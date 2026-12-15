using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The formatter's snapshot corpus: every <c>*.input.trulic</c> under
/// <c>Formatting/Snapshots/</c>, plus the parse of each one. Three gates read
/// this same corpus: the per-rule golden
/// (<c>FormatterSnapshotTests</c>), the round-trip
/// (<see cref="FormatterCorpusRoundTripTests"/>) and the node-kind convergence
/// gate (<c>FormatterNodeKindCoverageTests</c>). A fixture added for one
/// gate is thus exercised by all three.
/// </summary>
internal static class FormatterCorpus
{
    public static string SnapshotsDir =>
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Formatting", "Snapshots");

    /// <summary>Every fixture's path, relative to <see cref="SnapshotsDir"/>.</summary>
    public static IEnumerable<string> RelativeInputs()
    {
        var dir = SnapshotsDir;
        if (!Directory.Exists(dir))
            yield break;
        foreach (var input in Directory.GetFiles(dir, "*.input.trulic", SearchOption.AllDirectories)
                     .OrderBy(f => f, StringComparer.Ordinal))
        {
            yield return Path.GetRelativePath(dir, input);
        }
    }

    public static string InputPath(string relativeInput) => Path.Combine(SnapshotsDir, relativeInput);

    public static string ExpectedPath(string relativeInput)
    {
        var input = InputPath(relativeInput);
        return string.Concat(input.AsSpan(0, input.Length - ".input.trulic".Length), ".expected.trulic");
    }

    /// <summary>
    /// Parses a fixture, failing the calling test on any lex/parse error — a
    /// fixture the parser cannot read would silently contribute no node kinds
    /// to the convergence gate.
    /// </summary>
    public static ModuleDecl Parse(string source, string what)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.True(module is not null && diagnostics.Count == 0,
            $"{what} does not parse cleanly: "
            + (diagnostics.Count > 0 ? diagnostics[0].Message : string.Empty));
        return module!;
    }

    /// <summary>
    /// One parsed view of each CST view kind the corpus contains, keyed by the
    /// kind's type name.
    /// </summary>
    public static IReadOnlyDictionary<string, SyntaxView> NodesByKind()
    {
        var specimens = new Dictionary<string, SyntaxView>(StringComparer.Ordinal);
        var fixtures = RelativeInputs().ToList();
        Assert.NotEmpty(fixtures);

        foreach (var relative in fixtures)
        {
            var source = File.ReadAllText(InputPath(relative));
            foreach (var view in Walk(Parse(source, relative)))
                specimens.TryAdd(view.GetType().Name, view);
        }
        return specimens;
    }

    /// <summary>Every syntax view of a module, the module itself included.</summary>
    public static IEnumerable<SyntaxView> Walk(ModuleDecl module) => Walk(module.Syntax.Node);

    /// <summary>Every syntax view in the subtree rooted at <paramref name="root"/>.</summary>
    public static IEnumerable<SyntaxView> Walk(SyntaxView root) => Walk(root.Node);

    /// <summary>Every syntax view in the subtree rooted at <paramref name="root"/>.</summary>
    public static IEnumerable<SyntaxView> Walk(SyntaxNode root)
    {
        if (SyntaxView.Of(root) is { } rootView)
            yield return rootView;
        foreach (var node in root.DescendantNodes())
        {
            if (SyntaxView.Of(node) is { } view)
                yield return view;
        }
    }
}
