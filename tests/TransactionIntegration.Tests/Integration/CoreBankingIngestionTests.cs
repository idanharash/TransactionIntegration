using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Tests.Integration;

public class CoreBankingIngestionTests : DatabaseTest
{
    private sealed record StoredTransaction(
        string SourceSystem, string TransactionRef, string CustomerRef, string CustomerFullName, string TransactionTimestampUtc,
        string OriginalOffset, string BusinessDate, string Direction, long OriginalAmountMinor, string Currency, long IlsAmountMinor,
        string Category, string? Description, long RequiresReview);

    private sealed record StoredIssue(string? TransactionRef, string IssueType, string Outcome, string? OriginalValue, string? CorrectedValue, string? RecordContent);

    [Fact]
    public async Task Sample_file_is_persisted_with_normalized_values()
    {
        var summary = await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);

        Assert.Equal((9, 6, 1, 2, 2, 0), (summary.Received, summary.Inserted, summary.Duplicates, summary.Rejected, summary.Corrected, summary.PotentialDuplicates));
        var t = Assert.Single(await QueryAsync<StoredTransaction>("""
            SELECT SourceSystem, TransactionRef, CustomerRef, CustomerFullName, TransactionTimestampUtc, OriginalOffset, BusinessDate,
                   Direction, OriginalAmountMinor, Currency, IlsAmountMinor, Category, Description, RequiresReview
            FROM Transactions WHERE TransactionRef = 'A-900104'
            """));
        Assert.Equal(
            new StoredTransaction(SourceSystems.CoreBanking, "A-900104", "CUST-34567", "Noa Mizrahi", "2026-10-06T21:00:00Z", "+03:00",
                "2026-10-07", "DEBIT", 8990, "USD", 33263, "CARD_PURCHASE", "Netflix", 0),
            t);
        Assert.Equal(1, await ScalarAsync<long>("SELECT RequiresReview FROM Transactions WHERE TransactionRef = 'A-900107'"));
    }

    [Fact]
    public async Task Rejected_corrected_and_duplicate_records_are_traceable()
    {
        await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);

        var issues = await QueryAsync<StoredIssue>(
            "SELECT TransactionRef, IssueType, Outcome, OriginalValue, CorrectedValue, RecordContent FROM DataQualityIssues ORDER BY TransactionRef, IssueType");
        Assert.Equal(
            [
                ("A-900104", "CURRENCY_CASE_NORMALIZED", "CORRECTED"),
                ("A-900104", "DUPLICATE", "DUPLICATE"),
                ("A-900105", "MISSING_CUSTOMER_NAME", "REJECTED"),
                ("A-900106", "INVALID_DATE", "REJECTED"),
                ("A-900108", "UNKNOWN_CATEGORY", "CORRECTED"),
            ],
            issues.Select(i => (i.TransactionRef, i.IssueType, i.Outcome)));
        Assert.Equal("A-900106;0045678;BITON MICHAL;BSV;31/09/2026;300;ILS;01;BIT TRANSFER", issues.Single(i => i.IssueType == "INVALID_DATE").RecordContent);
        Assert.Equal(("99", "UNKNOWN"), issues.Single(i => i.IssueType == "UNKNOWN_CATEGORY") is var c ? (c.OriginalValue, c.CorrectedValue) : default);
        Assert.Equal(0, await ScalarAsync<long>("SELECT COUNT(*) FROM Transactions WHERE TransactionRef IN ('A-900105', 'A-900106')"));
    }

    [Fact]
    public async Task Repeated_ingestion_adds_no_transactions_or_issues()
    {
        await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);
        var issuesAfterFirstRun = await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues WHERE Outcome <> 'DUPLICATE'");

        var second = await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);

        Assert.Equal((0, 7, 2, 0), (second.Inserted, second.Duplicates, second.Rejected, second.Corrected));
        Assert.Equal(6, await ScalarAsync<long>("SELECT COUNT(*) FROM Transactions"));
        Assert.Equal(issuesAfterFirstRun, await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues WHERE Outcome <> 'DUPLICATE'"));
        // One DUPLICATE issue per transaction reference, however many times it was received again.
        Assert.Equal(6, await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues WHERE IssueType = 'DUPLICATE'"));
    }

    [Fact]
    public async Task Small_batches_give_the_same_result()
    {
        var summary = await Ingestion(batchSize: 2).IngestAsync(CoreBankingSource(), CancellationToken.None);

        Assert.Equal((5, 6, 1, 2), (summary.Batches, summary.Inserted, summary.Duplicates, summary.Rejected));
    }
}
