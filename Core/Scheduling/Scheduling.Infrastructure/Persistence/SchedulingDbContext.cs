using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Scheduling.Infrastructure.Persistence
{
    public class SchedulingDbContext : DbContext
    {
        /// <summary>
        /// Schema of Wolverine's envelope storage. Shared by the EF mapping below and by
        /// <c>AddWolverineMessaging</c> in Scheduling.WebApi, so the two cannot drift apart.
        /// </summary>
        public const string WolverineSchema = "wolverine_scheduling";

        public SchedulingDbContext(DbContextOptions<SchedulingDbContext> options)
         : base(options)
        { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(SchedulingDbContext).Assembly);

            // Wolverine Transactional Outbox — maps envelope storage so outgoing envelopes are saved
            // with the same SaveChanges as the aggregates. ExcludeFromMigrations is applied internally, so
            // no EF migration creates these tables. By default Wolverine builds them (Weasel) only in
            // Development; elsewhere provision them at deploy time (`resources setup`, see docs/SETUP.md)
            // or set Wolverine:AutoBuildMessageStorageOnStartup explicitly.
            modelBuilder.MapWolverineEnvelopeStorage(WolverineSchema);
        }
    }
}
