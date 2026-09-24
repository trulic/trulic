using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Json.Schema;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// Pins <c>docs/spec/mutation-run.schema.json</c> against the artifact records
/// <see cref="MutationRunExporter"/> serializes — the schema + targeted
/// semantic strategy of <c>DocArtifactSchemaTests</c>. A structural guard
/// asserts an exact bijection between each record's serialized properties and
/// the schema's <c>properties</c>/<c>required</c> sets (and between the two
/// C# enums and the schema's enum members); a conformance guard serializes a
/// REAL run — the committed worked example, through the full baseline +
/// runner pipeline — validates it against the schema, and asserts the exact
/// values the differential promises. Determinism is asserted directly: the
/// artifact is timestamp-free by design, so two serializations of the same
/// run are byte-identical.
/// </summary>
public sealed class MutationRunArtifactSchemaTests : IDisposable
{
    private static readonly string SchemaPath =
        Path.Combine(AppContext.BaseDirectory, "spec", "mutation-run.schema.json");

    private static readonly Lazy<string> SchemaText = new(() => File.ReadAllText(SchemaPath));
    private static readonly Lazy<JsonSchema> ParsedSchema = new(() => JsonSchema.FromText(SchemaText.Value));

    private readonly string _tempDir;

    public MutationRunArtifactSchemaTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutartifact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    // ---- structural guard -----------------------------------------------------

    private static List<string> SchemaPropertyNames(JsonElement objectNode) =>
        objectNode.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();

    private static List<string> SchemaRequiredNames(JsonElement objectNode) =>
        objectNode.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToList();

    private static List<string> RecordPropertyNames(Type t) =>
        t.GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

    [Theory]
    [InlineData(typeof(MutationRunArtifact), null)]
    [InlineData(typeof(MutationDeclarationArtifact), "declaration")]
    [InlineData(typeof(MutationVariantArtifact), "variant")]
    [InlineData(typeof(EquivalenceAssessment), "equivalenceAssessment")]
    public void SchemaProperties_AreABijectionWithTheRecord(Type record, string? defName)
    {
        using var doc = JsonDocument.Parse(SchemaText.Value);
        var node = defName is null
            ? doc.RootElement
            : doc.RootElement.GetProperty("$defs").GetProperty(defName);

        var schemaProps = SchemaPropertyNames(node).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var required = SchemaRequiredNames(node).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var recordProps = RecordPropertyNames(record);

        // Exact bijection in both directions, and every property required:
        // the artifact has no optional fields — a partial document is a
        // different (weaker) claim.
        Assert.Equal(recordProps, schemaProps);
        Assert.Equal(recordProps, required);
    }

    [Theory]
    [InlineData(typeof(MutationOp), "mutationOp")]
    [InlineData(typeof(MutationVariantOutcome), "variantOutcome")]
    [InlineData(typeof(EquivalenceVerdict), "equivalenceVerdict")]
    public void SchemaEnums_AreABijectionWithTheCSharpEnum(Type enumType, string defName)
    {
        using var doc = JsonDocument.Parse(SchemaText.Value);
        var schemaMembers = doc.RootElement.GetProperty("$defs").GetProperty(defName)
            .GetProperty("enum").EnumerateArray().Select(e => e.GetString()!)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        var enumMembers = Enum.GetNames(enumType).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.Equal(enumMembers, schemaMembers);
    }

    [Fact]
    public void LossSchemaEnum_IsABijectionWithTheUnion()
    {
        // MutationLoss is a union rather than an enum, so its members come
        // from the generated `Variants` types and their spelling from the one
        // place the artifact spells them. A fifth shape breaks FoldLoss at
        // compile time; without this it would still ship a name the schema
        // never learned.
        using var doc = JsonDocument.Parse(SchemaText.Value);
        var schemaMembers = doc.RootElement.GetProperty("$defs").GetProperty("loss")
            .GetProperty("enum").EnumerateArray().Select(e => e.GetString()!)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

        var unionMembers = typeof(MutationPolicy.MutationLoss.Variants).GetNestedTypes()
            .Select(t => MutationRunExporter.LossName(
                (MutationPolicy.MutationLoss)Activator.CreateInstance(t)!))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(unionMembers, schemaMembers);
    }

