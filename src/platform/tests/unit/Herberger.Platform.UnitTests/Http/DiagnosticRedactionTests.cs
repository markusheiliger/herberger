using System.Diagnostics;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Processing.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Herberger.Platform.UnitTests.Http;

public sealed class DiagnosticRedactionTests
{
    private const string Secret = "synthetic-config-secret";
    private const string Signature = "synthetic-s3-signature";
    private const string Credential = "synthetic-staff-token";
    private const string Diagnostic = $"Cannot read http://rustfs/media?X-Amz-Signature={Signature} (hj_{Credential}) with {Secret}";

    [Fact]
    public void Console_redacts_diagnostics_and_exceptions()
    {
        using var services = new ServiceCollection().AddOptions().BuildServiceProvider();
        var options = services.GetRequiredService<IOptionsMonitor<SimpleConsoleFormatterOptions>>();
        var formatter = new RedactingConsoleFormatter(options, new SecretRedactor([Secret]));
        var entry = new LogEntry<string>(LogLevel.Error, "Test", default, Diagnostic,
            new InvalidOperationException(Diagnostic), static (message, _) => message);
        using var writer = new StringWriter();

        formatter.Write(in entry, null, writer);

        AssertSafe(writer.ToString());
        Assert.Contains("http://rustfs/media?***", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Telemetry_redacts_the_log_record_before_export()
    {
        var capture = new LogCapture();
        using var factory = LoggerFactory.Create(builder => builder.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = true;
            options.AddProcessor(new TelemetryLogRedaction(new SecretRedactor([Secret])));
            options.AddProcessor(capture);
        }));
        factory.CreateLogger("Test").LogError(new InvalidOperationException(Diagnostic), "Media failed: {Diagnostic}", Diagnostic);

        AssertSafe(Assert.IsType<string>(capture.Body));
        AssertSafe(Assert.IsType<string>(capture.Formatted));
        AssertSafe(Assert.IsType<string>(capture.Diagnostic));
        Assert.Null(capture.Exception);
    }

    [Theory]
    [InlineData("GET", "/invitations/{token}", 200)]
    [InlineData("GET", "/recovery/{token}", 200)]
    [InlineData("POST", "/api/management/v1/auth/invitations/{token}/activate", 204)]
    [InlineData("POST", "/api/management/v1/auth/recovery/{token}", 204)]
    public void Request_diagnostics_mask_account_links(string method, string route, int status)
    {
        const string token = "Synthetic_Account-Token";
        var path = route.Replace("{token}", token, StringComparison.Ordinal);
        var url = $"https://platform.test{path}?key={Signature}";
        var safePath = route.Replace("{token}", SecretRedactor.Mask, StringComparison.Ordinal);
        var safeUrl = $"https://platform.test{safePath}?***";
        var redactor = new SecretRedactor([]);

        using var services = new ServiceCollection().AddOptions().BuildServiceProvider();
        var formatter = new RedactingConsoleFormatter(
            services.GetRequiredService<IOptionsMonitor<SimpleConsoleFormatterOptions>>(), redactor);
        var message = FormattableString.Invariant($"{method} {url} {status}");
        var entry = new LogEntry<string>(LogLevel.Information, "Microsoft.AspNetCore.Hosting.Diagnostics",
            default, message, null, static (text, _) => text);
        using var writer = new StringWriter();
        formatter.Write(in entry, null, writer);
        Assert.Contains(FormattableString.Invariant($"{method} {safeUrl} {status}"), writer.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(token, writer.ToString(), StringComparison.Ordinal);

        var logs = new LogCapture();
        using var factory = LoggerFactory.Create(builder => builder.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = true;
            options.AddProcessor(new TelemetryLogRedaction(redactor));
            options.AddProcessor(logs);
        }));
        factory.CreateLogger("Microsoft.AspNetCore.Hosting.Diagnostics")
            .LogInformation("{Method} {Diagnostic} {Status}", method, url, status);
        Assert.Equal(FormattableString.Invariant($"{method} {safeUrl} {status}"), logs.Formatted);
        Assert.Equal(safeUrl, logs.Diagnostic);
        factory.CreateLogger("Microsoft.AspNetCore.Hosting.Diagnostics").LogInformation("{Diagnostic}", path);
        Assert.Equal(safePath, logs.Diagnostic);

