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
            // no EF migration creates these tables. Wolverine builds them (Weasel) only in Development
            // (AutoBuildMessageStorageOnStartup); in every other environment they must be provisioned at
            // deploy time, e.g. with the host's `resources setup` command (see docs/SETUP.md).
            modelBuilder.MapWolverineEnvelopeStorage(WolverineSchema);
        }
    }
}
