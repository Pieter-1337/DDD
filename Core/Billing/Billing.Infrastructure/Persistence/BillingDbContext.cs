using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence
{
    public class BillingDbContext : DbContext
    {
        public BillingDbContext(DbContextOptions<BillingDbContext> options)
            : base(options)
        { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);

            // Wolverine Transactional Outbox — maps envelope storage for EF Core batching
            // ExcludeFromMigrations applied internally, Wolverine auto-provisions via Weasel
            modelBuilder.MapWolverineEnvelopeStorage("wolverine_billing");
        }
    }
}
