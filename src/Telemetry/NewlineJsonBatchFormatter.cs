using Serilog.Sinks.Http;

namespace CloudMediaVortex.Telemetry;

/// <summary>
/// Batch-форматтер Serilog.Sinks.Http: пишет события построчно (по одному JSON на строку),
/// чтобы Logstash разбирал поток через codec json_lines (в отличие от формата-массива по умолчанию).
/// </summary>
public sealed class NewlineJsonBatchFormatter : IBatchFormatter
{
    public void Format(IEnumerable<string> logEvents, TextWriter output)
    {
        foreach (var logEvent in logEvents)
        {
            output.WriteLine(logEvent);
        }
    }
}
