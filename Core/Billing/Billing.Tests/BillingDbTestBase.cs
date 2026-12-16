using BuildingBlocks.Tests;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Billing.Application;
using Billing.Infrastructure.Persistence;

namespace Billing.Tests;

public class BillingDbTestBase : TestBase<BillingDbContext>
{
    protected override void RegisterBoundedContextServices(IServiceCollection services)
    {
        services.AddBillingApplication();
    }

    protected override Assembly[] HandlerAssemblies =>
    [
        typeof(Billing.Application.ServiceCollectionExtensions).Assembly,
        typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly
    ];
}
