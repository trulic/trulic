using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Pins <c>docs/spec/proof-status.schema.json</c> against the sidecar
/// <see cref="ProofStatus.ExportSidecar(string, string, string)"/> writes.
/// <para>
/// Two guards, matching <c>VerificationResultSchemaTests</c> and
/// <c>MutationRunArtifactSchemaTests</c>. A STRUCTURAL guard asserts an exact
/// bijection between the schema's properties and the serialized shape, pins
/// the version literal, and reads the enum from the C# type. A CONFORMANCE
/// guard validates a POPULATED sidecar, so the <c>claims</c> subschema — the
/// hash pattern and the four-state enum — is validated against real instances
/// rather than against none.
/// </para>
/// <para>
/// The sidecar states which bundled time zone release a discharge ran against
/// (#795, ADR-0029). Purity closes the ambient-zone hole and not the
/// data-version hole, so a proof that reads a zone must name the data behind
/// it.
/// </para>
/// </summary>
public class ProofStatusSidecarSchemaTests : IDisposable
{
    private static readonly string SchemaPath =
        Path.Combine(AppContext.BaseDirectory, "spec", "proof-status.schema.json");

    private static readonly Lazy<string> SchemaText = new(() => File.ReadAllText(SchemaPath));

    private static readonly Lazy<JsonSchema> Schema = new(() => JsonSchema.FromText(SchemaText.Value));

    private static JsonObject Document() => JsonNode.Parse(SchemaText.Value)!.AsObject();

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "trulic-proof-status-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    // -------------------------------------------------------------------------
    // Structural guard
    // -------------------------------------------------------------------------

