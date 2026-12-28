using System.Text.Json.Nodes;
using Herberger.Platform.Api.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Applies an interface's <see cref="DocumentContract"/> to the document generated from its endpoints. It throws
/// when an operation, parameter, success response or schema property exists on one side only, so the generated
/// document can't silently diverge from the code or from the committed contract (FR-041).
/// </summary>
internal static class OpenApiContractTransformer
{
    /// <summary>Component names that differ from the code type's name.</summary>
    private static readonly Dictionary<Type, string> _schemaNames = new()
    {
        [typeof(Client.ClientTeamResponse)] = "Team",
        [typeof(Client.ClientNotificationSettingsRequest)] = "NotificationSettingsRequest",
        [typeof(Client.TokenResponse)] = "TokenResponse",
        [typeof(Uploads.UploadCreateRequest)] = "UploadSessionCreate",
        [typeof(Uploads.UploadCreatedResponse)] = "UploadSessionCreated",
        [typeof(Uploads.UploadProgressResponse)] = "UploadSessionProgress",
        [typeof(Staff.ArtifactUploadCreateRequest)] = "ArtifactUploadCreate",
        [typeof(Staff.OutcomeRequest)] = "OutcomeReport",
        [typeof(Staff.ProgressRequest)] = "ProgressReport",
        [typeof(Management.StaffManagerRequest)] = "StaffManagerRegistration",
    };

    /// <summary>The component name of a code type: <c>XResponse</c> is published as <c>X</c> and a page of X as <c>XPage</c>.</summary>
    public static string SchemaName(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(PageResponse<>))
        {
            return SchemaName(type.GetGenericArguments()[0]) + "Page";
        }

        if (_schemaNames.TryGetValue(type, out var name))
        {
            return name;
        }

