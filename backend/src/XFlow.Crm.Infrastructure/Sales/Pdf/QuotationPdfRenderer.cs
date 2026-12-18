using System.Globalization;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Infrastructure.Sales;

public interface IQuotationPdfRenderer
{
    byte[] Render(QuotationDto quotation, SalesCrmSync.PartyInfo customer, string language);
}

/// <summary>
/// Renders quotations with QuestPDF (Community licence). Uses the embedded DejaVu Sans font, which covers the full
/// Vietnamese alphabet, and disables system fonts so the output is identical on Windows and Linux servers.
/// </summary>
public sealed class QuotationPdfRenderer : IQuotationPdfRenderer
{
    public const string FontFamily = "DejaVu Sans";
    private static readonly object InitLock = new();
    private static bool _initialised;
    private readonly SalesOptions _options;

    public QuotationPdfRenderer(SalesOptions options)
    {
        _options = options;
        EnsureInitialised();
    }

    public static void EnsureInitialised()
    {
        if (_initialised) return;
        lock (InitLock)
        {
            if (_initialised) return;
            QuestPDF.Settings.License = LicenseType.Community;
            QuestPDF.Settings.UseSystemFonts = false;
            var asm = typeof(QuotationPdfRenderer).Assembly;
            foreach (var name in asm.GetManifestResourceNames().Where(n => n.Contains(".Sales.Pdf.Fonts.") && n.EndsWith(".ttf")))
            {
                using var s = asm.GetManifestResourceStream(name)!;
                FontManager.RegisterFontFromStream(s);
            }
            _initialised = true;
        }
    }

    private sealed record Labels(string Title, string Code, string Version, string IssueDate, string ValidUntil, string Customer, string TaxCode,
        string Address, string Contact, string No, string Description, string Phase, string Qty, string Unit, string UnitPrice, string Discount,
        string Vat, string Amount, string SubTotal, string DiscountTotal, string VatTotal, string Total, string PaymentTerms, string Notes,
        string Page, string Seller, string Status);

    private static readonly Labels Vi = new("BÁO GIÁ", "Số", "Phiên bản", "Ngày báo giá", "Hiệu lực đến", "Kính gửi", "Mã số thuế",
        "Địa chỉ", "Người liên hệ", "STT", "Hạng mục", "Giai đoạn", "SL", "ĐVT", "Đơn giá", "CK %", "VAT %", "Thành tiền",
        "Cộng tiền hàng", "Chiết khấu", "Thuế GTGT", "Tổng cộng thanh toán", "Điều khoản thanh toán", "Ghi chú", "Trang", "Đơn vị báo giá", "Trạng thái");

    private static readonly Labels En = new("QUOTATION", "No.", "Version", "Issue date", "Valid until", "To", "Tax code",
        "Address", "Contact", "#", "Item", "Phase", "Qty", "Unit", "Unit price", "Disc %", "VAT %", "Amount",
        "Subtotal", "Discount", "VAT", "Total", "Payment terms", "Notes", "Page", "Seller", "Status");

    public byte[] Render(QuotationDto q, SalesCrmSync.PartyInfo customer, string language)
    {
        var l = language == "en" ? En : Vi;
        string Money(decimal v) => FormatMoney(v, q.Currency, language);
        string Num(decimal v) => v == Math.Truncate(v) ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);
        static string Date(DateTime? d) => d?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "-";

        var doc = Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(28);
            page.DefaultTextStyle(x => x.FontFamily(FontFamily).FontSize(9));

