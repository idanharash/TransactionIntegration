namespace TransactionIntegration.Tests.Integration;

public class CardProcessorIngestionTests : DatabaseTest
{
    private sealed record StoredIssue(string? TransactionRef, string IssueType, string Outcome, string? RecordContent);

    [Fact]
    public async Task Sample_response_is_persisted_with_offsets_and_corrections()
    {
        var summary = await Ingestion().IngestAsync(CardProcessorSource(), CancellationToken.None);

        Assert.Equal((5, 3, 0, 2, 2, 0), (summary.Received, summary.Inserted, summary.Duplicates, summary.Rejected, summary.Corrected, summary.PotentialDuplicates));
        var gbp = (await QueryAsync<(string, string, string, long, long, string)>(
            "SELECT TransactionTimestampUtc, OriginalOffset, BusinessDate, OriginalAmountMinor, IlsAmountMinor, Direction FROM Transactions WHERE TransactionRef = 'B-77004'")).Single();
        Assert.Equal(("2026-10-30T10:00:00Z", "+02:00", "2026-10-30", 7550L, 35485L, "DEBIT"), gbp);
        var noMerchant = (await QueryAsync<(string, string?)>("SELECT Category, Description FROM Transactions WHERE TransactionRef = 'B-77002'")).Single();
        Assert.Equal(("UNKNOWN", null), noMerchant);

        var issues = await QueryAsync<StoredIssue>("SELECT TransactionRef, IssueType, Outcome, RecordContent FROM DataQualityIssues ORDER BY TransactionRef, IssueType");
        Assert.Equal(
            [
                ("B-77002", "UNKNOWN_CATEGORY", "CORRECTED"),
                ("B-77003", "MISSING_LAST_NAME", "REJECTED"),
                ("B-77004", "NEGATIVE_AMOUNT_NORMALIZED", "CORRECTED"),
                ("B-77005", "MISSING_EXCHANGE_RATE", "REJECTED"),
            ],
            issues.Select(i => (i.TransactionRef, i.IssueType, i.Outcome)));
        Assert.Contains("\"transactionId\": \"B-77003\"", issues.Single(i => i.TransactionRef == "B-77003").RecordContent);
    }

    [Fact]
    public async Task Repeated_ingestion_of_both_sources_adds_nothing()
    {
        await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);
        await Ingestion().IngestAsync(CardProcessorSource(), CancellationToken.None);
        var transactions = await ScalarAsync<long>("SELECT COUNT(*) FROM Transactions");
        var issues = await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues");

        await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);
        await Ingestion().IngestAsync(CardProcessorSource(), CancellationToken.None);
        await Ingestion().IngestAsync(CardProcessorSource(), CancellationToken.None);

        Assert.Equal(9, transactions);
        Assert.Equal(9, await ScalarAsync<long>("SELECT COUNT(*) FROM Transactions"));
        // Only the first re-run adds DUPLICATE issues (one per reference); later runs add none.
        Assert.Equal(issues + 5 + 3, await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues"));
    }
}