    [Fact]
    public void ExcludedTierNames_AreWithinTheSchemaEnum()
    {
        using var doc = JsonDocument.Parse(SchemaText.Value);
        var allowed = doc.RootElement.GetProperty("properties").GetProperty("ExcludedTiers")
            .GetProperty("items").GetProperty("enum").EnumerateArray()
            .Select(e => e.GetString()!).ToHashSet(StringComparer.Ordinal);

        Assert.All(MutationRunExporter.ExcludedTiers(withProofs: false), t => Assert.Contains(t, allowed));
        Assert.All(MutationRunExporter.ExcludedTiers(withProofs: true), t => Assert.Contains(t, allowed));
        // The proof tier is the only membership difference between the modes.
        Assert.Equal(
            new[] { "Proofs" },
            MutationRunExporter.ExcludedTiers(withProofs: false)
                .Except(MutationRunExporter.ExcludedTiers(withProofs: true)));
    }

    // ---- conformance guard ----------------------------------------------------

    private const string WeakSource = """
        module Examples.MutationUnderConstrained

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer
          verify "Bulk and standard rates" {
            (30) == 12
            (10) == 5
          }
        {
          return if (weightKg > 20) { 12 } else { 5 };
        }
        """;

    private const string RefusalSource = """
        module Examples.MutationEquivalenceRefusal

        error DomainError { Outside }

        pure IsPositive(n: Integer): Boolean
          rejects DomainError
          check n >= 0 rejects DomainError.Outside
          verify "positive" {
            (1) == true
            (-1) rejects DomainError.Outside
          }
        {
          return true;
        }
        """;

    private MutationRunArtifact RunWeakFixture(out string json)
    {
        var path = Path.Combine(_tempDir, "MutationUnderConstrained.trulic");
        File.WriteAllText(path, WeakSource);

        var baselineResult = MutationBaseline.Run(new[] { path });
        Assert.True(baselineResult.IsOk, baselineResult.IsError ? baselineResult.Error.ToString() : "");
        var baseline = baselineResult.Value;

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        var artifact = MutationRunExporter.ToArtifact(
            baseline, report, withProofs: false, MutationPolicy.MutationLoss.NoLoss);
        json = MutationRunExporter.ToJson(artifact);
        return artifact;
    }

