using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Tests.Unit;

public class BusinessRulesTests
{
    [Theory]
    [InlineData("0012345", "CUST-12345")]
    [InlineData("12345", "CUST-12345")]
    [InlineData("CUST-12345", "CUST-12345")]
    [InlineData(" cust-0012345 ", "CUST-12345")]
    public void Customer_refs_from_both_sources_normalize_to_the_same_value(string input, string expected) =>
        Assert.Equal(expected, BusinessRules.NormalizeCustomerRef(input).Value);

    [Theory]
    [InlineData("")]
    [InlineData("0000")]
    [InlineData("12A45")]
    public void Invalid_customer_ref_is_rejected(string input)
    {
        var result = BusinessRules.NormalizeCustomerRef(input);
        Assert.Equal(IssueTypes.InvalidCustomerRef, result.Rejection?.IssueType);
    }

    [Theory]
    [InlineData("dana", "LEVI", "Dana Levi")]
    [InlineData("  Noa ", "Mizrahi", "Noa Mizrahi")]
    public void Full_name_is_first_last_in_title_case(string first, string last, string expected) =>
        Assert.Equal(expected, BusinessRules.NormalizeFullName(first, last, null).Value);

    [Theory]
    [InlineData(null, null, IssueTypes.MissingCustomerName)]
    [InlineData(null, "Levi", IssueTypes.MissingFirstName)]
    [InlineData("Avi", " ", IssueTypes.MissingLastName)]
    public void Missing_name_parts_are_rejected(string? first, string? last, string issueType)
    {
        Assert.Equal(issueType, BusinessRules.NormalizeFullName(first, last, null).Rejection?.IssueType);
    }

    [Fact]
    public void Lowercase_currency_is_uppercased_and_recorded()
    {
        var result = BusinessRules.NormalizeCurrency("usd", TestReferenceData.Create());

        Assert.Equal(("USD", 3.70m), result.Value);
        var correction = Assert.Single(result.Corrections);
        Assert.Equal((IssueTypes.CurrencyCaseNormalized, "usd", "USD"), (correction.IssueType, correction.OriginalValue, correction.CorrectedValue));
    }

    [Fact]
    public void Currency_without_exchange_rate_is_rejected()
    {
        Assert.Equal(IssueTypes.MissingExchangeRate, BusinessRules.NormalizeCurrency("CHF", TestReferenceData.Create()).Rejection?.IssueType);
    }

    [Theory]
    [InlineData("89.90", "3.70", "332.63")]
    [InlineData("320", "4.00", "1280.00")]
    [InlineData("75.50", "4.70", "354.85")]
    [InlineData("0.05", "4.70", "0.24")] // 0.235 rounds away from zero
    public void Ils_conversion_rounds_to_two_decimals(string amount, string rate, string expected) =>
        Assert.Equal(decimal.Parse(expected), BusinessRules.ToIls(decimal.Parse(amount), decimal.Parse(rate)));

    [Theory]
    [InlineData(Direction.Debit, "10000.01", true)]
    [InlineData(Direction.Debit, "10000.00", false)]
    [InlineData(Direction.Credit, "50000", false)]
    public void Only_debits_above_10000_ils_require_review(Direction direction, string ils, bool expected) =>
        Assert.Equal(expected, BusinessRules.RequiresReview(direction, decimal.Parse(ils)));

    [Fact]
    public void Unknown_code_maps_to_unknown_category_with_correction()
    {
        var result = BusinessRules.MapCategory("99", TestReferenceData.Create().LegacyTransactionCodes, "transaction code");

        Assert.Equal("UNKNOWN", result.Value);
        var correction = Assert.Single(result.Corrections);
        Assert.Equal((IssueTypes.UnknownCategory, "99", "UNKNOWN"), (correction.IssueType, correction.OriginalValue, correction.CorrectedValue));
    }

    [Fact]
    public void Known_code_maps_without_correction()
    {
        var result = BusinessRules.MapCategory("7011", TestReferenceData.Create().CardMccCategories, "MCC");
        Assert.Equal("TRAVEL", result.Value);
        Assert.Empty(result.Corrections);
    }
}
