# Design

## Architecture
One console application, three production projects and one test project. Dependencies point inwards.

| Project | Responsibility |
|---|---|
| `Core` | Model (`NormalizedTransaction`, `QualityIssue`, `RecordResult`); typed source inputs (`CoreBankingRecord`, `CardTransactionRecord`, wrapped in `SourceRecord<T>`); the shared rules (`ITransactionRules` / `TransactionRules`); one normalizer per source (`IRecordNormalizer<T>`); `RuleResult<T>`; `IngestionService` (`IIngestionService`, batching); `BatchClassification` (business decisions of a batch); the `ITransactionSource` and `ITransactionStore` contracts; `AddApplication`. No database, file, CSV or JSON code. |
| `Infrastructure` | Source adapters `CoreBankingAdapter` and `CardProcessorAdapter` (`ITransactionSource`): file access, CSV header/delimiter/columns, JSON and the provider DTOs, mapping to the Core input model. `SqliteTransactionStore` (Dapper, typed `TransactionRow` / `IssueRow`), `SqliteDatabase`, embedded `schema.sql`, `AnalyticsRunner`, `ReferenceDataLoader`, typed options per component; `AddInfrastructure`. |
| `Console` | Composition root (`Program.cs` on the Generic Host: configuration, logging, options validation, Ctrl+C; `AddApplication`, `AddInfrastructure`, `AddConsoleApplication`); `ApplicationRunner` (orchestrates a command), `CommandLineParser`, `ConsoleReporter`. |
| `Tests` | Unit tests for the rules and normalizers (fed through the adapters); integration tests on real SQLite files. |

Standard .NET Generic Host, configuration, DI, options and logging only; no EF Core, mediator, CLI framework or generic repository.

**Code conventions.**
- Rules, normalizers, adapters, the store, the loader, the ingestion service and the runner are instance classes with constructor injection; settings arrive as `IOptions<T>` bound from one `appsettings.json` section each and validated at startup.
- Registrations are plain typed registrations (`AddSingleton<IService, Implementation>()`, `AddKeyedSingleton<ITransactionSource, CoreBankingAdapter>("A")`). One factory remains: `ReferenceData`, the result of loading a file.
- Interfaces exist where a consumer depends on a replaceable component (`ITransactionSource`, `ITransactionStore`, `ITransactionRules`, `IRecordNormalizer<T>`, `IIngestionService`); single-use concrete classes have none.
- Static code is limited to technical helpers (text casing, regexes, JSON reading, `FilePaths`, `MinorUnits`, row mapping, SQL text building), factory methods, constants and the DI extension methods.
- Expected data problems are values (`RuleResult<T>`, `RecordResult`), never exceptions; exceptions mean a bug or a structural failure that stops the run.

## Processing flow
1. **Read (streamed).** `ApplicationRunner` resolves the adapter for each source key on the command line. `CoreBankingAdapter` checks the file and header, then reads line by line with `StreamReader`; `CardProcessorAdapter` reads element by element with `JsonSerializer.DeserializeAsyncEnumerable`. Neither file is loaded whole. Each adapter maps a record to the Core input model (`SourceRecord<T>`: a typed record, or the format error and original content).
2. **Normalize.** The adapter passes the typed record to its `IRecordNormalizer<T>`. Every rule returns a `RuleResult<T>`: a value with its corrections, or a rejection. The normalizer returns at the first rejection and otherwise collects all corrections; the result is a `RecordResult`: a `NormalizedTransaction` plus its corrections, or a rejection with the original record content.
3. **Batch.** `IngestionService` collects `Ingestion:BatchSize` records (default 1000) and saves batches sequentially; each save returns a `BatchResult` that the service adds to the run summary (a mutable accumulator owned by the run). A saved batch is never modified.
4. **Persist atomically, set-based.** `SqliteTransactionStore` opens one database transaction per batch. The business decisions are made by `BatchClassification` (Core); the store supplies what only the database knows and writes the result:
   - `BatchClassification` records rejections, and treats a reference seen earlier in the same batch as a duplicate (the first occurrence wins);
   - the remaining valid records go in multi-row `INSERT ... ON CONFLICT (SourceSystem, TransactionRef) DO NOTHING RETURNING SourceSystem, TransactionRef`. Returned rows were inserted; `BatchClassification` gives any other record a `DUPLICATE` issue (with its source content) and records corrections only for inserted rows;
   - one join returns stored rows of another source with the same customer, business date, amount, currency and direction; `BatchClassification` turns them into one `POTENTIAL_DUPLICATE` issue per inserted row;
   - all issues (rejections, corrections, duplicates, potential duplicates) go in multi-row `INSERT ... ON CONFLICT (SourceSystem, TransactionRef, IssueType) DO NOTHING`.
   - Statements are split at about 2,000 parameters, well below SQLite's limit of 32,766. A 1,000-row batch takes about 10 statements. With up to 32,000 parameters per statement, a 4,000-row test took 57 s; with the cap (and a 1,000-row test) the whole suite takes 5 s. The suspected cause, not isolated or profiled, is that SQLite looks up named parameters linearly, which makes binding quadratic in the parameter count.
