using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

internal static class DiagnosticLogs
{
    public static DiagnosticExporter<LogRecord> Create() =>
        new(record => $"{record.CategoryName} {record.Body} {record.FormattedMessage} {record.Exception} " +
            string.Join(" ", record.Attributes ?? []));

    public static void Capture(IServiceCollection services, DiagnosticExporter<LogRecord> logs) =>
        services.AddLogging(logging => logging.AddOpenTelemetry(options =>
            options.AddProcessor(new SimpleLogRecordExportProcessor(logs))));
}

internal sealed class DiagnosticExporter<T>(Func<T, string> format) : BaseExporter<T>
    where T : class
{
    public ConcurrentQueue<string> Entries { get; } = new();

    public override ExportResult Export(in Batch<T> batch)
    {
        foreach (var item in batch)
        {
            Entries.Enqueue(format(item));
        }

        return ExportResult.Success;
    }
}
