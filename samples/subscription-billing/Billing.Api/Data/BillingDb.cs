using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Billing.Api.Data;

public sealed class BillingDb(DbContextOptions<BillingDb> options) : DbContext(options)
{
    public DbSet<PlanRow> Plans => Set<PlanRow>();
    public DbSet<CustomerRow> Customers => Set<CustomerRow>();
    public DbSet<SubscriptionRow> Subscriptions => Set<SubscriptionRow>();
    public DbSet<EventRow> Events => Set<EventRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<PlanRow>(plan =>
        {
            plan.Property(row => row.Price).HasPrecision(12, 2);
            plan.HasData(
                new PlanRow { Id = "solo", Price = 10.00m, Cycle = "Monthly", Trial = TimeSpan.FromDays(14), IsOffered = true },
                new PlanRow { Id = "team", Price = 300.00m, Cycle = "Yearly", Trial = TimeSpan.FromDays(30), IsOffered = true },
                new PlanRow { Id = "classic", Price = 7.50m, Cycle = "Monthly", Trial = TimeSpan.Zero, IsOffered = false });
        });

        model.Entity<CustomerRow>().HasIndex(row => row.Email).IsUnique();

        model.Entity<SubscriptionRow>(subscription =>
        {
            subscription.HasOne<CustomerRow>().WithMany().HasForeignKey(row => row.CustomerId).OnDelete(DeleteBehavior.Restrict);
            subscription.HasOne<PlanRow>().WithMany().HasForeignKey(row => row.PlanId).OnDelete(DeleteBehavior.Restrict);
            subscription.Property(row => row.Price).HasPrecision(12, 2);
            subscription.Property(row => row.Status).HasColumnType("jsonb");
            subscription.Property(row => row.StatusName).HasComputedColumnSql("\"Status\" ->> '$type'", stored: true);
            subscription.Property(row => row.Version).IsRowVersion();
            subscription.HasIndex(row => row.DueAt);

            // The rule AlreadySubscribed, for two requests at the same time.
            subscription.HasIndex(row => row.CustomerId).IsUnique().HasFilter($"\"StatusName\" <> '{SubscriptionRow.Cancelled}'");
        });

        model.Entity<EventRow>(row =>
        {
            row.HasOne<SubscriptionRow>().WithMany().HasForeignKey(each => each.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
            row.Property(each => each.Event).HasColumnType("jsonb");
            row.HasIndex(each => new { each.SubscriptionId, each.Id }).HasFilter("\"SentAt\" IS NULL").HasDatabaseName("IX_Events_Unsent");
        });
    }

    /// <summary>
    /// Runs a decision that reads facts and saves its result. When another request changed the same data in between, the
    /// decision runs again, so the rules answer on the new facts and not the database.
    /// </summary>
    public async Task<T> DecideAsync<T>(Func<Task<T>> decide)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await decide();
            }
            catch (DbUpdateException error) when (attempt < 3 && IsConflict(error))
            {
                ChangeTracker.Clear();
            }
        }
    }

    private static bool IsConflict(DbUpdateException error) =>
        error is DbUpdateConcurrencyException || error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
