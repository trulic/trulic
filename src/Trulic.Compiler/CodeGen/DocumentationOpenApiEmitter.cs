using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Lowering;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes an OpenAPI 3.1 document with one response per type that a host can parse: the validation problem that
/// answers an input its parser refuses, with each error path and the codes that path can carry (#352).</summary>
public static class DocumentationOpenApiEmitter
{
    public const string FileName = "openapi.json";

    private const string Problem = "ProblemDetails";

    public static string Emit(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        var responses = new JsonObject();
        var schemas = new JsonObject
        {
            [Problem] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["type"] = Text(), ["title"] = Text(), ["status"] = new JsonObject { ["type"] = "integer" },
                    ["detail"] = Text(), ["instance"] = Text(),
                },
            },
        };
        foreach (var (name, errors) in docs.Modules.SelectMany(module => module.ParseErrors.Select(errors => (Name: module.Name + "." + errors.Type, errors)))
                     .OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            var key = ComponentKey(name);
            responses[key] = new JsonObject
            {
                ["description"] = $"The parser of `{name}` refuses the input.",
                ["content"] = new JsonObject
                {
                    ["application/problem+json"] = new JsonObject { ["schema"] = Reference(key + ".Errors") },
                },
            };
            schemas[key + ".Errors"] = new JsonObject
            {
                ["allOf"] = new JsonArray(Reference(Problem)),
                ["type"] = "object",
                ["required"] = new JsonArray("errors"),
                ["properties"] = new JsonObject { ["errors"] = ErrorMap(errors.Paths) },
            };
        }
        return new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject
            {
                ["title"] = "Parse errors",
                ["description"] = "The validation problem for an input that a generated parser refuses. `errors` maps each path into the input to its error codes, as `ToErrorMap(error => error.Code)` gives them.",
                ["version"] = "1",
            },
            ["components"] = new JsonObject { ["responses"] = responses, ["schemas"] = schemas },
        }.ToJsonString(DocJson.Options).Replace("\r\n", "\n") + "\n";
    }

    private static JsonObject ErrorMap(ImmutableArray<ParseErrorPath> paths)
    {
        JsonObject Named(bool patterns) => new(paths.Where(path => path.IsPattern == patterns)
            .Select(path => new KeyValuePair<string, JsonNode?>(path.Path, Codes(path.Codes))));
        var map = new JsonObject { ["type"] = "object", ["minProperties"] = 1, ["properties"] = Named(patterns: false) };
        if (Named(patterns: true) is { Count: > 0 } patterns)
            map["patternProperties"] = patterns;
        map["additionalProperties"] = false;
        return map;
    }

    private static JsonObject Codes(ImmutableArray<string> codes) => new()
    {
        ["type"] = "array",
        ["minItems"] = 1,
        ["items"] = new JsonObject { ["enum"] = new JsonArray([.. codes.Select(code => (JsonNode?)code)]) },
    };

    private static JsonObject Text() => new() { ["type"] = "string" };

    private static JsonObject Reference(string schema) => new() { ["$ref"] = "#/components/schemas/" + schema };

    /// <summary>OpenAPI allows ASCII letters, digits and <c>. - _</c> in a component name.</summary>
    private static string ComponentKey(string name) => string.Concat(name.Select(c =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' ? c.ToString()
            : "-" + ((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture)));
}
