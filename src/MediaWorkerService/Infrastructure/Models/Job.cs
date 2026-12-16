namespace MediaWorkerService.Infrastructure.Models;

public enum JobStatus
{
    Pending,
    Processing,
    Completed,
    Failed,
    Cancelled
}

public class Job
{
    public Guid Id { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    public string TargetFormat { get; set; } = string.Empty;
    public JobStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUpdated { get; set; }
}
