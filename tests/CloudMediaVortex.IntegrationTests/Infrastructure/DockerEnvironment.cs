using System.Net.Sockets;

namespace CloudMediaVortex.IntegrationTests.Infrastructure;

/// <summary>
/// Определяет доступность Docker (нужен Testcontainers). Если Docker недоступен,
/// интеграционные тесты помечаются как пропущенные, чтобы локальный прогон оставался зелёным.
/// Проверка синхронная (выполняется на этапе discovery) и не требует клиента Docker.
/// </summary>
internal static class DockerEnvironment
{
    public static bool IsAvailable { get; } = Detect();

    private static bool Detect()
    {
        try
        {
            var host = Environment.GetEnvironmentVariable("DOCKER_HOST");
            if (!string.IsNullOrWhiteSpace(host))
            {
                return DetectFromHost(host);
            }

            if (OperatingSystem.IsWindows())
            {
                return HasDockerPipe();
            }

            return File.Exists("/var/run/docker.sock");
        }
        catch
        {
            return false;
        }
    }

    private static bool DetectFromHost(string host)
    {
        if (host.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(host);
            using var client = new TcpClient();
            client.Connect(uri.Host, uri.Port);
            return true;
        }

        if (host.StartsWith("unix://", StringComparison.OrdinalIgnoreCase))
        {
            return File.Exists(host["unix://".Length..]);
        }

        if (host.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase))
        {
            return HasDockerPipe();
        }

        return false;
    }

    private static bool HasDockerPipe() =>
        Directory.GetFiles(@"\\.\pipe\")
            .Any(pipe => pipe.Contains("docker", StringComparison.OrdinalIgnoreCase));
}
