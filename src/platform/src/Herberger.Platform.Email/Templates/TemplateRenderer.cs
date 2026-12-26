using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using Fluid;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Email;

namespace Herberger.Platform.Email.Templates;

/// <summary>A rendered email.</summary>
public sealed record RenderedEmail(string Subject, string HtmlBody, string TextBody);

/// <summary>
/// Renders the embedded Fluid _templates. Values are HTML-encoded in the HTML body and never contain
/// user-supplied HTML, so no sanitizer is needed (research R11).
/// </summary>
public sealed class TemplateRenderer
{
    private static readonly FluidParser _parser = new();
    private readonly ConcurrentDictionary<string, IFluidTemplate> _templates = new();

    public RenderedEmail Render(EmailTemplate template, IReadOnlyDictionary<string, string?> model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var name = EnumText.ToText(template);
        return new RenderedEmail(
            Render($"{name}.subject", model, NullEncoder.Default).Trim(),
            Render($"{name}.html", model, HtmlEncoder.Default),
            Render($"{name}.txt", model, NullEncoder.Default));
    }

    private string Render(string name, IReadOnlyDictionary<string, string?> model, TextEncoder encoder)
    {
        var template = _templates.GetOrAdd(name, Load);
        var context = new TemplateContext();
        foreach (var (key, value) in model)
        {
            context.SetValue(key, value ?? string.Empty);
        }

        return template.Render(context, encoder);
    }

    private static IFluidTemplate Load(string name)
    {
        var resource = $"{typeof(TemplateRenderer).Namespace}.{name}.liquid";
        using var stream = typeof(TemplateRenderer).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The email template '{resource}' was not found.");
        using var reader = new StreamReader(stream);
        return _parser.TryParse(reader.ReadToEnd(), out var template, out var error)
            ? template
            : throw new InvalidOperationException($"The email template '{name}' is invalid: {error}");
    }
}
