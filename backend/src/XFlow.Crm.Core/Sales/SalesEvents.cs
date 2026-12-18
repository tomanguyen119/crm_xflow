namespace XFlow.Crm.Core.Sales;

/// <summary>
/// Sales event types that are not (yet) part of <see cref="XFlow.Crm.Core.Domain.EventTypes"/>.
/// The main sales events (quotation.*, contract.*, payment.*) are defined there.
/// </summary>
public static class SalesEvents
{
    public const string QuotationAccepted = "quotation.accepted",
        QuotationDeclined = "quotation.declined",
        QuotationVersionCreated = "quotation.version_created",
        PaymentRejected = "payment.rejected",
        BankTransactionUnmatched = "payment.bank_unmatched";

    public static readonly string[] All = { QuotationAccepted, QuotationDeclined, QuotationVersionCreated, PaymentRejected, BankTransactionUnmatched };
}

public static class SalesEntityTypes
{
    public const string Product = "PRODUCT", ProductModule = "PRODUCT_MODULE", PriceList = "PRICE_LIST", Quotation = "QUOTATION",
        Contract = "CONTRACT", Payment = "PAYMENT", BankTransaction = "BANK_TRANSACTION", Opportunity = "OPPORTUNITY", Customer = "CUSTOMER";
}
