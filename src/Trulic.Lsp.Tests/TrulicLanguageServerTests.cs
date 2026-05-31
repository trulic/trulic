using OmniSharp.Extensions.LanguageServer.Protocol;
using Xunit;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Tests for <see cref="TrulicLanguageServer"/>'s pure bootstrap helpers. The
/// DI/handler wiring is exercised by the VS Code extension smoke test; the
/// workspace-root resolution is plain logic and tested directly.
/// </summary>
public class TrulicLanguageServerTests
{
    [Fact]
    public void ResolveWorkspaceRoot_PrefersRootPath_WhenPresent()
    {
        var root = TrulicLanguageServer.ResolveWorkspaceRoot(
            "/from/rootpath", DocumentUri.From("/from/rooturi"), null);

        Assert.Equal("/from/rootpath", root);
    }

    [Fact]
    public void ResolveWorkspaceRoot_FallsBackToRootUri_WhenRootPathUnset()
    {
        // Modern clients (e.g. VS Code) send only rootUri; the deprecated
        // rootPath is null. We must still resolve a local path so trulic.json
        // and the shared proof cache are discovered.
        var root = TrulicLanguageServer.ResolveWorkspaceRoot(
            null, DocumentUri.From("/from/rooturi"), null);

        Assert.Equal("/from/rooturi", root);
    }

    [Fact]
    public void ResolveWorkspaceRoot_FallsBackToFirstWorkspaceFolder_WhenRootPathAndUriUnset()
    {
        var root = TrulicLanguageServer.ResolveWorkspaceRoot(
            null,
            rootUri: null,
            workspaceFolderUris: new[] { DocumentUri.From("/folder/one"), DocumentUri.From("/folder/two") });

        Assert.Equal("/folder/one", root);
    }

    [Fact]
    public void ResolveWorkspaceRoot_ReturnsNull_WhenNothingResolves()
    {
        Assert.Null(TrulicLanguageServer.ResolveWorkspaceRoot(null, null, null));
        Assert.Null(TrulicLanguageServer.ResolveWorkspaceRoot("", null, Array.Empty<DocumentUri>()));
    }
}
