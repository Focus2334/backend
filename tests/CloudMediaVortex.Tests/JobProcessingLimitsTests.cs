using MediaWorkerService.Infrastructure;

namespace CloudMediaVortex.Tests;

public class JobProcessingLimitsTests
{
    [Fact]
    public void MaxAttempts_IsFour() =>
        Assert.Equal(4, JobProcessingLimits.MaxAttempts);

    [Fact]
    public void RetryIntervals_AreConsistentWithMaxAttempts()
    {
        Assert.Equal(JobProcessingLimits.MaxAttempts - 1, JobProcessingLimits.RetryIntervals.Length);
        Assert.All(
            JobProcessingLimits.RetryIntervals,
            interval => Assert.Equal(TimeSpan.FromSeconds(2), interval));
    }
}
