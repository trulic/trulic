using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The vendored copy of SchemaStore's workflow schema, and every key it defines
/// on a job and on a step. Backs
/// <see cref="WorkflowDraftGateTests.EverySchemaKey_IsAnsweredOrRefused"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DraftProofJob.RecognizedKeys"/> answers a key this repo USES. A
/// key that has arrived upstream and nobody here has written reaches no
/// committed workflow, so no file can raise it. This copy is the other half.
/// </para>
/// <para>
/// <b>The copy is verbatim, and nothing here curates it.</b> The keys are read
/// out of the file, so no key is dropped by opinion, and <see cref="Digest"/>
/// pins the bytes.
/// </para>
/// <para>
/// <b>The copy is not GitHub's, and no refresh makes it so.</b> SchemaStore is
/// a community project that transcribes GitHub's documented workflow syntax;
/// the file's own <c>$id</c> says so. A key GitHub ships that SchemaStore has
/// not transcribed yet produces no key here, so the arrival check stays green
/// and says nothing.
/// </para>
/// <para>
/// <b>What the copy cannot promise.</b> Nothing here fetches during a test
/// run. So the copy promises that it is the reviewed one and that the recorded
/// fetch date is no older than <see cref="StaleAfterDays"/> days. It promises
/// nothing about what upstream says today. The date is a report, not a
/// measurement: a bare edit of <see cref="FetchedOn"/> passes too.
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
    /// a guess, at a few arrivals on that rate.
    /// </summary>
    public const int StaleAfterDays = 120;

    /// <summary>The surfaces this reader takes keys from, and where each lives.</summary>
    private static readonly (string Surface, string[] Path)[] Surfaces =
    [
        ("job", ["definitions", "normalJob"]),
        ("step", ["definitions", "step"]),
    ];

    /// <summary>The vendored copy on disk.</summary>
    public static string CopyOnDisk() =>
        Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "WorkflowSchema",
            "github-workflow.json");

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
