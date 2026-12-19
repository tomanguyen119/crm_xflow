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
        BankTransactionUnmatched = "payment.bank_unmatched",
        /// <summary>A refund of a confirmed payment was requested (awaiting approval). Payload: paymentId, refundId, contractId, amount.</summary>
        PaymentRefundRequested = "payment.refund_requested",
        /// <summary>A refund was approved and the payment's allocation reversed. Payload: paymentId, refundId, contractId, amount, fullyRefunded.</summary>
        PaymentRefunded = "payment.refunded",
        PaymentRefundRejected = "payment.refund_rejected",
        /// <summary>After a refund the deployment-trigger installment(s) of a contract that was ready for deployment are no longer fully paid.</summary>
        ContractDeploymentConditionLost = "contract.deployment_condition_lost",
        /// <summary>The lost deployment condition is satisfied again (paid back in full). contract.deployment_ready is NOT raised again.</summary>
        ContractDeploymentConditionRestored = "contract.deployment_condition_restored",
        /// <summary>The contract's acceptance (biên bản nghiệm thu) was recorded: the customer approved the project's ACCEPTANCE request on the
        /// portal (source PORTAL) or staff recorded minutes signed offline (source MANUAL). Payload: contract, customer, extra {source, approvalId, projectId, fileId, acceptedDate}.</summary>
        ContractAccepted = "contract.accepted";

    public static readonly string[] All = { QuotationAccepted, QuotationDeclined, QuotationVersionCreated, PaymentRejected, BankTransactionUnmatched,
        PaymentRefundRequested, PaymentRefunded, PaymentRefundRejected, ContractDeploymentConditionLost, ContractDeploymentConditionRestored, ContractAccepted };
}

public static class SalesEntityTypes
{
    public const string Product = "PRODUCT", ProductModule = "PRODUCT_MODULE", PriceList = "PRICE_LIST", Quotation = "QUOTATION",
        Contract = "CONTRACT", Payment = "PAYMENT", PaymentRefund = "PAYMENT_REFUND", BankTransaction = "BANK_TRANSACTION", Opportunity = "OPPORTUNITY",
        Customer = "CUSTOMER";
}
