using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence
{
    public class BillingDbContext : DbContext
    {
        /// <summary>
        /// Schema of Wolverine's envelope storage. Shared by the EF mapping below and by
        /// <c>AddWolverineMessaging</c> in Billing.WebApi, so the two cannot drift apart.
        /// </summary>
        public const string WolverineSchema = "wolverine_billing";

        public BillingDbContext(DbContextOptions<BillingDbContext> options)
            : base(options)
        { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);

            // Wolverine Transactional Outbox — maps envelope storage for EF Core batching
            // ExcludeFromMigrations is applied internally, so no EF migration creates these tables.
            // By default Wolverine builds them (Weasel) only in Development; elsewhere provision them at
            // deploy time (`resources setup`, see docs/SETUP.md) or set
            // Wolverine:AutoBuildMessageStorageOnStartup explicitly.
            modelBuilder.MapWolverineEnvelopeStorage(WolverineSchema);
        }
    }
}
