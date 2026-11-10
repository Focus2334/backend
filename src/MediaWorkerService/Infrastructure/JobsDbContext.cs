using Microsoft.EntityFrameworkCore;
using MediaWorkerService.Infrastructure.Models;

namespace MediaWorkerService.Infrastructure;

/// <summary>
/// Минимальный контекст воркера: воркеру нужна только таблица jobs.
/// Схему создает MediaManagerService (миграции живут там); здесь — только маппинг
/// тех же таблиц для чтения/обновления. Никаких EnsureCreated/Migrate.
/// </summary>
public class JobsDbContext(DbContextOptions<JobsDbContext> options) : DbContext(options)
{
    public DbSet<Job> Jobs => Set<Job>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var job = modelBuilder.Entity<Job>();

        job.ToTable("jobs");

        job.HasKey(j => j.Id);
        job.Property(j => j.Id).HasColumnName("id");
        job.Property(j => j.SourceUrl).HasColumnName("source_url").IsRequired();
        job.Property(j => j.TargetFormat).HasColumnName("target_format").IsRequired();
        job.Property(j => j.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .IsRequired();
        job.Property(j => j.Attempts).HasColumnName("attempts");
        job.Property(j => j.CreatedAt).HasColumnName("created_at");
        job.Property(j => j.LastUpdated).HasColumnName("last_updated");
    }
}
