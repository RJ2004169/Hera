using Hera.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Hera.Modules.Accounting;

/// <summary>
/// How the module attaches itself to the host.
///
/// The host calls one method and learns nothing about what is inside. Everything the module
/// contributes — its services, its posting rules, its endpoints — is registered here, which is
/// what would make lifting this into a separate package a move rather than an untangling.
/// </summary>
public static class AccountingRegistration
{
    public static IServiceCollection AddAccountingModule(this IServiceCollection services)
    {
        services.AddScoped<AccountingModule>();
        services.AddScoped<GlPostingService>();

        // The engine collects guards without knowing what any of them check.
        services.AddScoped<ITransitionGuard, GlPostingGuard>();

        // Submitting a sales invoice is the moment the sale enters the books.
        services.AddScoped<ITransitionEffect, SalesInvoicePosting>();

        // And cancelling it is the moment the books have to say so, by reversal rather than
        // by deletion — a posted entry is history, not a draft.
        services.AddScoped<ITransitionEffect, SalesInvoiceReversal>();
        services.AddScoped<FinancialStatements>();

        return services;
    }
}
