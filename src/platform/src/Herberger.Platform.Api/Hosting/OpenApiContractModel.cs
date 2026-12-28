namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// The documentation an interface declares for its generated OpenAPI document (research R4). Everything the code
/// defines (paths, methods, parameters, bodies, success statuses and schema shapes) is still generated from the
/// endpoints; this adds only what the code cannot express, and <see cref="OpenApiContractTransformer"/> fails when
/// the two disagree, so drift stays visible to the contract tests (FR-041).
/// </summary>
internal sealed record DocumentContract
{
    /// <summary>Operations keyed by <c>"METHOD /path"</c>, relative to the versioned server.</summary>
    public Dictionary<string, OperationContract> Operations { get; } = new(StringComparer.Ordinal);

    /// <summary>Component schemas keyed by their contract name.</summary>
    public Dictionary<string, SchemaContract> Schemas { get; } = new(StringComparer.Ordinal);

    /// <summary>Convention parameters (<see cref="OpenApiConventions"/>) published in <c>components.parameters</c>.</summary>
    public IReadOnlyList<string> Parameters { get; init; } = [];

    /// <summary>Convention responses published in <c>components.responses</c>.</summary>
    public IReadOnlyList<string> Responses { get; init; } = [];

    /// <summary>Convention response headers published in <c>components.headers</c>.</summary>
    public IReadOnlyList<string> Headers { get; init; } = [];

    /// <summary>Convention schemas (for example <c>Problem</c>) published in <c>components.schemas</c>.</summary>
    public IReadOnlyList<string> SharedSchemas { get; init; } = [];

    /// <summary>Shared schemas of code types that no operation of this interface uses.</summary>
    public IReadOnlyList<Type> SharedTypes { get; init; } = [];

    /// <summary>Description overrides for convention responses in this interface.</summary>
    public Dictionary<string, string> ResponseDescriptions { get; } = new(StringComparer.Ordinal);
}

internal sealed record OperationContract(string OperationId, string? Summary = null)
{
    /// <summary>Parameters declared once for the path item.</summary>
    public IReadOnlyList<ParameterContract> PathParameters { get; init; } = [];

    public IReadOnlyList<ParameterContract> Parameters { get; init; } = [];

    /// <summary>Documented responses by status; 2xx responses must match the code.</summary>
    public Dictionary<int, ResponseContract> Responses { get; } = [];

    /// <summary>Problem statuses, each published as its convention response (contracts/http-conventions.md Errors).</summary>
    public IReadOnlyList<int> Problems { get; init; } = [];

    /// <summary>A raw (non-JSON) request body that the code reads from the request stream.</summary>
    public RawBodyContract? RawBody { get; init; }
}

internal enum ParameterSource
{
    /// <summary>A reference to a convention parameter; the code's parameter of the same name is replaced by it.</summary>
    Reference,

    /// <summary>The parameter the code binds, documented in place.</summary>
    Code,

    /// <summary>A request header the endpoint reads from the request itself.</summary>
    Header,
}

internal sealed record ParameterContract(ParameterSource Source, string Name)
{
    public string? Description { get; init; }

    public IReadOnlyList<string>? Enum { get; init; }

    public long? Minimum { get; init; }

    public long? Maximum { get; init; }

    public static ParameterContract Ref(string component) => new(ParameterSource.Reference, component);

    public static ParameterContract Code(string name) => new(ParameterSource.Code, name);

    public static ParameterContract Header(string name) => new(ParameterSource.Header, name);
}

internal enum ResponseSource
{
    /// <summary>The code's response with its content, described.</summary>
    Code,

    /// <summary>A response described without content (for example HEAD or 304).</summary>
    Bare,

    /// <summary>A convention response.</summary>
    Reference,

    /// <summary>The code's response with documented content (for example a stream of any type).</summary>
    Content,
}

internal sealed record ResponseContract(ResponseSource Source, string Value)
{
    /// <summary>Response headers: a convention header name, or <c>null</c> for a plain string header.</summary>
    public Dictionary<string, string?> Headers { get; } = new(StringComparer.Ordinal);

    public string? MediaType { get; init; }

    public string? SchemaReference { get; init; }

    public static ResponseContract Code(string description) => new(ResponseSource.Code, description);

    public static ResponseContract Bare(string description) => new(ResponseSource.Bare, description);

    public static ResponseContract Ref(string component) => new(ResponseSource.Reference, component);

    public static ResponseContract Stream(string description, string mediaType, string schema) =>
        new(ResponseSource.Content, description) { MediaType = mediaType, SchemaReference = schema };
}

/// <summary>A raw request body: inline binary, or a reference to a shared binary schema.</summary>
internal sealed record RawBodyContract(string MediaType, string? SchemaReference = null);

internal sealed record SchemaContract
{
    public string? Description { get; init; }

    /// <summary>Non-nullable properties that callers may omit (they aren't listed as required).</summary>
    public IReadOnlyList<string> Optional { get; init; } = [];

    /// <summary>Reject properties that aren't listed (<c>additionalProperties: false</c>).</summary>
    public bool Closed { get; init; }

    /// <summary>A page published as <c>allOf: [PageInfo, { items }]</c> instead of the inline page shape.</summary>
    public bool ComposedPage { get; init; }

    public Dictionary<string, PropertyContract> Properties { get; } = new(StringComparer.Ordinal);
}

internal sealed record PropertyContract
{
    public string? Description { get; init; }

    /// <summary>The contract never sends or accepts null, although the code type is nullable.</summary>
    public bool NotNull { get; init; }

    public IReadOnlyList<string?>? Enum { get; init; }

    public string? Const { get; init; }

    public string? Pattern { get; init; }

    public string? Format { get; init; }

    public int? MinLength { get; init; }

    public int? MaxLength { get; init; }

    public long? Minimum { get; init; }

    public long? Maximum { get; init; }

    public bool? Default { get; init; }
}
