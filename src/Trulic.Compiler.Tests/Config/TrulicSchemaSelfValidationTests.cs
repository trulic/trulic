using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.Tests.Config;

/// <summary>
/// The shipped VS Code JSON schema (<c>vscode-extension/schemas/trulic.schema.json</c>)
/// must validate the configs the tool itself writes and ships (#479). The
/// schema had <c>additionalProperties: false</c> but no <c>formatting</c>
/// property, so the repo-root <c>trulic.json</c> — which uses
/// <c>"formatting"</c> — was flagged in the editor while the compiler happily
/// loaded it. These tests run the actual committed config, plus the schema's
/// own declared <c>examples</c>, through a real JSON-Schema validator so the
/// schema can never again reject a config the toolchain accepts.
/// </summary>
public class TrulicSchemaSelfValidationTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src"))
                && Directory.Exists(Path.Combine(dir.FullName, "vscode-extension")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate repo root (a directory containing both 'src' and 'vscode-extension').");
    }

    private static string SchemaPath() =>
        Path.Combine(RepoRoot(), "vscode-extension", "schemas", "trulic.schema.json");

    private static JsonSchema LoadSchema()
    {
        var path = SchemaPath();
        Assert.True(File.Exists(path), $"editor schema not found at {path}");
        return JsonSchema.FromText(File.ReadAllText(path));
    }

    private static void AssertValid(JsonSchema schema, JsonNode? node, string what)
    {
        var result = schema.Evaluate(node, new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
        });

        if (result.IsValid) return;

        var messages = new List<string>();
        foreach (var detail in result.Details)
        {
            if (detail.IsValid || detail.Errors is null) continue;
            foreach (var err in detail.Errors)
                messages.Add($"  {detail.InstanceLocation} ({err.Key}): {err.Value}");
        }
        Assert.Fail($"{what} failed schema validation:\n" + string.Join("\n", messages));
    }

    [Fact]
    public void Schema_ParsesAsJsonSchema()
    {
        // A malformed schema would make every downstream validation vacuously
        // pass; pin that it loads as a real schema first.
        var schema = LoadSchema();
        Assert.NotNull(schema);
    }

    [Fact]
    public void CommittedRootConfig_ValidatesAgainstSchema()
    {
        // The exact file the issue named: /trulic.json uses "formatting", which
        // the schema previously rejected (additionalProperties: false).
        var configPath = Path.Combine(RepoRoot(), TrulicProjectConfigLoader.FileName);
        Assert.True(File.Exists(configPath), $"repo-root trulic.json not found at {configPath}");

        var schema = LoadSchema();
        var node = JsonNode.Parse(File.ReadAllText(configPath));
        AssertValid(schema, node, configPath);
    }

    [Fact]
    public void SchemaOwnExamples_ValidateAgainstSchema()
    {
        // A schema whose own advertised examples don't validate is self-
        // contradictory. These are the full-config examples the schema declares
        // at its root; each must pass the schema it belongs to.
        var schema = LoadSchema();

        using var doc = JsonDocument.Parse(File.ReadAllText(SchemaPath()));
        Assert.True(
            doc.RootElement.TryGetProperty("examples", out var examples)
                && examples.ValueKind == JsonValueKind.Array,
            "schema has no top-level 'examples' array to self-check");

        var count = 0;
        foreach (var example in examples.EnumerateArray())
        {
            var node = JsonNode.Parse(example.GetRawText());
            AssertValid(schema, node, $"schema example #{count}");
            count++;
        }

        Assert.True(count > 0, "expected at least one declared schema example");
    }
}
