using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The quick fix on TRULIC2029 (#744): a fact group that leaves a
/// variant untaken in some state gets <c>Variant: _ =&gt; unchanged</c> as its
/// last member, which takes the fact in every state its arrows leave open
/// and changes nothing there. The fix never writes code the next analysis
/// refuses, so it is not offered where the variant is named like a command
/// of the block (TRULIC2003). It is a quick fix only, not a
/// <c>compile fix</c> rewrite: whether a fact changes nothing in a state is
/// the author's decision, and <c>compile fix</c> applies its rewrites
/// without asking.
/// </summary>
public class FactArmQuickFixTests
{
    private const string Uri = "file:///lamp.trulic";

    private static string Lamp(string facts, string commands = "") => $$"""
        module Test.Lamp

        union PowerEvent {
          Surge
          Restored
        }

        union Lamp {
          Off
          On
          Broken

          transitions {
            init Off
            Toggle {
              Off => On
              On => Off
            }
        {{commands}}
            PowerEvent {
        {{facts}}
            }
          }
        }
        """;

    private static async Task<List<CodeAction>> FixesAsync(TrulicWorkspace workspace)
    {
        var diagnostics = workspace.GetDiagnostics(Uri)
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveProjection)
            .Select(d => new LspDiagnostic
            {
                Code = d.Code,
                Message = d.Message,
                Range = new LspRange(
                    new Position(d.Location.Line - 1, d.Location.Column - 1),
                    new Position(d.Location.Line - 1, d.Location.Column - 1 + d.Length)),
            })
            .ToArray();
        Assert.NotEmpty(diagnostics);
        var handler = new TrulicCodeActionHandler(workspace);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = diagnostics[0].Range,
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostics) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Kind == CodeActionKind.QuickFix)
            .Select(i => i.CodeAction!)];
    }

    private static string Apply(string source, CodeAction action)
    {
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        var lines = source.Split('\n');
        int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
        return source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
    }

    private static IReadOnlyList<string> Errors(string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return [.. workspace.GetDiagnostics(Uri).Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}")];
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task AVariantNoFactNames_GetsACatchAllThatChangesNothing(string newline)
    {
        var source = Lamp("      Surge: _ => Broken");
        source = source.ReplaceLineEndings(newline);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var fix = Assert.Single(await FixesAsync(workspace));

        Assert.Equal("Take `PowerEvent.Restored` in every state it is not taken: `Restored: _ => unchanged`", fix.Title);
        var fixedSource = Apply(source, fix);
        Assert.Equal(1, source.Split($"      Surge: _ => Broken{newline}", StringSplitOptions.None).Length - 1);
        Assert.Equal(source.Replace($"      Surge: _ => Broken{newline}",
            $"      Surge: _ => Broken{newline}      Restored: _ => unchanged{newline}", StringComparison.Ordinal), fixedSource);
        Assert.Equal([], Errors(fixedSource));
    }

    [Fact]
    public async Task AVariantSomeStatesDoNotTake_GetsACatchAllAfterItsArrows()
    {
        var source = Lamp("""
                  Surge: Off => Broken
                  Restored: _ => unchanged
            """);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var fix = Assert.Single(await FixesAsync(workspace));

        Assert.Equal("Take `PowerEvent.Surge` in every state it is not taken: `Surge: _ => unchanged`", fix.Title);
        Assert.Equal([], Errors(Apply(source, fix)));
    }

    [Fact]
    public async Task AVariantNamedLikeACommand_GetsNoFix_ThatTheNextAnalysisWouldRefuse()
    {
        var source = Lamp("      Surge: _ => Broken", commands: "    Restored: Broken => Off");
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        Assert.Empty(await FixesAsync(workspace));
    }

    /// <summary>
    /// A type case (#744 with #1241, D8) is a member of a group over its
    /// union, named by its type, so the fix takes it by that name. The title
    /// names it as the member it is, not as a variant of the union.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task ATypeCaseNoFactNames_GetsACatchAllNamedByItsType(string newline)
    {
        var source = Lamp("      Surge: _ => Broken\n      Restored: _ => unchanged")
            .Replace("union PowerEvent {", "shape Reading {\n  Volts: Integer\n}\n\nunion PowerEvent(Reading) {", StringComparison.Ordinal);
        source = source.ReplaceLineEndings(newline);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var fix = Assert.Single(await FixesAsync(workspace));

        Assert.Equal("Take `Reading` of `PowerEvent` in every state it is not taken: `Reading: _ => unchanged`", fix.Title);
        var fixedSource = Apply(source, fix);
        Assert.Equal(1, source.Split($"      Restored: _ => unchanged{newline}", StringSplitOptions.None).Length - 1);
        Assert.Equal(source.Replace($"      Restored: _ => unchanged{newline}",
            $"      Restored: _ => unchanged{newline}      Reading: _ => unchanged{newline}", StringComparison.Ordinal), fixedSource);
        Assert.Equal([], Errors(fixedSource));
    }

    /// <summary>The fix finds the group's closing brace through the syntax tree, so a file whose lines end
    /// with a carriage return alone gets it too, with that line break.</summary>
    [Fact]
    public async Task ACarriageReturnOnlyFile_GetsTheCatchAll_WithItsLineBreak()
    {
        var source = Lamp("      Surge: _ => Broken").ReplaceLineEndings("\r");
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var fix = Assert.Single(await FixesAsync(workspace));

        var edit = Assert.Single(Assert.Single(fix.Edit!.DocumentEdits()).Value);
        var lines = new Trulic.Compiler.Syntax.Tree.LineMap(source);
        int Offset(Position p) => lines.GetOffset(new SourceLocation(p.Line + 1, p.Character + 1));
        var fixedSource = source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
        Assert.Equal(source.Replace("      Surge: _ => Broken\r",
            "      Surge: _ => Broken\r      Restored: _ => unchanged\r", StringComparison.Ordinal), fixedSource);
        Assert.Equal([], Errors(fixedSource));
    }
}
