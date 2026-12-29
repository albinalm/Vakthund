using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Vakthund.UI.Models;

namespace Vakthund.UI.Services;

internal sealed class AuditReadContext(SqliteConnection connection) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSqlite(connection);
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditSummary>(entity =>
        {
            entity.HasNoKey().ToView("AuditEntries");
            entity.Property(row => row.Id).HasConversion(id => id.ToString(), value => Guid.Parse(value));
            entity.Property(row => row.Timestamp).HasConversion(time => time.ToString("O"), value => DateTimeOffset.Parse(value));
        });
    }
}
