namespace Trulic.Lsp.Tests;

public class TrulicWorkspaceTests
{
    private const string SimpleModule = """
        module Test.Simple

        type Email: String
        """;

    private const string ModuleWithError = """
        module Test.Bad

        shape Order {
            Status: NonExistentType
        }
        """;

    private const string ModuleA = """
        module Test.ModuleA

        type Money: Decimal
        """;

    private const string ModuleB = """
        module Test.ModuleB

        import Test.ModuleA { Money }

        shape Invoice {
            Total: Money
        }
        """;

    private const string SyntaxErrorModule = """
        module Test.SyntaxError

        shape Order {
        """;

    [Fact]
    public void AFileUriWithNoLocalPath_StillParses()
    {
        var workspace = new TrulicWorkspace();
        const string uri = "file:///tmp/foo%00.trulic";

        workspace.OpenDocument(uri, "module M\n");

        Assert.Equal("M", workspace.GetDocumentModule(uri)?.Name);
        Assert.Null(workspace.GetDocumentSource(uri)!.Path);
    }

    [Fact]
    public void ARequestThatReadAnOlderVersion_GetsNoTree_AndBuildsNoneForTheNewVersion()
    {
        var workspace = new TrulicWorkspace();
        const string uri = "file:///versions.trulic";
        workspace.OpenDocument(uri, "module A\n", version: 1);
        var older = workspace.GetDocumentContent(uri)!;

        const string broken = "module B\nshape {\n";
        workspace.UpdateDocument(uri, broken, version: 2);

        Assert.Null(workspace.GetSyntaxTree(uri, older));
        Assert.False(workspace.HasSyntaxTree(uri));
        var current = workspace.GetSyntaxTree(uri, broken);
        Assert.Same(workspace.GetSyntaxTree(uri), current);
    }

