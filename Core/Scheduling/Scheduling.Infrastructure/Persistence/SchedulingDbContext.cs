using MassTransit;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Scheduling.Infrastructure.Persistence
{
    public class SchedulingDbContext : DbContext
    {
        /// <summary>
        /// Schema of Wolverine's envelope storage. Shared by the EF mapping below and by
        /// <c>AddWolverineEventBus</c> in Scheduling.WebApi/Program.cs, so the two cannot drift apart.
        /// </summary>
        public const string WolverineSchema = "wolverine_scheduling";

        public SchedulingDbContext(DbContextOptions<SchedulingDbContext> options)
         : base(options)
        { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(SchedulingDbContext).Assembly);

            // MassTransit Transactional Outbox tables
            modelBuilder.AddInboxStateEntity(o => o.ToTable("Scheduling_InboxState"));
            modelBuilder.AddOutboxMessageEntity(o => o.ToTable("Scheduling_OutboxMessage"));
            modelBuilder.AddOutboxStateEntity(o => o.ToTable("Scheduling_OutboxState"));

            // Wolverine Transactional Outbox — maps envelope storage so the durable outbox writes its
            // outgoing envelopes in the same SaveChanges. ExcludeFromMigrations is applied internally:
            // Wolverine creates these tables itself (Development) or via `resources setup`.
            modelBuilder.MapWolverineEnvelopeStorage(WolverineSchema);
        }
    }
}
