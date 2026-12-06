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

---
Sections 5–17 come from my review after submission. All 74 tests passed and the end-to-end output was correct, but I rejected the design anyway: passing tests showed the behaviour was right, not that the code was maintainable. I asked for the corrections on `main`, one change at a time, each shown as code before its commit. After every change the database content and analytics output were compared with a baseline taken before the refactoring (identical each time), and exit codes were checked.

## 5. Positional persistence arrays → typed rows
- **Original AI decision:** the store built each row as `object?[]`, with the column names in separate `string[]` lists; `MultiRowInsert` matched them by position.
- **My objection:** a value and its column were linked only by index; adding or reordering a column could silently write into the wrong column. Principle: strongly typed persistence models.
- **Correction:** `TransactionRow` and `IssueRow` records with a `From(...)` mapping and a `Columns` list declaring each column name with the property it reads; `MultiRowInsert<TRow>` takes typed rows.
- **Rationale:** each column is declared once next to its value, and the compiler checks the mapping.

## 6. Exception-driven validation → explicit results
- **Original AI decision:** every rule threw an internal `RejectionException`; each normalizer wrapped its body in `try`/`catch`. Correction rules added issues to an `ICollection<QualityIssue>` passed in by the caller.
- **My objection:** invalid data is an expected outcome, not an error; control flow by exception, and rules with a side effect on a list they did not own.
- **Correction:** `RuleResult<T>` (a value with its corrections, or a rejection). Every rule returns one; normalizers return early on a rejection and merge the corrections. `RejectionException` was deleted. The only remaining `catch` is for `JsonException` at the JSON boundary (the serializer reports a wrong shape only by throwing); it becomes an `INVALID_RECORD` result.
- **Rationale:** each rule's signature says it can reject; normalizers read top to bottom; rules are tested by their return value.

## 7. Manual JSON traversal → typed DTOs
- **Original AI decision:** the Source B normalizer read the `JsonElement` property by property with helpers that threw on a missing or wrong-typed field.
- **My objection:** the provider's payload shape was spread through the business rules. Principle: strongly typed DTOs, provider parsing separate from business logic.
- **Correction:** the element is deserialized once into `CardTransactionDto`, `AccountDto`, `HolderDto`, `AmountDto` and `MerchantDto` (later moved into the adapter, see 12 and 15).
- **Rationale:** the payload shape is declared in one place.

## 8. Static business logic → injected instances
- **Original AI decision:** the shared rules were a `static class BusinessRules` with reference data passed into calls; the source-specific rules were `static` methods.
- **My objection:** static business logic hides dependencies, cannot be replaced or injected, and couples callers to one implementation. Static code is acceptable only for stateless technical helpers.
- **Correction:** `ITransactionRules` / `TransactionRules` with `ReferenceData` injected; normalizers receive `ITransactionRules` and their rules are instance methods.
- **Rationale:** dependencies are visible in constructors; components are replaceable and testable through their interfaces (Dependency Inversion).

## 9. Source selection in code → DI
- **Original AI decision:** `Program.cs` chose the source with `name == "A" ? new ... : new ...` in the ingestion loop.
- **My objection:** adding a source meant editing that conditional; adapters were built outside the container (Open/Closed).
- **Correction:** each adapter is a keyed `ITransactionSource` registration (`A`, `B`); see 16 for the final form.
- **Rationale:** a new source is a new adapter, normalizer and registration; `IngestionService` is unchanged.

## 10. Hidden side effects in the ingestion service
- **Original AI decision:** `IngestionService.SaveAsync` saved the batch, then updated the run summary and cleared the caller's batch list.
- **My objection:** a "save" method mutating two objects it received hid the run's state changes.
- **Correction:** `SaveAsync` returns the `BatchResult` and changes neither argument; the loop adds it to the summary and starts a new list.
- **Rationale:** every state change of a run is visible in `IngestAsync`.

## 11. Unnecessary immutability (I rejected the AI's correction)
- **Original AI decision:** while fixing 10 further, the AI turned `IngestionSummary` into an immutable record returning a new instance from `Add`.
- **My objection:** it is a simple accumulator used sequentially by one run, with no concurrency and no need for earlier states. Removing hidden side effects does not mean removing all mutation; no functional patterns without a reason.
- **Correction:** reverted; `IngestionSummary` stays a mutable class whose `Add` updates its counters.
- **Rationale:** pragmatic object-oriented C#; the change added ceremony without a benefit.

## 12. Parsing in Core → typed input models
- **Original AI decision:** the Core normalizers split CSV lines and read `JsonElement`. The AI's first fix only added `IRecordNormalizer<string>` and `IRecordNormalizer<JsonElement>`.
- **My objection:** interfaces did not fix the separation of concerns: Core still knew `JsonElement`, `JsonSerializer`, property traversal, CSV headers, delimiters, column positions and provider DTOs (SRP, DIP, architectural boundaries).
- **Correction:** Core receives typed input models, `CoreBankingRecord` and `CardTransactionRecord`, wrapped in `SourceRecord<T>` (a typed record, or the format error with the original content). Core has no CSV or JSON code; it keeps business value rules (dates, amounts, direction).
- **Rationale:** a format change touches one Infrastructure class; Core rules are independent of how a source delivers data.