    [Fact]
    public void OpenDocument_StoresContent()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.Simple", module.Name);
    }

    [Fact]
    public void UpdateDocument_ReplacesContent()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var updated = """
            module Test.Updated

            type Age: Integer
            """;
        workspace.UpdateDocument("file:///test.trulic", updated);

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.Updated", module.Name);
    }

    [Fact]
    public void CloseDocument_RemovesFromTracking()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);
        workspace.CloseDocument("file:///test.trulic");

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.Null(module);
    }

    [Fact]
    public void GetDiagnostics_ReturnsSyntaxErrors()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///bad.trulic", SyntaxErrorModule);

        var diagnostics = workspace.GetDiagnostics("file:///bad.trulic");
        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void GetDiagnostics_ReturnsSemanticErrors()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///bad.trulic", ModuleWithError);

        var diagnostics = workspace.GetDiagnostics("file:///bad.trulic");
        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void GetDiagnostics_ReturnsTheExactIntrinsicTypeError()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///intrinsic.trulic", """
            module Test.Intrinsic

            pure Window(value: String): String
              verify "window" { ("abc") == "abc" }
            {
              return value.slice("one", 1);
            }
            """);

        var diagnostic = Assert.Single(workspace.GetDiagnostics("file:///intrinsic.trulic"));
        Assert.Equal(DiagnosticCodes.IntrinsicArgumentType, diagnostic.Code);
        Assert.Equal(
            "`slice` on a `String` takes an `Integer` argument at position 1, and `\"one\"` has type `String`.",
            diagnostic.Message);
        Assert.Equal(6, diagnostic.Location.Line);
        Assert.Equal(22, diagnostic.Location.Column);
        Assert.Equal(5, diagnostic.Length);
    }

    [Fact]
    public void GetDiagnostics_MultiModule_ResolvesImports()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);

        var diagnostics = workspace.GetDiagnostics("file:///b.trulic");
        // No unresolved import errors when both modules are open
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void GetDocumentModule_ReturnsParseResult()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var module = workspace.GetDocumentModule("file:///test.trulic");
        Assert.NotNull(module);
        Assert.Single(module.Declarations);
    }

    [Fact]
    public void GetSymbolTable_ReturnsAnalysisResult()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var table = workspace.GetSymbolTable("file:///test.trulic");
        Assert.NotNull(table);
        Assert.NotNull(table.ResolveType("Email"));
    }

    [Fact]
    public void GetTokens_ReturnsLexerTokens()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var tokens = workspace.GetTokens("file:///test.trulic");
        Assert.NotEmpty(tokens);
        Assert.Contains(tokens, t => t.Kind == TokenKind.Module);
    }

    [Fact]
    public void GetAllModules_ReturnsAllOpenModules()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);

        var modules = workspace.GetAllModules();
        Assert.Equal(2, modules.Count);
    }

    [Fact]
    public void GetDiagnostics_UnknownUri_ReturnsEmpty()
    {
        var workspace = new TrulicWorkspace();
        var diagnostics = workspace.GetDiagnostics("file:///unknown.trulic");
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void GetDocumentModule_UnknownUri_ReturnsNull()
    {
        var workspace = new TrulicWorkspace();
        Assert.Null(workspace.GetDocumentModule("file:///unknown.trulic"));
    }

    // --- Import lifecycle tests ---

    [Fact]
    public void CloseImportedModule_ProducesUnresolvedImport()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);

        // Close the provider module
        workspace.CloseDocument("file:///a.trulic");

        // Module B now has an unresolved import
        var diagnostics = workspace.GetDiagnostics("file:///b.trulic");
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void ReopenModule_ReResolvesImports()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);
        workspace.CloseDocument("file:///a.trulic");

        // Reopen provider — import should resolve again
        workspace.OpenDocument("file:///a.trulic", ModuleA);

        var diagnostics = workspace.GetDiagnostics("file:///b.trulic");
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void CloseAllDocuments_ThenOpenNew_WorksCorrectly()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.CloseDocument("file:///a.trulic");

        workspace.OpenDocument("file:///b.trulic", SimpleModule);
        var module = workspace.GetDocumentModule("file:///b.trulic");
        Assert.NotNull(module);
        Assert.Equal("Test.Simple", module.Name);
    }

    // --- Diagnostic attribution tests ---

    [Fact]
    public void SemanticError_AttributedToCorrectModule()
    {
        // Module B references undefined type; Module A is clean
        var moduleWithBadRef = """
            module Test.BadRef

            shape Order {
                Status: CompletelyFakeType
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///bad.trulic", moduleWithBadRef);

        // Module A should be clean
        var diagsA = workspace.GetDiagnostics("file:///a.trulic");
        Assert.DoesNotContain(diagsA, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void SemanticError_InSecondOpenDocument_IsNotAttributedToFirstLongDocument()
    {
        var longCleanModule = """
            module Test.Long

            type Line01: String
            type Line02: String
            type Line03: String
            type Line04: String
            type Line05: String
            type Line06: String
            type Line07: String
            type Line08: String
            type Line09: String
            type Line10: String
            type Line11: String
            type Line12: String
            type Line13: String
            type Line14: String
            type Line15: String
            type Line16: String
            type Line17: String
            type Line18: String
            type Line19: String
            type Line20: String
            type Line21: String
            type Line22: String
            type Line23: String
            type Line24: String
            type Line25: String
            type Line26: String
            type Line27: String
            type Line28: String
            type Line29: String
            """;
        var moduleWithBadRef = """
            module Test.BadRef

            shape Order {
                Status: CompletelyFakeType
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///long.trulic", longCleanModule);
        workspace.OpenDocument("file:///err.trulic", moduleWithBadRef);

        var longDiagnostics = workspace.GetDiagnostics("file:///long.trulic");
        Assert.DoesNotContain(longDiagnostics, d => d.Code == DiagnosticCodes.UndefinedType);

        var errDiagnostics = workspace.GetDiagnostics("file:///err.trulic");
        var undefinedType = Assert.Single(errDiagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
        Assert.Equal(new SourceLocation(4, 13), undefinedType.Location);
    }

    [Fact]
    public void CrossModuleAnalyzerError_IsNotBroadcastToOtherOpenDocuments()
    {
        // Recursion detection runs across the whole module set, but each cycle
        // diagnostic belongs to the module whose function is in the cycle.
        // Before module-aware attribution it fell into the broadcast path and
        // duplicated onto every open document.
        var cleanModule = """
            module Test.Clean

            type Email: String
            """;
        var recursiveModule = """
            module Test.Recur

            pure Loop(n: Integer): Integer {
              return Loop(n);
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///clean.trulic", cleanModule);
        workspace.OpenDocument("file:///recur.trulic", recursiveModule);

        var cleanDiagnostics = workspace.GetDiagnostics("file:///clean.trulic");
        Assert.DoesNotContain(cleanDiagnostics, d => d.Code == DiagnosticCodes.RecursiveCallGraph);

        var recurDiagnostics = workspace.GetDiagnostics("file:///recur.trulic");
        Assert.Single(recurDiagnostics, d => d.Code == DiagnosticCodes.RecursiveCallGraph);
    }

    [Fact]
    public void TwoOpenDocuments_WithSameModuleName_BothReportDuplicateModule()
    {
        // Attribution keys on module name, so two open files declaring the same
        // module are inherently ambiguous. Rather than silently misroute their
        // diagnostics, the analyzer flags the collision (TRULIC2060) on each,
        // and both documents surface it.
        var moduleSource = """
            module Test.Dup

            type Email: String
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///first.trulic", moduleSource);
        workspace.OpenDocument("file:///second.trulic", moduleSource);

        var first = workspace.GetDiagnostics("file:///first.trulic");
        var second = workspace.GetDiagnostics("file:///second.trulic");
        Assert.Contains(first, d => d.Code == DiagnosticCodes.DuplicateModule);
        Assert.Contains(second, d => d.Code == DiagnosticCodes.DuplicateModule);
    }

    [Fact]
    public void ValidDocument_ProducesNoDiagnostics()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", SimpleModule);

        var diagnostics = workspace.GetDiagnostics("file:///test.trulic");
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);
    }

    // --- Update invalidation tests ---

    [Fact]
    public void UpdateDocument_InvalidatesDependentModuleDiagnostics()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);
        workspace.OpenDocument("file:///b.trulic", ModuleB);

        // Rename module A so module B's import breaks
        var renamedA = """
            module Test.Renamed

            type Money: Decimal
            """;
        workspace.UpdateDocument("file:///a.trulic", renamedA);

        // The UnresolvedImport diagnostic may be attributed to either module
        // due to the line-range-based attribution heuristic (known limitation).
        var allDiags = workspace.GetDiagnostics("file:///a.trulic")
            .Concat(workspace.GetDiagnostics("file:///b.trulic"));
        Assert.Contains(allDiags, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    // --- #306: trulic.json config feeds workspace analysis ---

    [Fact]
    public void ProjectConfig_NamespacePrefixCollision_SurfacesInEditorDiagnostics()
    {
        // Editor/CI parity: a TRULIC2045 collision that only exists because of
        // trulic.json's namespace_prefix must squiggle in the editor too. The
        // config prefix moves 'Refunds.Core' into 'Acme.Refunds.Core'; the
        // extern module 'Acme.Refunds.Core' ignores the prefix and lands there
        // too; their union names collide.
        var workspace = new TrulicWorkspace
        {
            ProjectConfig = new Trulic.Compiler.Config.TrulicProjectConfig(
                new Dictionary<string, string>(),
                new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
                NamespacePrefix: "Acme"),
        };

        workspace.OpenDocument("file:///moved.trulic", """
            module Refunds.Core

            union Status {
              Open
              Closed
            }
            """);
        workspace.OpenDocument("file:///pinned.trulic", """
            extern module Acme.Refunds.Core impl "core.impl.cs"

            union Status {
              Pending
            }
            """);

        var allDiags = workspace.GetDiagnostics("file:///moved.trulic")
            .Concat(workspace.GetDiagnostics("file:///pinned.trulic"))
            .ToList();

        Assert.Contains(allDiags, d => d.Code == DiagnosticCodes.CrossModuleTypeCollision);
    }

    [Fact]
    public void ProjectConfig_SetAfterDocumentsOpen_Reanalyzes()
    {
        // The LSP discovers trulic.json at initialization, but documents may
        // already be open (or the order may flip) — setting the config must
        // re-run analysis over what's already open.
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///moved.trulic", """
            module Refunds.Core

            union Status {
              Open
            }
            """);
        workspace.OpenDocument("file:///pinned.trulic", """
            extern module Acme.Refunds.Core impl "core.impl.cs"

            union Status {
              Pending
            }
            """);

        // Without the config there is no shared namespace → no collision.
        var before = workspace.GetDiagnostics("file:///moved.trulic")
            .Concat(workspace.GetDiagnostics("file:///pinned.trulic"));
        Assert.DoesNotContain(before, d => d.Code == DiagnosticCodes.CrossModuleTypeCollision);

        workspace.ProjectConfig = new Trulic.Compiler.Config.TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme");

        var after = workspace.GetDiagnostics("file:///moved.trulic")
            .Concat(workspace.GetDiagnostics("file:///pinned.trulic"));
        Assert.Contains(after, d => d.Code == DiagnosticCodes.CrossModuleTypeCollision);
    }

    // --- Edge case: GetUriForModule ---

    [Fact]
    public void GetUriForModule_ReturnsCorrectUri()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", ModuleA);

        Assert.Equal("file:///a.trulic", workspace.GetUriForModule("Test.ModuleA"));
    }

    [Fact]
    public void GetUriForModule_UnknownModule_ReturnsNull()
    {
        var workspace = new TrulicWorkspace();
        Assert.Null(workspace.GetUriForModule("Unknown.Module"));
    }

    // --- Edge case: tokens/table for unknown URI ---

    [Fact]
    public void GetTokens_UnknownUri_ReturnsEmpty()
    {
        var workspace = new TrulicWorkspace();
        Assert.Empty(workspace.GetTokens("file:///unknown.trulic"));
    }

    [Fact]
    public void GetSymbolTable_UnknownUri_ReturnsNull()
    {
        var workspace = new TrulicWorkspace();
        Assert.Null(workspace.GetSymbolTable("file:///unknown.trulic"));
    }
}