            page.Header().Column(col =>
            {
                col.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(_options.CompanyName ?? "xFlow AI").Bold().FontSize(13);
                        if (!string.IsNullOrWhiteSpace(_options.CompanyAddress)) c.Item().Text(_options.CompanyAddress);
                        if (!string.IsNullOrWhiteSpace(_options.CompanyTaxCode)) c.Item().Text($"{l.TaxCode}: {_options.CompanyTaxCode}");
                        var contact = string.Join(" · ", new[] { _options.CompanyPhone, _options.CompanyEmail }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (contact.Length > 0) c.Item().Text(contact);
                    });
                    row.ConstantItem(190).AlignRight().Column(c =>
                    {
                        c.Item().AlignRight().Text(l.Title).Bold().FontSize(18);
                        c.Item().AlignRight().Text($"{l.Code}: {q.Code}   {l.Version}: {q.VersionNo}");
                        c.Item().AlignRight().Text($"{l.IssueDate}: {Date(q.IssueDate)}");
                        c.Item().AlignRight().Text($"{l.ValidUntil}: {Date(q.ValidUntil)}");
                    });
                });
                col.Item().PaddingVertical(6).LineHorizontal(1).LineColor(Colors.Grey.Medium);
            });

            page.Content().Column(col =>
            {
                col.Spacing(6);
                col.Item().Text(q.Title).Bold().FontSize(12);
                col.Item().Column(c =>
                {
                    c.Item().Text(t => { t.Span($"{l.Customer}: ").Bold(); t.Span(customer.CustomerName); });
                    if (!string.IsNullOrWhiteSpace(customer.CustomerTaxCode)) c.Item().Text($"{l.TaxCode}: {customer.CustomerTaxCode}");
                    if (!string.IsNullOrWhiteSpace(customer.CustomerAddress)) c.Item().Text($"{l.Address}: {customer.CustomerAddress}");
                    if (!string.IsNullOrWhiteSpace(q.ContactName)) c.Item().Text($"{l.Contact}: {q.ContactName}");
                });

                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cd =>
                    {
                        cd.ConstantColumn(24); cd.RelativeColumn(5); cd.RelativeColumn(1.6f); cd.ConstantColumn(34); cd.ConstantColumn(40);
                        cd.RelativeColumn(2); cd.ConstantColumn(32); cd.ConstantColumn(32); cd.RelativeColumn(2.2f);
                    });
                    table.Header(h =>
                    {
                        foreach (var title in new[] { l.No, l.Description, l.Phase, l.Qty, l.Unit, l.UnitPrice, l.Discount, l.Vat, l.Amount })
                            h.Cell().Background(Colors.Grey.Lighten3).Border(0.5f).BorderColor(Colors.Grey.Medium).Padding(3).Text(title).Bold();
                    });
                    foreach (var it in q.Items ?? new List<SalesItemDto>())
                    {
                        IContainer Cell() => table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten1).Padding(3);
                        Cell().AlignCenter().Text(it.LineNumber.ToString(CultureInfo.InvariantCulture));
                        Cell().Column(c =>
                        {
                            c.Item().Text(it.Description);
                            c.Item().Text(SalesItemTypes.Label(it.ItemType, language)).FontSize(7).FontColor(Colors.Grey.Darken1);
                        });
                        Cell().Text(it.Phase ?? "");
                        Cell().AlignRight().Text(Num(it.Quantity));
                        Cell().Text(it.Unit);
                        Cell().AlignRight().Text(Money(it.UnitPrice));
                        Cell().AlignRight().Text(Num(it.DiscountPercent));
                        Cell().AlignRight().Text(Num(it.VatPercent));
                        Cell().AlignRight().Text(Money(it.LineTotal));
                    }
                });

                col.Item().AlignRight().Width(260).Table(t =>
                {
                    t.ColumnsDefinition(cd => { cd.RelativeColumn(); cd.RelativeColumn(); });
                    void Row(string label, string value, bool bold = false)
                    {
                        var a = t.Cell().Padding(2).Text(label); var b = t.Cell().Padding(2).AlignRight().Text(value);
                        if (bold) { a.Bold(); b.Bold(); }
                    }
                    Row(l.SubTotal, Money(q.SubTotal));
                    Row(l.DiscountTotal, Money(q.DiscountAmount));
                    Row(l.VatTotal, Money(q.VatAmount));
                    Row(l.Total, $"{Money(q.TotalAmount)} {q.Currency}", true);
                });

                if (!string.IsNullOrWhiteSpace(q.PaymentTerms))
                    col.Item().Column(c => { c.Item().Text(l.PaymentTerms).Bold(); c.Item().Text(q.PaymentTerms); });
                if (!string.IsNullOrWhiteSpace(q.Notes))
                    col.Item().Column(c => { c.Item().Text(l.Notes).Bold(); c.Item().Text(q.Notes); });

                col.Item().PaddingTop(20).Row(r =>
                {
                    r.RelativeItem();
                    r.ConstantItem(200).Column(c =>
                    {
                        c.Item().AlignCenter().Text(l.Seller).Bold();
                        c.Item().AlignCenter().Text(q.OwnerName ?? "");
                    });
                });
            });

            page.Footer().AlignCenter().Text(t =>
            {
                t.Span($"{q.Code} · {l.Page} ");
                t.CurrentPageNumber();
                t.Span(" / ");
                t.TotalPages();
            });
        }));
        doc.WithMetadata(new DocumentMetadata { Title = $"{l.Title} {q.Code}", Author = _options.CompanyName ?? "xFlow AI", Subject = q.Title });
        return doc.GeneratePdf();
    }

    /// <summary>Vietnamese style: 1.234.567 (no decimals for VND); English style: 1,234,567.</summary>
    public static string FormatMoney(decimal value, string currency, string language)
    {
        var s = value.ToString(currency == "VND" ? "#,0" : "#,0.00", CultureInfo.InvariantCulture);
        if (language != "en") s = s.Replace(",", "\u0001").Replace(".", ",").Replace("\u0001", ".");
        return s;
    }
}
