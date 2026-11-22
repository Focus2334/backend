using IdentityService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace IdentityService.Infrastructure;

/// <summary>
/// Контекст IdentityService: отдельная схема identity в PostgreSQL (ТЗ, раздел 4).
/// Таблица users с уникальным индексом IX_Users_Email.
/// </summary>
public class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("identity");

        var user = modelBuilder.Entity<User>();

        user.ToTable("users");

        user.HasKey(u => u.Id);
        user.Property(u => u.Id).HasColumnName("id").ValueGeneratedNever();
        user.Property(u => u.Email).HasColumnName("email").HasMaxLength(320).IsRequired();
        user.Property(u => u.PasswordHash).HasColumnName("password_hash").HasMaxLength(512).IsRequired();
        user.Property(u => u.Role).HasColumnName("role").HasMaxLength(50).IsRequired();
        user.Property(u => u.CreatedAt).HasColumnName("created_at");

        // Индекс 1 (ТЗ п.4): мгновенный поиск пользователя при аутентификации.
        user.HasIndex(u => u.Email).IsUnique().HasDatabaseName("IX_Users_Email");
    }
}