5. **Failures.** `SQLITE_BUSY` / `SQLITE_LOCKED` retry the whole batch, at most `Retry:MaxAttempts` (3) times with a growing delay. Any other error, or the last failed attempt, rolls the batch back and stops the run with exit code 1. Earlier batches stay committed. There is no checkpoint: re-running the source is safe because ingestion is idempotent.
6. **Report.** `ConsoleReporter` prints received, inserted, duplicates, rejected, corrected and potential duplicates per source. Exit codes: 0 success, 1 failure or Ctrl+C (committed batches are kept), 2 invalid arguments. An invalid setting stops the host at start, before any work.

## Physical data model
Two tables (`src/TransactionIntegration.Infrastructure/Persistence/schema.sql`), created on start with `CREATE ... IF NOT EXISTS`; no migration framework.

**`Transactions`:** one row per integrated transaction. Customer reference and full name are stored on the row (no customer table: there is no customer master data to own). Money is `INTEGER` minor units: `OriginalAmountMinor` + `Currency`, and `IlsAmountMinor`; both positive, with `Direction` `DEBIT`/`CREDIT`. Time is `TransactionTimestampUtc`, `OriginalOffset` and `BusinessDate`. `CHECK` constraints guard directions, signs, currency format and the review flag.
- Unique index `(SourceSystem, TransactionRef)`: same-source deduplication.
- Non-unique index `(CustomerRef, BusinessDate, OriginalAmountMinor, Currency, Direction)`: potential-duplicate lookup; it also serves per-customer monthly analytics.
- Partial index on `RequiresReview = 1`.

**`DataQualityIssues`:** one row per issue: source, transaction reference, specific `IssueType`, `Outcome` (`REJECTED`, `CORRECTED`, `DUPLICATE`, `POTENTIAL_DUPLICATE`), reason, original and corrected value, and `RecordContent` (the full source line or JSON) for rejected and duplicate records. Unique index `(SourceSystem, TransactionRef, IssueType)` makes repeated ingestion add no issues.

