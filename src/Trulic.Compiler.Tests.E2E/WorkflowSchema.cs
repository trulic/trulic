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
/// GitHub has added that nobody here has written yet reaches no committed
/// workflow, so no file can raise it. That is the limit #815 stated of its own
/// key reader, and this copy is the other half of it.
/// </para>
/// <para>
/// <b>The copy is verbatim, and nothing here curates it.</b> The key sets are
/// read out of the file, so a key cannot be dropped by opinion. #815's
/// objection to vendoring was a hand-kept list of which keys matter, and the
/// answer is that this list is not kept by hand: <see cref="Digest"/> pins the
/// bytes, and the keys are pinned by name in the test class.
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
    /// re-fetched. It is set against a measured rate rather than a guess: six
    /// key-set changes in the first eight months of 2026 (#846), about one
    /// every forty days, so a copy this old is around three arrivals behind on
    /// that rate. Arrivals burst, so it is a rate and not a bound.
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
            .Where(name => name is not null)
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    private static List<JsonElement> Alternatives(JsonElement node) =>
        node.TryGetProperty("oneOf", out var oneOf) && oneOf.ValueKind == JsonValueKind.Array
            ? oneOf.EnumerateArray().ToList()
            : [node];

    private static string? DefinitionName(JsonElement node) =>
        node.TryGetProperty("$ref", out var reference)
        && reference.GetString() is { } target
        && target.StartsWith("#/definitions/", StringComparison.Ordinal)
            ? target["#/definitions/".Length..]
            : null;

    /// <summary>SHA-256 of the copy on disk, lowercase hex.</summary>
    public static string DigestOnDisk() =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(CopyOnDisk())));

    /// <summary>Days between the day the copy was fetched and today, UTC.</summary>
    public static int AgeInDays() =>
        DateOnly.FromDateTime(DateTime.UtcNow).DayNumber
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
    /// The surfaces whose key list the schema does NOT close, by declaring
    /// <c>additionalProperties</c> anything but <c>false</c>. On such a surface
    /// the keys above are a sample rather than the whole set, and the arrival
    /// check promises less than it reads.
    /// </summary>
    public static IReadOnlyList<string> SurfacesThatAcceptAnyOtherKey()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(CopyOnDisk()));

        return Surfaces
            .Where(surface => Node(document.RootElement, surface.Path) is not { } node
                || !node.TryGetProperty("additionalProperties", out var extra)
                || extra.ValueKind != JsonValueKind.False)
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
