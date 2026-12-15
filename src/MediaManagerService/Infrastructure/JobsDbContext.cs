using MassTransit;
using MediaManagerService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace MediaManagerService.Infrastructure;

public class JobsDbContext(DbContextOptions<JobsDbContext> options) : DbContext(options)
{
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobEvent> JobEvents => Set<JobEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var job = modelBuilder.Entity<Job>();

        job.ToTable("jobs");

        job.HasKey(j => j.Id);
        job.Property(j => j.Id).HasColumnName("id").ValueGeneratedNever();
        job.Property(j => j.UserId).HasColumnName("user_id").IsRequired();
        job.Property(j => j.SourceUrl).HasColumnName("source_url").IsRequired();
        job.Property(j => j.TargetFormat).HasColumnName("target_format").IsRequired();
        job.Property(j => j.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .IsRequired();
        job.Property(j => j.Attempts).HasColumnName("attempts");
        job.Property(j => j.CreatedAt).HasColumnName("created_at");
        job.Property(j => j.LastUpdated).HasColumnName("last_updated");

        // Индекс 1 (ТЗ п.4): история задач пользователя
        // (WHERE user_id = @userId). FK на identity.users не создаётся:
        // таблица принадлежит другому сервису/схеме, ссылка логическая.
        job.HasIndex(j => j.UserId).HasDatabaseName("IX_Jobs_UserId");

        // Индекс 2 (композитный, ТЗ п.4): быстрый поиск зависших задач Cron-воркером
        // (WHERE status = 'Processing' AND last_updated < @time).
        job.HasIndex(j => new { j.Status, j.LastUpdated })
            .HasDatabaseName("IX_Jobs_Status_LastUpdated");

        var jobEvent = modelBuilder.Entity<JobEvent>();

        jobEvent.ToTable("job_events");

        jobEvent.HasKey(e => e.Id);
        jobEvent.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
        jobEvent.Property(e => e.JobId).HasColumnName("job_id");
        jobEvent.Property(e => e.EventName).HasColumnName("event_name").IsRequired();
        jobEvent.Property(e => e.Message).HasColumnName("message").IsRequired();
        jobEvent.Property(e => e.Timestamp).HasColumnName("timestamp");

        // Связь one-to-many с Job по конвенции (JobId -> jobs.id).
        jobEvent.HasIndex(e => e.JobId).HasDatabaseName("IX_JobEvents_JobId");

        // MassTransit EF Outbox: хранение исходящих сообщений и состояния доставки
        // в той же БД, чтобы публикация команды была атомарна с записью задачи.
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
