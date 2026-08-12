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
    public static IEnumerable<object[]> Cases() =>
        FormatterCorpus.RelativeInputs().Select(relative => new object[] { relative });

    [Theory]
    [MemberData(nameof(Cases))]
    public void Snapshot_MatchesExpected(string relativeInput)
    {
        var source = File.ReadAllText(FormatterCorpus.InputPath(relativeInput));
        var output = Formatter.FormatOrThrow(source, FormattingOptions.Default);

        GoldenFile.AssertMatches(
            FormatterCorpus.ExpectedPath(relativeInput),
            output,
            $"Formatter snapshot drift for {relativeInput}.");
    }
}
