using System.Collections.Concurrent;
using OpenTelemetry;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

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
