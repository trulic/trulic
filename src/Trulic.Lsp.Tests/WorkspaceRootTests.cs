namespace Trulic.Lsp.Tests;

/// <summary>
/// Tests for workspace-root awareness: loading unopened .trulic files from
/// disk, distinguishing open (editor) documents from disk-loaded ones, and
/// tracking document versions for stale-edit refusal. This is the foundation
/// the refactoring suite (References / Rename / Move / Extract) builds on —
/// workspace-wide edits must see every file in the project, not just the
/// ones open in the editor.
/// </summary>
public class WorkspaceRootTests
{
    [Fact]
    public void DiskAndProtocolUris_ShareOneDocumentThroughItsLifecycle()
    {
        var root = Directory.CreateTempSubdirectory("trulic-uri-");
        try
        {
            var path = Path.Combine(root.FullName, "Source with spaces.trulic");
            File.WriteAllText(path, ProviderModule);
            var uri = OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(path).ToString();
            var workspace = new TrulicWorkspace();
            Assert.Empty(workspace.InitializeRoot(root.FullName));
            Assert.Equal(new[] { uri }, workspace.GetAllDocumentUris());
            Assert.Equal(ProviderModule, workspace.GetDocumentContent(uri));

            workspace.OpenDocument(uri, ConsumerModule, version: 1);
            workspace.UpdateDocument(uri, ProviderModule + "\n", version: 2);
            Assert.Empty(workspace.InitializeRoot(root.FullName));
            Assert.Equal(new[] { uri }, workspace.GetAllDocumentUris());
            Assert.Equal(2, workspace.GetDocumentVersion(uri));
            Assert.Equal(ProviderModule + "\n", workspace.GetDocumentContent(uri));
            Assert.Empty(workspace.GetDiagnostics(uri));
            workspace.CloseDocument(uri);
            Assert.False(workspace.IsOpenDocument(uri));
            Assert.Equal(ProviderModule, workspace.GetDocumentContent(uri));

            workspace.OpenDocument(uri, ProviderModule + "\n", version: 3);
            workspace.MarkDocumentSaved(uri);
            workspace.CloseDocument(uri);
            Assert.Equal(ProviderModule + "\n", workspace.GetDocumentContent(uri));
            var diskUri = TrulicWorkspace.PathToUri(path);
            workspace.LoadDiskDocument(diskUri, ProviderModule);
            Assert.Equal(new[] { uri }, workspace.GetAllDocumentUris());
            Assert.Equal(ProviderModule, workspace.GetDocumentContent(uri));
            workspace.DeleteDocument(diskUri);
            Assert.Empty(workspace.GetAllDocumentUris());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private const string ProviderModule = """
        module Test.Provider

        type Money: Decimal
        """;

    private const string ConsumerModule = """
        module Test.Consumer

        import Test.Provider { Money }

        shape Invoice {
            Total: Money
        }
        """;

    // --- LoadDiskDocument: in-memory disk-document seam ---

    [Fact]
    public void LoadDiskDocument_AddsModule()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///provider.trulic", ProviderModule);

        var module = workspace.GetDocumentModule("file:///provider.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.Provider", module.Name);
    }

    [Fact]
    public void LoadDiskDocument_IsNotOpen()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///provider.trulic", ProviderModule);

        Assert.False(workspace.IsOpenDocument("file:///provider.trulic"));
    }

    [Fact]
    public void OpenDocument_IsOpen()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///provider.trulic", ProviderModule);

