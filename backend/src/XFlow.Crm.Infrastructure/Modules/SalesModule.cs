using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Sales;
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
        };
        services.AddSingleton(options);
        services.AddSingleton<IQuotationPdfRenderer, QuotationPdfRenderer>();
        // A real eContract provider registers its own IESignProvider before this module; otherwise "not configured".
        services.TryAddSingleton<IESignProvider, NotConfiguredESignProvider>();
        services.AddScoped<IProductCatalogService, ProductCatalogService>();
        services.AddScoped<IQuotationService, QuotationService>();
        services.AddScoped<IContractService, ContractService>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<IPaymentRefundService, PaymentRefundService>();
        services.AddScoped<QuotationExpiryJob>();
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<QuotationExpiryWorker>();
        return services;
    }
}
