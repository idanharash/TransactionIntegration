using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;
using TransactionIntegration.Infrastructure.Sources;

namespace TransactionIntegration.Tests.Integration;

/// <summary>Regression tests for multi-row INSERT ... RETURNING persistence.</summary>
public class SetBasedPersistenceTests : DatabaseTest
{
    private readonly CoreBankingAdapter _adapter = new(Options.Create(new CoreBankingOptions()), new CoreBankingNormalizer(new TransactionRules(TestReferenceData.Create()), TestReferenceData.Create()));

    private RecordResult Line(string transactionRef, string amount = "-10.00", string currency = "ILS") =>
        _adapter.Read($"{transactionRef};0012345;LEVI DANA;TLV;01/10/2026;{amount};{currency};20;SHOP");

    [Fact]
    public async Task Same_batch_duplicate_keeps_the_first_occurrence()
    {
        var second = Line("A-1", amount: "-99.00");

        var result = await Store.SaveBatchAsync([Line("A-1", amount: "-10.00"), second], CancellationToken.None);

        Assert.Equal((1, 1), (result.Inserted, result.Duplicates));
        Assert.Equal(1000L, await ScalarAsync<long>("SELECT OriginalAmountMinor FROM Transactions WHERE TransactionRef = 'A-1'"));
        Assert.Equal(second.RawContent, await ScalarAsync<string>("SELECT RecordContent FROM DataQualityIssues WHERE IssueType = 'DUPLICATE'"));
    }

    [Fact]
    public async Task Batch_larger_than_one_statement_is_split_within_parameter_limits()
    {
        // 15 columns per transaction and 9 per issue: 1,000 rows need several statements for each table.
        var records = Enumerable.Range(1, 1000).Select(i => Line($"A-{i}", amount: $"-{i}.00", currency: "usd")).ToList();
        records.Add(Line("A-1", amount: "-1.00", currency: "usd"));
        await Store.SaveBatchAsync([Line("A-1", amount: "-1.00", currency: "usd")], CancellationToken.None); // A-1 already stored before the batch

        var result = await Store.SaveBatchAsync(records, CancellationToken.None);

        Assert.Equal((999, 2, 999), (result.Inserted, result.Duplicates, result.Corrected));
        Assert.Equal(1000L, await ScalarAsync<long>("SELECT COUNT(*) FROM Transactions"));
        Assert.Equal(1000L, await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues WHERE IssueType = 'CURRENCY_CASE_NORMALIZED'"));
        Assert.Equal(1L, await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues WHERE IssueType = 'DUPLICATE'"));
    }
}
