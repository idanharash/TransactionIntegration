# Kickoff: Multi-Source Transaction Integration

Profile A, home assignment. Date: 2026-12-06. Language: C# / .NET 10 (approved instead of Python).

## Problem
A bank needs one queryable view of transactions from a legacy core banking CSV extract (A) and a card processor JSON API (B), with business rules applied, data quality issues traceable, and three analytics queries answered.

## Requirements (Must)
| # | Requirement | Verified by |
|---|---|---|
| R1 | Ingest A (semicolon CSV) and B (JSON file standing in for the API), streamed, in batches | integration tests, manual run |
| R2 | Unified customer ref `CUST-n` and full name "First Last" | unit tests |
| R3 | Original amount and currency, ILS amount (reference rates), positive amount and DEBIT/CREDIT | unit tests |
| R4 | Unified category (legacy code / MCC), UNKNOWN when unmapped | unit tests |
| R5 | Debits above 10,000 ILS flagged for review | unit tests |
| R6 | Approved data quality policies; rejected and corrected records traceable in DataQualityIssues | unit + integration tests |
| R7 | Same-source dedup by unique index; cross-source potential duplicates recorded, both kept; repeated ingestion idempotent | integration tests |
| R8 | One DB transaction per batch, bounded retry, stop on persistent failure | integration tests |
| R9 | `analytics.sql` with the three queries; results in README and via `--analytics` | integration tests, manual run |
| R10 | README, DESIGN, AI_USAGE | final review |

## Decisions recorded at kickoff
- Source B BusinessDate: the local date in the original offset. Source A: date in Asia/Jerusalem (midnight, DST aware).
- Description: A `DESCR` in title case; B merchant name. Null merchant: category UNKNOWN with a recorded correction.
- DataQualityIssues unique on (SourceSystem, TransactionRef, IssueType), inserted with ON CONFLICT DO NOTHING. Issue types are specific per rule.

## Out of scope
Web API, UI, Docker, CI/CD, brokers, scheduler, polling, mock REST server, microservices, checkpoints, load/mutation/E2E tests, extra tables, customer mapping table, production monitoring.

## Time budget (17:30 to 21:00, 3 h 30 min)
| Milestone | Planned end | Actual |
|---|---|---|
| M0 plan and approval | 17:45 | 17:35 |
| M1 Source A end to end | 18:30 | 17:43 |
| M2 Source B, quality policies, dedup | 19:15 | 17:52 |
| M3 batches and retry, analytics | 19:50 | 18:36 |
| M4 documentation | 20:15 | 19:05 |
| Final verification | 20:50 | |
| Push and submission | 21:00 | |

## Minimum successful deliverable
Both sources ingested with all approved policies, idempotent, three analytics queries correct, tests passing, README literally runnable.
