using Microsoft.EntityFrameworkCore;

namespace KycDemo.Signup;

// EF Core's view of the database: which tables exist and how their columns look
public class KycDbContext(DbContextOptions<KycDbContext> options) : DbContext(options)
{
    // The Operations table. Each row is one Operation record.
    public DbSet<Operation> Operations => Set<Operation>();

    // Extra rules EF can't guess from the record alone
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Operation>(op =>
        {
            op.HasKey(o => o.Id);                                  // primary key

            op.Property(o => o.IdempotencyKey).HasMaxLength(100);
            op.HasIndex(o => o.IdempotencyKey).IsUnique();         // one operation per key, enforced by SQL Server

            op.Property(o => o.Name).HasMaxLength(200);
            op.Property(o => o.Status).HasMaxLength(20);

            op.HasIndex(o => o.CreatedAt);                         // the dashboard sorts by this
        });
    }
}