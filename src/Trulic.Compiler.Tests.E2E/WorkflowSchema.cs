using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The vendored copy of SchemaStore's workflow schema, and every key it defines
/// at the surfaces the crash-dump gate reads. Backs the arrival check in
/// <see cref="WorkflowCrashDumpTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// <c>WorkflowCrashDumps.RecognizedKeys</c> answers a key this repo USES. A key
/// that has arrived upstream and nobody here has written reaches no committed
/// workflow, so no file can raise it. This copy is the other half.
/// </para>
/// <para>
/// <b>The copy is verbatim, and nothing here curates it.</b> The key sets are
/// read out of the file, so no key is dropped by opinion:
/// <see cref="Digest"/> pins the bytes, and the keys are pinned by name in the
/// test class.
/// </para>
/// <para>
/// <b>The copy is not GitHub's, and no refresh makes it so.</b> SchemaStore is
/// a community project that transcribes GitHub's documented workflow syntax;
/// the file's own <c>$id</c> says so. A key GitHub ships that SchemaStore has
/// not transcribed yet produces no key here, so the arrival check stays green
/// and says nothing. That gap is not time, and refreshing daily would not close
/// it: the copy is a different document, not an old one.
/// </para>
/// <para>
/// <b>What the copy cannot promise.</b> Drift from the live schema is not
/// visible without fetching it, and nothing here fetches during a test run. So
/// the copy promises that it is the reviewed one, that its keys are the pinned
/// ones, and that the recorded fetch date is no older than
/// <see cref="StaleAfterDays"/> days. It promises nothing about what upstream
/// says today, and nothing about what GitHub says at all.
/// </para>
/// <para>
/// <b>The date is a report, not a measurement.</b> A refresh that returns
/// identical bytes and a bare edit of <see cref="FetchedOn"/> leave the same
/// two constants behind, so nothing offline can tell them apart. The age bound
/// is worth having anyway, and it is worth saying that this is what it checks.
/// </para>
/// </remarks>
internal static class WorkflowSchema
{
    /// <summary>Where the copy came from. A refresh re-fetches this URL.</summary>
    public const string SourceUrl = "https://json.schemastore.org/github-workflow.json";

    /// <summary>The day the copy was fetched, UTC, as <c>yyyy-MM-dd</c>.</summary>
    public const string FetchedOn = "2026-08-26";

    /// <summary>SHA-256 of the copy, lowercase hex.</summary>
    public const string Digest = "df76df76d282228d7139d282af094391413133c1aa0336ab5c05b4e2d67f495c";

    /// <summary>
    /// How long the recorded fetch date may stand before the copy must be
    /// re-fetched. It is set against the arrival rate #846 measures rather than
    /// a guess, at a few arrivals on that rate. Nothing here re-takes the
    /// measurement, and arrivals burst, so it bounds the date and not the
    /// distance from upstream.
    /// </summary>
    public const int StaleAfterDays = 120;

    /// <summary>The surfaces this reader takes keys from, and where each lives.</summary>
    /// <remarks>
    /// <c>workflow</c> and <c>reusable-job</c> have no counterpart in the gate:
    /// the gate reads no workflow key by name, and a job that calls a reusable
    /// workflow carries no steps, so it is never gated. They are here to be
    /// noticed, not to be refused.
    /// <para>
    /// The two job forms are named here and derived by <see cref="JobForms"/>,
    /// so a third form the schema grows fails rather than going unvisited.
    /// </para>
    /// </remarks>
    private static readonly (string Surface, string[] Path)[] Surfaces =
    [
        ("workflow", []),
        ("job", ["definitions", "normalJob"]),
        ("reusable-job", ["definitions", "reusableWorkflowCallJob"]),
        ("step", ["definitions", "step"]),
        ("container", ["definitions", "jobContainer"]),
    ];

