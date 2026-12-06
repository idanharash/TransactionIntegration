# CLAUDE.md

Multi-source transaction integration (home assignment, C# / .NET 10 approved instead of Python).
Scope, time budget and definition of done: [docs/KICKOFF.md](docs/KICKOFF.md). Design: [DESIGN.md](DESIGN.md).

## Layout
- `src/TransactionIntegration.Core`: models, normalization rules, ingestion flow, store/source interfaces. No I/O libraries.
- `src/TransactionIntegration.Infrastructure`: file sources (CSV, JSON), SQLite store (Dapper), `schema.sql`.
- `src/TransactionIntegration.Console`: composition root, command-line handling.
- `tests/TransactionIntegration.Tests`: unit tests and integration tests on real SQLite files.

## Commands (run from the repository root)
```powershell
dotnet build
dotnet test
dotnet run --project src/TransactionIntegration.Console -- --source all
dotnet run --project src/TransactionIntegration.Console -- --analytics
```

## Working rules
Project profile: home assignment, 4 hours, ready by 21:00.
- The kickoff Must list and exclusions are the scope. Classify any proposal (correctness / requirement / optional / future); only the first two without asking.
- No business rules beyond the approved policies. No EF Core, MediatR, CQRS, generic repositories, CLI frameworks or extra tables.
- Small, buildable commits, one-line messages, only with approval. The user pushes.
- Unit tests for business logic, integration tests on real SQLite for persistence and integrity. No E2E, load, mutation tests or coverage targets.
- Never log raw record content, customer names or amounts.
- Report facts separately from assumptions. One bounded final review; when done, stop.
