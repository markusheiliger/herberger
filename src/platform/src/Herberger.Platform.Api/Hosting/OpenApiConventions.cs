using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// The shared OpenAPI components of contracts/http-conventions.md: problem responses, paging and identifier
/// parameters, media streams and the problem document. Every interface publishes the ones it uses.
/// </summary>
internal static class OpenApiConventions
{
    private const string ProblemMediaType = "application/problem+json";

    private static readonly Dictionary<int, string> _problemResponses = new()
    {
        [400] = "ValidationFailed",
        [401] = "Unauthenticated",
        [403] = "Forbidden",
        [404] = "NotFound",
        [409] = "Conflict",
        [412] = "PreconditionFailed",
        [413] = "TooLarge",
        [415] = "UnsupportedMediaType",
        [416] = "RangeNotSatisfiable",
        [428] = "PreconditionRequired",
        [503] = "DependencyUnavailable",
    };

    private static readonly Dictionary<string, string> _problemDescriptions = new(StringComparer.Ordinal)
    {
        ["ValidationFailed"] = "validation-failed or unsupported-version",
        ["Unauthenticated"] = "unauthenticated: credentials are missing, invalid, revoked or expired",
        ["Forbidden"] = "forbidden: the caller is known but may not perform the action",
        ["NotFound"] = "not-found: the resource doesn't exist or the caller may not know it exists",
        ["Conflict"] = "conflict or last-administrator",
        ["TooLarge"] = "too-large: above the configured media limits",
        ["UnsupportedMediaType"] = "unsupported-media-type: send JSON with Content-Type application/json",
        ["PreconditionRequired"] = "precondition-required: If-Match is missing",
        ["PreconditionFailed"] = "precondition-failed: a conditional media read failed",
        ["RangeNotSatisfiable"] = "range-not-satisfiable: the requested range is outside the content",
        ["NotReady"] = "not-ready: initialization hasn't succeeded",
        ["DependencyUnavailable"] = "dependency-unavailable: the database or object store can't be reached; retry later",
    };

    public static string ProblemResponse(int status) =>
        _problemResponses.TryGetValue(status, out var name)
            ? name
            : throw new InvalidOperationException($"No problem response is documented for status {status}.");

