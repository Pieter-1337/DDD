using MassTransit;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence
{
    public class BillingDbContext : DbContext
    {
        /// <summary>
        /// Schema of Wolverine's envelope storage. Shared by the EF mapping below and by
        /// <c>AddWolverineEventBus</c> in Billing.WebApi/Program.cs, so the two cannot drift apart.
        /// </summary>
        public const string WolverineSchema = "wolverine_billing";

        public BillingDbContext(DbContextOptions<BillingDbContext> options)
            : base(options)
        { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);

            // MassTransit Transactional Outbox tables
            modelBuilder.AddInboxStateEntity(o => o.ToTable("Billing_InboxState"));
            modelBuilder.AddOutboxMessageEntity(o => o.ToTable("Billing_OutboxMessage"));
            modelBuilder.AddOutboxStateEntity(o => o.ToTable("Billing_OutboxState"));

            // Wolverine Transactional Outbox — maps envelope storage for EF Core batching
            // ExcludeFromMigrations applied internally. Wolverine builds these tables only in Development by default;
            // elsewhere provision them at deploy time (`resources setup`, docs/SETUP.md) or set Wolverine:AutoBuildMessageStorageOnStartup.
            modelBuilder.MapWolverineEnvelopeStorage(WolverineSchema);
        }
    }
}
