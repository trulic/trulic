using System.IO;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// Per-rule snapshot harness for the formatter (#218). Each style rule owns a
/// folder under <c>Formatting/Snapshots/</c> with <c>.input.trulic</c> /
/// <c>.expected.trulic</c> pairs; the test formats the input and compares to
/// the committed expected output. Regenerate intentional changes with
/// <c>UPDATE_GOLDENS=1</c>, then review the diff.
/// </summary>
public class FormatterSnapshotTests
{
    private static string SnapshotsDir =>
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Formatting", "Snapshots");

    public static IEnumerable<object[]> Cases()
    {
        var dir = SnapshotsDir;
        if (!Directory.Exists(dir))
            yield break;
        foreach (var input in Directory.GetFiles(dir, "*.input.trulic", SearchOption.AllDirectories)
                     .OrderBy(f => f, System.StringComparer.Ordinal))
        {
            yield return new object[] { Path.GetRelativePath(dir, input) };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Snapshot_MatchesExpected(string relativeInput)
    {
        var inputPath = Path.Combine(SnapshotsDir, relativeInput);
        var expectedPath = string.Concat(
            inputPath.AsSpan(0, inputPath.Length - ".input.trulic".Length), ".expected.trulic");

        var source = File.ReadAllText(inputPath);
        var output = Formatter.FormatOrThrow(source, FormattingOptions.Default);

        GoldenFile.AssertMatches(expectedPath, output, $"Formatter snapshot drift for {relativeInput}.");
    }
}