        Assert.True(workspace.IsOpenDocument("file:///provider.trulic"));
    }

    [Fact]
    public void LoadDiskDocument_ResolvesCrossModuleImports()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///provider.trulic", ProviderModule);
        workspace.OpenDocument("file:///consumer.trulic", ConsumerModule);

        var diagnostics = workspace.GetDiagnostics("file:///consumer.trulic");
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void OpenDocument_OverDiskDocument_EditorContentWins()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///provider.trulic", ProviderModule);

        var editorContent = """
            module Test.ProviderEdited

            type Money: Decimal
            """;
        workspace.OpenDocument("file:///provider.trulic", editorContent);

        var module = workspace.GetDocumentModule("file:///provider.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.ProviderEdited", module.Name);
        Assert.True(workspace.IsOpenDocument("file:///provider.trulic"));
    }

    [Fact]
    public void CloseDocument_WithDiskSnapshot_RevertsToDiskContent()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///provider.trulic", ProviderModule);

        var editorContent = """
            module Test.ProviderEdited

            type Money: Decimal
            """;
        workspace.OpenDocument("file:///provider.trulic", editorContent, version: 3);
        workspace.LoadDiskDocument("file:///provider.trulic", "module Other\n");
        Assert.Equal(editorContent, workspace.GetDocumentContent("file:///provider.trulic"));
        Assert.Equal(3, workspace.GetDocumentVersion("file:///provider.trulic"));
        workspace.CloseDocument("file:///provider.trulic");

        // The document survives the close as a disk document with the
        // original content, so workspace-wide refactoring still sees it.
        var module = workspace.GetDocumentModule("file:///provider.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.Provider", module.Name);
        Assert.False(workspace.IsOpenDocument("file:///provider.trulic"));
    }

    [Fact]
    public void MarkDocumentSaved_ThenClose_KeepsSavedContent()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///provider.trulic", ProviderModule);

        var editorContent = """
            module Test.ProviderEdited

            type Money: Decimal
            """;
        workspace.OpenDocument("file:///provider.trulic", editorContent);
        workspace.MarkDocumentSaved("file:///provider.trulic");
        workspace.CloseDocument("file:///provider.trulic");

        // Saved content (not the original disk content) survives the close
        var module = workspace.GetDocumentModule("file:///provider.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.ProviderEdited", module.Name);
    }

    [Fact]
    public void CloseDocument_WithoutDiskSnapshot_RemovesDocument()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///scratch.trulic", ProviderModule);
        workspace.CloseDocument("file:///scratch.trulic");

        Assert.Null(workspace.GetDocumentModule("file:///scratch.trulic"));
    }

    // --- InitializeRoot: filesystem scanning ---

    [Fact]
    public void InitializeRoot_LoadsAllTrulicFilesRecursively()
    {
        var root = CreateTempRoot();
        try
        {
            WriteFile(root, "Provider.trulic", ProviderModule);
            WriteFile(root, Path.Combine("nested", "Consumer.trulic"), ConsumerModule);

            var workspace = new TrulicWorkspace();
            workspace.InitializeRoot(root);

            var modules = workspace.GetAllModules();
            Assert.Equal(2, modules.Count);
            Assert.Contains(modules, m => m.Name == "Test.Provider");
            Assert.Contains(modules, m => m.Name == "Test.Consumer");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void InitializeRoot_SetsRootPath()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new TrulicWorkspace();
            workspace.InitializeRoot(root);

            Assert.Equal(Path.GetFullPath(root), workspace.RootPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void InitializeRoot_CrossFileImports_Resolve()
    {
        var root = CreateTempRoot();
        try
        {
            WriteFile(root, "Provider.trulic", ProviderModule);
            WriteFile(root, "Consumer.trulic", ConsumerModule);

            var workspace = new TrulicWorkspace();
            workspace.InitializeRoot(root);

            var consumerUri = workspace.GetUriForModule("Test.Consumer");
            Assert.NotNull(consumerUri);

            var diagnostics = workspace.GetDiagnostics(consumerUri);
            Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void InitializeRoot_FileWithSyntaxErrors_LoadsWithDiagnostics()
    {
        var root = CreateTempRoot();
        try
        {
            WriteFile(root, "Broken.trulic", "module Test.Broken\n\nshape Order {");
            WriteFile(root, "Provider.trulic", ProviderModule);

            var workspace = new TrulicWorkspace();
            workspace.InitializeRoot(root);

            // The valid file still loads even though a sibling is broken
            Assert.Contains(workspace.GetAllModules(), m => m.Name == "Test.Provider");

            // The broken file reports diagnostics
            var brokenUri = workspace.GetAllDocumentUris()
                .First(u => u.EndsWith("Broken.trulic", StringComparison.Ordinal));
            Assert.NotEmpty(workspace.GetDiagnostics(brokenUri));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // --- IsInWorkspaceRoot ---

    [Fact]
    public void IsInWorkspaceRoot_FullMapping()
    {
        var root = CreateTempRoot();
        try
        {
            WriteFile(root, "Inside.trulic", ProviderModule);

            var workspace = new TrulicWorkspace();
            workspace.InitializeRoot(root);

            var insideUri = workspace.GetAllDocumentUris()
                .First(u => u.EndsWith("Inside.trulic", StringComparison.Ordinal));
            var outsideUri = new Uri(
                Path.Combine(Path.GetTempPath(), "elsewhere", "Outside.trulic")).AbsoluteUri;

            Assert.True(workspace.IsInWorkspaceRoot(insideUri));
            Assert.False(workspace.IsInWorkspaceRoot(outsideUri));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void IsInWorkspaceRoot_NoRoot_ReturnsFalse()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", ProviderModule);

        Assert.False(workspace.IsInWorkspaceRoot("file:///test.trulic"));
    }

    // --- Document versions ---

    [Fact]
    public void GetDocumentVersion_OpenWithVersion_ReturnsVersion()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", ProviderModule, version: 1);

        Assert.Equal(1, workspace.GetDocumentVersion("file:///test.trulic"));
    }

    [Fact]
    public void GetDocumentVersion_UpdateWithVersion_ReturnsLatest()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", ProviderModule, version: 1);
        workspace.UpdateDocument("file:///test.trulic", ProviderModule, version: 7);

        Assert.Equal(7, workspace.GetDocumentVersion("file:///test.trulic"));
    }

    [Fact]
    public void GetDocumentVersion_NoVersion_ReturnsNull()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", ProviderModule);

        Assert.Null(workspace.GetDocumentVersion("file:///test.trulic"));
    }

    [Fact]
    public void GetDocumentVersion_UnknownUri_ReturnsNull()
    {
        var workspace = new TrulicWorkspace();

        Assert.Null(workspace.GetDocumentVersion("file:///unknown.trulic"));
    }

    [Fact]
    public void GetDocumentVersion_DiskDocument_ReturnsNull()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///disk.trulic", ProviderModule);

        Assert.Null(workspace.GetDocumentVersion("file:///disk.trulic"));
    }

    [Fact]
    public void DeleteDocument_DiskDocument_RemovesFromWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///gone.trulic", ProviderModule);
        workspace.LoadDiskDocument("file:///stays.trulic", ConsumerModule);

        workspace.DeleteDocument("file:///gone.trulic");

        Assert.Null(workspace.GetDocumentModule("file:///gone.trulic"));
        Assert.NotNull(workspace.GetDocumentModule("file:///stays.trulic"));
    }

    [Fact]
    public void DeleteDocument_OpenDocument_KeepsEditorStateDropsDiskSnapshot()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///doc.trulic", ProviderModule);
        workspace.OpenDocument("file:///doc.trulic", ProviderModule);

        // The file is deleted on disk while open in the editor: the editor
        // state survives, but closing it later removes the document entirely
        workspace.DeleteDocument("file:///doc.trulic");

        Assert.True(workspace.IsOpenDocument("file:///doc.trulic"));
        Assert.NotNull(workspace.GetDocumentModule("file:///doc.trulic"));

        workspace.CloseDocument("file:///doc.trulic");
        Assert.Null(workspace.GetDocumentModule("file:///doc.trulic"));
    }

    [Fact]
    public void LoadDiskDocument_ChangedContent_ReplacesDiskDocument()
    {
        // The file-watcher change path: a disk document's content is reloaded
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///watched.trulic", ProviderModule);

        var updated = ProviderModule.Replace("Test.Provider", "Test.Renamed");
        workspace.LoadDiskDocument("file:///watched.trulic", updated);

        Assert.Equal("Test.Renamed", workspace.GetDocumentModule("file:///watched.trulic")!.Name);
        Assert.Null(workspace.GetUriForModule("Test.Provider"));
    }

    // --- GetAllDocumentUris ---

    [Fact]
    public void GetAllDocumentUris_ReturnsOpenAndDiskDocuments()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument("file:///disk.trulic", ProviderModule);
        workspace.OpenDocument("file:///open.trulic", ConsumerModule);

        var uris = workspace.GetAllDocumentUris();
        Assert.Equal(2, uris.Count);
        Assert.Contains("file:///disk.trulic", uris);
        Assert.Contains("file:///open.trulic", uris);
    }

    // --- Path/URI conversion ---

    [Fact]
    public void UriToPath_FileUri_ReturnsLocalPath()
    {
        var path = TrulicWorkspace.UriToPath("file:///tmp/test.trulic");
        Assert.NotNull(path);
        Assert.EndsWith("test.trulic", path, StringComparison.Ordinal);
    }

    [Fact]
    public void UriToPath_NonFileUri_ReturnsNull()
    {
        Assert.Null(TrulicWorkspace.UriToPath("untitled:Untitled-1"));
    }

    [Fact]
    public void PathToUri_RoundTripsWithUriToPath()
    {
        var root = CreateTempRoot();
        try
        {
            var path = Path.Combine(root, "Test.trulic");
            var uri = TrulicWorkspace.PathToUri(path);
            Assert.Equal(Path.GetFullPath(path), TrulicWorkspace.UriToPath(uri),
                StringComparer.FromComparison(Trulic.Lsp.Refactoring.PathComparison.ForPaths));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // --- Helpers ---

    private static string CreateTempRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-lsp-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteFile(string root, string relativePath, string content)
    {
        var fullPath = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }
}
