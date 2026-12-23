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
