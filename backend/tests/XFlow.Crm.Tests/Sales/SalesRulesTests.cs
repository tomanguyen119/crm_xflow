using FluentAssertions;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Tests.Sales;

public class SalesRulesTests
{
    [Fact]
    public void Calculator_applies_line_discount_then_header_discount_then_vat_per_line()
    {
        var doc = QuotationCalculator.Calculate(new[]
        {
            new PricedLineInput(1, 500_000_000m, 0, 0),      // licence, VAT exempt
            new PricedLineInput(1, 120_000_000m, 10, 8),     // implementation
        }, headerDiscountPercent: 5);

        doc.Lines[0].Should().Be(new PricedLine(500_000_000m, 25_000_000m, 0m, 475_000_000m));
        // 120M - 12M (10%) = 108M; header 5% = 5.4M; net 102.6M; VAT 8% = 8,208,000
        doc.Lines[1].Should().Be(new PricedLine(120_000_000m, 17_400_000m, 8_208_000m, 110_808_000m));
        doc.SubTotal.Should().Be(620_000_000m);
        doc.DiscountAmount.Should().Be(42_400_000m);
        doc.VatAmount.Should().Be(8_208_000m);
        doc.TotalAmount.Should().Be(585_808_000m);
    }

    [Fact]
    public void Calculator_rounds_vnd_to_whole_dong()
    {
        var doc = QuotationCalculator.Calculate(new[] { new PricedLineInput(3, 333_333.33m, 0, 10) });
        doc.Lines[0].SubTotal.Should().Be(1_000_000m);
        doc.Lines[0].Vat.Should().Be(100_000m);
    }

    [Fact]
    public void Split_by_percent_sums_to_total_and_last_installment_absorbs_rounding()
    {
        var parts = QuotationCalculator.SplitByPercent(1_000_000_001m, new[] { 33.33m, 33.33m, 33.34m });
        parts.Sum().Should().Be(1_000_000_001m);
        parts[0].Should().Be(333_300_000m);
        parts[2].Should().Be(1_000_000_001m - 2 * 333_300_000m);
    }

    [Fact]
    public void Split_by_percent_rejects_percents_not_adding_to_100()
    {
        var act = () => QuotationCalculator.SplitByPercent(100m, new[] { 50m, 40m });
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("DRAFT", "PENDING_APPROVAL", true)]
    [InlineData("PENDING_APPROVAL", "APPROVED", true)]
    [InlineData("PENDING_APPROVAL", "REJECTED", true)]
    [InlineData("REJECTED", "PENDING_APPROVAL", true)]
    [InlineData("APPROVED", "SENT", true)]
    [InlineData("SENT", "ACCEPTED", true)]
    [InlineData("SENT", "DECLINED", true)]
    [InlineData("SENT", "EXPIRED", true)]
    [InlineData("DRAFT", "APPROVED", false)]
    [InlineData("DRAFT", "SENT", false)]
    [InlineData("PENDING_APPROVAL", "SENT", false)]
    [InlineData("ACCEPTED", "SUPERSEDED", false)]
    [InlineData("SUPERSEDED", "DRAFT", false)]
    public void Quotation_transitions(string from, string to, bool allowed) =>
        QuotationWorkflow.CanTransition(from, to).Should().Be(allowed);

    [Fact]
    public void Quotation_edit_version_and_contract_rules()
    {
        QuotationWorkflow.IsEditable("DRAFT").Should().BeTrue();
        QuotationWorkflow.IsEditable("REJECTED").Should().BeTrue();
        QuotationWorkflow.IsEditable("APPROVED").Should().BeFalse();
        QuotationWorkflow.CanCreateNewVersion("SENT").Should().BeTrue();
        QuotationWorkflow.CanCreateNewVersion("DRAFT").Should().BeFalse();
        QuotationWorkflow.CanCreateNewVersion("ACCEPTED").Should().BeFalse();
        QuotationWorkflow.CanCreateContract("APPROVED").Should().BeTrue();
        QuotationWorkflow.CanCreateContract("ACCEPTED").Should().BeTrue();
        QuotationWorkflow.CanCreateContract("SENT").Should().BeFalse();
        var act = () => QuotationWorkflow.EnsureTransition("DRAFT", "SENT");
        act.Should().Throw<BusinessRuleException>().Which.Code.Should().Be("invalid_status_transition");
    }

    [Theory]
    [InlineData(100_000_000, 0, true)]               // threshold 0 => always requires approval
    [InlineData(10_000_000, 50_000_000, false)]
    [InlineData(50_000_000, 50_000_000, true)]
    public void Auto_approve_threshold(decimal total, decimal threshold, bool requires) =>
        QuotationWorkflow.RequiresApproval(total, threshold).Should().Be(requires);

    [Theory]
    [InlineData("DRAFT", "PENDING_APPROVAL", true)]
    [InlineData("PENDING_APPROVAL", "PENDING_SIGNATURE", true)]
    [InlineData("PENDING_SIGNATURE", "SIGNED", true)]
    [InlineData("SIGNED", "IN_PROGRESS", true)]
    [InlineData("IN_PROGRESS", "COMPLETED", true)]
    [InlineData("COMPLETED", "LIQUIDATED", true)]
    [InlineData("DRAFT", "CANCELLED", true)]
    [InlineData("DRAFT", "SIGNED", false)]
    [InlineData("PENDING_APPROVAL", "SIGNED", false)]
    [InlineData("COMPLETED", "CANCELLED", false)]
    [InlineData("CANCELLED", "DRAFT", false)]
    public void Contract_transitions(string from, string to, bool allowed) =>
        ContractWorkflow.CanTransition(from, to).Should().Be(allowed);

