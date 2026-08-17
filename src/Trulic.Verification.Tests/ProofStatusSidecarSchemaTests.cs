using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Pins <c>docs/spec/proof-status.schema.json</c> against the sidecar
/// <see cref="ProofStatus.ExportSidecar(string, string)"/> writes.
/// <para>
/// The sidecar states which bundled time zone release a discharge ran against
/// (#795, ADR-0029). Purity closes the ambient-zone hole and not the
/// data-version hole, so a proof that reads a zone must name the data behind
/// it. Two guards, as the verification-result schema has: the schema REQUIRES
/// the field, and a real sidecar is validated against the schema.
/// </para>
/// </summary>
public class ProofStatusSidecarSchemaTests : IDisposable
{
    private static readonly string SchemaPath =
        Path.Combine(AppContext.BaseDirectory, "spec", "proof-status.schema.json");

    private static readonly Lazy<JsonSchema> Schema =
        new(() => JsonSchema.FromText(File.ReadAllText(SchemaPath)));

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "trulic-proof-status-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TheSchema_RequiresTheZoneDataVersion()
    {
        var schema = JsonNode.Parse(File.ReadAllText(SchemaPath))!.AsObject();

        var required = schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();

        Assert.Contains("zoneDataVersion", required);
        Assert.Contains("trulicVersion", required);
    }

    /// <summary>
    /// The sidecar an empty cache produces still names both versions, so the
    /// field is a property of the artifact rather than of a claim.
    /// </summary>
    [Fact]
    public void AWrittenSidecar_NamesTheBundledReleaseAndValidates()
    {
        Directory.CreateDirectory(_root);
        var output = Path.Combine(_root, "proof-status.json");

        ProofStatus.ExportSidecar(_root, output, "1.2.3");

        var written = JsonNode.Parse(File.ReadAllText(output))!.AsObject();
        Assert.Equal("1.2.3", written["trulicVersion"]!.GetValue<string>());
        Assert.Equal(
            Trulic.Runtime.Tzdb.ZoneDatabase.Version,
            written["zoneDataVersion"]!.GetValue<string>());

        var result = Schema.Value.Evaluate(
            written, new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(result.IsValid, Describe(result));
    }

    private static string Describe(EvaluationResults results) =>
        string.Join(
            "; ",
            results.Details
                .Where(d => !d.IsValid && d.Errors is not null)
                .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}")));
}
