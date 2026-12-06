using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;
using TransactionIntegration.Infrastructure.Sources;

namespace TransactionIntegration.Tests.Unit;

public class CoreBankingNormalizerTests
{
    private static readonly ReferenceData Reference = TestReferenceData.Create();
    private readonly CoreBankingNormalizer _normalizer = new(new TransactionRules(Reference), Reference);
    private readonly CoreBankingAdapter _adapter;

    public CoreBankingNormalizerTests() => _adapter = new CoreBankingAdapter(Options.Create(new CoreBankingOptions()), _normalizer);

    /// <summary>Through the adapter, so each case starts from a delivered line.</summary>
    private RecordResult Normalize(string line) => _adapter.Read(line);

    [Fact]
    public void Debit_line_matches_the_target_model_example()
    {
        var result = Normalize("A-900102;0012345;LEVI DANA;TLV;03/10/2026;-230.50;ILS;20;SUPERMARKET SHUFERSAL");

        var t = Assert.IsType<NormalizedTransaction>(result.Transaction);
        Assert.Equal("A-900102", t.TransactionRef);
        Assert.Equal(SourceSystems.CoreBanking, t.SourceSystem);
        Assert.Equal("CUST-12345", t.CustomerRef);
        Assert.Equal("Dana Levi", t.CustomerFullName);
        Assert.Equal(DateTimeOffset.Parse("2026-10-03T00:00:00+03:00"), t.TransactionTimestamp);
        Assert.Equal(TimeSpan.FromHours(3), t.TransactionTimestamp.Offset);
        Assert.Equal(new DateOnly(2026, 10, 3), t.BusinessDate);
        Assert.Equal(Direction.Debit, t.Direction);
        Assert.Equal((230.50m, "ILS", 230.50m), (t.OriginalAmount, t.Currency, t.IlsAmount));
        Assert.Equal("CARD_PURCHASE", t.Category);
        Assert.Equal("Supermarket Shufersal", t.Description);
        Assert.False(t.RequiresReview);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Positive_amount_is_credit()
    {
        var t = Normalize("A-900101;0012345;LEVI DANA;TLV;01/10/2026;1500.00;ILS;01;SALARY OCT").Transaction!;
        Assert.Equal((Direction.Credit, 1500m, "INCOME"), (t.Direction, t.OriginalAmount, t.Category));
    }

    [Fact]
    public void Winter_date_uses_standard_time_offset()
    {
        var (timestamp, _) = _normalizer.ParseDate("26/10/2026").Value; // DST ended on 25/10/2026
        Assert.Equal(TimeSpan.FromHours(2), timestamp.Offset);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 22, 0, 0, TimeSpan.Zero), timestamp.ToUniversalTime());
    }

    [Fact]
    public void Large_debit_requires_review()
    {
        var t = Normalize("A-900107;0023456;COHEN YOSSI;HFA;15/10/2026;-45000;ILS;30;TRANSFER TO UNKNOWN ACCOUNT").Transaction!;
        Assert.True(t.RequiresReview);
        Assert.Equal("Yossi Cohen", t.CustomerFullName);
    }

    [Fact]
    public void Lowercase_foreign_currency_is_corrected_and_converted()
    {
        var result = Normalize("A-900104;0034567;MIZRAHI NOA;RAA;07/10/2026;-89.90;usd;20;NETFLIX");

        Assert.Equal(("USD", 332.63m), (result.Transaction!.Currency, result.Transaction.IlsAmount));
        Assert.Equal(IssueTypes.CurrencyCaseNormalized, Assert.Single(result.Issues).IssueType);
    }

    [Fact]
    public void Unknown_transaction_code_is_corrected_to_unknown()
    {
        var result = Normalize("A-900108;0056789;PERETZ AVI;LOD;20/10/2026;-320;EUR;99;HOTEL ROME");

        Assert.Equal(("UNKNOWN", 1280m), (result.Transaction!.Category, result.Transaction.IlsAmount));
        Assert.Equal(IssueTypes.UnknownCategory, Assert.Single(result.Issues).IssueType);
    }

    [Theory]
    [InlineData("A-900105;0099999;;LOD;10/10/2026;-50;ILS;20;COFFEE", IssueTypes.MissingCustomerName)]
    [InlineData("A-900109;0099999;LEVI;LOD;10/10/2026;-50;ILS;20;COFFEE", IssueTypes.MissingFirstName)]
    [InlineData("A-900106;0045678;BITON MICHAL;BSV;31/09/2026;300;ILS;01;BIT TRANSFER", IssueTypes.InvalidDate)]
    [InlineData("A-900110;0045678;BITON MICHAL;BSV;01/10/2026;300;CHF;01;X", IssueTypes.MissingExchangeRate)]
    [InlineData("A-900111;0045678;BITON MICHAL;BSV;01/10/2026;12.345;ILS;01;X", IssueTypes.InvalidAmount)]
    [InlineData("A-900112;0045678;BITON MICHAL;BSV;01/10/2026;abc;ILS;01;X", IssueTypes.InvalidAmount)]
    [InlineData("A-900113;0045678;BITON MICHAL", IssueTypes.InvalidRecord)]
    [InlineData(";0045678;BITON MICHAL;BSV;01/10/2026;300;ILS;01;X", IssueTypes.MissingTransactionRef)]
    public void Invalid_lines_are_rejected_with_the_line_preserved(string line, string issueType)
    {
        var result = Normalize(line);

        Assert.True(result.IsRejected);
        Assert.Equal(line, result.RawContent);
        var issue = Assert.Single(result.Issues);
        Assert.Equal((issueType, IssueOutcome.Rejected), (issue.IssueType, issue.Outcome));
    }

    [Fact]
    public void Rejected_record_keeps_only_the_rejection_not_earlier_corrections()
    {
        var result = Normalize("A-900114;0045678;BITON MICHAL;BSV;01/10/2026;300;chf;01;X");
        Assert.Equal(IssueTypes.MissingExchangeRate, Assert.Single(result.Issues).IssueType);
    }
}