    /// <summary>
    /// The schema's root properties are exactly the ones the sidecar writes,
    /// in both directions. An added field that the schema does not describe,
    /// or a described field the writer dropped, fails here.
    /// </summary>
    [Fact]
    public void TheRootProperties_AreExactlyWhatTheSidecarWrites()
    {
        var declared = Document()["properties"]!.AsObject()
            .Select(pair => pair.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(WrittenRootProperties(), declared);
    }

    /// <summary>
    /// Every root property is REQUIRED. A sidecar with a missing version names
    /// nothing, so there is no optional half to describe.
    /// </summary>
    [Fact]
    public void EveryRootProperty_IsRequired()
    {
        var document = Document();
        var required = document["required"]!.AsArray()
            .Select(n => n!.GetValue<string>())
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(WrittenRootProperties(), required);
        Assert.False(document["additionalProperties"]!.GetValue<bool>());
    }

    /// <summary>
    /// The claim subschema's properties, and its <c>state</c> enum, match the
    /// C# side exactly. The enum is READ from <see cref="VerificationState"/>,
    /// so a fifth state fails here rather than validating as an unknown value.
    /// </summary>
    [Fact]
    public void TheClaimSubschema_MatchesTheRecordAndTheFourStateModel()
    {
        var claim = Document()["properties"]!["claims"]!["additionalProperties"]!.AsObject();

        var declared = claim["properties"]!.AsObject()
            .Select(pair => pair.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["claimHash", "proofEvidence", "sampledCases", "state", "target"], declared);

        var required = claim["required"]!.AsArray()
            .Select(n => n!.GetValue<string>())
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(declared, required);
        Assert.False(claim["additionalProperties"]!.GetValue<bool>());

        var states = claim["properties"]!["state"]!["enum"]!.AsArray()
            .Select(n => n!.GetValue<string>())
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            Enum.GetNames<VerificationState>().OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            states);

        var availability = Document()["$defs"]!["proofEvidenceAvailability"]!["enum"]!.AsArray()
            .Select(n => n!.GetValue<string>())
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            Enum.GetNames<ProofEvidenceAvailability>().OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            availability);
    }

    /// <summary>The version literal, so a shape change without a bump fails
    /// here rather than shipping silently.</summary>
    [Fact]
    public void TheSchemaVersion_IsPinned()
    {
        Assert.Equal("0.5", Document()["schemaVersion"]!.GetValue<string>());
    }

    /// <summary>Every sibling schema carries the bump-and-changelog clause, and
    /// the CHANGELOG it names exists.</summary>
    [Fact]
    public void TheSchema_CarriesTheChangeDisciplineAndItsChangelog()
    {
        Assert.Contains(
            "MUST bump `schemaVersion`",
            Document()["description"]!.GetValue<string>(),
            StringComparison.Ordinal);

        var changelog = Path.Combine(
            AppContext.BaseDirectory, "spec", "proof-status.CHANGELOG.md");
        Assert.True(File.Exists(changelog), $"no CHANGELOG beside the schema at {changelog}");
        Assert.Contains(
            "## " + Document()["schemaVersion"]!.GetValue<string>(),
            File.ReadAllText(changelog),
            StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // Conformance guard
    // -------------------------------------------------------------------------

    /// <summary>
    /// A POPULATED sidecar validates, so the claim subschema is exercised. An
    /// empty cache validates the root and nothing else.
    /// </summary>
    [Fact]
    public void APopulatedSidecar_ValidatesAndNamesTheBundledRelease()
    {
        var written = Write(Populated());

        Assert.Equal("1.2.3", written["trulicVersion"]!.GetValue<string>());
        Assert.Equal(
            Trulic.Runtime.Tzdb.ZoneDatabase.Version,
            written["zoneDataVersion"]!.GetValue<string>());
        Assert.NotEmpty(written["claims"]!.AsObject());

        AssertValid(written);
    }

    /// <summary>An empty cache still names both versions, so the fields are
    /// properties of the artifact rather than of a claim.</summary>
    [Fact]
    public void AnEmptySidecar_StillNamesBothVersions()
    {
        var written = Write(claims: 0);

        Assert.Empty(written["claims"]!.AsObject());
        AssertValid(written);
    }

    /// <summary>
    /// The conformance guard is not vacuous: a claim that breaks the hash
    /// pattern or leaves the four-state model is REFUSED by the schema.
    /// </summary>
    [Theory]
    [InlineData("claimHash", "not-a-hash")]
    [InlineData("claimHash", "ABCDEF0123456789")]
    [InlineData("state", "Probably")]
    [InlineData("sampledCases", "two hundred")]
    public void AClaimOutsideTheSchema_IsRefused(string property, string value)
    {
        var written = Write(Populated());
        var claim = written["claims"]!.AsObject().First().Value!.AsObject();
        claim[property] = value;

        Assert.False(
            Schema.Value.Evaluate(written, new EvaluationOptions()).IsValid,
            $"a claim with {property} = '{value}' validated, so the subschema pins nothing");
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static string[] WrittenRootProperties() =>
        ["claims", "trulicVersion", "zoneDataVersion"];

    /// <summary>
    /// Seeds the cache with one claim per verification state, so the
    /// conformance guard validates every enum member rather than one.
    /// </summary>
    private int Populated()
    {
        Directory.CreateDirectory(_root);
        var cache = ProofCache.ForRoot(_root, "1.2.3");
        var states = Enum.GetValues<VerificationState>();
        for (var i = 0; i < states.Length; i++)
        {
            cache.PutClaim(
                "Test.Claims",
                (ulong)(i + 1),
                new CachedClaim(
                    EntryName: $"forall_Rule_{states[i]}",
                    SourceFile: "Claims.trulic",
                    Line: i + 1,
                    Column: 1,
                    State: states[i],
                    Message: null,
                    TargetFunction: "Test.Claims.Rule",
                    // One sampled claim (#922), so the count's subschema is
                    // exercised and not only its null.
                    SampledCases: states[i] == VerificationState.Verified ? 200 : null,
                    ProofEvidence: i == 0
                        ? new ProofEvidenceReport(
                            ProofEvidenceAvailability.Available,
                            [new ProofObligationEvidence(
                                3, 5, false,
                                [new ProofAssumption("where clause", 2, 7)],
                                [])])
                        : null));
        }
        cache.Flush();
        return states.Length;
    }

    private JsonObject Write(int claims = 0)
    {
        Directory.CreateDirectory(_root);
        var output = Path.Combine(_root, "proof-status.json");
        var written = ProofStatus.ExportSidecar(_root, output, "1.2.3");
        Assert.Equal(claims, written);
        return JsonNode.Parse(File.ReadAllText(output))!.AsObject();
    }

    private static void AssertValid(JsonObject document)
    {
        var result = Schema.Value.Evaluate(
            document, new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(result.IsValid, Describe(result));
    }

    private static string Describe(EvaluationResults results) =>
        string.Join(
            "; ",
            results.Details
                .Where(d => !d.IsValid && d.Errors is not null)
                .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}")));
}
