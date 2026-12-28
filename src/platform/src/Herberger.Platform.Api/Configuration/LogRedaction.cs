using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace Herberger.Platform.Api.Configuration;

/// <summary>Removes secrets and credentials from text before it is written to a log (research R9).</summary>
public sealed partial class SecretRedactor(IReadOnlyList<string> secretValues)
{
    public const string Mask = "***";

    public string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var secret in secretValues)
        {
            text = text.Replace(secret, Mask, StringComparison.Ordinal);
        }

        text = CredentialPattern().Replace(text, m => m.Groups["prefix"].Value + Mask);
        return TokenPathPattern().Replace(text, m => m.Groups["prefix"].Value + Mask);
    }

    [GeneratedRegex(@"(?<prefix>\b(?:hm_|hj_|Bearer\s+|Password=))[^\s;,""']+", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialPattern();

    [GeneratedRegex(@"(?<prefix>/(?:invitations|recovery)/)[^\s/;?,#""']+", RegexOptions.IgnoreCase)]
    private static partial Regex TokenPathPattern();
}

internal sealed class RedactTraceProcessor(SecretRedactor redactor) : BaseProcessor<Activity>
{
    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        data.DisplayName = redactor.Redact(data.DisplayName);
        foreach (var (key, value) in data.TagObjects.ToArray())
        {
            if (value is not string text)
            {
                continue;
            }

            data.SetTag(key, key == "url.query" ? null
                : redactor.Redact(key is "http.url" or "http.target" or "url.full" ? text.Split('?', 2)[0] : text));
        }
    }
}

internal sealed class RedactLogProcessor(SecretRedactor redactor) : BaseProcessor<LogRecord>
{
    public override void OnEnd(LogRecord data)
    {
        ArgumentNullException.ThrowIfNull(data);
        data.Body = data.Body is { } body ? redactor.Redact(body) : null;
        data.FormattedMessage = data.FormattedMessage is { } message ? redactor.Redact(message) : null;
        data.Attributes = data.Attributes?.Select(pair =>
            new KeyValuePair<string, object?>(pair.Key, pair.Value is string text ? redactor.Redact(text) : pair.Value)).ToArray();
        if (data.Exception is { } exception)
        {
            data.Exception = new InvalidOperationException(redactor.Redact(exception.ToString()));
        }
    }
}

/// <summary>A console formatter that writes the simple format with secrets and credentials redacted.</summary>
public sealed class RedactingConsoleFormatter(IOptionsMonitor<SimpleConsoleFormatterOptions> options, SecretRedactor redactor)
    : ConsoleFormatter(Name)
{
    public new const string Name = "redacted";

    public override void Write<TState>(in LogEntry<TState> logEntry, Microsoft.Extensions.Logging.IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        ArgumentNullException.ThrowIfNull(textWriter);
        var message = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception) ?? string.Empty;
        var line = $"{TimestampOf()}{LevelOf(logEntry.LogLevel)}: {logEntry.Category}[{logEntry.EventId.Id}] {message}";
        if (logEntry.Exception is not null)
        {
            line += Environment.NewLine + logEntry.Exception;
        }

        textWriter.WriteLine(redactor.Redact(line));
    }

    private string TimestampOf() =>
        options.CurrentValue.TimestampFormat is { } format ? DateTimeOffset.UtcNow.ToString(format, System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    private static string LevelOf(Microsoft.Extensions.Logging.LogLevel level) => level switch
    {
        Microsoft.Extensions.Logging.LogLevel.Trace => "trce",
        Microsoft.Extensions.Logging.LogLevel.Debug => "dbug",
        Microsoft.Extensions.Logging.LogLevel.Information => "info",
        Microsoft.Extensions.Logging.LogLevel.Warning => "warn",
        Microsoft.Extensions.Logging.LogLevel.Error => "fail",
        Microsoft.Extensions.Logging.LogLevel.Critical => "crit",
        _ => "none",
    };
}
