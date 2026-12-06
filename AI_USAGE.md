# AI usage

I used Claude (Claude Code) throughout: for the requirements discussion, the plan, the implementation, the tests and the documentation. I reviewed and approved each change before it was committed, and I verified the results by running the tests and the application. The examples below are real decisions from this assignment.

## 1. Cross-source duplicates: flag, do not merge
- **Problem:** the same real-world transaction can arrive from both systems, but they share no transaction identifier.
- **AI recommendation:** do not deduplicate automatically on matching attributes (customer, date, amount, currency, direction). Two genuine transactions can match exactly, for example two identical purchases on the same day; merging them silently loses money movement. Keep both rows and record a `POTENTIAL_DUPLICATE` issue for reconciliation.
- **Decision:** accepted.
- **Why:** losing a real transaction is worse than temporarily double counting a known, flagged one. The trade-off (analytics may double count until reconciliation) is documented in DESIGN.md.

## 2. Database failures: bounded retry, then stop
- **Problem:** what to do when a batch cannot be written.
- **AI recommendation:** retry the whole batch a bounded number of times for transient errors only (SQLite busy or locked), then stop the run and report it, instead of skipping the failed batch and continuing.
- **Decision:** accepted.
- **Why:** skipping a batch silently drops up to `BatchSize` records, which violates "records must not be silently dropped". Stopping is safe because ingestion is idempotent: re-running the source resumes correctly without a checkpoint mechanism.

## 3. Duplicate handling without exceptions
- **Problem:** detect same-source duplicates (the repeated A-900104, and every record on a re-run).
- **AI recommendation:** a unique index on `(SourceSystem, TransactionRef)` and `INSERT ... ON CONFLICT DO NOTHING`, reading which rows were actually inserted, instead of catching unique-constraint exceptions or selecting before inserting.
- **Decision:** accepted.
- **Why:** duplicates are an expected case, not an error; one statement avoids a read-then-write race and exception-driven control flow. The same pattern keeps quality issues from being recorded twice.

## 4. Set-based batch persistence (I corrected the AI)
- **Problem:** the first implementation inserted rows one by one inside each batch transaction. I asked why: batching was chosen to reduce database operations.
- **AI answer and recommendation:** it confirmed that a 1,000-row batch executed about 2,000 statements (one `INSERT` and one potential-duplicate `SELECT` per row), so batching only reduced commits. It had chosen single-row inserts to read the affected-row count per record. It recommended multi-row `INSERT ... ON CONFLICT DO NOTHING RETURNING`, which reports exactly which rows were inserted, plus one join for potential duplicates and multi-row issue inserts; same-batch duplicates resolved in memory (first occurrence wins).
- **Decision:** accepted, with a 30-minute limit and only essential regression tests.
- **Why:** it keeps every guarantee (deduplication, issue tracking, atomicity, retry) while reducing a 1,000-row batch to about 10 statements.
- **What the tests showed:** the first version put up to 32,000 parameters in one statement, and a 4,000-row test took 57 seconds. The AI's first two explanations (Dapper parameter handling, then the shape of the test data) were wrong; measuring after each change ruled them out. Statements are now capped at about 2,000 parameters, and the suite runs in 5 seconds again (verified). The suspected cause is that SQLite looks up named parameters linearly, so binding is quadratic in the parameter count; this was not profiled, and the fix changed the test size at the same time, so the cause is not isolated.

## 5. Architecture review after the tests passed (I corrected the AI)
After submission, all 74 tests passed and the end-to-end output was correct. I reviewed the code anyway and rejected several design decisions: passing tests showed the behaviour was right, not that the code was maintainable. I asked for the corrections below on `main`, one change at a time, each shown as a diff before its commit, with the database content and analytics output compared against a baseline after every change (identical each time). Each entry describes the actual code before and after.

### 5.1 Positional persistence arrays → typed rows
- **Original:** the store built each row as `object?[]` and kept the column names in separate `string[]` lists (`TransactionColumns`, `IssueColumns`); `MultiRowInsert` matched them by position.
- **Problem I identified:** a value and its column were linked only by index. Adding or reordering a column could silently write a value into the wrong column, and the compiler could not help.
- **Principle:** strongly typed persistence models; readability.
- **Requested:** typed rows for each table.
- **Correction:** `TransactionRow` and `IssueRow` records (`PersistenceRows.cs`) with a `From(...)` mapping from the domain model and a `Columns` list that declares each column name together with the property it reads. `MultiRowInsert<TRow>` takes typed rows.
- **Why better:** each column is declared once next to its value; mapping from the domain model to the stored representation is in one place.