## Key decisions and alternatives
| Decision | Why | Alternatives considered |
|---|---|---|
| SQLite + Dapper, explicit SQL | Zero-install for the reviewer, real SQL for constraints and analytics, `ON CONFLICT` support. | EF Core (excluded; hides the SQL that matters here); a server database (setup cost). |
| Multi-row `ON CONFLICT DO NOTHING RETURNING` | Duplicates are an expected case, handled without exceptions or a read-then-write race; `RETURNING` tells exactly which rows were inserted, so batching reduces statements and not only commits. | Single-row inserts with the affected-row count (first version: about 2,000 statements per 1,000-row batch); catching unique-constraint exceptions; `SELECT` before `INSERT`. |
| Cross-source duplicates are only flagged | No shared business identifier; matching attributes can be two genuine transactions (two identical coffees on the same day). Both rows are kept and a `POTENTIAL_DUPLICATE` issue is recorded on the later one. **Analytics may double count until reconciliation.** | Automatic merge or discard (rejected: risk of silently losing a real transaction). |
| One transaction per batch, bounded retry, stop on persistent failure | A batch is all or nothing, so transactions and their issues never diverge. Stopping keeps order and makes the failure visible; idempotency makes a re-run safe. | Skipping failed batches (silent data loss); per-record transactions (slow, partial batches). |
| Integer minor units | Exact storage and aggregation; `decimal` in C#. | `REAL` (binary rounding errors); `TEXT` decimals (no arithmetic). |
| Reference data in `config/reference-data.json`, loaded once | Changeable without a build; no extra tables. | Hard-coded values; database tables (not approved). |
| Rules return `RuleResult<T>`; normalizers return early on a rejection | Invalid data is an expected outcome, so it is a value, not control flow by exception; corrections travel with the value, so no rule writes to a list it was given. | Throwing an internal `RejectionException` and catching it in the normalizer (the first version, replaced). |
| Rules and normalizers are injected instances behind interfaces | Dependencies (reference data) are explicit, normalizers and adapters depend on abstractions, and a new source is a new adapter, normalizer and registration. | A static `BusinessRules` class (the first version, replaced). |
| Adapters own the source format; Core receives typed records | Core normalizes and validates business values only; CSV and JSON details change in one class per source. | Normalizers that split CSV lines and read `JsonElement` (the first version, replaced). |
| Batch decisions in Core, store does database work only | Duplicate, correction and potential-duplicate decisions are testable without SQL; the store keeps atomicity, `RETURNING` and set-based statements. The match criteria stay in one SQL join so matching remains set-based. | Classification inside the store (the first version, replaced); loading candidate rows into memory to match them in C#. |
| Generic Host for the console tool | Standard configuration, logging, `ValidateOnStart` options validation and Ctrl+C handling (`ApplicationStopping`) without custom wiring; the run itself is one call to `ApplicationRunner`. | Hand-built `ConfigurationBuilder` + `ServiceCollection` with `Console.CancelKeyPress` (an intermediate version, replaced). |

## Data quality policies and assumptions
| Issue in the data | Handling | Issue type |
|---|---|---|
| Missing customer name | Reject | `MISSING_CUSTOMER_NAME` |
| Missing first or last name | Reject | `MISSING_FIRST_NAME`, `MISSING_LAST_NAME` |
| Invalid date (31/09/2026), or a B timestamp without an offset | Reject | `INVALID_DATE` |
| Unknown transaction code or MCC, or no merchant | Category `UNKNOWN`, recorded | `UNKNOWN_CATEGORY` |
| Currency without an exchange rate (CHF) | Reject | `MISSING_EXCHANGE_RATE` |
| Lowercase currency | Uppercase, recorded | `CURRENCY_CASE_NORMALIZED` |
| Negative amount with explicit direction (B) | Absolute value, direction kept, recorded | `NEGATIVE_AMOUNT_NORMALIZED` |
| Numeric amount as a string (B) | Converted to decimal, recorded | `AMOUNT_STRING_CONVERTED` |
| Same reference twice in one source | Not inserted again, recorded | `DUPLICATE` |
| Same customer, business date, amount, currency, direction across sources | Both kept, recorded | `POTENTIAL_DUPLICATE` |
| Record that cannot be read (wrong field count, non-numeric amount, more than 2 decimals, unknown direction, missing reference, non-numeric customer number) | Reject | `INVALID_RECORD`, `INVALID_AMOUNT`, `INVALID_DIRECTION`, `MISSING_TRANSACTION_REF`, `INVALID_CUSTOMER_REF` |

Assumptions:
- **Customer identity:** identifiers map deterministically: legacy `0012345` and card `CUST-12345` are the same customer, `CUST-` + the number without leading zeros. No mapping table.
- **Names:** Source A is "LAST FIRST": the first word is the last name, the remaining words the first name. Names are title-cased to "First Last".
- **Dates:** Source A dates are midnight in `Asia/Jerusalem` with the offset in effect on that date (DST aware); BusinessDate is that date. Source B keeps the original offset; the timestamp is stored in UTC and BusinessDate is the local date in the original offset. Near midnight this can differ from the Israeli calendar date.
- **Direction:** Source A negative = DEBIT, zero or positive = CREDIT. Source B direction must be `DEBIT` or `CREDIT`.
- **Precision and rounding:** all supplied currencies have 2 decimal places. An original amount with more decimals is rejected rather than rounded. The ILS amount is computed once per transaction, `amount × rate`, rounded to 2 decimals, midpoint away from zero; analytics sum the stored integers, so totals never re-round.
- **Review:** a debit whose ILS amount is strictly greater than 10,000.00.
- **Descriptions:** Source A `DESCR` title-cased (as in the target example); Source B merchant name; none when the merchant is missing. Branch and country code are not part of the target model and are not stored.
- **Structural failures stop the run:** a CSV with an unexpected header or a file that is not a JSON array is a delivery problem, not a record problem.
- **Unique issue index limitation:** at most one issue per record and issue type. Because every correction rule has its own type this loses no corrections, but: only the first rejection reason of a record is stored; several potential-duplicate matches are combined into one issue; records without a reference (NULL) are not deduplicated, so re-running such a rejected record records it again.