        const string Suffix = "Response";
        return type.Name.EndsWith(Suffix, StringComparison.Ordinal) ? type.Name[..^Suffix.Length] : type.Name;
    }

    public static async Task ApplyAsync(
        OpenApiDocument document, DocumentContract contract, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(context);
        document.Components ??= new OpenApiComponents();
        var components = document.Components;
        components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        foreach (var type in contract.SharedTypes)
        {
            var name = SchemaName(type);
            if (!components.Schemas.ContainsKey(name))
            {
                var schema = await context.GetOrCreateSchemaAsync(type, null, cancellationToken).ConfigureAwait(false);
                if (!components.Schemas.ContainsKey(name))
                {
                    components.Schemas[name] = schema;
                }
            }
        }

        foreach (var (name, schema) in components.Schemas)
        {
            Normalize(schema);
            ApplySchema(name, schema, contract.Schemas.GetValueOrDefault(name), document);
        }

        foreach (var name in contract.Schemas.Keys.Where(name => !components.Schemas.ContainsKey(name)))
        {
            throw new InvalidOperationException($"The documented schema {name} isn't generated from any endpoint.");
        }

        foreach (var name in contract.SharedSchemas)
        {
            components.Schemas[name] = OpenApiConventions.Schema(name);
        }

        if (contract.Parameters.Count > 0)
        {
            components.Parameters = contract.Parameters.ToDictionary(name => name, OpenApiConventions.Parameter, StringComparer.Ordinal);
        }

        if (contract.Responses.Count > 0)
        {
            components.Responses = contract.Responses.ToDictionary(
                name => name, name => OpenApiConventions.Response(name, document, contract.ResponseDescriptions), StringComparer.Ordinal);
        }

        if (contract.Headers.Count > 0)
        {
            components.Headers = contract.Headers.ToDictionary(name => name, OpenApiConventions.Header, StringComparer.Ordinal);
        }

        var documented = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, item) in document.Paths)
        {
            if (item is not OpenApiPathItem pathItem || pathItem.Operations is null)
            {
                continue;
            }

            IList<IOpenApiParameter>? pathParameters = null;
            foreach (var (method, operation) in pathItem.Operations)
            {
                var key = $"{method.Method} {path}";
                if (!contract.Operations.TryGetValue(key, out var operationContract))
                {
                    throw new InvalidOperationException($"The operation {key} isn't documented in the {document.Info.Title}.");
                }

                documented.Add(key);
                var operationPathParameters = ApplyOperation(key, operation, operationContract, document);
                if (pathParameters is not null && !pathParameters.Select(Describe).SequenceEqual(operationPathParameters.Select(Describe)))
                {
                    throw new InvalidOperationException($"The operations of {path} document different path-level parameters.");
                }

                pathParameters = operationPathParameters;
            }

            pathItem.Parameters = pathParameters is { Count: > 0 } ? pathParameters : null;
        }

        foreach (var key in contract.Operations.Keys.Where(key => !documented.Contains(key)))
        {
            throw new InvalidOperationException($"The documented operation {key} isn't implemented.");
        }
    }

    private static List<IOpenApiParameter> ApplyOperation(
        string key, OpenApiOperation operation, OperationContract contract, OpenApiDocument document)
    {
        operation.OperationId = contract.OperationId;
        operation.Summary = contract.Summary;
        operation.Description = null;

        var generated = (operation.Parameters ?? []).ToList();
        var pathParameters = contract.PathParameters.Select(parameter => Resolve(key, parameter, generated, document)).ToList();
        var parameters = contract.Parameters.Select(parameter => Resolve(key, parameter, generated, document)).ToList();
        if (generated.Count > 0)
        {
            throw new InvalidOperationException(
                $"The parameters {string.Join(", ", generated.Select(parameter => parameter.Name))} of {key} aren't documented.");
        }

        operation.Parameters = parameters.Count > 0 ? parameters : null;

        if (contract.RawBody is { } raw)
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal)
                {
                    [raw.MediaType] = new OpenApiMediaType
                    {
                        Schema = raw.SchemaReference is null
                            ? OpenApiConventions.Binary()
                            : new OpenApiSchemaReference(raw.SchemaReference, document),
                    },
                },
            };
        }
        else if (operation.RequestBody is OpenApiRequestBody body)
        {
            body.Description = null;
            if (body.Content?.ContainsKey("application/json") == true)
            {
                // The wildcard keeps JSON routes selected so the Platform can issue its own 415 problem.
                body.Content.Remove("*/*");
            }

            foreach (var media in body.Content?.Values ?? [])
            {
                Normalize(media.Schema);
            }
        }

        var responses = new OpenApiResponses();
        var codeResponses = operation.Responses ?? [];
        foreach (var (status, response) in contract.Responses)
        {
            var code = status.ToString(System.Globalization.CultureInfo.InvariantCulture);
            codeResponses.Remove(code, out var generatedResponse);
            if (generatedResponse is null && status is >= 200 and < 300)
            {
                throw new InvalidOperationException($"{key} documents a {code} response that the code doesn't produce.");
            }

            responses[code] = response.Source switch
            {
                ResponseSource.Reference => new OpenApiResponseReference(response.Value, document),
                ResponseSource.Bare => new OpenApiResponse { Description = response.Value },
                ResponseSource.Content => new OpenApiResponse
                {
                    Description = response.Value,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal)
                    {
                        [response.MediaType!] = new OpenApiMediaType { Schema = new OpenApiSchemaReference(response.SchemaReference!, document) },
                    },
                },
                _ => Described(generatedResponse ?? new OpenApiResponse(), response, document),
            };
        }

        if (codeResponses.Count > 0)
        {
            throw new InvalidOperationException($"The {string.Join(", ", codeResponses.Keys)} responses of {key} aren't documented.");
        }

        foreach (var status in contract.Problems)
        {
            responses[status.ToString(System.Globalization.CultureInfo.InvariantCulture)] =
                new OpenApiResponseReference(OpenApiConventions.ProblemResponse(status), document);
        }

        operation.Responses = responses;
        return pathParameters;
    }

    private static OpenApiResponse Described(IOpenApiResponse generated, ResponseContract contract, OpenApiDocument document)
    {
        var response = generated as OpenApiResponse ?? new OpenApiResponse();
        response.Description = contract.Value;
        foreach (var media in response.Content?.Values ?? [])
        {
            Normalize(media.Schema);
        }

        if (response.Content is { Count: 0 })
        {
            response.Content = null;
        }

        if (contract.Headers.Count > 0)
        {
            response.Headers = contract.Headers.ToDictionary(
                header => header.Key,
                header => header.Value is null
                    ? new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } }
                    : (IOpenApiHeader)new OpenApiHeaderReference(header.Value, document),
                StringComparer.Ordinal);
        }

        return response;
    }

    private static IOpenApiParameter Resolve(
        string key, ParameterContract contract, List<IOpenApiParameter> generated, OpenApiDocument document)
    {
        switch (contract.Source)
        {
            case ParameterSource.Reference:
                {
                    var convention = OpenApiConventions.Parameter(contract.Name);
                    var match = generated.Find(parameter => parameter.In == convention.In
                        && string.Equals(parameter.Name, convention.Name, StringComparison.OrdinalIgnoreCase));
                    if (match is null && convention.In != ParameterLocation.Header)
                    {
                        throw new InvalidOperationException($"{key} documents the parameter {convention.Name} that the code doesn't bind.");
                    }

                    if (match is not null)
                    {
                        generated.Remove(match);
                    }

                    return new OpenApiParameterReference(contract.Name, document);
                }

            case ParameterSource.Header:
                return new OpenApiParameter
                {
                    Name = contract.Name,
                    In = ParameterLocation.Header,
                    Description = contract.Description,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                };

            default:
                {
                    var match = generated.Find(parameter => string.Equals(parameter.Name, contract.Name, StringComparison.Ordinal))
                        ?? throw new InvalidOperationException($"{key} documents the parameter {contract.Name} that the code doesn't bind.");
                    generated.Remove(match);
                    var parameter = (OpenApiParameter)match;
                    parameter.Description = contract.Description;
                    Normalize(parameter.Schema);
                    if (parameter.Schema is OpenApiSchema schema)
                    {
                        schema.Description = null;
                        if (contract.Enum is not null)
                        {
                            schema.Enum = contract.Enum.Select(value => (JsonNode)JsonValue.Create(value)).ToList();
                        }

                        schema.Minimum = contract.Minimum is { } minimum ? OpenApiConventions.Number(minimum) : schema.Minimum;
                        schema.Maximum = contract.Maximum is { } maximum ? OpenApiConventions.Number(maximum) : schema.Maximum;
                    }

                    return parameter;
                }
        }
    }

    private static void ApplySchema(string name, IOpenApiSchema component, SchemaContract? contract, OpenApiDocument document)
    {
        if (component is not OpenApiSchema schema)
        {
            return;
        }

        schema.Description = contract?.Description;
        schema.AdditionalPropertiesAllowed = contract?.Closed != true;
        var properties = schema.Properties ?? new Dictionary<string, IOpenApiSchema>();
        foreach (var property in ((IEnumerable<string>?)contract?.Properties.Keys ?? []).Where(property => !properties.ContainsKey(property)))
        {
            throw new InvalidOperationException($"The documented property {name}.{property} isn't generated.");
        }

        foreach (var property in (contract?.Optional ?? []).Where(property => !properties.ContainsKey(property)))
        {
            throw new InvalidOperationException($"The documented property {name}.{property} isn't generated.");
        }

        var isPage = properties.Count == 2 && properties.ContainsKey("items") && properties.ContainsKey("nextCursor");
        foreach (var (property, value) in properties)
        {
            var propertyContract = contract?.Properties.GetValueOrDefault(property);
            if (value is not OpenApiSchema propertySchema)
            {
                if (propertyContract is not null)
                {
                    throw new InvalidOperationException($"The property {name}.{property} is a reference and can't be documented in place.");
                }

                continue;
            }

            ApplyProperty(propertySchema, propertyContract);
        }

        if (isPage && contract?.ComposedPage == true)
        {
            schema.Type = null;
            schema.Properties = null;
            schema.Required = null;
            schema.AllOf =
            [
                new OpenApiSchemaReference("PageInfo", document),
                new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Required = new HashSet<string>(["items"], StringComparer.Ordinal),
                    Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal) { ["items"] = properties["items"] },
                },
            ];
            return;
        }

        var optional = contract?.Optional ?? [];
        var required = properties
            .Where(property => isPage || (!IsNullable(property.Value) && !optional.Contains(property.Key, StringComparer.Ordinal)))
            .Select(property => property.Key)
            .ToList();
        schema.Required = required.Count > 0 ? new HashSet<string>(required, StringComparer.Ordinal) : null;
    }

    private static void ApplyProperty(OpenApiSchema schema, PropertyContract? contract)
    {
        schema.Description = contract?.Description;
        if (contract is null)
        {
            return;
        }

        if (contract.NotNull && schema.Type is { } type)
        {
            schema.Type = type & ~JsonSchemaType.Null;
        }

        if (contract.Enum is not null)
        {
            schema.Enum = contract.Enum.Select(value => value is null ? null! : (JsonNode)JsonValue.Create(value)).ToList();
        }

        if (contract.Const is not null)
        {
            schema.Const = contract.Const;
        }

        schema.Pattern = contract.Pattern ?? schema.Pattern;
        schema.Format = contract.Format ?? schema.Format;
        schema.MinLength = contract.MinLength ?? schema.MinLength;
        schema.MaxLength = contract.MaxLength ?? schema.MaxLength;
        schema.Minimum = contract.Minimum is { } minimum ? OpenApiConventions.Number(minimum) : schema.Minimum;
        schema.Maximum = contract.Maximum is { } maximum ? OpenApiConventions.Number(maximum) : schema.Maximum;
        if (contract.Default is { } value)
        {
            schema.Default = JsonValue.Create(value);
        }
    }

    private static bool IsNullable(IOpenApiSchema schema) => schema.Type is { } type && type.HasFlag(JsonSchemaType.Null);

    /// <summary>
    /// Publishes numbers as JSON numbers only (the serializer also reads numeric strings, which isn't part of the
    /// contract) and keeps only the formats the contract relies on.
    /// </summary>
    private static void Normalize(IOpenApiSchema? candidate)
    {
        if (candidate is not OpenApiSchema schema)
        {
            return;
        }

        if (schema.Type is { } type && (type.HasFlag(JsonSchemaType.Integer) || type.HasFlag(JsonSchemaType.Number)))
        {
            schema.Type = type & ~JsonSchemaType.String;
            schema.Pattern = null;
        }

        if (schema.Format is "int32" or "double")
        {
            schema.Format = null;
        }

        foreach (var property in schema.Properties?.Values ?? [])
        {
            Normalize(property);
        }

        Normalize(schema.Items);
        Normalize(schema.AdditionalProperties);
        foreach (var part in schema.AllOf ?? [])
        {
            Normalize(part);
        }
    }

    private static string Describe(IOpenApiParameter parameter) =>
        parameter is OpenApiParameterReference reference ? "#" + reference.Reference.Id : parameter.Name + ":" + parameter.In;
}
