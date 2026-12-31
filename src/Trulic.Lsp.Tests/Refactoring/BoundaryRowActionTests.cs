using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The action on a comparison of a parameter with a threshold (#1880): rows at the threshold and one step to each
/// side, on the grid the parameter's type declares. The other inputs and the result stay blank, and an input the type
/// refuses or a row already gives is left out.
/// </summary>
public class BoundaryRowActionTests
{
    private const string Uri = "file:///boundary.trulic";

    private const int Version = 7;

    private static async Task<List<CodeAction>> ActionsAtAsync(string source, string marker)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, Version);
        var offset = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(offset >= 0, marker);
        var line = source[..offset].Count(c => c == '\n');
        var character = offset - (source.LastIndexOf('\n', offset - 1) + 1);
        var result = await new TrulicCodeActionHandler(workspace).Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = new LspRange(new Position(line, character), new Position(line, character)),
                Context = new CodeActionContext { Diagnostics = new Container<OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic>() },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Title.StartsWith("Add rows for ", StringComparison.Ordinal))
            .Select(i => i.CodeAction!)];
    }

    private static string Apply(string source, CodeAction action)
    {
        // The edit names the version it was planned against, so a client that holds a later one refuses it.
        Assert.Equal(Version, Assert.Single(action.Edit!.DocumentVersions()).Value);
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        var lines = source.Split('\n');
        int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
        return source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
    }

    private static IReadOnlyList<string> Errors(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return [.. workspace.GetDiagnostics(Uri).Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code}@{d.Location.Line}")];
    }

    private static string Shipping(string due) => $$"""
        module Test.Shipping

        error ShipError {
          OffGrid
        }

        type Money: Decimal
          check value == value rounded HalfUp by 0.01 rejects ShipError.OffGrid
          verify "money" {
            (0.001) rejects ShipError.OffGrid
            (1.00) == 1.00
          }

        const FreeShippingFrom: Money = 100.00

        pure Fee(due: {{due}}, rush: Boolean): Decimal {
          return match due >= FreeShippingFrom {
            true => 0.00
            false => 4.90
          }

          verify "fee" {
            (due: 120.00, rush: false) == 0.00
          }
        }
        """;

    [Fact]
    public async Task ACentGrid_AroundANamedThreshold_GivesTheCentOnEachSide()
    {
        var source = Shipping("Money");

        var action = Assert.Single(await ActionsAtAsync(source, ">= FreeShippingFrom"));

        Assert.Equal("Add rows for `due` at 99.99, 100.00, 100.01 around `FreeShippingFrom`, then state their results", action.Title);
        Assert.Equal(CodeActionKind.RefactorRewrite, action.Kind);
        var fixedSource = Apply(source, action);
        Assert.Equal(source.Replace(
            "    (due: 120.00, rush: false) == 0.00\n",
            "    (due: 120.00, rush: false) == 0.00\n"
            + "    (due: 99.99, rush: ___) == ___\n    (due: 100.00, rush: ___) == ___\n    (due: 100.01, rush: ___) == ___\n",
            StringComparison.Ordinal), fixedSource);
        // Each blank keeps the build red until the author states the row.
        Assert.Equal(Enumerable.Repeat($"{DiagnosticCodes.UndefinedSymbol}@24", 2)
            .Concat(Enumerable.Repeat($"{DiagnosticCodes.UndefinedSymbol}@25", 2))
            .Concat(Enumerable.Repeat($"{DiagnosticCodes.UndefinedSymbol}@26", 2)), Errors(fixedSource));
    }

    [Fact]
    public async Task AProtectedImplementationGivesNoBoundaryRows()
    {
        var source = Shipping("Money").Replace("pure Fee", "tag Secret redacts\n@Secret\npure Fee", StringComparison.Ordinal);
        Assert.Empty(await ActionsAtAsync(source, ">= FreeShippingFrom"));
    }

    [Theory]
    [InlineData("Decimal")]
    [InlineData("@Secret Money")]
    public async Task NoGrid_OrAProtectedInput_GivesNoRows(string due)
    {
        Assert.Empty(await ActionsAtAsync(Shipping(due), ">= FreeShippingFrom"));
    }

    [Fact]
    public async Task AnIntegerPattern_GivesTheNeighbours_AndLeavesOutARefusedOrWrittenInput()
    {
        var source = """
            module Test.Parcel

            error ParcelError {
              TooLight
            }

            type Kg: Integer
              check value >= -2 rejects ParcelError.TooLight
              verify "kg" {
                (-3) rejects ParcelError.TooLight
                (-2) == -2
              }

            pure Price(kg: Kg): Integer {
              return match kg {
                < -1 => 0
                _ => kg
              }

              verify "price" {
                (kg: -1) == -1
              }
            }
            """;

        var action = Assert.Single(await ActionsAtAsync(source, "< -1"));

        Assert.Equal("Add rows for `kg` at -2, 0 around `-1`, then state their results", action.Title);
        Assert.Equal(source.Replace(
            "    (kg: -1) == -1\n",
            "    (kg: -1) == -1\n    (kg: -2) == ___\n    (kg: 0) == ___\n", StringComparison.Ordinal), Apply(source, action));
    }
}
