using System.IO;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Tests for the LSP half of trulic.json handling (#479): reloading the project
/// config on change and surfacing the loader's own diagnostics in the editor,
/// reusing the CLI loader rather than reimplementing it. The reload orchestration
/// (ReloadProjectConfig) is tested directly; the watcher glue that drives it is
/// framework wiring.
/// </summary>
public class ProjectConfigReloadTests
{
    private static string CreateTempRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-lsp-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static List<(string Uri, IReadOnlyList<CompilerDiagnostic> Diags)> Reload(
        TrulicWorkspace workspace, string root)
    {
        var published = new List<(string, IReadOnlyList<CompilerDiagnostic>)>();
        TrulicLanguageServer.ReloadProjectConfig(
            workspace, root, (uri, diags) => published.Add((uri, diags)));
        return published;
    }

    [Fact]
    public void Reload_ValidConfig_AppliesToWorkspace_AndPublishesNoDiagnostics()
    {
        var root = CreateTempRoot();
        try
        {
            File.WriteAllText(
                Path.Combine(root, "trulic.json"),
                """{ "namespace_prefix": "Acme.Billing" }""");

            var workspace = new TrulicWorkspace();
            var published = Reload(workspace, root);

            // The reloaded config reaches workspace analysis.
            Assert.Equal("Acme.Billing", workspace.ProjectConfig?.NamespacePrefix);

            // Loader diagnostics are published (empty set) on the config's URI so
            // any prior errors clear.
            var entry = Assert.Single(published);
            Assert.Empty(entry.Diags);
            Assert.EndsWith("trulic.json", TrulicWorkspace.UriToPath(entry.Uri)!.Replace('\\', '/'));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Reload_MalformedConfig_FallsBackToDefaults_AndSurfacesLoaderDiagnostics()
    {
        var root = CreateTempRoot();
        try
        {
            File.WriteAllText(Path.Combine(root, "trulic.json"), "{ not valid json ");

            var workspace = new TrulicWorkspace();
            var published = Reload(workspace, root);

            // Analysis continues against defaults (never null) rather than being
            // silently disabled.
            Assert.NotNull(workspace.ProjectConfig);

            // The parse error is surfaced on the config file's URI — the editor
            // feedback the CLI already gives (#479).
            var entry = Assert.Single(published);
            Assert.Contains(entry.Diags, d => d.Code == DiagnosticCodes.ConfigJsonParseError);
            Assert.EndsWith("trulic.json", TrulicWorkspace.UriToPath(entry.Uri)!.Replace('\\', '/'));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Reload_InvalidNamespacePrefix_SurfacesTheOverrideDiagnostic()
    {
        var root = CreateTempRoot();
        try
        {
            File.WriteAllText(
                Path.Combine(root, "trulic.json"),
                """{ "namespace_prefix": "1bad.prefix" }""");

            var workspace = new TrulicWorkspace();
            var published = Reload(workspace, root);

            var entry = Assert.Single(published);
            Assert.Contains(entry.Diags, d => d.Code == DiagnosticCodes.ConfigInvalidNamespacePrefix);
            // The invalid prefix is dropped, not applied.
            Assert.Null(workspace.ProjectConfig?.NamespacePrefix);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Reload_NoConfigFile_ClearsToDefaults_AndPublishesNothing()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new TrulicWorkspace();
            var published = Reload(workspace, root);

            Assert.Null(workspace.ProjectConfig);
            Assert.Empty(published);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Reload_PicksUpAConfigWrittenAfterStartup()
    {
        // The reload path must see a trulic.json created after initialize — the
        // whole point of watching it (#479).
        var root = CreateTempRoot();
        try
        {
            var workspace = new TrulicWorkspace();
            Assert.Empty(Reload(workspace, root)); // none yet

            File.WriteAllText(
                Path.Combine(root, "trulic.json"),
                """{ "namespace_prefix": "Later.Added" }""");

            Reload(workspace, root);
            Assert.Equal("Later.Added", workspace.ProjectConfig?.NamespacePrefix);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
