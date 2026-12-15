using Contracts;
using MediaWorkerService.MediaProcessing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CloudMediaVortex.Tests;

public class FfmpegMediaProcessorTests
{
    private static FfmpegMediaProcessor CreateProcessor() =>
        new(
            Options.Create(new FfmpegOptions { Enabled = false }),
            NullLogger<FfmpegMediaProcessor>.Instance);

    [Fact]
    public async Task ConvertAsync_SimulationMode_ReturnsStorageUrl()
    {
        var processor = CreateProcessor();
        var jobId = Guid.NewGuid();

        var result = await processor.ConvertAsync(
            new Command(jobId, "corr", "https://example.com/a.mp4", null, "webm"),
            CancellationToken.None);

        Assert.Equal($"https://storage.local/results/{jobId}.webm", result);
    }

    [Fact]
    public async Task ConvertAsync_SimulationMode_HonorsCancellation()
    {
        var processor = CreateProcessor();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            processor.ConvertAsync(
                new Command(Guid.NewGuid(), "corr", "https://example.com/a.mp4", null, "webm"),
                cts.Token));
    }

    private sealed record Command(
        Guid JobId,
        string CorrelationId,
        string SourceUrl,
        string? SourcePath,
        string TargetFormat) : ProcessMediaCommand;
}
