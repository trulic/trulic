using Trulic.Compiler.Diagnostics;
using Trulic.Lsp;
using Trulic.Lsp.Handlers;
using Xunit;

namespace Trulic.Lsp.Tests;

public sealed class WorkspaceIncrementalParityTests
{
    private const string RootUri = "file:///proj/root.trulic";
    private const string LeafUri = "file:///proj/leaf.trulic";

    private static string RootSource(string bodyExpr, string extraLines = "") => $$"""
        module Bench.Root

        pure Shared(n: Integer): Integer {
        {{extraLines}}  return {{bodyExpr}}
        }
        """;

    private static string LeafSource(string bodyExpr) => $$"""
        module Bench.Leaf

        import Bench.Root { Shared }

        pure Compute(n: Integer): Integer {
          return Shared(n) + {{bodyExpr}}
        }
        """;

    [Theory]
    [InlineData("mod")]
    [InlineData("rem")]
    public void AWeakerDivisorGuardReportsZeroAfterAnEdit(string operation)
    {
        var safe = $$"""
            module Bench.Root
            pure Shared(n: Integer): Integer {
              return n > 0 ? 12.{{operation}}(n) : 0
              verify "positive" { (5) == 2 }
            }
            """;
        var broken = safe.Replace("n > 0", "n >= 0", StringComparison.Ordinal);
        var leaf = """
            module Bench.Leaf
            import Bench.Root { Shared }
            pure Use(n: Integer): Integer {
              return Shared(n)
              verify "positive" { (5) == 2 }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(RootUri, safe);
        workspace.OpenDocument(LeafUri, leaf);
        Assert.Empty(workspace.GetDiagnostics(RootUri).Where(d => d.Severity == DiagnosticSeverity.Error));
        workspace.UpdateDocument(RootUri, broken);
        AssertParity(workspace, (RootUri, broken), (LeafUri, leaf));
        Assert.Equal([DiagnosticCodes.DivisionByZeroNotGuarded],
            workspace.GetDiagnostics(RootUri).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
    }

    [Fact]
    public void BodyEditsToRootAndLeaf_MatchFreshWorkspaceDiagnosticsAndRecovery()
    {
        var incremental = new TrulicWorkspace();
        incremental.OpenDocument(RootUri, RootSource("n + 1"));
        incremental.OpenDocument(LeafUri, LeafSource("2"));

        // Edit body of widely imported root cleanly.
        var rootClean = RootSource("n + 10");
        incremental.UpdateDocument(RootUri, rootClean);
        AssertParity(incremental, (RootUri, rootClean), (LeafUri, LeafSource("2")));

        // Introduce a type error in the root body.
        var rootBroken = RootSource("\"bad\"");
        incremental.UpdateDocument(RootUri, rootBroken);
        AssertParity(incremental, (RootUri, rootBroken), (LeafUri, LeafSource("2")));
        Assert.Contains(incremental.GetDiagnostics(RootUri), d => d.Severity == DiagnosticSeverity.Error);

        // Recover root body, then edit leaf body.
        incremental.UpdateDocument(RootUri, rootClean);
        var leafEdited = LeafSource("99");
        incremental.UpdateDocument(LeafUri, leafEdited);
        AssertParity(incremental, (RootUri, rootClean), (LeafUri, leafEdited));
    }

    [Fact]
    public void MultiLineBodyEdit_ShiftsDiagnosticsBelowEditedFunction()
    {
        var rootWithWarningBelow = """
            module Bench.Root

            pure First(n: Integer): Integer {
              return n + 1
            }

            pure Second(n: Integer): Integer {
              let unused: Integer = 1
              return n
            }
            """;

        var rootExpanded = """
            module Bench.Root

            pure First(n: Integer): Integer {
              let a = n + 1
              let b = a + 2
              return b
            }

            pure Second(n: Integer): Integer {
              let unused: Integer = 1
              return n
            }
            """;

        var leaf = """
            module Bench.Leaf

            import Bench.Root { First }

            pure Use(n: Integer): Integer {
              return First(n)
            }
            """;

        var incremental = new TrulicWorkspace();
        incremental.OpenDocument(RootUri, rootWithWarningBelow);
        incremental.OpenDocument(LeafUri, leaf);

        incremental.UpdateDocument(RootUri, rootExpanded);
        AssertParity(incremental, (RootUri, rootExpanded), (LeafUri, leaf));
    }

    [Fact]
    public void VerifyRowEdit_AndDuplicateLabelCollision_MatchFreshWorkspace()
    {
        const string rootInitial = """
            module Bench.Root

            pure First(n: Integer): Integer {
              return n + 1

              verify "basic" {
                (1) == 2
              }
            }

            pure Second(n: Integer): Integer {
              return n * 2

              verify "other" {
                (2) == 4
              }
            }
            """;
        const string leaf = """
            module Bench.Leaf

            import Bench.Root { First }

            pure Use(n: Integer): Integer {
              return First(n)

              verify "uses" {
                (1) == 2
              }
            }
            """;

        var incremental = new TrulicWorkspace();
        incremental.OpenDocument(RootUri, rootInitial);
        incremental.OpenDocument(LeafUri, leaf);

        // 1. Valid verify row edit.
        var editedRow = rootInitial.Replace("(1) == 2", "(2) == 3", StringComparison.Ordinal);
        incremental.UpdateDocument(RootUri, editedRow);
        AssertParity(incremental, (RootUri, editedRow), (LeafUri, leaf));

        // 2. Type error introduced inside a verify row.
        var brokenRow = rootInitial.Replace("(1) == 2", "(1) == \"bad\"", StringComparison.Ordinal);
        incremental.UpdateDocument(RootUri, brokenRow);
        AssertParity(incremental, (RootUri, brokenRow), (LeafUri, leaf));
        Assert.Contains(incremental.GetDiagnostics(RootUri), d => d.Severity == DiagnosticSeverity.Error);

        // 3. Duplicate verify label on same function.
        var duplicateLabel = rootInitial.Replace(
            "verify \"basic\" {\n    (1) == 2\n  }",
            "verify \"basic\" {\n    (1) == 2\n  }\n  verify \"basic\" {\n    (2) == 3\n  }",
            StringComparison.Ordinal);
        incremental.UpdateDocument(RootUri, duplicateLabel);
        AssertParity(incremental, (RootUri, duplicateLabel), (LeafUri, leaf));
        Assert.Contains(incremental.GetDiagnostics(RootUri), d => d.Code == DiagnosticCodes.DuplicateVerifyLabel);
    }

    [Fact]
    public void CommentEditShiftingLines_UpdatesCrossModuleDefinitionAndSingleModuleParity()
    {
        const string root = """
            module Bench.Root

            type Money: Integer

            pure Shared(n: Money): Money {
              return n + 1

              verify "one" { (1) == 2 }
            }
            """;
        const string leaf = """
            module Bench.Leaf

            import Bench.Root { Money, Shared }

            pure Use(n: Money): Money {
              return Shared(n)

              verify "use" { (1) == 2 }
            }
            """;

        var incremental = new TrulicWorkspace();
        incremental.OpenDocument(RootUri, root);
        incremental.OpenDocument(LeafUri, leaf);

        var shifted = "// comment line 1\n// comment line 2\n" + root;
        incremental.UpdateDocument(RootUri, shifted);
        AssertParity(incremental, (RootUri, shifted), (LeafUri, leaf));

        // Cross-module definition from Leaf into shifted Root must land on the shifted line (5, not 3).
        var def = DefinitionResolver.Resolve(incremental, LeafUri, 5, 13);
        Assert.NotNull(def);
        Assert.Equal(RootUri, def.Uri);
        Assert.Equal(5, def.Line);

        // Local parameter definition and hover after edit must resolve accurately.
        var paramDef = DefinitionResolver.Resolve(incremental, RootUri, 8, 10);
        Assert.NotNull(paramDef);
        Assert.Equal(RootUri, paramDef.Uri);
        Assert.Equal(7, paramDef.Line);
        Assert.Contains("Money", HoverProvider.GetHover(incremental, RootUri, 8, 10)?.Markdown ?? "", StringComparison.Ordinal);

        // Single-module workspace incremental body + comment edits.
        var single = new TrulicWorkspace();
        single.OpenDocument(RootUri, root);
        var singleEdited = root.Replace("return n + 1", "return n + 2", StringComparison.Ordinal);
        single.UpdateDocument(RootUri, singleEdited);
        AssertParity(single, (RootUri, singleEdited));
    }

    [Fact]
    public void DeletingTheBrokenFileRestoresDecisionDiagnostics()
    {
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument(RootUri, "module Rates\nconst Wrong: Integer =");
        workspace.LoadDiskDocument(LeafUri, "module Billing\nconst Fee: Integer = 2 [#Rates.Terms]");
        IEnumerable<string> Errors() => workspace.GetDiagnostics(LeafUri)
            .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code);
        Assert.Empty(Errors());
        workspace.DeleteDocument(RootUri);
        Assert.Equal([DiagnosticCodes.InvalidDecisionReference], Errors());
        workspace.LoadDiskDocument(RootUri, "module Rates\nconst Wrong: Integer =");
        Assert.Empty(Errors());
    }

    [Fact]
    public void DecisionDiagnosticsWaitUntilTheWorkspaceMemberParses()
    {
        var root = Directory.CreateTempSubdirectory("trulic-decisions-");
        try
        {
            var app = root.CreateSubdirectory("App").FullName;
            File.WriteAllText(Path.Combine(root.FullName, "trulic.json"), """{"projects":["App"]}""");
            File.WriteAllText(Path.Combine(app, "trulic.json"), "{}");
            var billing = Path.Combine(app, "Billing.trulic");
            var rates = Path.Combine(app, "Rates.trulic");
            File.WriteAllText(billing, "module Billing\nconst Fee: Integer = 2 [#Rates.Terms]");
            const string terms = "module Rates\n[#Terms]: \"Charge?\"";
            File.WriteAllText(rates, terms + "\nconst Wrong: Integer =");

            var workspace = new TrulicWorkspace { WorkspaceFolder = root.FullName };
            TrulicLanguageServer.OpenFolder(workspace, root.FullName);
            var uri = TrulicWorkspace.PathToUri(rates);
            IEnumerable<string> Errors() => workspace.GetDiagnostics(TrulicWorkspace.PathToUri(billing))
                .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code);
            Assert.Contains(workspace.GetDiagnostics(uri), d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(Errors());
            workspace.OpenDocument(uri, "module Rates\nconst Other: Integer = 1");
            Assert.Equal([DiagnosticCodes.InvalidDecisionReference], Errors());
            workspace.UpdateDocument(uri, terms);
            Assert.Empty(Errors());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void MultiProjectWorkspace_ReferenceErrorAndRecovery_MatchFreshWorkspace()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "trulic-mp-parity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "Lib"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "App"));
            File.WriteAllText(Path.Combine(tempRoot, "trulic.json"), """{ "projects": ["Lib", "App"] }""");
            File.WriteAllText(Path.Combine(tempRoot, "Lib", "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(tempRoot, "App", "trulic.json"), """{ "references": ["../Lib"] }""");

            const string libClean = """
                module Lib.Math

                pure Inc(n: Integer): Integer {
                  return n + 1

                  verify "inc" { (1) == 2 }
                }
                """;
            const string appClean = """
                module App.Main

                import Lib.Math { Inc }

                pure Run(n: Integer): Integer {
                  return Inc(n)

                  verify "run" { (1) == 2 }
                }
                """;
            var libPath = Path.Combine(tempRoot, "Lib", "Math.trulic");
            var appPath = Path.Combine(tempRoot, "App", "Main.trulic");
            File.WriteAllText(libPath, libClean);
            File.WriteAllText(appPath, appClean);

            var libUri = TrulicWorkspace.PathToUri(libPath);
            var appUri = TrulicWorkspace.PathToUri(appPath);

            var ws = new TrulicWorkspace { WorkspaceFolder = tempRoot };
            TrulicLanguageServer.OpenFolder(ws, tempRoot);
            ws.OpenDocument(libUri, libClean, version: 1);
            ws.OpenDocument(appUri, appClean, version: 1);
            Assert.Empty(ws.GetDiagnostics(appUri).Where(d => d.Severity == DiagnosticSeverity.Error));

            // 1. Semantic error in Lib must propagate TRULIC4018 to App.
            var libSemanticErr = libClean.Replace("return n + 1", "return \"nope\"", StringComparison.Ordinal);
            ws.UpdateDocument(libUri, libSemanticErr, version: 2);
            Assert.Contains(ws.GetDiagnostics(appUri), d => d.Code == DiagnosticCodes.ReferenceDoesNotAnalyze);

            // 2. Syntax error in Lib (leaving Lib with 0 parsed modules) must still report TRULIC4018 on App.
            var libSyntaxErr = libClean.Replace("return n + 1", "return ", StringComparison.Ordinal);
            ws.UpdateDocument(libUri, libSyntaxErr, version: 3);
            Assert.Contains(ws.GetDiagnostics(appUri), d => d.Code == DiagnosticCodes.ReferenceDoesNotAnalyze);

            // 3. Recovery in Lib clears TRULIC4018 on App.
            ws.UpdateDocument(libUri, libClean, version: 4);
            Assert.DoesNotContain(ws.GetDiagnostics(appUri), d => d.Code == DiagnosticCodes.ReferenceDoesNotAnalyze);
            Assert.Empty(ws.GetDiagnostics(libUri).Where(d => d.Severity == DiagnosticSeverity.Error));

            // 4. Repeated clean body-only edits in Lib update App's analyzed scope, hover, and subsequent App edits cleanly.
            var libEdit1 = libClean.Replace("return n + 1", "return n + 2", StringComparison.Ordinal);
            ws.UpdateDocument(libUri, libEdit1, version: 5);
            Assert.Empty(ws.GetDiagnostics(libUri).Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Empty(ws.GetDiagnostics(appUri).Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(ws.GetAnalyzedScope("App.Main"), m => m.Name == "Lib.Math" && ReferenceEquals(m, ws.GetDocumentModule(libUri)));

            var libEdit2 = libClean.Replace("return n + 1", "return n + 3", StringComparison.Ordinal);
            ws.UpdateDocument(libUri, libEdit2, version: 6);
            Assert.Contains(ws.GetAnalyzedScope("App.Main"), m => m.Name == "Lib.Math" && ReferenceEquals(m, ws.GetDocumentModule(libUri)));
            Assert.NotNull(HoverProvider.GetHover(ws, appUri, 6, 10));

            // 5. Editing App after fast-path Lib edits still reports diagnostics accurately.
            var appErr = appClean.Replace("return Inc(n)", "return \"bad\"", StringComparison.Ordinal);
            ws.UpdateDocument(appUri, appErr, version: 2);
            Assert.NotEmpty(ws.GetDiagnostics(appUri).Where(d => d.Severity == DiagnosticSeverity.Error));
            ws.UpdateDocument(appUri, appClean, version: 3);
            Assert.Empty(ws.GetDiagnostics(appUri).Where(d => d.Severity == DiagnosticSeverity.Error));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); }
            catch (IOException) { }
        }
    }

    private static void AssertParity(TrulicWorkspace actual, params (string Uri, string Text)[] docs)
    {
        var fresh = new TrulicWorkspace();
        foreach (var (uri, text) in docs)
            fresh.OpenDocument(uri, text);

        foreach (var (uri, _) in docs)
        {
            var expected = fresh.GetDiagnostics(uri)
                .Select(d => (d.Code, d.Severity, d.Location, d.Message))
                .OrderBy(x => x.Location.Line).ThenBy(x => x.Location.Column).ThenBy(x => x.Code, StringComparer.Ordinal)
                .ToList();
            var got = actual.GetDiagnostics(uri)
                .Select(d => (d.Code, d.Severity, d.Location, d.Message))
                .OrderBy(x => x.Location.Line).ThenBy(x => x.Location.Column).ThenBy(x => x.Code, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(expected, got);
            Assert.NotNull(actual.GetSymbolTable(uri));
            Assert.Equal(
                HoverProvider.GetHover(fresh, uri, 2, 7)?.Markdown,
                HoverProvider.GetHover(actual, uri, 2, 7)?.Markdown);
        }
    }
}