    [Fact]
    public void Allocator_applies_to_one_installment_and_rejects_overpayment()
    {
        var s = new[] { new ScheduleBalance(1, 1, 300m, 0m, "PENDING"), new ScheduleBalance(2, 2, 700m, 100m, "PARTIAL") };
        var a = PaymentAllocator.Allocate(s, 300m, 1);
        a.Should().ContainSingle().Which.Should().Be(new ScheduleAllocation(1, 300m, 300m, "PAID"));
        PaymentAllocator.Allocate(s, 200m, 2).Single().NewStatus.Should().Be("PARTIAL");
        var over = () => PaymentAllocator.Allocate(s, 601m, 2);
        over.Should().Throw<BusinessRuleException>().Which.Code.Should().Be("overpayment");
    }

    [Fact]
    public void Allocator_without_installment_fills_in_order()
    {
        var s = new[] { new ScheduleBalance(1, 1, 300m, 0m, "PENDING"), new ScheduleBalance(2, 2, 700m, 0m, "PENDING"), new ScheduleBalance(3, 3, 50m, 0m, "CANCELLED") };
        var a = PaymentAllocator.Allocate(s, 500m, null);
        a.Should().HaveCount(2);
        a[0].Should().Be(new ScheduleAllocation(1, 300m, 300m, "PAID"));
        a[1].Should().Be(new ScheduleAllocation(2, 200m, 200m, "PARTIAL"));
        var over = () => PaymentAllocator.Allocate(s, 1001m, null);
        over.Should().Throw<BusinessRuleException>();
    }

    [Fact]
    public void Deployment_ready_only_when_signed_and_all_trigger_installments_paid()
    {
        var paid = new[] { (true, "PAID"), (true, "PAID"), (false, "PENDING") };
        DeploymentReadiness.IsReady("SIGNED", paid).Should().BeTrue();
        DeploymentReadiness.IsReady("IN_PROGRESS", paid).Should().BeTrue();
        DeploymentReadiness.IsReady("PENDING_SIGNATURE", paid).Should().BeFalse();
        DeploymentReadiness.IsReady("CANCELLED", paid).Should().BeFalse();
        DeploymentReadiness.IsReady("SIGNED", new[] { (true, "PAID"), (true, "PARTIAL") }).Should().BeFalse();
        DeploymentReadiness.IsReady("SIGNED", new[] { (false, "PAID") }).Should().BeFalse(); // no trigger installment
    }

    [Fact]
    public void Contract_dates_from_months()
    {
        var t = ContractDates.Compute(new DateTime(2026, 1, 15), 12, 24);
        t.WarrantyEndDate.Should().Be(new DateTime(2027, 1, 14));
        t.MaintenanceStartDate.Should().Be(new DateTime(2027, 1, 15));
        t.MaintenanceEndDate.Should().Be(new DateTime(2029, 1, 14));
        var noWarranty = ContractDates.Compute(new DateTime(2026, 3, 1), null, 12);
        noWarranty.WarrantyEndDate.Should().BeNull();
        noWarranty.MaintenanceStartDate.Should().Be(new DateTime(2026, 3, 1));
        noWarranty.MaintenanceEndDate.Should().Be(new DateTime(2027, 2, 28));
    }

    [Fact]
    public void Renewal_fee_is_annual_rate_pro_rata()
    {
        RenewalPricing.MaintenanceFee(475_000_000m, 20m, 12).Should().Be(95_000_000m);
        RenewalPricing.MaintenanceFee(475_000_000m, 20m, 6).Should().Be(47_500_000m);
    }

    [Theory]
    [InlineData("CK thanh toan HD000123 dot 1", "HD000123")]
    [InlineData("TT hop dong hd-000045 cong ty ABC", "HD000045")]
    [InlineData("HD 000007", "HD000007")]
    [InlineData("PHD0000123 khong phai", null)]
    [InlineData("chuyen tien", null)]
    public void Bank_reference_matcher(string text, string? expected)
    {
        var codes = BankReferenceMatcher.ExtractContractCodes(text);
        if (expected is null) codes.Should().BeEmpty();
        else codes.Should().Equal(expected);
    }

    [Fact]
    public void Opportunity_only_moves_forward()
    {
        OpportunityStageRules.ShouldAdvance("DEMO", "QUOTE_SENT").Should().BeTrue();
        OpportunityStageRules.ShouldAdvance("NEGOTIATION", "QUOTE_SENT").Should().BeFalse();
        OpportunityStageRules.ShouldAdvance("LOST", "WON").Should().BeFalse();
        OpportunityStageRules.ShouldAdvance("AWAITING_SIGNATURE", "WON").Should().BeTrue();
    }

    [Fact]
    public void Money_format_vi_and_en()
    {
        QuotationPdfRenderer.FormatMoney(1_234_567m, "VND", "vi").Should().Be("1.234.567");
        QuotationPdfRenderer.FormatMoney(1_234_567m, "VND", "en").Should().Be("1,234,567");
        QuotationPdfRenderer.FormatMoney(1234.5m, "USD", "vi").Should().Be("1.234,50");
    }
}
