using System.IO;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Config;

/// <summary>
/// The one source rule (#922) and the system around it: which files under a
/// root are sources, which layouts are errors, and where the walk up to the
/// root stops.
/// </summary>
public sealed class TrulicSourcesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-sources-" + Guid.NewGuid().ToString("N"));

    public TrulicSourcesTests()
    {
        // The .git folder stops every walk here, so no file above the temp
        // folder can join a test's system.
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Write(string relativePath, string content = "module M\n")
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private static List<SourceGlob> Globs(params string[] patterns) =>
        [.. patterns.Select(p => SourceGlob.TryParse(p, out _)!)];

    private List<string> Relative(IEnumerable<string> sources) =>
        [.. sources.Select(s => TrulicSources.RelativeToRoot(_root, s)!)];

    [Fact]
    public void Scan_TakesEveryTrulicFile_SkipsBuildFolders_AndSortsOrdinally()
    {
        Write("b/B.trulic");
        Write("A.trulic");
        Write("a/Z.trulic");
        Write("a/notes.md");
        Write("bin/Skip.trulic");
        Write("src/obj/Skip.trulic");
        Write(".git/Skip.trulic");
        Write("web/node_modules/pkg/Skip.trulic");
        Write("binary/Kept.trulic");

        var scan = TrulicSources.Scan(_root, [], configPath: null);

        Assert.Empty(scan.Diagnostics);
        Assert.Equal(["A.trulic", "a/Z.trulic", "b/B.trulic", "binary/Kept.trulic"], Relative(scan.Sources));
    }

    [Fact]
    public void Scan_DropsExcludedFiles()
    {
        Write("domain/Orders.trulic");
        Write("samples/bad/Broken.trulic");
        Write("samples/bad/deep/Broken.trulic");

        var scan = TrulicSources.Scan(_root, Globs("samples/bad/**"), Path.Combine(_root, "trulic.json"));

        Assert.Empty(scan.Diagnostics);
        Assert.Equal(["domain/Orders.trulic"], Relative(scan.Sources));
    }

    [Fact]
    public void Scan_AnExcludeGlobThatMatchesNothing_IsAnError()
    {
        Write("domain/Orders.trulic");
        var config = Path.Combine(_root, "trulic.json");

        var scan = TrulicSources.Scan(_root, Globs("domain/**", "sample/bad/**"), config);

        var diagnostic = Assert.Single(scan.Diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigInvalidExclude, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"Exclude glob 'sample/bad/**' in '{config}' matches no .trulic file and no trulic.json under '{_root}'. Remove it, or fix the glob.",
            diagnostic.Message);
    }

    [Fact]
    public void Scan_ANestedTrulicJsonNoGlobMatches_IsAnError()
    {
        Write("domain/Orders.trulic");
        Write("tools/trulic.json", "{}");
        Write("tools/Tool.trulic");
        var config = Path.Combine(_root, "trulic.json");

        var scan = TrulicSources.Scan(_root, [], config);

        var diagnostic = Assert.Single(scan.Diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigNestedRoot, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"'tools/trulic.json' is a second trulic.json inside the root '{_root}'. Add an exclude glob that matches it to '{config}': that leaves its whole directory to it as a root of its own. Or delete it.",
            diagnostic.Message);
    }

    [Fact]
    public void Scan_ANestedTrulicJsonUnderAnExcludeGlob_IsARootOfItsOwn()
    {
        Write("trulic.json", """{ "exclude": ["tools/**"] }""");
        Write("domain/Orders.trulic");
        Write("tools/trulic.json", "{}");
        Write("tools/Tool.trulic");

        var outer = TrulicRoot.Find(Path.Combine(_root, "domain"));
        var inner = TrulicRoot.Find(Path.Combine(_root, "tools"));

        Assert.NotNull(outer);
        Assert.Empty(outer.Diagnostics);
        Assert.Equal(["domain/Orders.trulic"], Relative(outer.Sources));
        Assert.NotNull(inner);
        Assert.Equal(Path.Combine(_root, "tools"), inner.Directory);
        Assert.Equal(["tools/Tool.trulic"], Relative(inner.Sources));
    }

    [Fact]
    public void Scan_AnExcludeThatNamesOnlyTheNestedTrulicJson_LeavesItsWholeDirectory()
    {
        // The glob names the nested root's trulic.json alone. Its directory is
        // that root's, so none of its files is the outer system's too.
        Write("trulic.json", """{ "exclude": ["tools/trulic.json"] }""");
        Write("domain/Orders.trulic");
        Write("tools/trulic.json", "{}");
        Write("tools/Tool.trulic");
        Write("tools/deep/Deep.trulic");

        var outer = TrulicRoot.Find(Path.Combine(_root, "domain"));
        var inner = TrulicRoot.Find(Path.Combine(_root, "tools"));

        Assert.NotNull(outer);
        Assert.Empty(outer.Diagnostics);
        Assert.Equal(["domain/Orders.trulic"], Relative(outer.Sources));
        Assert.NotNull(inner);
        Assert.Equal(["tools/Tool.trulic", "tools/deep/Deep.trulic"], Relative(inner.Sources));
    }

    [Theory]
    [InlineData("tools/Tool.trulic", false)]
    [InlineData("tools/deep/Deep.trulic", false)]
    [InlineData("toolsmith/Kept.trulic", true)]
    [InlineData("domain/Orders.trulic", true)]
    public void IsSource_DropsTheDirectoryOfAnExcludedNestedTrulicJson(string relativePath, bool expected) =>
        Assert.Equal(expected, TrulicSources.IsSource(
            relativePath, Globs("tools/trulic.json"), config => config is "tools/trulic.json"));

    [Fact]
    public void IsSource_AGlobOverATrulicJsonThatIsNotThere_DropsNothing() =>
        Assert.True(TrulicSources.IsSource("tools/Tool.trulic", Globs("tools/trulic.json"), _ => false));

    [Fact]
    public void Scan_WithNoRoot_ReportsNoNestedRoot()
    {
        // The language server scans an open folder with no trulic.json above
        // it; that folder has no layout to break.
        Write("A.trulic");
        Write("tools/trulic.json", "{}");

        var scan = TrulicSources.Scan(_root, [], configPath: null);

        Assert.Empty(scan.Diagnostics);
        Assert.Equal(["A.trulic"], Relative(scan.Sources));
    }

    [Fact]
    public void Scan_DoesNotFollowADirectoryLink()
    {
        var outside = Path.Combine(Path.GetTempPath(), "trulic-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Outside.trulic"), "module Outside\n");
        try
        {
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(_root, "linked"), outside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows needs a privilege to create a link; the rule is the
                // same, and the Linux and macOS runs pin it.
                return;
            }
            Write("A.trulic");

            var scan = TrulicSources.Scan(_root, [], configPath: null);

            Assert.Equal(["A.trulic"], Relative(scan.Sources));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Theory]
    [InlineData("domain/Orders.trulic", true)]
    [InlineData("samples/bad/Broken.trulic", false)]
    [InlineData("src/bin/Debug/Copied.trulic", false)]
    [InlineData("obj/Copied.trulic", false)]
    [InlineData("node_modules/x/Copied.trulic", false)]
    [InlineData("binary/Kept.trulic", true)]
    public void IsSource_AppliesTheSkipListAndTheGlobs(string relativePath, bool expected) =>
        Assert.Equal(expected, TrulicSources.IsSource(relativePath, Globs("samples/bad/**")));

    [Fact]
    public void RelativeToRoot_UsesForwardSlashes_AndRefusesAFileOutsideTheRoot()
    {
        Assert.Equal("a/b/C.trulic", TrulicSources.RelativeToRoot(_root, Path.Combine(_root, "a", "b", "C.trulic")));
        Assert.Null(TrulicSources.RelativeToRoot(_root, Path.Combine(Path.GetTempPath(), "Elsewhere.trulic")));
        // A sibling whose name starts with the root's name is not under it.
        Assert.Null(TrulicSources.RelativeToRoot(_root, _root + "-sibling" + Path.DirectorySeparatorChar + "X.trulic"));
    }

    [Fact]
    public void Find_WalksUpToTheFirstTrulicJson()
    {
        Write("trulic.json", "{}");
        Write("a/b/C.trulic");

        var system = TrulicRoot.Find(Path.Combine(_root, "a", "b"));

        Assert.NotNull(system);
        Assert.Equal(_root, system.Directory);
        Assert.Equal(Path.Combine(_root, "trulic.json"), system.ConfigPath);
        Assert.Equal(["a/b/C.trulic"], Relative(system.Sources));
    }

    [Fact]
    public void Find_StopsAtTheFolderThatHoldsGit()
    {
        // A trulic.json above the repository is not this repository's root.
        var above = Path.Combine(Path.GetTempPath(), "trulic-above-" + Guid.NewGuid().ToString("N"));
        var repository = Path.Combine(above, "repo");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        Directory.CreateDirectory(Path.Combine(repository, "domain"));
        File.WriteAllText(Path.Combine(above, "trulic.json"), "{}");
        try
        {
            Assert.Null(TrulicRoot.Find(Path.Combine(repository, "domain")));
        }
        finally
        {
            Directory.Delete(above, recursive: true);
        }
    }

    [Fact]
    public void Find_StopsAtAFolderThatHoldsAGitFile()
    {
        // A worktree or a submodule: .git is a file there, not a folder.
        var above = Path.Combine(Path.GetTempPath(), "trulic-above-" + Guid.NewGuid().ToString("N"));
        var checkout = Path.Combine(above, "checkout");
        Directory.CreateDirectory(Path.Combine(checkout, "domain"));
        File.WriteAllText(Path.Combine(checkout, ".git"), "gitdir: /elsewhere/.git/worktrees/checkout\n");
        File.WriteAllText(Path.Combine(above, "trulic.json"), "{}");
        try
        {
            Assert.Null(TrulicRoot.Find(Path.Combine(checkout, "domain")));
        }
        finally
        {
            Directory.Delete(above, recursive: true);
        }
    }

    [Fact]
    public void Open_AConfigWithAnInvalidExclude_IsNotScanned()
    {
        Write("trulic.json", """{ "exclude": ["!samples/**"] }""");
        Write("A.trulic");

        var system = TrulicRoot.Find(_root);

        Assert.NotNull(system);
        Assert.True(system.HasErrors);
        Assert.Empty(system.Sources);
        var diagnostic = Assert.Single(system.Diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigInvalidExclude, diagnostic.Code);
    }

    [Fact]
    public void Open_AScanError_LeavesNoSources()
    {
        Write("trulic.json", """{ "exclude": ["nothing/**"] }""");
        Write("A.trulic");

        var system = TrulicRoot.Find(_root);

        Assert.NotNull(system);
        Assert.True(system.HasErrors);
        Assert.Empty(system.Sources);
    }

    [Fact]
    public void Open_ARootWithNoSource_IsTrulic4014()
    {
        // A gate that passes on zero sources reports green for an emptied or
        // renamed domain folder, so an empty root is an error.
        Write("trulic.json", "{}");

        var system = TrulicRoot.Find(_root);

        Assert.NotNull(system);
        Assert.True(system.HasErrors);
        var diagnostic = Assert.Single(system.Diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigNoSources, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"The root '{_root}' holds no .trulic file. Add a module under it, "
            + $"or check the exclude globs in '{Path.Combine(_root, "trulic.json")}'.",
            diagnostic.Message);
    }

    [Fact]
    public void Open_ARootWhoseEverySourceIsExcluded_IsTrulic4014()
    {
        Write("trulic.json", """{ "exclude": ["samples/**"] }""");
        Write("samples/A.trulic");

        var system = TrulicRoot.Find(_root);

        Assert.NotNull(system);
        var diagnostic = Assert.Single(system.Diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigNoSources, diagnostic.Code);
    }

    [Fact]
    public void Open_ARootWithOneSource_IsNotTrulic4014()
    {
        Write("trulic.json", "{}");
        Write("A.trulic");

        var system = TrulicRoot.Find(_root);

        Assert.NotNull(system);
        Assert.False(system.HasErrors);
        Assert.Empty(system.Diagnostics);
        Assert.Single(system.Sources);
    }
}
