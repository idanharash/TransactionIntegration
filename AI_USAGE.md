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

## Other corrections during the work
- A lock test hung: the AI set SQLite's busy timeout to 0, which means "wait forever", not "fail immediately". The test now uses 1 second.
- I asked for commits to follow the actual development order (one change, approval, commit) instead of splitting a finished milestone into commits afterwards; the workflow was changed from M2 onwards.