## 13. Ingestion contracts and the service interface
- **Original AI decision:** `Contracts.cs` held four unrelated types; `Program.cs` used the concrete `IngestionService`.
- **My objection:** types could not be found by file name, and the documented "interface where a consumer depends on it" was not true in the code.
- **Correction:** one file per type; `IIngestionService`, registered and consumed through the interface.
- **Rationale:** discoverability, and code that matches its documentation.

## 14. Persistence responsibilities
- **Original AI decision:** `SqliteTransactionStore` decided each record's outcome (rejected, same-batch duplicate, corrected, already existing), built every quality issue with its reason text, counted the batch and wrote the SQL.
- **My objection:** business decisions inside the persistence layer (SRP, architectural boundaries).
- **Correction:** `BatchClassification` (Core) makes the decisions and builds the issues; the store opens the transaction, runs the `RETURNING` insert and the match query, reports the database's answers to it, writes the issues and commits. The match query returns the source and reference of both rows; the `"SOURCE REF"` text is built in Core.
- **Rationale:** the business rules of a batch are readable and testable without SQL; atomicity (one transaction per batch), `ON CONFLICT` idempotency, `RETURNING`, chunking and retry are unchanged.

## 15. Proper source adapters
- **Original AI decision:** after 12, file reading (`CoreBankingCsvSource`, `CardProcessorJsonSource`) and format mapping (`CoreBankingLineParser`, `CardTransactionJsonParser`) were separate classes.
- **My objection:** an adapter should encapsulate its source's data access, parsing, DTO mapping and coordination with the normalizer, without wrapper classes (Adapter pattern).
- **Correction:** `CoreBankingAdapter` and `CardProcessorAdapter`, both `ITransactionSource`, each owning its file access, format, DTOs and mapping to the Core input model; the parser classes were removed. `IngestionService` depends only on `ITransactionSource`.
- **Rationale:** one class per source system; adding a source changes neither `IngestionService` nor the existing adapters.

## 16. Factories and manual construction in DI → typed registrations and options
- **Original AI decision:** adapters, `SqliteDatabase`, `ReferenceDataLoader` and the options objects were built with `new` inside registration factories, with file paths passed as strings and `GetRequiredService` calls.
- **My objection:** the container should resolve the dependency graph; components should receive strongly typed `IOptions<T>` through their constructors.
- **Correction:** `AddKeyedSingleton<ITransactionSource, CoreBankingAdapter>("A")` and `...CardProcessorAdapter>("B")`; `IOptions<T>` for every setting (`DatabaseOptions`, `ReferenceDataOptions`, `CoreBankingOptions`, `CardProcessorOptions`, `RetryOptions`, `IngestionOptions`, `AnalyticsOptions`). `ReferenceDataLoader` became an instance class with injected options (it was static). Files are still checked only when used (`FilePaths.RequireExisting`), so `--analytics` does not need the reference data. One factory remains: `ReferenceData`, the result of loading the file.
- **Rationale:** explicit, validated configuration; no hidden construction; lazy, source-specific file validation preserved.

## 17. Composition root
- **Original AI decision:** `Program.cs` parsed arguments, loaded settings into one `AppSettings` class, registered everything, resolved services and ran ingestion and analytics, and printed all output.
- **My objection:** the entry point mixed composition, orchestration, parsing and output.
- **Correction:** `AddApplication` (Core), `AddInfrastructure` (Infrastructure) and `AddConsoleApplication` (Console) register their own components and bind one configuration section per options class with startup validation. `ApplicationRunner` orchestrates a command; `CommandLineParser` and `ConsoleReporter` handle arguments and output. `Program.cs` builds the Generic Host and calls the runner. Under deadline pressure the AI first built this without the Generic Host and with `Console.CancelKeyPress`; at my request it was moved onto the Generic Host (`ValidateOnStart`, Ctrl+C through `ApplicationStopping`).
- **Rationale:** each class has one reason to change; settings errors stop the run before any work; exit codes are unchanged (0, 1, 2).

## Remaining limitations (not corrected)
- `ApplicationRunner` resolves the adapter for each command-line key with `IServiceProvider.GetRequiredKeyedService`, because the key is known only at run time; injecting both adapters would load the reference data even for `--analytics`.
- `ReferenceData` is registered with one factory delegate.
- The potential-duplicate match criteria remain in the store's SQL join so matching stays set-based; Core decides what a match means.
- Ctrl+C handling was implemented but not tested manually.

## Other corrections during the work
- A lock test hung: the AI set SQLite's busy timeout to 0, which means "wait forever", not "fail immediately". The test now uses 1 second.
- I asked for commits to follow the actual development order (one change, approval, commit) instead of splitting a finished milestone into commits afterwards; the workflow was changed from M2 onwards.
- During the review the AI again completed several changes before asking for approval of each; I required one change, its code, my approval, then the commit, and the remaining changes followed that order.
- Commits had been authored with a test account name from the global git configuration; at my request the repository uses `idanharash` and the existing history was rewritten and force-pushed (contents unchanged).
- When I asked about the design, the AI first argued that the code was acceptable because the tests passed. I rejected that argument; the review in section 5 followed.
