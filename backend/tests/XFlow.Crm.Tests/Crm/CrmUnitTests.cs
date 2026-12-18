using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Crm;

namespace XFlow.Crm.Tests.Crm;

public class LeadAssignmentPolicyTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Prefers_users_with_product_skill_even_if_more_loaded()
    {
        var owner = LeadAssignmentPolicy.PickOwner(new[]
        {
            new AssignmentCandidate(1, HasProductSkill: false, IsSalesStaff: true, OpenLeadCount: 0, null),
            new AssignmentCandidate(2, HasProductSkill: true, IsSalesStaff: false, OpenLeadCount: 7, T0),
        }, productLineKnown: true);
        owner.Should().Be(2);
    }

    [Fact]
    public void Falls_back_to_sales_staff_when_nobody_has_the_skill()
    {
        var owner = LeadAssignmentPolicy.PickOwner(new[]
        {
            new AssignmentCandidate(1, false, IsSalesStaff: false, 0, null), // manager without skill is not in the fallback pool
            new AssignmentCandidate(2, false, IsSalesStaff: true, 3, T0),
            new AssignmentCandidate(3, false, IsSalesStaff: true, 1, T0),
        }, productLineKnown: true);
        owner.Should().Be(3);
    }

    [Fact]
    public void Lowest_open_lead_count_wins_then_least_recently_assigned()
    {
        var candidates = new[]
        {
            new AssignmentCandidate(10, true, true, 2, T0),
            new AssignmentCandidate(11, true, true, 1, T0.AddHours(2)),
            new AssignmentCandidate(12, true, true, 1, T0.AddHours(1)),
        };
        LeadAssignmentPolicy.PickOwner(candidates, true).Should().Be(12);
    }

    [Fact]
    public void Never_assigned_user_wins_a_tie_and_ids_break_remaining_ties()
    {
        LeadAssignmentPolicy.PickOwner(new[]
        {
            new AssignmentCandidate(5, true, true, 0, T0),
            new AssignmentCandidate(6, true, true, 0, null),
        }, true).Should().Be(6);
        LeadAssignmentPolicy.PickOwner(new[]
        {
            new AssignmentCandidate(9, true, true, 0, null),
            new AssignmentCandidate(4, true, true, 0, null),
        }, true).Should().Be(4);
    }

    [Fact]
    public void Returns_null_when_no_candidate()
    {
        LeadAssignmentPolicy.PickOwner(Array.Empty<AssignmentCandidate>(), true).Should().BeNull();
        LeadAssignmentPolicy.PickOwner(new[] { new AssignmentCandidate(1, true, false, 0, null) }, productLineKnown: false).Should().BeNull();
        LeadAssignmentPolicy.SkillCodeFor("hronline").Should().Be("SALES_HRONLINE");
        LeadAssignmentPolicy.SkillCodeFor(null).Should().BeNull();
    }
}

public class LeadStatusRulesTests
{
    [Theory]
    [InlineData("NEW", "CONTACTED", true)]
    [InlineData("NEW", "QUALIFIED", true)]
    [InlineData("CONTACTED", "NEW", false)]
    [InlineData("QUALIFIED", "NURTURING", true)]
    [InlineData("UNQUALIFIED", "NURTURING", true)]
    [InlineData("DUPLICATE", "NEW", true)]
    [InlineData("CONVERTED", "NEW", false)]
    [InlineData("CONVERTED", "UNQUALIFIED", false)]
    public void Transition_table(string from, string to, bool allowed) => LeadStatusRules.CanTransition(from, to).Should().Be(allowed);

    [Fact]
    public void Unqualified_requires_reason()
    {
        var act = () => LeadStatusRules.EnsureTransition("NEW", "UNQUALIFIED", " ");
        act.Should().Throw<ValidationException>().Which.Errors.Should().ContainKey("reason");
        LeadStatusRules.EnsureTransition("NEW", "UNQUALIFIED", "Không có nhu cầu");
    }

