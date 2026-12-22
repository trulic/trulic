using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Json.Schema;
using Trulic.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Pins <c>docs/spec/verification-result.schema.json</c> against the
/// <see cref="VerificationResult"/> record it describes (#293). The schema is
/// hand-maintained (the <c>doc-artifact</c> / <c>parse-result</c> discipline —
/// there is no generator for this record), so this is the CI drift check that
/// fails when the C# record and the JSON schema diverge: every serialized
/// field and every enum value present in one must be present in the other.
///
/// <para>Two independent guards: a <em>structural</em> guard reflects over the
/// record and its enums and asserts an exact bijection with the schema's
/// property names, <c>required</c> set, and enum members (so an added or
/// renamed field / enum member fails here until the schema is updated); a
/// <em>conformance</em> guard serializes real instances the way
/// <c>Trulic.Verification</c> does and validates them against the schema (so a
/// type or shape mismatch fails too).</para>
/// </summary>
public class VerificationResultSchemaTests
{
    private static readonly string SchemaPath =
        Path.Combine(AppContext.BaseDirectory, "spec", "verification-result.schema.json");

    // The schema file is read and compiled once per suite, not once per test:
    // the JSON is immutable during a run, so every test shares the cached text
    // and the compiled JsonSchema instead of re-reading and re-parsing (#543).
    private static readonly Lazy<string> SchemaText = new(() => File.ReadAllText(SchemaPath));

    private static readonly Lazy<JsonSchema> ParsedSchema = new(() => JsonSchema.FromText(SchemaText.Value));

    /// <summary>
    /// The exact serialization <c>Trulic.Verification</c> uses for these
    /// records: PascalCase property names (no naming policy) and string-valued
    /// enums.
    /// </summary>
    private static readonly JsonSerializerOptions ResultJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // The compiled schema is immutable and safe to share across evaluations.
    private static JsonSchema LoadSchema() => ParsedSchema.Value;

    // A fresh JsonDocument per call (callers own it via `using`), parsed from the
    // cached text so the disk read is not repeated.
    private static JsonDocument LoadSchemaDoc() => JsonDocument.Parse(SchemaText.Value);

    private static string ToPascalMembers(IEnumerable<string> names) =>
        string.Join(", ", names.OrderBy(n => n, StringComparer.Ordinal));

    /// <summary>Public instance property names of a record type, as serialized (verbatim).</summary>
    private static List<string> RecordPropertyNames(Type t) =>
        t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToList();

    /// <summary>Property keys declared under a schema object node's <c>properties</c>.</summary>
    private static List<string> SchemaPropertyNames(JsonElement objectNode) =>
        objectNode.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();

