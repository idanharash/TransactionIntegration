# Multi-Source Transaction Integration

A console application that ingests transactions from two source systems, applies the business rules and loads them into one SQLite target model, then answers the three analytics questions with SQL.

- **Source A, core banking:** semicolon-delimited CSV extract (`data/core_banking.csv`).
- **Source B, card processor:** the REST API response, saved as a JSON file (`data/card_processor.json`).

Design and trade-offs: [DESIGN.md](DESIGN.md). AI usage: [AI_USAGE.md](AI_USAGE.md).

## Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Nothing else: SQLite is embedded (NuGet `Microsoft.Data.Sqlite`), no server and no database tools are needed.

## Quick start
From the repository root, ingest both sources and print all analytics results:
```powershell
dotnet run --project src/TransactionIntegration.Console -- --source all && dotnet run --project src/TransactionIntegration.Console -- --analytics
```
The `&&` operator needs PowerShell 7 or later (`pwsh`); Windows PowerShell 5.1 does not support it. There, run the two commands one after the other.

## Build and test
Run every command from the repository root.
```powershell
dotnet build
dotnet test
```
`dotnet test` runs the unit tests and the integration tests (real SQLite database files in the temp folder).

## Run
```powershell
dotnet run --project src/TransactionIntegration.Console -- --source A
dotnet run --project src/TransactionIntegration.Console -- --source B
dotnet run --project src/TransactionIntegration.Console -- --source all
dotnet run --project src/TransactionIntegration.Console -- --analytics
```
The database is `transactions.db` in the current folder, created on first use from `schema.sql`. To start again from an empty database:
```powershell
Remove-Item transactions.db
```
Settings (one section per component: file paths, `Ingestion:BatchSize` default 1000, `Retry`) are in `src/TransactionIntegration.Console/appsettings.json` and are validated at startup. Reference data (exchange rates, transaction code and MCC mappings) is in `config/reference-data.json`.

## Demonstration with the sample data
On an empty database, `--source A` then `--source B`:
```
Ingestion summary: CORE_BANKING          Ingestion summary: CARD_PROCESSOR
  Received records:      9                 Received records:      5
  Inserted transactions: 6                 Inserted transactions: 3
  Duplicates:            1                 Duplicates:            0
  Rejected records:      2                 Rejected records:      2
  Corrected records:     2                 Corrected records:     2
  Potential duplicates:  0                 Potential duplicates:  0
```
Running `--source all` again inserts nothing: A reports 0 inserted, 7 duplicates, 2 rejected; B reports 0 inserted, 3 duplicates, 2 rejected.

What happened to each sample record:

| Record | Outcome | Issue type |
|---|---|---|
| A-900104 (second line) | Duplicate in the same file, not inserted | `DUPLICATE` |
| A-900104 | Loaded; `usd` → `USD` | `CURRENCY_CASE_NORMALIZED` |
| A-900105 | Rejected: no customer name | `MISSING_CUSTOMER_NAME` |
| A-900106 | Rejected: 31/09/2026 is not a date | `INVALID_DATE` |
| A-900107 | Loaded; 45,000 ILS debit flagged for review | none |
| A-900108 | Loaded; code 99 is unmapped → `UNKNOWN` | `UNKNOWN_CATEGORY` |
| B-77002 | Loaded; no merchant → `UNKNOWN` | `UNKNOWN_CATEGORY` |
| B-77003 | Rejected: last name is null | `MISSING_LAST_NAME` |
| B-77004 | Loaded; -75.50 with DEBIT → 75.50 DEBIT | `NEGATIVE_AMOUNT_NORMALIZED` |
| B-77005 | Rejected: no CHF exchange rate | `MISSING_EXCHANGE_RATE` |

The sample data contains no cross-source potential duplicate: the only candidate pair (A-900108 / B-77003) includes a rejected record. Detection is covered by `CrossSourceDuplicateTests`.

## Analytics results
`analytics.sql` holds the three queries. `--analytics` runs that file and prints the results; after loading both sources:

**Q1: Monthly income, spending and net balance per customer (ILS)**

| CustomerRef | FullName | Month | IncomeIls | SpendingIls | NetBalanceIls |
|---|---|---|---|---|---|
| CUST-12345 | Dana Levi | 2026-10 | 1500.00 | 290.50 | 1209.50 |
| CUST-23456 | Yossi Cohen | 2026-10 | 0.00 | 46554.85 | -46554.85 |
| CUST-34567 | Noa Mizrahi | 2026-10 | 2000.00 | 332.63 | 1667.37 |
| CUST-56789 | Avi Peretz | 2026-10 | 0.00 | 1280.00 | -1280.00 |

**Q2: Top 3 spending categories in October 2026 (ILS)**

| Category | SpendingIls |
|---|---|
| TRANSFER | 46200.00 |
| UNKNOWN | 1280.00 |
| CARD_PURCHASE | 563.13 |

`UNKNOWN` is included: no rule excludes unmapped categories (A-900108, transaction code 99).

**Q3: Transactions requiring manual review**

| TransactionRef | SourceSystem | CustomerRef | CustomerFullName | BusinessDate | Direction | OriginalAmount | Currency | IlsAmount | Category | Description |
|---|---|---|---|---|---|---|---|---|---|---|
| A-900107 | CORE_BANKING | CUST-23456 | Yossi Cohen | 2026-10-15 | DEBIT | 45000.00 | ILS | 45000.00 | TRANSFER | Transfer To Unknown Account |

## Inspecting the processed data and quality issues
`transactions.db` is a standard SQLite file with two tables (`Transactions`, `DataQualityIssues`; see `src/TransactionIntegration.Infrastructure/Persistence/schema.sql`). Open it with any SQLite client, for example the `sqlite3` shell or the VS Code extension "SQLite Viewer":
```sql
SELECT * FROM Transactions ORDER BY Id;
SELECT SourceSystem, TransactionRef, IssueType, Outcome, OriginalValue, CorrectedValue, Reason, RecordContent
FROM DataQualityIssues ORDER BY Id;
```
Amounts are stored in minor units (`23050` = 230.50). Rejected and duplicate records keep the full source line or JSON in `RecordContent`.

## Project layout
```
src/TransactionIntegration.Core            models, business rules, normalizers, ingestion flow
src/TransactionIntegration.Infrastructure  CSV/JSON sources, SQLite store (Dapper), schema.sql, analytics runner
src/TransactionIntegration.Console         composition root and command line
tests/TransactionIntegration.Tests         unit tests and SQLite integration tests
```
