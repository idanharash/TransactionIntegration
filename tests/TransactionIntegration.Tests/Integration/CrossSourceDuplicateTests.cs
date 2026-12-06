namespace TransactionIntegration.Tests.Integration;

public class CrossSourceDuplicateTests : DatabaseTest, IDisposable
{
    private readonly string _cardFile = Path.Combine(Path.GetTempPath(), $"ti-card-{Guid.NewGuid():N}.json");

    /// <summary>Same customer, business date, amount, currency and direction as A-900108 (20/10/2026, -320 EUR).</summary>
    private const string MatchingCardRecord = """
        [{ "transactionId": "B-88001",
           "account": { "customerRef": "CUST-56789", "countryCode": "IT", "holder": { "firstName": "Avi", "lastName": "Peretz" } },
           "postedAt": "2026-10-20T21:40:00+02:00",
           "amount": { "value": 320.00, "currency": "EUR", "direction": "DEBIT" },
           "merchant": { "name": "Hotel Roma Centro", "mcc": "7011" } },
         { "transactionId": "B-88002",
           "account": { "customerRef": "CUST-56789", "countryCode": "IT", "holder": { "firstName": "Avi", "lastName": "Peretz" } },
           "postedAt": "2026-10-20T22:00:00+02:00",
           "amount": { "value": 320.01, "currency": "EUR", "direction": "DEBIT" },
           "merchant": { "name": "Hotel Roma Centro", "mcc": "7011" } }]
        """;

    private sealed record StoredIssue(string SourceSystem, string? TransactionRef, string IssueType, string? OriginalValue);

    public void Dispose() => File.Delete(_cardFile);

    [Fact]
    public async Task Matching_transactions_from_both_sources_are_kept_and_flagged_once()
    {
        await File.WriteAllTextAsync(_cardFile, MatchingCardRecord);
        await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);

        var summary = await Ingestion().IngestAsync(CardProcessorSource(_cardFile), CancellationToken.None);
        await Ingestion().IngestAsync(CardProcessorSource(_cardFile), CancellationToken.None);

        Assert.Equal((2, 1), (summary.Inserted, summary.PotentialDuplicates));
        Assert.Equal(2, await ScalarAsync<long>("SELECT COUNT(*) FROM Transactions WHERE TransactionRef IN ('A-900108', 'B-88001')"));
        var issue = Assert.Single(await QueryAsync<StoredIssue>(
            "SELECT SourceSystem, TransactionRef, IssueType, OriginalValue FROM DataQualityIssues WHERE IssueType = 'POTENTIAL_DUPLICATE'"));
        Assert.Equal(new StoredIssue("CARD_PROCESSOR", "B-88001", "POTENTIAL_DUPLICATE", "CORE_BANKING A-900108"), issue);
    }

    [Fact]
    public async Task Detection_works_whichever_source_arrives_first()
    {
        await File.WriteAllTextAsync(_cardFile, MatchingCardRecord);
        await Ingestion().IngestAsync(CardProcessorSource(_cardFile), CancellationToken.None);

        var summary = await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);

        Assert.Equal(1, summary.PotentialDuplicates);
        var issue = Assert.Single(await QueryAsync<StoredIssue>(
            "SELECT SourceSystem, TransactionRef, IssueType, OriginalValue FROM DataQualityIssues WHERE IssueType = 'POTENTIAL_DUPLICATE'"));
        Assert.Equal(new StoredIssue("CORE_BANKING", "A-900108", "POTENTIAL_DUPLICATE", "CARD_PROCESSOR B-88001"), issue);
    }
}
