using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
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
            data.Attributes = attributes.Select(pair => KeyValuePair.Create<string, object?>(pair.Key,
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

/// <summary>Writes one JSON log object per line with secrets and credentials redacted.</summary>
public sealed class RedactingConsoleFormatter(SecretRedactor redactor)
    : ConsoleFormatter(Name)
{
    public new const string Name = "redacted";

    public override void Write<TState>(in LogEntry<TState> logEntry, Microsoft.Extensions.Logging.IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        ArgumentNullException.ThrowIfNull(textWriter);
        var message = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception) ?? string.Empty;
        textWriter.WriteLine(JsonSerializer.Serialize(new
        {
            timestamp = DateTimeOffset.UtcNow,
            level = logEntry.LogLevel.ToString(),
            category = redactor.Redact(logEntry.Category),
            eventId = logEntry.EventId.Id,
            traceId = Activity.Current?.TraceId.ToString(),
            message = redactor.Redact(message),
            exception = logEntry.Exception is { } error ? redactor.Redact(error.ToString()) : null,
        }));
    }
}
