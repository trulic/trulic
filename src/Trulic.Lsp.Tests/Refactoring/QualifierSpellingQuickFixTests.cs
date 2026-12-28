using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>A case read through <c>Variants</c> (TRULIC2209), and a module name that an import alias replaces
/// (TRULIC2002, or TRULIC2001 for a rejection owner), get the quick fix that <c>trulic compile fix</c> applies.</summary>
public class QualifierSpellingQuickFixTests
{
    private const string LibraryUri = "file:///lib.trulic";
    private const string Uri = "file:///app.trulic";

    private const string Library = """
        module Hf.Lib

        union Fig {
          Circle(R: Integer)
          Square(S: Integer)
        }

        pure Make(n: Integer): Fig
        {
          return Fig.Circle(n)

          verify "make" {
            (1) == Fig.Circle(1)
          }
        }

        error MathError {
          Bad(Why: Integer)
        }
        """;

    [Theory]
    [InlineData("n.Make()", DiagnosticCodes.DeclaredMethodCall, "Call `Make` by name", "Make(n)")]
    [InlineData("L.Fig.Variants.Circle(n)", DiagnosticCodes.VariantsHolderSpelling, "Drop `.Variants`", "L.Fig.Circle(n)")]
    [InlineData("Lib.Fig.Circle(n)", DiagnosticCodes.UndefinedSymbol, "Write `L.Fig.Circle`", "L.Fig.Circle(n)")]
    public async Task AQualifierSpelling_IsFixedInPlace(string written, string code, string title, string fixedSpelling)
    {
        var source = $$"""
            module Hf.App

            import Hf.Lib as L { Fig, Make }

            pure Same(n: Integer): Boolean
            {
              return {{written}} == Make(n)

              verify "same" {
                (1) == true
              }
            }
            """;
        await AssertFixedInPlace(source, written, code, title, fixedSpelling);
    }

    [Fact]
    public async Task ARejectionOwner_ThroughAReplacedSegment_IsFixedInPlace()
    {
        const string source = """
            module Hf.App

            import Hf.Lib as L { MathError }

            pure Guard(n: Integer): Integer
              rejects Lib.MathError
              check n != 0 rejects L.MathError.Bad(n)
            {
              return n

              verify "guard" {
                (1) == 1
                (0) rejects L.MathError.Bad(0)
              }
            }
            """;
        await AssertFixedInPlace(source, "rejects Lib.MathError\n", DiagnosticCodes.UndefinedType, "Write `L.MathError`", "rejects L.MathError\n");
    }

    [Theory]
    [InlineData("import Hf.Lib as L { Make }\n", "return n", "Remove the import of `Hf.Lib`", "")]
    [InlineData("import Hf.Lib as L { Make, Fig }\n", "return Make(n) == Make(1) ? n : 1", "Remove `Fig` from the import of `Hf.Lib`", "import Hf.Lib as L { Make }\n")]
    public async Task AnUnusedImport_IsRemovedInPlace(string written, string body, string title, string fixedSpelling) =>
        await AssertFixedInPlace(
            $"module Hf.App\n\n{written}\npure Same(n: Integer): Integer\n{{\n  {body}\n\n  verify \"same\" {{ (1) == 1 }}\n}}\n",
            written, DiagnosticCodes.UnusedImport, title, fixedSpelling);

    private static async Task AssertFixedInPlace(string source, string written, string code, string title, string fixedSpelling)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibraryUri, Library, version: 1);
        workspace.OpenDocument(Uri, source, version: 7);
        bool Judged(Trulic.Compiler.Diagnostics.Diagnostic diagnostic) => (diagnostic.Code == DiagnosticCodes.UnusedImport) == (code == DiagnosticCodes.UnusedImport);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri), Judged);
        Assert.Equal(code, finding.Code);
        var published = DiagnosticsPublisher.ConvertDiagnostics([finding]);
        var request = new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(Uri) },
            Range = Assert.Single(published).Range,
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(published) },
        };

        var actions = await new TrulicCodeActionHandler(workspace).Handle(request, CancellationToken.None);

        var action = Assert.Single(actions!, a => a.CodeAction?.Title == title).CodeAction!;
        Assert.Equal(CodeActionKind.QuickFix, action.Kind);
        var document = Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!;
        Assert.Equal(7, document.TextDocument.Version);
        var edit = Assert.Single(document.Edits);
        var lines = source.Split('\n');
        int Offset(OmniSharp.Extensions.LanguageServer.Protocol.Models.Position at) => lines.Take(at.Line).Sum(line => line.Length + 1) + at.Character;
        var changed = source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
        Assert.Equal(source.Replace(written, fixedSpelling, StringComparison.Ordinal), changed);
        workspace.OpenDocument(Uri, changed, version: 8);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), Judged);
    }
}