## Production questions
- Is there a shared business identifier (card authorization ID, end-to-end reference) for reliable cross-source matching? Who reconciles potential duplicates, and how is the decision recorded?
- Is the customer-number mapping really deterministic, or is there a customer master system to use instead?
- Which exchange rate applies: transaction date, posting date, or settlement? From which provider?
- What is the bank's business day for card transactions abroad: the local date or the Israeli date?
- Can a source correct or reverse a transaction after delivery (same reference, new values)? Today the first version wins.
- Retention, access rules and audit requirements for rejected records, which contain personal and financial data.
- Expected latency for Source B: is the nightly view enough, or is near-real-time reporting needed?

## Limitations and production considerations
This is production-oriented, not production-ready.
- **Bulk ingestion and volume (1.5 million/day):** each batch is already written with a few set-based statements in one transaction. On a server database, load each batch into a staging table with the bulk API (`SqlBulkCopy`, PostgreSQL `COPY`) and apply deduplication, issue recording and potential-duplicate matching as `INSERT ... SELECT` from it. Batches of the same source could run in parallel once ordering no longer matters. No benchmark was run.
- **Database scaling:** move to SQL Server or PostgreSQL; partition `Transactions` by `BusinessDate` (month); keep the unique key per source; archive old partitions; serve analytics from a read replica or pre-aggregated monthly tables.
- **Historical exchange rates:** replace the single rate per currency with a dated rate table and convert with the rate of the BusinessDate; store the rate used on the transaction.
- **Customer master data:** resolve customers through the bank's master data service instead of string normalization; store a stable customer key.
- **Cross-source reconciliation:** a reconciliation process (or analyst queue) over `POTENTIAL_DUPLICATE` issues that confirms or dismisses each match; analytics then exclude confirmed duplicates.
- **Scheduling:** an external scheduler (nightly for A, frequent for B); not part of this application. The Source B adapter becomes an HTTP adapter: an `ITransactionSource` that calls the API with authentication, paging and a "since" cursor, and streams the response with the same `DeserializeAsyncEnumerable`, reusing `CardProcessorNormalizer` unchanged.
- **Additional sources:** one new `ITransactionSource` adapter plus an `IRecordNormalizer<TRecord>`, registered as a keyed source in `AddInfrastructure`, plus its options section; the rules, `IngestionService`, store and analytics stay the same. A `SourceSystem` value is added to the CHECK constraint.
- **Security of financial data:** encrypt the database at rest and the transport to the APIs; keep credentials in a secret store; restrict access to `RecordContent` (raw personal data) and `CustomerFullName`; mask names in non-production copies. Logs never contain record content, names or amounts (already the case).
- **Monitoring and recovery:** metrics per run (received, rejected, duplicates, duration) with alerts on failure or unusual rejection rates; a failed run is recovered by re-running the source, which idempotency makes safe. With very large files, a checkpoint (last committed batch) would avoid re-reading the file.

## Known limitations of the code structure
- `ApplicationRunner` resolves the adapter for each command-line key through `IServiceProvider.GetRequiredKeyedService`, because the key is known only at run time; injecting every adapter would also load the reference data for `--analytics`.
- `ReferenceData` is registered with one factory delegate (the result of `ReferenceDataLoader.Load()`).
- The potential-duplicate match criteria are expressed in the store's SQL join, not in Core, so matching stays set-based.
