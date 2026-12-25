using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace Herberger.Platform.Api.Configuration;

internal sealed class TelemetryLogRedaction(SecretRedactor redactor) : BaseProcessor<LogRecord>
{
    public override void OnEnd(LogRecord record)
    {
        record.Body = record.Body is { } body ? redactor.Redact(body) : null;
        record.FormattedMessage = record.FormattedMessage is { } message ? redactor.Redact(message) : null;
        if (record.Attributes is { } attributes)
        {
            record.Attributes = attributes.Select(pair => new KeyValuePair<string, object?>(
                redactor.Redact(pair.Key),
                pair.Value switch
                {
                    null or bool or int or long or float or double => pair.Value,
                    _ => redactor.Redact(pair.Value.ToString() ?? string.Empty),
                })).ToArray();
        }

        if (record.Exception is { } exception)
        {
            var diagnostic = exception.ToString();
            var sanitized = redactor.Redact(diagnostic);
            if (!string.Equals(diagnostic, sanitized, StringComparison.Ordinal))
            {
                record.Exception = null;
                record.FormattedMessage += Environment.NewLine + sanitized;
                record.Body = record.FormattedMessage;
            }
        }
    }
}

internal sealed class TelemetryTraceRedaction(SecretRedactor redactor) : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        foreach (var (key, value) in activity.TagObjects.ToArray())
        {
            if (value is string text)
            {
                activity.SetTag(key, redactor.Redact(text));
            }
        }

        activity.DisplayName = redactor.Redact(activity.DisplayName);
        if (activity.StatusDescription is { } description)
        {
            activity.SetStatus(activity.Status, redactor.Redact(description));
        }
    }
}
