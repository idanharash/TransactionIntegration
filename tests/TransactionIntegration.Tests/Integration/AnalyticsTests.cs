using TransactionIntegration.Infrastructure.Persistence;

namespace TransactionIntegration.Tests.Integration;

/// <summary>Runs the real analytics.sql against both sample sources.</summary>
public class AnalyticsTests : DatabaseTest
{
    private async Task<IReadOnlyList<QueryResult>> RunAnalyticsAsync()
    {
        await Ingestion().IngestAsync(CoreBankingSource(), CancellationToken.None);
        await Ingestion().IngestAsync(CardProcessorSource(), CancellationToken.None);
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "analytics.sql"));
        return await new AnalyticsRunner(Database).RunAsync(sql, CancellationToken.None);
    }

    [Fact]
    public async Task Analytics_file_has_the_three_queries()
    {
        var results = await RunAnalyticsAsync();

        Assert.Equal(3, results.Count);
        Assert.StartsWith("Q1", results[0].Title);
        Assert.StartsWith("Q2", results[1].Title);
        Assert.StartsWith("Q3", results[2].Title);
    }

    [Fact]
    public async Task Monthly_income_spending_and_net_balance_per_customer()
    {
        var q1 = (await RunAnalyticsAsync())[0];

        Assert.Equal(["CustomerRef", "FullName", "Month", "IncomeIls", "SpendingIls", "NetBalanceIls"], q1.Columns);
        Assert.Equal(
            [
                ["CUST-12345", "Dana Levi", "2026-10", "1500.00", "290.50", "1209.50"],
                ["CUST-23456", "Yossi Cohen", "2026-10", "0.00", "46554.85", "-46554.85"],
                ["CUST-34567", "Noa Mizrahi", "2026-10", "2000.00", "332.63", "1667.37"],
                ["CUST-56789", "Avi Peretz", "2026-10", "0.00", "1280.00", "-1280.00"],
            ],
            q1.Rows);
    }

    [Fact]
    public async Task Top_three_spending_categories_in_october_2026()
    {
        var q2 = (await RunAnalyticsAsync())[1];

        Assert.Equal(
            [
                ["TRANSFER", "46200.00"],
                ["UNKNOWN", "1280.00"],
                ["CARD_PURCHASE", "563.13"],
            ],
            q2.Rows);
    }

    [Fact]
    public async Task Transactions_requiring_review_include_the_full_name()
    {
        var q3 = (await RunAnalyticsAsync())[2];

        var row = Assert.Single(q3.Rows);
        Assert.Equal(
            ["A-900107", "CORE_BANKING", "CUST-23456", "Yossi Cohen", "2026-10-15", "DEBIT", "45000.00", "ILS", "45000.00", "TRANSFER", "Transfer To Unknown Account"],
            row);
    }
}