    public static IOpenApiParameter Parameter(string name) => name switch
    {
        "TeamId" => Identifier("teamId"),
        "MatchId" => Identifier("matchId"),
        "UploadId" => Identifier("uploadId"),
        "VideoId" => Identifier("videoId"),
        "AnalysisId" => Identifier("analysisId"),
        "ArtifactId" => Identifier("artifactId"),
        "Id" => Identifier("id"),
        "Token" => new OpenApiParameter
        {
            Name = "token",
            In = ParameterLocation.Path,
            Required = true,
            Description = "The single-use token from the email link.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        },
        "Range" => new OpenApiParameter
        {
            Name = "Range",
            In = ParameterLocation.Header,
            Description = "A single byte range, for example `bytes=0-1048575`.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        },
        "Limit" => new OpenApiParameter
        {
            Name = "limit",
            In = ParameterLocation.Query,
            Description = "Page size; 50 by default and at most 100.",
            Schema = new OpenApiSchema
            {
                Type = JsonSchemaType.Integer,
                Minimum = "1",
                Maximum = "100",
                Default = JsonValue.Create(50),
            },
        },
        "Cursor" => new OpenApiParameter
        {
            Name = "cursor",
            In = ParameterLocation.Query,
            Description = "The opaque `nextCursor` from the previous page.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        },
        "IfMatch" => new OpenApiParameter
        {
            Name = "If-Match",
            In = ParameterLocation.Header,
            Required = true,
            Description = "The record's current ETag. Missing returns 428; stale returns 409.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        },
        "ArchiveIfMatch" => new OpenApiParameter
        {
            Name = "If-Match",
            In = ParameterLocation.Header,
            Description = "The current ETag is required only while the match is not archived.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        },
        "Antiforgery" => new OpenApiParameter
        {
            Name = Authentication.ManagementCookieSetup.AntiforgeryHeader,
            In = ParameterLocation.Header,
            Required = true,
            Description = "Copy the value of the XSRF-TOKEN cookie issued by a safe Management request.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        },
        _ => throw new InvalidOperationException($"No convention parameter is named {name}."),
    };

    public static IOpenApiResponse Response(string name, OpenApiDocument document, IReadOnlyDictionary<string, string> descriptions)
    {
        if (_problemDescriptions.TryGetValue(name, out var description))
        {
            var response = new OpenApiResponse
            {
                Description = descriptions.GetValueOrDefault(name, description),
                Content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal)
                {
                    [ProblemMediaType] = new OpenApiMediaType { Schema = new OpenApiSchemaReference("Problem", document) },
                },
            };
            if (name == "RangeNotSatisfiable")
            {
                response.Headers = new Dictionary<string, IOpenApiHeader>(StringComparer.Ordinal)
                {
                    ["Content-Range"] = new OpenApiHeader
                    {
                        Description = "The unsatisfied range (`bytes */length`), when supplied by storage.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                    },
                };
            }

            return response;
        }

        return name switch
        {
            "VideoStream" => Stream(
                "The prepared MP4, streamed from private storage. No object-store headers are exposed.",
                ("video/mp4", Binary())),
            "ArtifactStream" => Stream(
                "An artifact streamed from private storage; detection results as JSON, the overlay as MP4. No object-store headers are exposed.",
                ("application/json", new OpenApiSchema()),
                ("video/mp4", Binary())),
            _ => throw new InvalidOperationException($"No convention response is named {name}."),
        };
    }

    public static IOpenApiHeader Header(string name) => name switch
    {
        "ETag" => new OpenApiHeader
        {
            Description = "The record's version; send it as If-Match to change the record.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        },
        _ => throw new InvalidOperationException($"No convention header is named {name}."),
    };

    public static IOpenApiSchema Schema(string name) => name switch
    {
        "Problem" => new OpenApiSchema
        {
            Description = "An RFC 9457 problem document (contracts/http-conventions.md § Errors). It never contains stack traces, SQL, object-store keys or other members' data.",
            Type = JsonSchemaType.Object,
            Required = new HashSet<string>(["type", "title", "status"], StringComparer.Ordinal),
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
            {
                ["type"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String,
                    Format = "uri",
                    Description = "https://herberger.app/problems/<slug>",
                },
                ["title"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer },
                ["detail"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String | JsonSchemaType.Null,
                    Description = "What happened and what the caller can do next.",
                },
                ["traceId"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["errors"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Description = "For validation-failed, the messages for each field.",
                    AdditionalProperties = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        Items = new OpenApiSchema { Type = JsonSchemaType.String },
                    },
                },
                ["supportedVersions"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Array,
                    Description = "For unsupported-version, the versions the Platform supports.",
                    Items = new OpenApiSchema { Type = JsonSchemaType.String },
                },
            },
        },
        "PageInfo" => new OpenApiSchema
        {
            Description = "The cursor part of every collection response; each list adds its own `items`.",
            Type = JsonSchemaType.Object,
            Required = new HashSet<string>(["nextCursor"], StringComparer.Ordinal),
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
            {
                ["nextCursor"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String | JsonSchemaType.Null,
                    Description = "Opaque cursor for the next page, or null on the last page.",
                },
            },
        },
        "Binary" => Binary(),
        _ => throw new InvalidOperationException($"No convention schema is named {name}."),
    };

    public static OpenApiSchema Binary() => new() { Type = JsonSchemaType.String, Format = "binary" };

    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static OpenApiParameter Identifier(string name) => new()
    {
        Name = name,
        In = ParameterLocation.Path,
        Required = true,
        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
    };

    private static OpenApiResponse Stream(string description, params (string MediaType, IOpenApiSchema Schema)[] content) => new()
    {
        Description = description,
        Headers = new Dictionary<string, IOpenApiHeader>(StringComparer.Ordinal)
        {
            ["Accept-Ranges"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
            ["Content-Range"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
            ["ETag"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
        },
        Content = content.ToDictionary(
            item => item.MediaType,
            item => new OpenApiMediaType { Schema = item.Schema },
            StringComparer.Ordinal),
    };
}
