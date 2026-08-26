using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The vendored copy of GitHub's workflow schema, and every key it defines at
/// the surfaces the crash-dump gate reads. Backs the arrival check in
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
/// <b>What the copy cannot promise.</b> Drift from the live schema is not
/// visible without fetching it, and nothing here fetches during a test run. So
/// the copy promises that it is the reviewed one, that its keys are the pinned
/// ones, and that it is no older than <see cref="StaleAfterDays"/> days. It
/// promises nothing about what upstream says today. The age bound is the proxy,
/// and it is set against a measured arrival rate rather than a guess: six
/// key-set changes in the first eight months of 2026 (#846).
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
    /// How long the copy may stand before it must be re-fetched. A key-set
    /// change arrived about every forty days through 2026, so a copy this old
    /// is a few arrivals behind at worst, and the arrival pin names each one
    /// the moment it is refreshed.
    /// </summary>
    public const int StaleAfterDays = 120;

    /// <summary>The surfaces this reader takes keys from, and where each lives.</summary>
    /// <remarks>
    /// <c>workflow</c> and <c>reusable-job</c> have no counterpart in the gate:
    /// the gate reads no workflow key by name, and a job that calls a reusable
    /// workflow carries no steps, so it is never gated. They are here to be
    /// noticed, not to be refused.
    /// </remarks>
    private static readonly (string Surface, string[] Path)[] Surfaces =
    [
        ("workflow", []),
        ("job", ["definitions", "normalJob"]),
        ("reusable-job", ["definitions", "reusableWorkflowCallJob"]),
        ("step", ["definitions", "step"]),
        ("container", ["definitions", "jobContainer"]),
    ];

    public static string Path() =>
        System.IO.Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "WorkflowSchema",
            "github-workflow.json");

    /// <summary>SHA-256 of the copy on disk, lowercase hex.</summary>
    public static string DigestOnDisk() =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path())));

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
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path()));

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
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path()));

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
