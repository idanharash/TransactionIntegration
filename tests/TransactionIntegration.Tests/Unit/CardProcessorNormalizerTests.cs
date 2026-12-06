using System.Text.Json;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;
using TransactionIntegration.Infrastructure.Sources;

namespace TransactionIntegration.Tests.Unit;

public class CardProcessorNormalizerTests
{
    private static readonly ReferenceData Reference = TestReferenceData.Create();
    private readonly CardProcessorNormalizer _normalizer = new(new TransactionRules(Reference), Reference);

    private readonly CardProcessorAdapter _adapter;

    public CardProcessorNormalizerTests() => _adapter = new CardProcessorAdapter(Options.Create(new CardProcessorOptions()), _normalizer);

    /// <summary>Through the adapter, so each case starts from a delivered JSON element.</summary>
    private RecordResult Normalize(string json) => _adapter.Read(JsonDocument.Parse(json).RootElement);

    private static string Record(string id = "B-1", string customerRef = "CUST-12345", string firstName = "\"Dana\"", string lastName = "\"Levi\"",
        string postedAt = "\"2026-10-25T08:15:00+03:00\"", string value = "60.00", string currency = "\"ILS\"", string direction = "\"DEBIT\"",
        string merchant = """{ "name": "Paz Gas Station", "mcc": "5541" }""") => $$"""
        { "transactionId": "{{id}}",
          "account": { "customerRef": "{{customerRef}}", "countryCode": "IL", "holder": { "firstName": {{firstName}}, "lastName": {{lastName}} } },
          "postedAt": {{postedAt}},
          "amount": { "value": {{value}}, "currency": {{currency}}, "direction": {{direction}} },
          "merchant": {{merchant}} }
        """;

