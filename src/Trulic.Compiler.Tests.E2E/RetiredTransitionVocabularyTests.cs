using System.Text.RegularExpressions;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The retired <c>transitions</c> vocabulary of #744 leaves the tree (issue
/// acceptance criteria 2 and 9). Each word is matched as a whole word, the way
/// <c>grep -w</c> matches it, over every tracked file under the roots below.
/// The words are spelled only in <see cref="RetiredTransitionSpellings"/>, so
/// this file names them through it and never matches itself.
/// <para>
/// The allowed places are history and the rename table: the ADRs, the root
/// <c>CHANGELOG.md</c> (outside the roots), the doc-artifact schema changelog,
/// whose earlier entries describe the injected member, and the
/// <c>compile fix</c> rename table itself.
/// </para>
/// <para>
/// The pinned Mermaid bundle is third-party code, not Trulic vocabulary: the
/// vendored file, and each line of the HTML page that inlines a line of it
/// verbatim, is skipped. Every other line of that page is read.
/// </para>
/// </summary>
[Collection(CitationIntegrityTests.TreeMutatingCollection)]
public class RetiredTransitionVocabularyTests
{
    private static readonly string[] Roots =
        ["src/", "docs/", "examples/", "samples/", "stdlib/", "patterns/", "vscode-extension/"];

    private const string RenameTable = "src/Trulic.Compiler/Syntax/RetiredTransitionSpellings.cs";

    private const string VendoredMermaid = "src/Trulic.Cli/Docs/Mermaid/mermaid.min.js";

    [Fact]
    public void TheRetiredBanKeyword_AppearsOnlyInAdrHistoryAndTheRenameTable() =>
        Assert.Equal(
            [],
            Offenders(RetiredTransitionSpellings.Forbidden, path => path == RenameTable || path.StartsWith("docs/adr/", StringComparison.Ordinal)));

    [Fact]
    public void TheRetiredInjectedMember_AppearsOnlyInHistoryAndTheRenameTable() =>
        Assert.Equal(
            [],
            Offenders(RetiredTransitionSpellings.InjectedMember, IsInjectedMemberHistory));

    [Fact]
    public void TheRetiredSynthesizedChannel_AppearsOnlyInHistoryAndTheRenameTable() =>
        Assert.Equal(
            [],
            Offenders(RetiredTransitionSpellings.SynthesizedChannel, IsInjectedMemberHistory));

    private static bool IsInjectedMemberHistory(string path) =>
        path == RenameTable
        || path == "docs/spec/doc-artifact.CHANGELOG.md"
        || path.StartsWith("docs/adr/", StringComparison.Ordinal);

    /// <summary>Every <c>path:line</c> under the roots that spells <paramref name="word"/> outside <paramref name="allowed"/>.</summary>
    private static List<string> Offenders(string word, Func<string, bool> allowed)
    {
        var pattern = new Regex(
            "(?<![A-Za-z0-9_])" + Regex.Escape(word) + "(?![A-Za-z0-9_])",
            RegexOptions.CultureInvariant);
        var offenders = new List<string>();
        var root = GoldenFile.RepoRoot();
        // TrackedFiles answers with absolute paths of files that exist.
        var tracked = CitationIntegrityTests.TrackedFiles()
            .Select(full => (Full: full, Path: Path.GetRelativePath(root, full).Replace('\\', '/')))
            .OrderBy(file => file.Path, StringComparer.Ordinal)
            .ToList();
        Assert.Contains(tracked, file => file.Path == RenameTable);
        var vendored = tracked.Single(file => file.Path == VendoredMermaid);
        var vendoredLines = File.ReadAllLines(vendored.Full).ToHashSet(StringComparer.Ordinal);
        foreach (var (full, path) in tracked)
        {
            if (!Roots.Any(r => path.StartsWith(r, StringComparison.Ordinal)) || allowed(path) || path == VendoredMermaid)
                continue;
            var lines = File.ReadAllLines(full);
            for (var i = 0; i < lines.Length; i++)
                if (pattern.IsMatch(lines[i]) && !vendoredLines.Contains(lines[i]))
                    offenders.Add($"{path}:{i + 1}");
        }
        return offenders;
    }
}
