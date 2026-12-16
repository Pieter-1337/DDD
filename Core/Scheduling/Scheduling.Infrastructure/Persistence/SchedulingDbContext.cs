using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Scheduling.Infrastructure.Persistence
{
    public class SchedulingDbContext : DbContext
    {
        public SchedulingDbContext(DbContextOptions<SchedulingDbContext> options)
         : base(options)
        { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(SchedulingDbContext).Assembly);

            // Wolverine Transactional Outbox — maps envelope storage so outgoing envelopes are saved
            // with the same SaveChanges as the aggregates. ExcludeFromMigrations applied internally,
            // Wolverine auto-provisions via Weasel
            modelBuilder.MapWolverineEnvelopeStorage("wolverine_scheduling");
        }
    }
}
