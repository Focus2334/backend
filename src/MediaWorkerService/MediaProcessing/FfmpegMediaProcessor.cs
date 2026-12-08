using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Contracts;
using Microsoft.Extensions.Options;

namespace MediaWorkerService.MediaProcessing;

/// <summary>
/// Реальная обработка через ffmpeg CLI (ТЗ п.3 Сервис 3).
/// ffmpeg умеет читать входной поток по HTTP(S) напрямую, поэтому ручное скачивание не требуется.
/// Результат записывается в OutputDirectory атомарно (через временный файл .tmp);
/// ResultUrl — file:// URI готового файла.
/// В stderr ffmpeg пишет диагностический вывод, в stdout (при -progress pipe:1) — прогресс.
/// </summary>
public partial class FfmpegMediaProcessor(
    IOptions<FfmpegOptions> options,
    ILogger<FfmpegMediaProcessor> logger) : IMediaProcessor
{
    // Защита от path traversal: TargetFormat приходит из внешнего запроса
    // и используется для формирования имени выходного файла.
    [GeneratedRegex("^[A-Za-z0-9]{2,5}$")]
    private static partial Regex FormatNameRegex();

    public async Task<string> ConvertAsync(ProcessMediaCommand command, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return await SimulateWorkAsync(command, ct);
        }

        return await ConvertWithFfmpegAsync(command, ct);
    }

    private async Task<string> ConvertWithFfmpegAsync(ProcessMediaCommand command, CancellationToken ct)
    {
        var opts = options.Value;

        var format = command.TargetFormat.Trim();
        if (!FormatNameRegex().IsMatch(format))
        {
            throw new InvalidOperationException($"Unsupported target format '{command.TargetFormat}'.");
        }

        // Источник — либо URL (ffmpeg читает по HTTP), либо путь к загруженному файлу.
        var input = string.IsNullOrWhiteSpace(command.SourcePath) ? command.SourceUrl : command.SourcePath;

        var outputDirectory = Path.GetFullPath(opts.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var extension = format.ToLowerInvariant();
        var finalPath = Path.Combine(outputDirectory, $"{command.JobId:N}.{extension}");
        // Атомарность перезапусков: сначала пишем во временный файл, потом переименовываем.
        // Расширение формата обязано оставаться в конце имени: ffmpeg определяет
        // контейнер по расширению и путь "...webm.tmp" распознать не может.
        var tempPath = Path.Combine(outputDirectory, $"{command.JobId:N}.tmp.{extension}");

        var timeout = TimeSpan.FromMinutes(opts.TimeoutMinutes);

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = opts.BinaryPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        // ArgumentList — без shell-интерполяции, исключает инъекции через SourceUrl.
        process.StartInfo.ArgumentList.Add("-hide_banner");
        process.StartInfo.ArgumentList.Add("-y");
        process.StartInfo.ArgumentList.Add("-nostdin");
        process.StartInfo.ArgumentList.Add("-i");
        process.StartInfo.ArgumentList.Add(input);
        process.StartInfo.ArgumentList.Add("-progress");
        process.StartInfo.ArgumentList.Add("pipe:1");
        process.StartInfo.ArgumentList.Add("-nostats");
        process.StartInfo.ArgumentList.Add(tempPath);

        logger.LogInformation(
            "Job {JobId}: starting ffmpeg ({BinaryPath}) -> {OutputPath}",
            command.JobId, opts.BinaryPath, finalPath);

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start '{opts.BinaryPath}'.");
        }

        // Небольшой «хвост» stderr для диагноза ошибки в исключении.
        var stderrTail = new StringBuilder();

        var stderrTask = ConsumeStreamAsync(
            process.StandardError,
            line =>
            {
                logger.LogDebug("Job {JobId}: ffmpeg: {Line}", command.JobId, line);
                lock (stderrTail)
                {
                    stderrTail.AppendLine(line);
                    if (stderrTail.Length > 4000)
                    {
                        stderrTail.Remove(0, stderrTail.Length - 4000);
                    }
                }
            },
            CancellationToken.None);

        var stdoutTask = ConsumeStreamAsync(
            process.StandardOutput,
            line => OnProgressLine(command.JobId, line),
            CancellationToken.None);

        // Совмещаем внешний CancellationToken (шатдаун) с таймаутом обработки.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Сработал таймаут обработки — это бизнес-ошибка, а не шатдаун.
            TryKill(process);
            throw new InvalidOperationException(
                $"ffmpeg timed out after {timeout.TotalMinutes:0} minutes (job {command.JobId}).");
        }
        catch (OperationCanceledException)
        {
            // Шатдаун: убиваем процесс, задача останется в Processing до Cron-восстановления.
            TryKill(process);
            throw;
        }

        await Task.WhenAll(stderrTask, stdoutTask);

        try
        {
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"ffmpeg exited with code {process.ExitCode} (job {command.JobId}): {Tail(stderrTail, 1000)}");
            }

            if (!File.Exists(tempPath))
            {
                throw new InvalidOperationException(
                    $"ffmpeg reported success but output file is missing (job {command.JobId}).");
            }

            File.Move(tempPath, finalPath, overwrite: true);

            var resultUrl = new Uri(finalPath).AbsoluteUri;
            logger.LogInformation(
                "Job {JobId}: ffmpeg finished, output at {OutputPath}",
                command.JobId, finalPath);
            return resultUrl;
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private void OnProgressLine(Guid jobId, string line)
    {
        // Строки вида "out_time_us=123456" из -progress pipe:1.
        var separator = line.IndexOf('=');
        if (separator <= 0)
        {
            return;
        }

        var key = line[..separator];
        var value = line[(separator + 1)..];

        if (key == "out_time_us" && long.TryParse(value, out var microseconds))
        {
            logger.LogInformation(
                "Job {JobId}: ffmpeg progress {Position}",
                jobId, TimeSpan.FromMicroseconds(microseconds));
        }
    }

    private static async Task ConsumeStreamAsync(StreamReader reader, Action<string> onLine, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                onLine(line);
            }
        }
    }

    private static string Tail(StringBuilder builder, int maxLength)
    {
        lock (builder)
        {
            var text = builder.ToString().TrimEnd();
            return text.Length <= maxLength ? text : "…" + text[^maxLength..];
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best effort: процесс мог завершиться между проверкой и Kill.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort очистка временного файла.
        }
    }

    /// <summary>
    /// Имитация ресурсоемкой работы (fallback, когда Ffmpeg:Enabled = false):
    /// пошаговый Task.Delay с логированием, как до появления реального ffmpeg.
    /// </summary>
    private static async Task<string> SimulateWorkAsync(ProcessMediaCommand command, CancellationToken ct)
    {
        const int steps = 5;
        var stepDelay = TimeSpan.FromSeconds(5) / steps;

        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(stepDelay, ct);
        }

        return $"https://storage.local/results/{command.JobId}.{command.TargetFormat}";
    }
}
