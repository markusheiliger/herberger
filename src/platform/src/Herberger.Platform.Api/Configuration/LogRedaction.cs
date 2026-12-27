using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Configuration;

/// <summary>Removes secrets and credentials from text before it is written to a log (research R9).</summary>
public sealed partial class SecretRedactor(IReadOnlyList<string> secretValues)
{
    public const string Mask = "***";

    public string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = AccountLinkPattern().Replace(text, "${path}" + Mask);
        text = UrlCredentialsPattern().Replace(text, m =>
            m.Groups["scheme"].Value +
            (m.Groups["userinfo"].Success ? Mask + "@" : string.Empty) +
            m.Groups["location"].Value +
            (m.Groups["delimiter"].Success ? m.Groups["delimiter"].Value + Mask : string.Empty));
        foreach (var secret in secretValues)
        {
            text = text.Replace(secret, Mask, StringComparison.Ordinal);
        }

        return CredentialPattern().Replace(text, m => m.Groups["prefix"].Value + Mask);
    }

    [GeneratedRegex(@"(?<prefix>\b(?:hm_|hj_|Bearer\s+|Password=))(?:""[^""]*""|'[^']*'|[^\s;,""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialPattern();

    [GeneratedRegex(@"(?<path>/(?:api/management/v1/auth/)?(?:invitations|recovery)/)(?:[a-z0-9_-]|%[0-9a-f]{2})+", RegexOptions.IgnoreCase)]
    private static partial Regex AccountLinkPattern();

    [GeneratedRegex(@"(?<scheme>https?://)(?:(?<userinfo>[^\s/?#@""'<>]+)@)?(?<location>[^\s?#""'<>]+)(?:(?<delimiter>[?#])[^\s""'<>]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex UrlCredentialsPattern();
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