    [Fact]
    public void Converted_only_via_convert_and_unknown_status_rejected()
    {
        ((Action)(() => LeadStatusRules.EnsureTransition("QUALIFIED", "CONVERTED", null))).Should().Throw<BusinessRuleException>()
            .Which.Code.Should().Be("lead_convert_required");
        ((Action)(() => LeadStatusRules.EnsureTransition("NEW", "FOO", null))).Should().Throw<ValidationException>();
        ((Action)(() => LeadStatusRules.EnsureTransition("CONTACTED", "NEW", null))).Should().Throw<BusinessRuleException>()
            .Which.Code.Should().Be("invalid_status_transition");
    }
}

public class LeadImportParserTests
{
    [Fact]
    public void Maps_vietnamese_english_and_unaccented_headers()
    {
        var fields = LeadImportParser.MapHeaders(new[] { "Họ và tên", "SĐT", "E-mail", "Ma so thue", "Company Name", "Tỉnh/Thành phố", "Không rõ" });
        fields.Should().Equal("fullName", "phone", "email", "taxCode", "companyName", "province", null);
    }

    [Fact]
    public void Header_without_identity_columns_is_rejected()
    {
        var act = () => LeadImportParser.MapHeaders(new[] { "Ngành nghề", "Ghi chú" });
        act.Should().Throw<ValidationException>();
    }

    [Fact]
    public void Csv_reader_handles_quotes_semicolons_and_bom()
    {
        var csv = "\uFEFFHọ tên;Điện thoại;Ghi chú\r\n\"Nguyễn Văn A\";0901 234 567;\"Cần \"\"demo\"\"; gấp\nxin gọi lại\"\r\nTrần B;0912345678;\r\n";
        var rows = CsvReader.ReadAll(new StringReader(csv));
        rows.Should().HaveCount(3);
        rows[0].Should().Equal("Họ tên", "Điện thoại", "Ghi chú");
        rows[1].Should().Equal("Nguyễn Văn A", "0901 234 567", "Cần \"demo\"; gấp\nxin gọi lại");
        rows[2].Should().Equal("Trần B", "0912345678", "");
    }

    [Fact]
    public void Rows_are_converted_and_errors_reported_per_row()
    {
        var headers = new[] { "Name", "Phone", "Email", "Product", "Budget", "Employees", "Đồng ý nhận tin" };
        var parsed = LeadImportParser.Parse(headers, new (int, IReadOnlyList<string>)[]
        {
            (2, new[] { "Lê C", "+84 912 345 678", "c@acme.vn", "hronline", "50.000.000", "120", "Có" }),
            (3, new[] { "", "", "", "", "", "", "" }),                          // blank row skipped
            (4, new[] { "Phạm D", "", "not-an-email", "", "", "", "" }),
            (5, new[] { "Vũ E", "0987654321", "", "HRONLINE-PRO", "", "abc", "" }),
            (6, new[] { "Chỉ có tên", "", "", "", "", "", "" }),
        });
        parsed.Should().HaveCount(4);
        var ok = parsed[0].Command!;
        ok.ProductLine.Should().Be("HRONLINE");
        ok.Budget.Should().Be(50_000_000m);
        ok.EmployeeCount.Should().Be(120);
        ok.MarketingConsent.Should().BeTrue();
        ok.SourceChannel.Should().Be("IMPORT");
        ok.RequestType.Should().Be("IMPORT");
        parsed[1].Row.Should().Be(4);
        parsed[1].Error.Should().Contain("email");
        parsed[2].Error.Should().Contain("employee");
        parsed[3].Error.Should().NotBeNull();
    }

    [Fact]
    public void More_than_max_rows_is_rejected()
    {
        var rows = Enumerable.Range(2, LeadImportParser.MaxRows + 1).Select(i => (i, (IReadOnlyList<string>)new[] { $"0{900000000 + i}" }));
        var act = () => LeadImportParser.Parse(new[] { "Phone" }, rows);
        act.Should().Throw<ValidationException>().WithMessage("*5000*");
    }

    [Fact]
    public void Money_and_bool_parsing()
    {
        LeadImportParser.ParseMoney("1,200,000 VND").Should().Be(1_200_000m);
        LeadImportParser.ParseMoney("abc").Should().BeNull();
        LeadImportParser.ParseBool("yes").Should().BeTrue();
        LeadImportParser.ParseBool("Không").Should().BeFalse();
    }
}
