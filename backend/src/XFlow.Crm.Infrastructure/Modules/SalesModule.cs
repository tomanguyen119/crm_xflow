using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Sales module. Owned by the Sales module team; other modules must not edit this file.</summary>
public static class SalesModule
{
    public static IServiceCollection AddSalesModule(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new SalesOptions
        {
            QuotationAutoApproveBelow = configuration.GetValue<decimal?>("Sales:QuotationAutoApproveBelow") ?? 0m,
            BankWebhookSecret = configuration["Payments:BankWebhookSecret"],
            CompanyName = configuration["Sales:CompanyName"],
            CompanyAddress = configuration["Sales:CompanyAddress"],
            CompanyTaxCode = configuration["Sales:CompanyTaxCode"],
            CompanyPhone = configuration["Sales:CompanyPhone"],
            CompanyEmail = configuration["Sales:CompanyEmail"],
            ESignCallbackSecret = configuration["ESign:CallbackSecret"],
        };
        services.AddSingleton(options);
        services.AddSingleton<IQuotationPdfRenderer, QuotationPdfRenderer>();
        // A real eContract provider registers its own IESignProvider before this module; otherwise "not configured".
        services.TryAddSingleton<IESignProvider, NotConfiguredESignProvider>();
        services.AddScoped<IProductCatalogService, ProductCatalogService>();
        services.AddScoped<IQuotationService, QuotationService>();
        services.AddScoped<IContractService, ContractService>();
        services.AddScoped<ContractAcceptanceService>();
        services.AddScoped<ProductPackageService>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<IPaymentRefundService, PaymentRefundService>();
        services.AddScoped<QuotationExpiryJob>();

        // sales documents: quotation e-mail + tracked public link, contract e-signature flow, appendices, payment proofs, bank statements
        services.AddSingleton<QuotationLinkKey>();
        services.AddScoped<IQuotationShareService, QuotationShareService>();
        services.AddScoped<IContractESignService, ContractESignService>();
        services.AddScoped<IContractAppendixService, ContractAppendixService>();
        services.AddScoped<IPaymentProofService, PaymentProofService>();
        services.AddScoped<IBankStatementService, BankStatementService>();
        // appendix documents follow the contract (owner scope); never visible to the portal
        services.AddSingleton(new FileEntityDefinition(SalesDocumentEntityTypes.ContractAppendix, "sales.ContractAppendices", Permissions.ContractsView,
            Permissions.ContractsUpdate, "(SELECT c.OwnerUserId FROM sales.Contracts c WHERE c.Id = e.ContractId)", null));
        // transfer receipts: the customer uploads them from the portal for its own receivables; staff follow the contract owner scope
        services.AddSingleton(new FileEntityDefinition(SalesDocumentEntityTypes.PaymentProof, "sales.PaymentProofs", Permissions.PaymentsView,
            Permissions.PaymentsRecord, "(SELECT c.OwnerUserId FROM sales.Contracts c WHERE c.Id = e.ContractId)", "e.CustomerId",
            CustomerCanUpload: true, RejectInfected: true));
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<QuotationExpiryWorker>();
        return services;
    }
}