    /// <summary>The vendored copy on disk.</summary>
    public static string CopyOnDisk() =>
        Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "WorkflowSchema",
            "github-workflow.json");

    /// <summary>
    /// The job forms the schema allows under <c>jobs</c>, by definition name.
    /// </summary>
    /// <remarks>
    /// <see cref="Surfaces"/> names two of them. A form the schema adds carries
    /// keys nobody here has seen, and enumerating the forms would leave the new
    /// one unvisited while every other check stayed green.
    /// <para>
    /// A form written inline rather than as a named definition has no name to
    /// return. It answers <see cref="UnnamedForm"/> rather than dropping out,
    /// because a form this reader cannot name is the one it certainly does not
    /// read.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> JobForms()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(CopyOnDisk()));

        if (Node(document.RootElement, ["properties", "jobs", "patternProperties"])
            is not { ValueKind: JsonValueKind.Object } patterns)
        {
            return [];
        }

        return patterns.EnumerateObject()
            .SelectMany(pattern => Alternatives(pattern.Value))
            .Select(DefinitionName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    private static List<JsonElement> Alternatives(JsonElement node) =>
        node.TryGetProperty("oneOf", out var oneOf) && oneOf.ValueKind == JsonValueKind.Array
            ? oneOf.EnumerateArray().ToList()
            : [node];

    /// <summary>What a job form is called, or <see cref="UnnamedForm"/>.</summary>
    private static string DefinitionName(JsonElement node) =>
        node.TryGetProperty("$ref", out var reference)
        && reference.GetString() is { } target
        && target.StartsWith("#/definitions/", StringComparison.Ordinal)
            ? target["#/definitions/".Length..]
            : UnnamedForm;

    /// <summary>Stands for a job form written inline, with no definition to name.</summary>
    public const string UnnamedForm = "(a job form written inline)";

    /// <summary>
    /// The step properties that carry steps of their own, by name. A step
    /// nested under one of these is not a step of the job's own sequence.
    /// </summary>
    /// <remarks>
    /// The crash-dump gate places a <c>dotnet test</c> among the job's flat
    /// steps and refuses one it cannot place there (#847). Which keys can nest
    /// is the schema's question, not the gate's, so it is asked here: a nesting
    /// key the schema grows fails the test that pins this set rather than
    /// quietly moving another command out of the gate's reach.
    /// <para>
    /// A property nests when its own subschema, or its array items, points at
    /// the step definition. Following the reference by name reaches a property
    /// spelled either way without knowing which is used today.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> StepKeysThatNestSteps()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(CopyOnDisk()));

        // Guarded on the kind at every hop, so schema drift shows up as a
        // pinned-set mismatch rather than as an exception from this reader. A
        // step definition that became a boolean schema or a bare reference
        // would otherwise throw here while every other reader in this file
        // answered empty.
        if (Node(document.RootElement, ["definitions", "step"])
                is not { ValueKind: JsonValueKind.Object } step
            || !step.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return properties.EnumerateObject()
            .Where(property => PointsAtAStep(property.Value))
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    /// <remarks>
    /// The alternatives are read from <c>oneOf</c> here rather than through
    /// <see cref="Alternatives"/>, which answers <c>[node]</c> when there is no
    /// <c>oneOf</c> — recursing on that would not terminate. A schema that is a
    /// boolean rather than an object answers false and stops.
    /// </remarks>
    private static bool PointsAtAStep(JsonElement node) =>
        node.ValueKind == JsonValueKind.Object
        && (DefinitionName(node) == "step"
            || (node.TryGetProperty("items", out var items) && PointsAtAStep(items))
            || (node.TryGetProperty("oneOf", out var alternatives)
                && alternatives.ValueKind == JsonValueKind.Array
                && alternatives.EnumerateArray().Any(PointsAtAStep)));

    /// <summary>SHA-256 of the copy on disk, lowercase hex.</summary>
    public static string DigestOnDisk() =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(CopyOnDisk())));

    /// <summary>Days between the day the copy was fetched and today, UTC.</summary>
    public static int AgeInDays() =>
        DateOnly.FromDateTime(System.DateTime.UtcNow).DayNumber
        - DateOnly.ParseExact(FetchedOn, "yyyy-MM-dd").DayNumber;

    /// <summary>
    /// Every key the schema defines, as <c>surface:key</c>, sorted. Read out of
    /// the copy, never listed here.
    /// </summary>
    public static IReadOnlyList<string> DeclaredKeys()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(CopyOnDisk()));

        return Surfaces
            .SelectMany(surface => Properties(document.RootElement, surface.Path)
                .Select(key => surface.Surface + ":" + key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The surfaces whose key list the schema does NOT close. On such a surface
    /// the keys above are a sample rather than the whole set, and the arrival
    /// check promises less than it reads.
    /// </summary>
    /// <remarks>
    /// Two ways to be open, and <c>additionalProperties: false</c> only answers
    /// the first. A <c>patternProperties</c> block accepts a whole family of
    /// keys by shape, and those keys are named nowhere for this reader to take
    /// them from, so a surface carrying one is open however its
    /// <c>additionalProperties</c> reads.
    /// </remarks>
    public static IReadOnlyList<string> SurfacesThatAcceptAnyOtherKey()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(CopyOnDisk()));

        return Surfaces
            .Where(surface => Node(document.RootElement, surface.Path) is not { } node
                || !node.TryGetProperty("additionalProperties", out var extra)
                || extra.ValueKind != JsonValueKind.False
                || node.TryGetProperty("patternProperties", out _))
            .Select(surface => surface.Surface)
            .ToList();
    }

    private static IEnumerable<string> Properties(JsonElement root, string[] path) =>
        Node(root, path) is { } node && node.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject().Select(property => property.Name)
            : [];

    private static JsonElement? Node(JsonElement root, string[] path)
    {
        var node = root;
        foreach (var segment in path)
        {
            if (!node.TryGetProperty(segment, out var child))
            {
                return null;
            }

            node = child;
        }

        return node;
    }
}