### 5.2 Exception-driven validation → explicit results
- **Original:** every rule threw an internal `RejectionException`; each normalizer wrapped its whole body in `try`/`catch` and turned the exception into a rejection. Correction rules wrote into an `ICollection<QualityIssue>` passed in by the caller.
- **Problem I identified:** invalid data is an expected outcome, not an error, yet it was handled as control flow by exception; and rules had a side effect on a list they did not own.
- **Principle:** no exception-driven business validation; no hidden side effects; explicit contracts.
- **Requested:** explicit validation results instead of exceptions.
- **Correction:** `RuleResult<T>` (accepted value with its corrections, or a rejection). Every rule returns one (`NormalizeCustomerRef`, `NormalizeFullName`, `NormalizeCurrency`, `RequireMinorUnitPrecision`, `MapCategory`, and the source-specific date, amount and direction rules). Normalizers return early on a rejection and merge the corrections of the accepted values. `RejectionException` was deleted. The only remaining `catch` is for `JsonException` at the JSON boundary, where the serializer can report a wrong shape only by throwing; it becomes an `INVALID_RECORD` result.
- **Why better:** each rule's signature says it can reject; the flow of a normalizer reads top to bottom; rules have no side effects and are tested by their return value.

### 5.3 Manual JSON traversal → typed DTOs
- **Original:** the Source B normalizer read the `JsonElement` property by property with helpers (`Property`, `Child`, `String`) that threw on a missing or wrong-typed field.
- **Problem I identified:** the shape of the provider's payload was spread across the code and mixed with business rules.
- **Principle:** strongly typed DTOs; isolate provider-specific parsing from business logic.
- **Requested:** strongly typed DTOs for the source format.
- **Correction:** the element is deserialized once into `CardTransactionDto`, `AccountDto`, `HolderDto`, `AmountDto` and `MerchantDto`; the rules read typed properties. A name rejection still stores the holder object exactly as received.
- **Why better:** the payload shape is declared in one place and the rules no longer navigate JSON.

### 5.4 Static business logic → injected instances behind interfaces
- **Original:** the shared rules were a `static class BusinessRules`; reference data was passed into individual calls; the source-specific rules were `static` methods of the normalizers; the adapters depended on the concrete normalizer classes.
- **Problem I identified:** business logic hidden in static helpers cannot be replaced or injected, hides its dependencies, and couples every caller to one implementation.
- **Principle:** Dependency Inversion; explicit dependencies through constructor injection; static code only for stateless technical helpers.
- **Requested:** instance classes with constructor injection and meaningful interfaces for rules, normalizers, adapters and services; static methods only for pure technical helpers.
- **Correction:** `ITransactionRules` / `TransactionRules`, with `ReferenceData` injected (so `NormalizeCurrency` no longer takes it as a parameter). Both normalizers receive `ITransactionRules` and implement `IRecordNormalizer<TRecord>` (`string` for Source A, `JsonElement` for Source B); their rule methods are instance methods. The adapters depend on `IRecordNormalizer<TRecord>`. Everything is registered in `Program.cs`. What remains static: text casing and whitespace helpers, regexes, JSON reading helpers, `MinorUnits`, row mapping and SQL text building, and constants.
- **Why better:** dependencies are visible in constructors, each component can be replaced or tested through its interface, and normalizers and adapters depend on abstractions.

### 5.5 Source selection in code → registered adapters
- **Original:** `Program.cs` chose the source with `name == "A" ? new CoreBankingCsvSource(...) : new CardProcessorJsonSource(...)` inside the ingestion loop.
- **Problem I identified:** adding a source meant editing that conditional; adapters were constructed outside the container.
- **Principle:** Open/Closed; Adapter pattern with a single composition root.
- **Requested:** adapters resolved through DI, so a new source needs no change to business logic.
- **Correction:** each adapter is registered as a keyed `ITransactionSource` (`A`, `B`) with its normalizer; the loop resolves sources by key. `IngestionService` works on `ITransactionSource` only.
- **Why better:** a new source is a new adapter, a normalizer and one registration; `IngestionService`, the rules and the store do not change.

### 5.6 Hidden side effects in the ingestion service
- **Original:** `IngestionService.SaveAsync` saved the batch, then updated the run summary and cleared the caller's batch list.
- **Problem I identified:** a method named "save" also mutated two objects it received, which made the loop's state changes invisible at the call site.
- **Principle:** no hidden side effects; single responsibility; readability.
- **Requested:** removal of hidden side effects.
- **Correction:** `SaveAsync` returns the `BatchResult` and changes neither argument; the loop adds the result to the summary and starts a new batch list.
- **Why better:** every state change of a run is visible in `IngestAsync`.

### 5.7 Not corrected yet (stated as limitations in DESIGN.md)
These were identified in the same review but did not fit the time box. They are recorded rather than presented as done:
- **Separation of persistence responsibilities:** `SqliteTransactionStore` still classifies records (rejected, same-batch duplicate, corrected) as well as writing them; that classification belongs in Core.
- **Architectural boundary of parsing:** the CSV split and the Source B DTOs are still in the Core normalizers instead of the Infrastructure adapters.
- `ReferenceDataLoader` is still static.

## Other corrections during the work
- A lock test hung: the AI set SQLite's busy timeout to 0, which means "wait forever", not "fail immediately". The test now uses 1 second.
- I asked for commits to follow the actual development order (one change, approval, commit) instead of splitting a finished milestone into commits afterwards; the workflow was changed from M2 onwards.
- When I asked about the design, the AI first argued that the code was acceptable because the tests passed. I rejected that argument; the review in section 5 followed.
