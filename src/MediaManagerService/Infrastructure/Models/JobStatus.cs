using System.ComponentModel.DataAnnotations;

namespace MediaManagerService.Infrastructure.Models;

public enum JobStatus
{
    Pending,
    Processing,
    Completed,
    Failed
}
