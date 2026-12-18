using System.Security.Cryptography;
using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Tests.Sales;

public class SalesDocumentsUnitTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    [Fact]
    public void Link_token_round_trips_and_rejects_tampering_and_other_keys()
    {
        var exp = DateTime.UtcNow.AddDays(3);
        var nonce = QuotationLinkToken.NewNonce();
        var token = QuotationLinkToken.Create(Key, 42, exp, nonce);
        var parsed = QuotationLinkToken.Verify(Key, token);
        parsed.Should().NotBeNull();
        parsed!.LinkId.Should().Be(42);
        parsed.Nonce.Should().Be(nonce);
        parsed.ExpiresAtUtc.Should().BeCloseTo(exp, TimeSpan.FromSeconds(1));

        QuotationLinkToken.Verify(RandomNumberGenerator.GetBytes(32), token).Should().BeNull();
        QuotationLinkToken.Verify(Key, token.Replace('.', 'x')).Should().BeNull();
        QuotationLinkToken.Verify(Key, "abc").Should().BeNull();
        QuotationLinkToken.Verify(Key, null).Should().BeNull();
        var other = QuotationLinkToken.Create(Key, 43, exp, nonce);
        QuotationLinkToken.Verify(Key, other.Split('.')[0] + "." + token.Split('.')[1]).Should().BeNull();
        QuotationLinkToken.HashIp(Key, "203.0.113.5").Should().HaveLength(64).And.NotContain("203");
    }

    [Theory]
    [InlineData("1.500.000", 1500000)]
    [InlineData("1.500.000,50", 1500000.50)]
    [InlineData("1,500,000.50", 1500000.50)]
    [InlineData("150,000", 150000)]
    [InlineData("12,5", 12.5)]
    [InlineData("(2.000.000)", -2000000)]
    [InlineData("-300000", -300000)]
    [InlineData("300.000 VND", 300000)]
    public void Amounts_in_vietnamese_and_international_formats(string text, double expected) =>
        BankStatementParser.ParseAmount(text).Should().Be((decimal)expected);

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1.2.3,4,5x")]
    public void Invalid_amounts_are_null(string text) => BankStatementParser.ParseAmount(text).Should().BeNull();

    [Fact]
    public void Dates_are_vietnam_local_and_returned_as_utc()
    {
        BankStatementParser.ParseDate("15/03/2026", null).Should().Be(new DateTime(2026, 3, 14, 17, 0, 0));
        BankStatementParser.ParseDate("2026-03-15 08:30:00", null).Should().Be(new DateTime(2026, 3, 15, 1, 30, 0));
        BankStatementParser.ParseDate("03/15/2026", "dd/MM/yyyy").Should().BeNull();
        BankStatementParser.ParseDate("46096", null).Should().NotBeNull(); // Excel serial date
    }

    [Fact]
    public void Parse_keeps_credits_only_and_builds_stable_ids()
    {
        var mapping = new BankStatementMapping(0, null, 1, 2, 3, 4, null, null, "dd/MM/yyyy", null);
        var rows = new List<(int, IReadOnlyList<string>)>
        {
            (2, new[] { "15/03/2026", "5.000.000", "", "TT HD000001", "FT1" }),
            (3, new[] { "15/03/2026", "", "200.000", "Phi", "FT2" }),
            (4, new[] { "xx", "1.000", "", "Sai", "FT3" }),
            (5, new[] { "", "", "", "", "" }),
        };
        var r = BankStatementParser.Parse(rows, mapping);
        r.Credits.Should().ContainSingle();
        r.Credits[0].Amount.Should().Be(5_000_000m);
        r.Credits[0].Currency.Should().Be("VND");
        r.Credits[0].ExternalTransactionId.Should().StartWith("IMP-").And.HaveLength(44);
        r.SkippedDebits.Should().Be(1);
        r.Errors.Should().ContainSingle(e => e.Row == 4);
        BankStatementParser.Parse(rows, mapping).Credits[0].ExternalTransactionId.Should().Be(r.Credits[0].ExternalTransactionId);

        var withId = BankStatementParser.Parse(rows, mapping with { TransactionId = 4 });
        withId.Credits[0].ExternalTransactionId.Should().Be("IMP-FT1");
    }

    [Fact]
    public void Mapping_suggestion_and_validation()
    {
        var m = BankStatementParser.SuggestMapping(new[] { "Ngày giao dịch", "Ghi có", "Ghi nợ", "Diễn giải", "Số tham chiếu", "Số tài khoản" });
        m.Should().Contain(new KeyValuePair<string, int>("transactionAt", 0)).And.Contain(new KeyValuePair<string, int>("credit", 1))
            .And.Contain(new KeyValuePair<string, int>("debit", 2)).And.Contain(new KeyValuePair<string, int>("description", 3))
            .And.Contain(new KeyValuePair<string, int>("referenceNo", 4)).And.Contain(new KeyValuePair<string, int>("accountNumber", 5));
        var en = BankStatementParser.SuggestMapping(new[] { "Date", "Description", "Amount" });
        en["amount"].Should().Be(2);

        FluentActions.Invoking(() => BankStatementParser.Validate(new BankStatementMapping(null, 1, null, null, null, null, null, null, null, null), 3))
            .Should().Throw<ValidationException>();
        FluentActions.Invoking(() => BankStatementParser.Validate(new BankStatementMapping(0, 5, null, null, null, null, null, null, null, null), 3))
            .Should().Throw<ValidationException>();
        FluentActions.Invoking(() => BankStatementParser.Validate(new BankStatementMapping(0, 1, null, null, null, null, null, null, "yyyy", "vnd"), 3))
            .Should().Throw<ValidationException>();
        BankStatementParser.Validate(new BankStatementMapping(0, 1, null, null, 2, null, null, null, "dd/MM/yyyy", "USD"), 3);
    }

    [Fact]
    public void Scorer_prefers_contract_code_and_exact_remaining_amount()
    {
        var due = new DateTime(2026, 3, 20);
        BankMatchCandidate C(long id, string code, decimal amount, decimal remaining, string name = "Cong ty A", string? tax = null) =>
            new(id, code, null, id, name, tax, id * 10, 1, "Đợt 1", amount, remaining, due, "VND");
        var candidates = new[]
        {
            C(1, "HD000001", 30_000_000m, 30_000_000m),
            C(2, "HD000002", 30_000_000m, 30_000_000m, "Công ty TNHH Thép Việt Đức", "0101234567"),
            C(3, "HD000003", 10_000_000m, 10_000_000m),
        };
        var ranked = BankMatchScorer.Rank(30_000_000m, "VND", new DateTime(2026, 3, 18), "CONG TY THEP VIET DUC TT HD 000002 MST 0101234567", candidates);
        ranked[0].Candidate.ContractId.Should().Be(2);
        ranked[0].Reasons.Should().Contain(new[] { "AMOUNT_EQUALS_REMAINING", "TAX_CODE_IN_TEXT", "DUE_DATE_NEAR" });
        ranked.Should().NotContain(s => s.Candidate.ContractId == 3 && s.Score >= ranked[0].Score);
        BankMatchScorer.Rank(30_000_000m, "USD", DateTime.UtcNow, "x", candidates).Should().BeEmpty();
    }
}
