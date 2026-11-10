using System.ComponentModel.DataAnnotations;

namespace MediaManagerService.Infrastructure.Models;

public class Job
{
    [Key]
    public Guid Id { get; set; }

    [Required]
    [MaxLength(2048)]
    public string SourceUrl { get; set; } = string.Empty;

    [Required]
    [MaxLength(20)]
    public string TargetFormat { get; set; } = string.Empty;

    public JobStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastUpdated { get; set; }
}
