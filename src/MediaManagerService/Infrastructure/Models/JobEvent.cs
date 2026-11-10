using System.ComponentModel.DataAnnotations;

namespace MediaManagerService.Infrastructure.Models;

public class JobEvent
{
    [Key]
    public Guid Id { get; set; }

    public Guid JobId { get; set; }

    [MaxLength(100)]
    public string EventName { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string Message { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; }
}