    [Fact]
    public void Valid_record_is_normalized_and_keeps_its_offset()
    {
        var result = Normalize(Record());

        var t = Assert.IsType<NormalizedTransaction>(result.Transaction);
        Assert.Equal((SourceSystems.CardProcessor, "B-1", "CUST-12345", "Dana Levi"), (t.SourceSystem, t.TransactionRef, t.CustomerRef, t.CustomerFullName));
        Assert.Equal(TimeSpan.FromHours(3), t.TransactionTimestamp.Offset);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 5, 15, 0, TimeSpan.Zero), t.TransactionTimestamp.ToUniversalTime());
        Assert.Equal((Direction.Debit, 60m, "ILS", 60m), (t.Direction, t.OriginalAmount, t.Currency, t.IlsAmount));
        Assert.Equal(("FUEL", "Paz Gas Station", false), (t.Category, t.Description, t.RequiresReview));
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Business_date_is_the_local_date_in_the_original_offset()
    {
        // 23:30 at -05:00 is already the next day in UTC.
        var t = Normalize(Record(postedAt: "\"2026-10-31T23:30:00-05:00\"")).Transaction!;
        Assert.Equal(new DateOnly(2026, 10, 31), t.BusinessDate);
        Assert.Equal(new DateOnly(2026, 11, 1), DateOnly.FromDateTime(t.TransactionTimestamp.UtcDateTime));
    }

    [Fact]
    public void Utc_timestamp_is_accepted()
    {
        var t = Normalize(Record(postedAt: "\"2026-10-28T09:00:00Z\"")).Transaction!;
        Assert.Equal(TimeSpan.Zero, t.TransactionTimestamp.Offset);
    }

    [Fact]
    public void Negative_amount_with_direction_is_made_positive_and_recorded()
    {
        var result = Normalize(Record(value: "-75.50", currency: "\"GBP\""));

        Assert.Equal((Direction.Debit, 75.50m, 354.85m), (result.Transaction!.Direction, result.Transaction.OriginalAmount, result.Transaction.IlsAmount));
        var issue = Assert.Single(result.Issues);
        Assert.Equal((IssueTypes.NegativeAmountNormalized, "-75.50", "75.50"), (issue.IssueType, issue.OriginalValue, issue.CorrectedValue));
    }

    [Fact]
    public void Negative_credit_keeps_credit_direction()
    {
        var t = Normalize(Record(value: "-10", direction: "\"CREDIT\"")).Transaction!;
        Assert.Equal((Direction.Credit, 10m), (t.Direction, t.OriginalAmount));
    }

    [Fact]
    public void Numeric_string_amount_is_converted_and_recorded()
    {
        var result = Normalize(Record(value: "\"320.00\"", currency: "\"EUR\""));

        Assert.Equal((320m, 1280m), (result.Transaction!.OriginalAmount, result.Transaction.IlsAmount));
        Assert.Equal(IssueTypes.AmountStringConverted, Assert.Single(result.Issues).IssueType);
    }

    [Fact]
    public void Missing_merchant_gives_unknown_category_and_no_description()
    {
        var result = Normalize(Record(direction: "\"CREDIT\"", merchant: "null"));

        Assert.Equal(("UNKNOWN", null), (result.Transaction!.Category, result.Transaction.Description));
        Assert.Equal(IssueTypes.UnknownCategory, Assert.Single(result.Issues).IssueType);
    }

    [Fact]
    public void Several_corrections_are_recorded_separately()
    {
        var result = Normalize(Record(value: "\"-12.00\"", currency: "\"usd\"", merchant: """{ "name": "X", "mcc": "0000" }"""));

        Assert.Equal(
            [IssueTypes.AmountStringConverted, IssueTypes.NegativeAmountNormalized, IssueTypes.CurrencyCaseNormalized, IssueTypes.UnknownCategory],
            result.Issues.Select(i => i.IssueType));
    }

    [Fact]
    public void Large_debit_in_foreign_currency_requires_review()
    {
        Assert.True(Normalize(Record(value: "2500.01", currency: "\"EUR\"")).Transaction!.RequiresReview);
        Assert.False(Normalize(Record(value: "2500.00", currency: "\"EUR\"")).Transaction!.RequiresReview);
    }

    [Theory]
    [InlineData("lastName", IssueTypes.MissingLastName)]
    [InlineData("firstName", IssueTypes.MissingFirstName)]
    [InlineData("currency", IssueTypes.MissingExchangeRate)]
    [InlineData("postedAt", IssueTypes.InvalidDate)]
    [InlineData("postedAtNoOffset", IssueTypes.InvalidDate)]
    [InlineData("value", IssueTypes.InvalidAmount)]
    [InlineData("direction", IssueTypes.InvalidDirection)]
    [InlineData("customerRef", IssueTypes.InvalidCustomerRef)]
    public void Invalid_records_are_rejected_with_content_preserved(string field, string issueType)
    {
        var json = field switch
        {
            "lastName" => Record(lastName: "null"),
            "firstName" => Record(firstName: "\"\""),
            "currency" => Record(currency: "\"CHF\""),
            "postedAt" => Record(postedAt: "\"2026-02-30T10:00:00+02:00\""),
            "postedAtNoOffset" => Record(postedAt: "\"2026-10-25T08:15:00\""),
            "value" => Record(value: "\"abc\""),
            "direction" => Record(direction: "\"SIDEWAYS\""),
            "customerRef" => Record(customerRef: "ACC-1"),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        var result = Normalize(json);

        Assert.True(result.IsRejected);
        Assert.Equal("B-1", result.TransactionRef);
        Assert.Contains("\"transactionId\": \"B-1\"", result.RawContent);
        Assert.Equal((issueType, IssueOutcome.Rejected), (result.Issues.Single().IssueType, result.Issues.Single().Outcome));
    }

    [Fact]
    public void Wrongly_shaped_record_is_rejected_as_invalid()
    {
        Assert.Equal(IssueTypes.InvalidRecord, Normalize("""{ "transactionId": "B-9", "account": "x" }""").Issues.Single().IssueType);
        Assert.Equal(IssueTypes.InvalidRecord, Normalize("42").Issues.Single().IssueType);
    }
}