    /// <summary>The <c>enum</c> string members of a <c>$defs</c> entry.</summary>
    private static List<string> SchemaDefEnum(JsonDocument doc, string defName) =>
        doc.RootElement.GetProperty("$defs").GetProperty(defName).GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()!).ToList();

    private static JsonElement SchemaDef(JsonDocument doc, string defName) =>
        doc.RootElement.GetProperty("$defs").GetProperty(defName);

    [Fact]
    public void Schema_FileExists_AndParsesAsJsonSchema()
    {
        Assert.True(File.Exists(SchemaPath), $"schema not found at {SchemaPath}");
        Assert.NotNull(LoadSchema());
    }

    [Fact]
    public void RejectedCall_WithQualifiedKind_ConformsToSchema()
    {
        var row = new VerificationResult("reject", "Lib.trulic", 1, 1, VerificationState.Verified,
            Calls: [new CallRecord("Lib.Helper", [], [], 1, false, 0,
                Trulic.Runtime.Internal.Verification.CallExit.Rejected, "Bad", 0, 0)
                { RejectionType = "Lib.Fault+Variants+Bad" }], Subject: new CallSpan(0, 1));
        AssertConformsToSchema(row);
    }

    [Fact]
    public void SchemaVersion_IsPinned()
    {
        // Mirrors DocArtifactSchemaTests.SchemaVersion_IsTheModelVersionAndHeadsTheChangelog:
        // a version bump without a CHANGELOG entry must be visible in review.
        using var doc = LoadSchemaDoc();
        Assert.Equal("0.17", doc.RootElement.GetProperty("schemaVersion").GetString());
    }

    // ---- Structural drift: property-name bijections ------------------------

    [Fact]
    public void RootProperties_MirrorRecordVerbatim()
    {
        using var doc = LoadSchemaDoc();
        var schemaProps = SchemaPropertyNames(doc.RootElement);
        var recordProps = RecordPropertyNames(typeof(VerificationResult));

        Assert.Equal(ToPascalMembers(recordProps), ToPascalMembers(schemaProps));
    }

    [Fact]
    public void RequiredSet_MatchesNonNullableProperties()
    {
        // A property is required iff it is always present in a serialization:
        // a non-nullable value type or a non-nullable reference type. The
        // nullable-with-default-null fields are optional.
        var ctx = new NullabilityInfoContext();
        var expectedRequired = typeof(VerificationResult)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => IsNonNullable(p, ctx))
            .Select(p => p.Name);

        using var doc = LoadSchemaDoc();
        var schemaRequired = doc.RootElement.GetProperty("required")
            .EnumerateArray().Select(e => e.GetString()!);

        Assert.Equal(ToPascalMembers(expectedRequired), ToPascalMembers(schemaRequired));
    }

    private static bool IsNonNullable(PropertyInfo p, NullabilityInfoContext ctx)
    {
        var t = p.PropertyType;
        if (t.IsValueType)
            return Nullable.GetUnderlyingType(t) is null;
        return ctx.Create(p).ReadState == NullabilityState.NotNull;
    }

    [Theory]
    [InlineData(typeof(ConsumedRef), "consumedRef")]
    [InlineData(typeof(BranchStep), "branchStep")]
    [InlineData(typeof(BindingValue), "bindingValue")]
    [InlineData(typeof(WitnessModel), "witnessModel")]
    [InlineData(typeof(ExecutionTrace), "executionTrace")]
    [InlineData(typeof(ProofAssumption), "proofAssumption")]
    [InlineData(typeof(ProofObligationEvidence), "proofObligationEvidence")]
    [InlineData(typeof(ProofEvidenceReport), "proofEvidenceReport")]
    [InlineData(typeof(Delivery), "delivery")]
    [InlineData(typeof(CallRecord), "callRecord")]
    [InlineData(typeof(CallCapability), "callCapability")]
    [InlineData(typeof(CallSpan), "callSpan")]
    [InlineData(typeof(CrossCheck), "crossCheck")]
    [InlineData(typeof(ConfirmedDefect), "confirmedDefect")]
    [InlineData(typeof(ThrownValidation), "thrownValidation")]
    public void NestedRecordProperties_MirrorSchemaDef(Type recordType, string defName)
    {
        using var doc = LoadSchemaDoc();
        var schemaProps = SchemaPropertyNames(SchemaDef(doc, defName));
        var recordProps = RecordPropertyNames(recordType);

        Assert.Equal(ToPascalMembers(recordProps), ToPascalMembers(schemaProps));
    }

    // ---- Structural drift: enum bijections ---------------------------------

    [Fact]
    public void FourStateModel_MapsExactly()
    {
        // Per AGENTS.md N-state -> M-vocabulary guidance: assert the FULL
        // mapping, every state to its exact spelling, and the exact count —
        // an existence check would pass even if a fifth state leaked in or one
        // was mis-spelled.
        using var doc = LoadSchemaDoc();
        var schemaStates = SchemaDefEnum(doc, "verificationState");
        var enumStates = Enum.GetNames<VerificationState>();

        Assert.Equal(new[] { "Verified", "Failed", "Unverified", "Refused" }, schemaStates);
        Assert.Equal(4, enumStates.Length);
        // Ordered equality: Enum.GetNames returns declaration (value) order,
        // which the schema mirrors — so a reordering or drift fails here.
        Assert.Equal(enumStates, schemaStates);
    }

    [Theory]
    [InlineData(typeof(VerificationState), "verificationState")]
    [InlineData(typeof(ModuleVcClaim), "moduleVcClaim")]
    [InlineData(typeof(VcTier), "vcTier")]
    [InlineData(typeof(VerificationFailureReason), "verificationFailureReason")]
    [InlineData(typeof(WitnessKind), "witnessKind")]
    [InlineData(typeof(ProofEvidenceAvailability), "proofEvidenceAvailability")]
    [InlineData(typeof(Trulic.Runtime.Internal.Verification.CallExit), "callExit")]
    [InlineData(typeof(DefectKind), "defectKind")]
    [InlineData(typeof(CrossCheckKind), "crossCheckKind")]
    public void Enum_MembersMirrorSchema(Type enumType, string defName)
    {
        using var doc = LoadSchemaDoc();
        var schemaMembers = SchemaDefEnum(doc, defName);
        var enumMembers = Enum.GetNames(enumType);

        // Bijection (order-independent) plus exact count: neither side may
        // carry a member the other lacks.
        Assert.Equal(ToPascalMembers(enumMembers), ToPascalMembers(schemaMembers));
        Assert.Equal(enumMembers.Length, schemaMembers.Count);
    }

    // ---- Conformance: serialized instances validate against the schema -----

    [Fact]
    public void MinimalVerifiedRow_ConformsToSchema()
    {
        // The common shape: a verify-block row that held. Most fields null.
        var result = new VerificationResult(
            EntryName: "verify_ApplyDiscount_basic",
            SourceFile: "Billing.trulic",
            Line: 12,
            Column: 3,
            State: VerificationState.Verified,
            TargetFunction: "Billing.ApplyDiscount");

        AssertConformsToSchema(result);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(2, null)]
    [InlineData(0, Trulic.Runtime.Internal.Verification.CallExit.Returned)]
    [InlineData(2, Trulic.Runtime.Internal.Verification.CallExit.Returned)]
    [InlineData(0, Trulic.Runtime.Internal.Verification.CallExit.Threw)]
    [InlineData(2, Trulic.Runtime.Internal.Verification.CallExit.Threw)]
    public void IndependentCheckCall_ConformsToSchema(int clause, Trulic.Runtime.Internal.Verification.CallExit? exit)
    {
        AssertConformsToSchema(new VerificationResult("type_Item_rows", "Items.trulic", 3, 1,
            VerificationState.Verified, TargetFunction: "check:Items.Item",
            Calls: [new CallRecord("check:Items.Item", [], [], exit is null ? 0 : 1, false, 0, exit,
                exit is null ? null : "False", 0, 0) { CheckClause = clause }], Subject: new CallSpan(0, 1)));
    }

    [Fact]
    public void ConfirmedFilterDefect_ConformsToSchema() =>
        AssertConformsToSchema(new VerificationResult("forall_F_all", "F.trulic", 3, 1, VerificationState.Failed,
            Reason: VerificationFailureReason.ProofDisproven, Defect: new(DefectKind.ArithmeticOverflow, 3, 40)));

    [Fact]
    public void FullyPopulatedModuleVcRow_ConformsToSchema()
    {
        // A rich module-VC failure row that exercises every optional field and
        // every nested $def (witness tree, consumed refs, tier, branch path,
        // execution trace, call record) so the schema entries for them stay honest.
        var witness = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["Total"] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "-1.00"),
                ["Status"] = new WitnessModel(WitnessKind.Variant, VariantName: "Draft"),
                ["Items"] = new WitnessModel(
                    WitnessKind.List,
                    Elements: new[] { new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "widget") }),
            });

        var trace = new ExecutionTrace(
            Bindings: new[] { new BindingValue(0, "item", "-1.00", Pii: false) },
            Branches: new[] { new BranchStep(0, 1) });

        var result = new VerificationResult(
            EntryName: "invariant_Order",
            SourceFile: "Billing.trulic",
            Line: 40,
            Column: 5,
            State: VerificationState.Failed,
            Message: "invariant Total >= 0 violated",
            Actual: "-1.00",
            Expected: ">= 0",
            TraceHashes: new ulong[] { 1UL, ulong.MaxValue },
            TargetFunction: "Billing.Confirm",
            Claim: ModuleVcClaim.InvariantPreservation,
            Reason: VerificationFailureReason.InvariantViolated,
            Witness: witness,
            ConsumedSymbols: new[] { new ConsumedRef("Billing.Order", 42UL) },
            ConsumedProofs: new[] { new ConsumedRef("Billing.NonNegative", 7UL) },
            ProofEvidence: new ProofEvidenceReport(
                ProofEvidenceAvailability.Available,
                [new ProofObligationEvidence(
                    41, 7, false,
                    [new ProofAssumption("where clause", 39, 9)],
                    [])]),
            Tier: VcTier.Fast,
            BranchPath: new[] { new BranchStep(0, 1) },
            Trace: trace,
            Calls: [new CallRecord("Billing.Confirm", ["-1.00", "Draft"], [], 2, true, 44, Trulic.Runtime.Internal.Verification.CallExit.Threw, "boom", 1, 3),
                new CallRecord("Billing.Total", [], [new CallCapability("Moment", "1970-01-01T00:00:00Z")], 0, false, 0, null, null, 3, 3, Parent: 0)],
            Subject: new CallSpan(0, 2));

        AssertConformsToSchema(result);
    }

    /// <summary>
    /// A `verify … forall` claim Z3 refused and the sampler held (#922): the
    /// row carries the sample count, which is what marks it sampled, not
    /// proven, and keeps the reason Z3 refused.
    /// </summary>
    [Theory]
    [InlineData(VerificationState.Verified, 200)]
    [InlineData(VerificationState.Refused, 0)]
    public void ASampledForallRow_ConformsToSchema(VerificationState state, int cases)
    {
        var result = new VerificationResult(
            EntryName: "forall_Identity_identity",
            SourceFile: "Billing.trulic",
            Line: 7,
            Column: 3,
            State: state,
            Message: "sampled",
            TargetFunction: "Billing.Identity",
            Reason: VerificationFailureReason.RefusedOperator,
            SampledCases: cases);

        AssertConformsToSchema(result);
    }

    /// <summary>
    /// A forall row the run cross-checked (#1049), once per kind: the nested
    /// record and its kind serialize to what the schema admits.
    /// </summary>
    [Theory]
    [InlineData(CrossCheckKind.Confirmed, 200)]
    [InlineData(CrossCheckKind.Confirmed, null)]
    [InlineData(CrossCheckKind.Disputed, null)]
    [InlineData(CrossCheckKind.NotRun, null)]
    [InlineData(CrossCheckKind.EmptyDomain, null)]
    public void ACrossCheckedForallRow_ConformsToSchema(CrossCheckKind kind, int? cases)
    {
        var result = new VerificationResult(
            EntryName: "forall_Identity_identity",
            SourceFile: "Billing.trulic",
            Line: 7,
            Column: 3,
            State: kind switch
            {
                CrossCheckKind.Disputed => VerificationState.Failed,
                CrossCheckKind.EmptyDomain => VerificationState.Unverified,
                _ => VerificationState.Verified,
            },
            Message: "cross-checked",
            TargetFunction: "Billing.Identity",
            Reason: kind == CrossCheckKind.Disputed ? VerificationFailureReason.ToolchainDisagreement : null,
            CrossCheck: new CrossCheck(kind, "what ran", cases));

        AssertConformsToSchema(result);
    }

    [Theory]
    [InlineData(VerificationState.Verified)]
    [InlineData(VerificationState.Failed)]
    [InlineData(VerificationState.Unverified)]
    [InlineData(VerificationState.Refused)]
    public void EveryState_SerializesToAnAcceptedString(VerificationState state)
    {
        // The serialized state string must be one the schema's enum admits —
        // catches a state whose serialized spelling drifts from the schema.
        var result = new VerificationResult(
            EntryName: "e", SourceFile: "f.trulic", Line: 1, Column: 1, State: state,
            Reason: state == VerificationState.Verified ? null : VerificationFailureReason.EncoderError,
            Tier: VcTier.Background);

        AssertConformsToSchema(result);
    }

    private static void AssertConformsToSchema(VerificationResult result)
    {
        var json = JsonSerializer.Serialize(result, ResultJsonOptions);
        var node = JsonNode.Parse(json);
        var evaluation = LoadSchema().Evaluate(node, new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = true,
        });

        if (evaluation.IsValid) return;

        var messages = new List<string>();
        foreach (var detail in evaluation.Details)
        {
            if (detail.IsValid || detail.Errors is null) continue;
            foreach (var err in detail.Errors)
                messages.Add($"  {detail.InstanceLocation} ({err.Key}): {err.Value}");
        }
        Assert.Fail(
            "VerificationResult JSON failed schema validation:\n" +
            json + "\n" + string.Join("\n", messages));
    }
}
