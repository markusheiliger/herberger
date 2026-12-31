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
        text = TokenPath().Replace(text, m => m.Groups["prefix"].Value + Mask);
        return PresignedQuery().Replace(text, "?" + Mask);
    }

    internal static bool IsCredentialField(string key) =>
        key.Contains("authorization", StringComparison.OrdinalIgnoreCase)
        || key.Contains("cookie", StringComparison.OrdinalIgnoreCase)
        || key.Contains("password", StringComparison.OrdinalIgnoreCase)
        || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || key.Contains("token", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"(?<prefix>\b(?:hm_|hj_|Bearer\s+|password=))[^\s;,""']+", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialPattern();

    [GeneratedRegex(@"(?<prefix>/(?:invitations|recovery)/)(?!\{token\})[^/?#\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex TokenPath();

    [GeneratedRegex(@"\?(?=[^\s""']*\bX-Amz-)[^\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex PresignedQuery();
}

internal sealed class RedactingLogProcessor(SecretRedactor redactor) : BaseProcessor<LogRecord>
{
    public override void OnEnd(LogRecord data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.FormattedMessage is { } formatted)
        {
            data.FormattedMessage = redactor.Redact(formatted);
        }

        if (data.Body is { } body)
        {
            data.Body = redactor.Redact(body);
        }

        if (data.Attributes is { } attributes)
        {
            data.Attributes = attributes.Select(pair => KeyValuePair.Create(pair.Key,
                SecretRedactor.IsCredentialField(pair.Key) ? SecretRedactor.Mask
                : pair.Value is string value ? redactor.Redact(value) : pair.Value)).ToArray();
        }

        if (data.Exception is { } exception)
        {
            data.Exception = new InvalidOperationException(redactor.Redact(exception.GetType().Name + ": " + exception.Message));
        }
    }
}

internal sealed class RedactingTraceProcessor(SecretRedactor redactor) : BaseProcessor<Activity>
{
    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        data.DisplayName = redactor.Redact(data.DisplayName);
        foreach (var pair in data.TagObjects.ToArray())
        {
            if (SecretRedactor.IsCredentialField(pair.Key))
            {
                data.SetTag(pair.Key, SecretRedactor.Mask);
            }
            else if (pair.Value is string value)
            {
                data.SetTag(pair.Key, redactor.Redact(value));
            }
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