    [Fact]
    public void EmptyArtifact_ValidatesAgainstTheSchema()
    {
        // The second output shape of this surface: the run `--allow-empty`
        // produces over a tree with no module. The inventory records this
        // surface as schema-validated, so both shapes are validated.
        // The loss comes from the policy over an empty run's own counts, not
        // from a constant this test could restate: both sides would otherwise
        // come from one choice.
        var artifact = MutationRunExporter.EmptyArtifact(
            withProofs: false,
            MutationPolicy.MutationPolicyFunctions.MutateMeasurementLoss(0, 0, 0, 0));
        var json = MutationRunExporter.ToJson(artifact);

        var evaluation = ParsedSchema.Value.Evaluate(
            JsonDocument.Parse(json).RootElement,
            new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(evaluation.IsValid, string.Join("; ",
            evaluation.Details.Where(d => d.HasErrors).SelectMany(d => d.Errors!.Values)));

        Assert.Equal(MutationRunExporter.SchemaVersion, artifact.SchemaVersion);
        Assert.Equal("NothingDerived", artifact.Loss);
        Assert.Empty(artifact.Declarations);
    }

    [Fact]
    public void RealRunArtifact_ValidatesAgainstTheSchema_AndPinsTheSemantics()
    {
        var artifact = RunWeakFixture(out var json);

        var evaluation = ParsedSchema.Value.Evaluate(
            JsonDocument.Parse(json).RootElement,
            new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(evaluation.IsValid, string.Join("; ",
            evaluation.Details.Where(d => d.HasErrors).SelectMany(d => d.Errors!.Values)));

        // Targeted semantic assertions: the exact numbers the worked example
        // promises, full mapping — one variant, indistinguishable, in the
        // denominator, its whole edit rendered.
        Assert.Equal(MutationRunExporter.SchemaVersion, artifact.SchemaVersion);
        Assert.Equal(2, artifact.EffectiveOracleSize);
        Assert.Equal(0, artifact.RefusedVerifyRowCount);
        Assert.Equal(
            new[] { "Proofs", "Conjectures", "ModuleVerificationConditions" },
            artifact.ExcludedTiers);
        Assert.Equal(1, artifact.DenominatorSize);
        Assert.Equal(0, artifact.DistinguishedCount);
        Assert.Equal(1, artifact.IndistinguishableCount);
        // The run's measurement facts, carried so a consumer reads what the
        // console line and the exit code read.
        Assert.Equal(0, artifact.UnassessedCount);
        Assert.Equal(0, artifact.NoIndependentOracleCount);
        Assert.Equal("NoLoss", artifact.Loss);

        var declaration = Assert.Single(artifact.Declarations);
        Assert.Equal("Examples.MutationUnderConstrained.ParcelFee", declaration.Target);
        Assert.Matches("^[0-9a-f]{16}$", declaration.LogicHash);

        var variant = Assert.Single(declaration.Variants);
        Assert.Equal(MutationOp.RelationalSwap, variant.Op);
        Assert.Equal(">", variant.Original);
        Assert.Equal(">=", variant.Replacement);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
        Assert.Equal(2, variant.OracleRowCount);
        Assert.Equal(0, variant.DisqualifiedRowCount);
        Assert.Equal(2, variant.ExecutedRowCount);
        Assert.True(variant.SiteReached);
        Assert.True(variant.CountsInDenominator);
        Assert.Equal(EquivalenceVerdict.Disproved, variant.EquivalenceAssessment?.Verdict);
    }

    [Fact]
    public void RefusedEquivalence_SerializesItsDiagnosticCodeAndCause()
    {
        var path = Path.Combine(_tempDir, "MutationEquivalenceRefusal.trulic");
        File.WriteAllText(path, RefusalSource);
        var baselineResult = MutationBaseline.Run(new[] { path });
        Assert.True(baselineResult.IsOk, baselineResult.IsError ? baselineResult.Error.ToString() : "");
        var baseline = baselineResult.Value;

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        var artifact = MutationRunExporter.ToArtifact(
            baseline, report, withProofs: false, MutationPolicy.MutationLoss.NoLoss);
        var json = MutationRunExporter.ToJson(artifact);

        var evaluation = ParsedSchema.Value.Evaluate(
            JsonDocument.Parse(json).RootElement,
            new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(evaluation.IsValid, string.Join("; ",
            evaluation.Details.Where(d => d.HasErrors).SelectMany(d => d.Errors!.Values)));

        var variant = Assert.Single(Assert.Single(artifact.Declarations).Variants);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome);
        Assert.Equal(EquivalenceVerdict.Refused, variant.EquivalenceAssessment?.Verdict);
        Assert.Equal("TRULIC3006", variant.EquivalenceAssessment?.DiagnosticCode);
        Assert.Equal(
            "the target function has a check clause; constrained subject equivalence is outside the supported fragment",
            variant.EquivalenceAssessment?.Cause);
    }

    [Fact]
    public void ProvedEquivalence_SerializesTheVerdictWithoutRefusalMetadata()
    {
        var path = Path.Combine(_tempDir, "MutationEquivalent.trulic");
        File.WriteAllText(path, """
            module Examples.MutationEquivalent

            pure Both(a: Boolean): Boolean
              verify "both" {
                (true) == true
                (false) == false
              }
            {
              return a && a;
            }
            """);
        var baselineResult = MutationBaseline.Run(new[] { path });
        Assert.True(baselineResult.IsOk, baselineResult.IsError ? baselineResult.Error.ToString() : "");
        var baseline = baselineResult.Value;

        using var runner = new MutationRunner();
        var artifact = MutationRunExporter.ToArtifact(
            baseline, runner.Run(baseline), withProofs: false, MutationPolicy.MutationLoss.NoLoss);
        var json = MutationRunExporter.ToJson(artifact);

        var evaluation = ParsedSchema.Value.Evaluate(
            JsonDocument.Parse(json).RootElement,
            new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(evaluation.IsValid, string.Join("; ",
            evaluation.Details.Where(d => d.HasErrors).SelectMany(d => d.Errors!.Values)));

        var assessment = Assert.Single(Assert.Single(artifact.Declarations).Variants).EquivalenceAssessment;
        Assert.NotNull(assessment);
        Assert.Equal(EquivalenceVerdict.Proved, assessment.Verdict);
        Assert.Null(assessment.DiagnosticCode);
        Assert.Null(assessment.Cause);
    }

    [Fact]
    public void Artifact_IsDeterministic_TwoRunsSerializeByteIdentically()
    {
        RunWeakFixture(out var first);
        RunWeakFixture(out var second);
        Assert.Equal(first, second);
    }
}
