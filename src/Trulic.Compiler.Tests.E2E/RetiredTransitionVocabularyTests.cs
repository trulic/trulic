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

    /// <summary>
    /// A <c>projection</c> declaration (acceptance criterion 9): a read model
    /// is a shape's <c>transitions</c> block that <c>handles</c> its union.
    /// The word itself still names the idea in prose, so the gate matches the
    /// declaration's head, <c>projection Name handles</c>, at the start of a
    /// line.
    /// <para>
    /// The declaration still parses, so TRULIC2160 can name it, <c>compile
    /// fix</c> can merge it and the formatter keeps it as written (#744 D5).
    /// The files that pin those three paths are listed by name in
    /// <see cref="RetiredProjectionPaths"/>, so a new spelling anywhere else
    /// fails here.
    /// </para>
    /// </summary>
    [Fact]
    public void TheRetiredProjectionDeclaration_AppearsOnlyInHistory() =>
        Assert.Equal(
            [],
            Offenders(
                new Regex(
                    @"^\s*" + Regex.Escape(RetiredTransitionSpellings.Projection) + @"\s+[A-Za-z_][A-Za-z0-9_]*\s+handles(?![A-Za-z0-9_])",
                    RegexOptions.CultureInvariant),
                path => path.StartsWith("docs/adr/", StringComparison.Ordinal) || RetiredProjectionPaths.Contains(path)));

    /// <summary>
    /// The editor grammar holds no prose, so there the bare word is the
    /// declaration: no rule, scope or recovery boundary may name the retired
    /// <c>projection</c> (acceptance criterion 9, issue PR 4: "the grammar
    /// loses the projection body"). The declaration-head pattern above cannot
    /// see a rule name, a scope or a keyword alternation.
    /// </summary>
    [Fact]
    public void TheRetiredProjectionWord_IsNotInTheEditorGrammar() =>
        Assert.Equal(
            [],
            Offenders(
                new Regex(Regex.Escape(RetiredTransitionSpellings.Projection), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
                path => !path.StartsWith("vscode-extension/syntaxes/", StringComparison.Ordinal)));

    /// <summary>
    /// A group of facts is headed by its union's name alone (#744): the
    /// <c>handles</c> head was never released, so it has no migration, and
    /// only the test that pins its parse error spells it at the start of a
    /// line. The retired <c>projection Name handles Union</c> declaration
    /// spells the word mid-line and is held above.
    /// </summary>
    [Fact]
    public void TheRetiredFactGroupHead_AppearsOnlyInHistoryAndItsParseErrorTest() =>
        Assert.Equal(
            [],
            Offenders(
                new Regex(@"^\s*" + Regex.Escape(RetiredTransitionSpellings.Handles) + @"\s+[A-Za-z_]", RegexOptions.CultureInvariant),
                path => path.StartsWith("docs/adr/", StringComparison.Ordinal) || path == RetiredHandlesPath));

    /// <summary>The editor grammar gives the retired head no scope: no rule,
    /// scope or keyword alternation names it.</summary>
    [Fact]
    public void TheRetiredFactGroupHead_IsNotInTheEditorGrammar() =>
        Assert.Equal(
            [],
            Offenders(
                new Regex("(?<![A-Za-z0-9_])" + Regex.Escape(RetiredTransitionSpellings.Handles), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
                path => !path.StartsWith("vscode-extension/syntaxes/", StringComparison.Ordinal)));

    /// <summary>The test that pins the retired head's parse error.</summary>
    private const string RetiredHandlesPath = "src/Trulic.Compiler.Tests/Syntax/FactGroupTests.cs";

    /// <summary>The listed test still spells the retired head.</summary>
    [Fact]
    public void TheRetiredFactGroupHeadPath_StillSpellsTheHead() =>
        Assert.Matches(
            new Regex(@"^\s*" + Regex.Escape(RetiredTransitionSpellings.Handles) + @"\s+[A-Za-z_]", RegexOptions.CultureInvariant | RegexOptions.Multiline),
            File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), RetiredHandlesPath)));

    /// <summary>Each listed file still spells the declaration, so the list
    /// cannot keep a file that no longer needs its place.</summary>
    [Fact]
    public void EveryRetiredProjectionPath_StillSpellsTheDeclaration()
    {
        var root = GoldenFile.RepoRoot();
        var pattern = new Regex(
            @"^\s*" + Regex.Escape(RetiredTransitionSpellings.Projection) + @"\s+[A-Za-z_][A-Za-z0-9_]*\s+handles(?![A-Za-z0-9_])",
            RegexOptions.CultureInvariant | RegexOptions.Multiline);
        Assert.Equal(
            [],
            RetiredProjectionPaths
                .Where(path => !pattern.IsMatch(File.ReadAllText(Path.Combine(root, path))))
                .Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The tests of the paths that keep the retired declaration: its parse
    /// (and the parse errors inside its body), the formatter, and the
    /// <c>compile fix</c> merge.
    /// </summary>
    private static readonly HashSet<string> RetiredProjectionPaths = new(StringComparer.Ordinal)
    {
        // The parse path TRULIC2160 and `compile fix` read.
        "src/Trulic.Compiler.Tests/Syntax/NegativeParserTests.cs",
        "src/Trulic.Compiler.Tests/Syntax/ParseDiagTests.cs",
        "src/Trulic.Compiler.Tests/Syntax/ParserErrorPathTests.cs",
        "src/Trulic.Compiler.Tests/Syntax/ParserTests.cs",
        "src/Trulic.Compiler.Tests/Syntax/VerifyForallRemovedKeywordTests.cs",
        // The formatter keeps the declaration as written.
        "src/Trulic.Compiler.Tests/Formatting/FormatterTests.cs",
        "src/Trulic.Compiler.Tests/Formatting/Snapshots/comments/nested-row-owners.expected.trulic",
        "src/Trulic.Compiler.Tests/Formatting/Snapshots/comments/nested-row-owners.input.trulic",
        "src/Trulic.Compiler.Tests/Formatting/Snapshots/declaration-kinds/all-kinds.expected.trulic",
        "src/Trulic.Compiler.Tests/Formatting/Snapshots/declaration-kinds/all-kinds.input.trulic",
        "src/Trulic.Compiler.Tests/Formatting/Snapshots/empty-and-extern/extern-module.expected.trulic",
        "src/Trulic.Compiler.Tests/Formatting/Snapshots/empty-and-extern/extern-module.input.trulic",
        // The `compile fix` merge.
        "src/Trulic.Compiler.Tests/Formatting/ProjectionMergeFixTests.cs",
        "src/Trulic.Cli.Tests/CompileFixCommandTests.cs",
    };

    private static bool IsInjectedMemberHistory(string path) =>
        path == RenameTable
        || path == "docs/spec/doc-artifact.CHANGELOG.md"
        || path.StartsWith("docs/adr/", StringComparison.Ordinal);

    /// <summary>Every <c>path:line</c> under the roots that spells <paramref name="word"/> outside <paramref name="allowed"/>.</summary>
    private static List<string> Offenders(string word, Func<string, bool> allowed) =>
        Offenders(
            new Regex("(?<![A-Za-z0-9_])" + Regex.Escape(word) + "(?![A-Za-z0-9_])", RegexOptions.CultureInvariant),
            allowed);

    /// <summary>Every <c>path:line</c> under the roots that <paramref name="pattern"/> matches outside <paramref name="allowed"/>.</summary>
    private static List<string> Offenders(Regex pattern, Func<string, bool> allowed)
    {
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