        using var source = new ActivitySource(nameof(DiagnosticRedactionTests));
        var traces = new TraceCapture();
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(source.Name)
            .AddProcessor(new TelemetryTraceRedaction(redactor)).AddProcessor(traces).Build();
        using (var span = Assert.IsType<Activity>(source.StartActivity($"{method} {path}", ActivityKind.Server)))
        {
            span.SetTag("url.path", path);
            span.SetTag("url.full", url);
            span.SetTag("http.route", route);
            span.SetTag("http.request.method", method);
            span.SetTag("http.response.status_code", status);
        }

        Assert.Equal($"{method} {safePath}", traces.Name);
        Assert.Equal(safePath, traces.Tags["url.path"]);
        Assert.Equal(safeUrl, traces.Tags["url.full"]);
        Assert.Equal(route, traces.Tags["http.route"]);
        Assert.Equal(method, traces.Tags["http.request.method"]);
        Assert.Equal(status, traces.Tags["http.response.status_code"]);
    }

    [Fact]
    public async Task Ffmpeg_failure_does_not_log_process_stderr()
    {
        var capture = new LogCapture();
        using var factory = LoggerFactory.Create(builder => builder.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = true;
            options.AddProcessor(capture);
        }));
        using var supervisor = new FfmpegSupervisor(Options.Create(new MediaLimits()), factory.CreateLogger<FfmpegSupervisor>());
        var outcome = await supervisor.RunAsync("sh", ["-c", "printf '%s\\n' \"$1\" >&2; exit 1", "test", Diagnostic],
            TestContext.Current.CancellationToken);

        Assert.Contains(Diagnostic, outcome.StandardError, StringComparison.Ordinal);
        var message = Assert.IsType<string>(capture.Formatted);
        Assert.Contains("exited with 1", message, StringComparison.Ordinal);
        AssertSafe(message);
    }

    [Fact]
    public async Task Ffmpeg_supervisor_drains_both_pipes_without_retaining_the_overflow()
    {
        using var supervisor = new FfmpegSupervisor(Options.Create(new MediaLimits { ProcessTimeoutSeconds = 10 }),
            NullLogger<FfmpegSupervisor>.Instance);
        var outcome = await supervisor.RunAsync("sh",
            ["-c", "head -c 1048576 /dev/zero >&2 & head -c 1048576 /dev/zero; wait"],
            TestContext.Current.CancellationToken);

        Assert.True(outcome.Succeeded);
        Assert.True(outcome.StandardOutputTruncated);
        Assert.True(outcome.StandardErrorTruncated);
        Assert.Equal(FfmpegSupervisor.MaxCapturedOutputLength, outcome.StandardOutput.Length);
        Assert.Equal(FfmpegSupervisor.MaxCapturedErrorLength, outcome.StandardError.Length);
    }

    private static void AssertSafe(string text)
    {
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Signature, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Credential, text, StringComparison.Ordinal);
    }

    private sealed class LogCapture : BaseProcessor<LogRecord>
    {
        public string? Body { get; private set; }
        public string? Formatted { get; private set; }
        public object? Diagnostic { get; private set; }
        public Exception? Exception { get; private set; }

        public override void OnEnd(LogRecord record)
        {
            Body = record.Body;
            Formatted = record.FormattedMessage;
            Diagnostic = record.Attributes?.FirstOrDefault(pair => pair.Key == "Diagnostic").Value;
            Exception = record.Exception;
        }

        private sealed class TraceCapture : BaseProcessor<Activity>
        {
            public string? Name { get; private set; }
            public Dictionary<string, object?> Tags { get; private set; } = [];

            public override void OnEnd(Activity activity)
            {
                Name = activity.DisplayName;
                Tags = activity.TagObjects.ToDictionary(StringComparer.Ordinal);
            }
        }
    }
}
