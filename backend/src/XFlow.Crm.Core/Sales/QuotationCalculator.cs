namespace XFlow.Crm.Core.Sales;

public sealed record PricedLineInput(decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal VatPercent);

public sealed record PricedLine(decimal SubTotal, decimal Discount, decimal Vat, decimal Total);

public sealed record PricedDocument(IReadOnlyList<PricedLine> Lines, decimal SubTotal, decimal DiscountAmount, decimal VatAmount, decimal TotalAmount);

/// <summary>
/// Calculates quotation/contract amounts. Rounding is to whole VND (0 decimals) per line, which is how
/// Vietnamese invoices are issued; other currencies are rounded to 2 decimals.
/// A header discount (percent) is applied on the net amount of every line before VAT.
/// </summary>
public static class QuotationCalculator
{
    public static PricedDocument Calculate(IEnumerable<PricedLineInput> lines, decimal headerDiscountPercent = 0, string currency = "VND")
    {
        var decimals = currency == "VND" ? 0 : 2;
        if (headerDiscountPercent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(headerDiscountPercent));
        var result = new List<PricedLine>();
        foreach (var l in lines)
        {
            if (l.Quantity <= 0) throw new ArgumentException("Quantity must be > 0");
            if (l.UnitPrice < 0) throw new ArgumentException("Unit price must be >= 0");
            if (l.DiscountPercent is < 0 or > 100 || l.VatPercent is < 0 or > 100) throw new ArgumentException("Percent must be within 0..100");
            var sub = Round(l.Quantity * l.UnitPrice, decimals);
            var lineDiscount = Round(sub * l.DiscountPercent / 100m, decimals);
            var afterLine = sub - lineDiscount;
            var headerDiscount = Round(afterLine * headerDiscountPercent / 100m, decimals);
            var discount = lineDiscount + headerDiscount;
            var net = sub - discount;
            var vat = Round(net * l.VatPercent / 100m, decimals);
            result.Add(new PricedLine(sub, discount, vat, net + vat));
        }
        return new PricedDocument(result, result.Sum(x => x.SubTotal), result.Sum(x => x.Discount), result.Sum(x => x.Vat), result.Sum(x => x.Total));
    }

    /// <summary>
    /// Splits a total into installments by percentage; the last installment absorbs rounding. Every installment must be a positive
    /// amount (a zero installment can never be paid, and a zero deployment-trigger installment would block or fake readiness):
    /// when the total is too small for the requested split, 422 installment_amount_not_positive.
    /// </summary>
    public static IReadOnlyList<decimal> SplitByPercent(decimal total, IReadOnlyList<decimal> percents, string currency = "VND")
    {
        if (percents.Count == 0) throw new ArgumentException("At least one installment is required");
        if (percents.Any(p => p <= 0)) throw new ArgumentException("Installment percent must be > 0");
        if (Math.Abs(percents.Sum() - 100m) > 0.001m) throw new ArgumentException("Installment percents must add up to 100");
        var decimals = currency == "VND" ? 0 : 2;
        var amounts = new List<decimal>();
        for (var i = 0; i < percents.Count - 1; i++) amounts.Add(Round(total * percents[i] / 100m, decimals));
        amounts.Add(total - amounts.Sum());
        var bad = amounts.FindIndex(a => a <= 0);
        if (bad >= 0)
            throw new Common.BusinessRuleException("installment_amount_not_positive",
                $"Installment {bad + 1} ({percents[bad]}% of {total:0.##} {currency}) would be {amounts[bad]:0.##}; every installment must be greater than 0. Use fewer installments.");
        return amounts;
    }

    private static decimal Round(decimal v, int decimals) => Math.Round(v, decimals, MidpointRounding.AwayFromZero);
}
