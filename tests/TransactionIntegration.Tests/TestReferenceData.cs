using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Tests;

/// <summary>The reference values from the assignment.</summary>
public static class TestReferenceData
{
    public static ReferenceData Create() => new()
    {
        ExchangeRatesToIls = new Dictionary<string, decimal> { ["ILS"] = 1.00m, ["USD"] = 3.70m, ["EUR"] = 4.00m, ["GBP"] = 4.70m },
        LegacyTransactionCodes = new Dictionary<string, string> { ["01"] = "INCOME", ["20"] = "CARD_PURCHASE", ["30"] = "TRANSFER" },
        CardMccCategories = new Dictionary<string, string>
        {
            ["5411"] = "GROCERIES", ["5541"] = "FUEL", ["5814"] = "RESTAURANTS", ["5942"] = "SHOPPING", ["7011"] = "TRAVEL",
        },
    };
}
