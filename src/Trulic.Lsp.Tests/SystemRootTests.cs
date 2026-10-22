using System.IO;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Tests;

/// <summary>
/// The language server opens the system its folder belongs to (#922): the
/// root is the folder of the first <c>trulic.json</c> at or above the open
/// folder, and the disk documents are the sources the CLI's own rule finds
/// there. With no root, the open folder and the defaults.
/// </summary>
public sealed class SystemRootTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-lsp-system-" + Guid.NewGuid().ToString("N"));

    public SystemRootTests()
    {
        // The .git folder stops the walk, so nothing above the temp folder is read.
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Write(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private static string Module(string name) => $"module {name}\n\ntype Money: Decimal\n";

    private static List<string> ModuleNames(TrulicWorkspace workspace) =>
        [.. workspace.GetAllModules().Select(m => m.Name).Order(StringComparer.Ordinal)];

    [Fact]
    public void ResolveSystemRoot_IsTheFolderOfTheTrulicJsonAbove()
    {
        Write("trulic.json", "{}");
        Directory.CreateDirectory(Path.Combine(_root, "domain", "billing"));

        Assert.Equal(_root, TrulicLanguageServer.ResolveSystemRoot(Path.Combine(_root, "domain", "billing")));
    }

    [Fact]
    public void ResolveSystemRoot_WithNoTrulicJson_IsTheOpenFolder()
    {
        var folder = Path.Combine(_root, "domain");
        Directory.CreateDirectory(folder);

        Assert.Equal(folder, TrulicLanguageServer.ResolveSystemRoot(folder));
        Assert.Null(TrulicLanguageServer.ResolveSystemRoot(null));
    }

    [Fact]
    public void InitializeRoot_LoadsOnlyTheSourcesTheRootHolds()
    {
        Write("domain/Orders.trulic", Module("Sys.Orders"));
        Write("samples/bad/Broken.trulic", Module("Sys.Broken"));
        Write("src/bin/Debug/Copied.trulic", Module("Sys.Copied"));
        var exclude = new[] { Trulic.Compiler.Config.SourceGlob.TryParse("samples/bad/**", out _)! };

        var workspace = new TrulicWorkspace();
        var diagnostics = workspace.InitializeRoot(_root, exclude, Path.Combine(_root, "trulic.json"));

        Assert.Empty(diagnostics);
        Assert.Equal(["Sys.Orders"], ModuleNames(workspace));
        Assert.True(workspace.IsSourcePath(Path.Combine(_root, "domain", "New.trulic")));
        Assert.False(workspace.IsSourcePath(Path.Combine(_root, "samples", "bad", "New.trulic")));
        Assert.False(workspace.IsSourcePath(Path.Combine(_root, "src", "obj", "New.trulic")));
        Assert.False(workspace.IsSourcePath(Path.Combine(Path.GetTempPath(), "Elsewhere.trulic")));
    }

    [Fact]
    public void InitializeRoot_ReturnsTheScanErrors()
    {
        Write("domain/Orders.trulic", Module("Sys.Orders"));
        var config = Path.Combine(_root, "trulic.json");
        var exclude = new[] { Trulic.Compiler.Config.SourceGlob.TryParse("nothing/**", out _)! };

        var workspace = new TrulicWorkspace();
        var diagnostics = workspace.InitializeRoot(_root, exclude, config);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigInvalidExclude, diagnostic.Code);
    }

    [Fact]
    public void InitializeRoot_DropsADiskDocumentThatIsNoLongerASource_AndKeepsAnOpenOne()
    {
        var dropped = Write("samples/Dropped.trulic", Module("Sys.Dropped"));
        var open = Write("samples/Open.trulic", Module("Sys.Open"));
        Write("domain/Orders.trulic", Module("Sys.Orders"));

        var workspace = new TrulicWorkspace();
        workspace.InitializeRoot(_root);
        workspace.OpenDocument(TrulicWorkspace.PathToUri(open), Module("Sys.Open"));
        Assert.Equal(["Sys.Dropped", "Sys.Open", "Sys.Orders"], ModuleNames(workspace));

        workspace.InitializeRoot(_root, [Trulic.Compiler.Config.SourceGlob.TryParse("samples/**", out _)!], Path.Combine(_root, "trulic.json"));

        Assert.Equal(["Sys.Open", "Sys.Orders"], ModuleNames(workspace));
        Assert.Null(workspace.GetDocumentModule(TrulicWorkspace.PathToUri(dropped)));
    }

    [Fact]
    public void Reload_RescansWithTheNewExcludeList_AndPublishesItsErrorsOnTheConfig()
    {
        Write("domain/Orders.trulic", Module("Sys.Orders"));
        Write("samples/Sample.trulic", Module("Sys.Sample"));
        var config = Write("trulic.json", "{}");
        var folder = Path.Combine(_root, "domain");
        var published = new List<(string Uri, IReadOnlyList<CompilerDiagnostic> Diagnostics)>();

        var workspace = new TrulicWorkspace();
        TrulicLanguageServer.ReloadProjectConfig(workspace, folder, (uri, d) => published.Add((uri, d)));
        Assert.Equal(_root, workspace.RootPath);
        Assert.Equal(["Sys.Orders", "Sys.Sample"], ModuleNames(workspace));

        File.WriteAllText(config, """{ "exclude": ["samples/**", "missing/**"] }""");
        TrulicLanguageServer.ReloadProjectConfig(workspace, folder, (uri, d) => published.Add((uri, d)));

        Assert.Equal(["Sys.Orders"], ModuleNames(workspace));
        var (lastUri, lastDiagnostics) = published[^1];
        Assert.Equal(TrulicWorkspace.PathToUri(config), lastUri);
        var diagnostic = Assert.Single(lastDiagnostics);
        Assert.Equal(DiagnosticCodes.ConfigInvalidExclude, diagnostic.Code);
        Assert.Contains("'missing/**'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reload_WithNoTrulicJson_ScansTheOpenFolderWithTheDefaults()
    {
        var folder = Path.Combine(_root, "domain");
        Write("domain/Orders.trulic", Module("Sys.Orders"));
        Write("Outside.trulic", Module("Sys.Outside"));

        var workspace = new TrulicWorkspace();
        var configPath = TrulicLanguageServer.ReloadProjectConfig(workspace, folder, (_, _) => { });

        Assert.Null(configPath);
        Assert.Null(workspace.ProjectConfig);
        Assert.Equal(folder, workspace.RootPath);
        Assert.Equal(["Sys.Orders"], ModuleNames(workspace));
    }
}
