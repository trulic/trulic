using System.IO;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Refactoring;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// The two quick fixes on an unproven landing, TRULIC3020 (#751, R2.6): one
/// declares the rejection with the row Z3's counterexample gives, and one
/// handles it with <c>match Alias(value)</c>. Both read the message the
/// landing gate writes; each result is a module the build accepts, which
/// <see cref="AssertBuilds"/> checks by running <c>trulic compile</c>'s
/// pipeline, landing gate included, on it.
/// </summary>
public class LandingQuickFixTests
{
    private const string Uri = "file:///landing.trulic";

    // As the editor shows it: the gate's row carries the remedies after the
    // first line, and the reading stops at that line.
    private const string Counterexample =
        "`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).\n"
        + "Remedies, in order: 1) take `i` as a `WireId` parameter, so the caller lands it; "
        + "2) guard the landing with `if (i >= 0) { … }`; "
        + "3) handle it with `match WireId(i) { WireId.OutOfRange => …  w => … }`; "
        + "4) declare the rejection: `rejects WireId.OutOfRange`.";

    // The landing `i` is on (1-based) line 11, column 19: LSP (10, 18).
    private const string Source = """
        module Test.Landing

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Bare(i: Integer): Integer
          verify "rows" {
            (1) == 1
          }
        {
          let w: WireId = i;
          return w.Value;
        }
        """;

    [Fact]
    public void ACounterexample_IsRead()
    {
        var reading = LandingQuickFixes.Read(Counterexample);

        Assert.NotNull(reading);
        Assert.Equal("i", reading.Expression);
        Assert.Equal("WireId", reading.Alias);
        Assert.Equal("WireId.OutOfRange", reading.Rejection);
        Assert.Equal("-1", Assert.Single(reading.Inputs, kv => kv.Key == "i").Value);
    }

    [Fact]
    public void ACounterexampleOverSeveralInputs_IsRead()
    {
        var reading = LandingQuickFixes.Read(
            "`a - b` may not be a valid WireId: Z3 found that for a = 0, b = 1 it is -1, which fails `value >= 0` (WireId.OutOfRange).");

        Assert.NotNull(reading);
        Assert.Equal("a - b", reading.Expression);
        Assert.Equal("0", reading.Inputs["a"]);
        Assert.Equal("1", reading.Inputs["b"]);
    }

    [Fact]
    public void ALandingZ3CannotRead_HasNoRejectionToDeclare()
    {
        var reading = LandingQuickFixes.Read(
            "cannot prove that `x` is a valid WireId: Z3 does not read what `xs.filter(x => x >= 0)` holds beyond its element type.");

        Assert.NotNull(reading);
        Assert.Equal("x", reading.Expression);
        Assert.Equal("WireId", reading.Alias);
        Assert.Null(reading.Rejection);
        Assert.Null(LandingQuickFixes.Read("expected 4 got 5"));
    }

    private static Task<List<CodeAction>> LandingActionsAsync(string message) =>
        LandingActionsAsync(message, Source, new Position(10, 18));

    private static async Task<List<CodeAction>> LandingActionsAsync(string message, string source, Position at)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var diagnostic = new LspDiagnostic
        {
            Code = "TRULIC3020",
            Message = message,
            Range = new LspRange(at, new Position(at.Line, at.Character + 1)),
        };
        var handler = new TrulicCodeActionHandler(workspace);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = new LspRange(at, at),
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Kind == CodeActionKind.QuickFix
                && i.CodeAction.Diagnostics?.Any(d => d.Code?.String == "TRULIC3020") == true)
            .Select(i => i.CodeAction!)];
    }

    /// <summary>Applies the edits from the last position to the first, so
    /// each edit's range still names the text it replaces.</summary>
    private static string Apply(string source, CodeAction action)
    {
        var edits = Assert.Single(action.Edit!.Changes!).Value
            .OrderByDescending(e => e.Range.Start.Line)
            .ThenByDescending(e => e.Range.Start.Character);
        foreach (var edit in edits)
        {
            var lines = source.Split('\n');
            int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
            var start = Offset(edit.Range.Start);
            source = source[..start] + edit.NewText + source[Offset(edit.Range.End)..];
        }
        return source;
    }

    /// <summary>The fixed module builds as <c>trulic compile</c> builds it:
    /// no error, from the analysis, the landing gate or a row.</summary>
    private static void AssertBuilds(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "trulic-landing-fix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Fixed.trulic"), source);
            var run = Trulic.Verification.VerifyRunner.Run(directory);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
            Assert.DoesNotContain(run.Results, r => r.State is Trulic.Verification.VerificationState.Failed
                or Trulic.Verification.VerificationState.Refused);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    [Fact]
    public async Task DeclaringTheRejection_AddsTheClauseAndTheWitnessRow()
    {
        var action = Assert.Single(await LandingActionsAsync(Counterexample), a => a.Title.StartsWith("Declare", StringComparison.Ordinal));

        Assert.Equal("Declare `rejects WireId.OutOfRange` on Bare and add the row `(-1) rejects WireId.OutOfRange`", action.Title);
        Assert.Equal(
            """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
              rejects WireId.OutOfRange
              verify "rows" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              let w: WireId = i;
              return w.Value;
            }
            """,
            Apply(Source, action));
        AssertBuilds(Apply(Source, action));
    }

    [Fact]
    public async Task HandlingTheRejection_WrapsTheValueInAMatch()
    {
        var action = Assert.Single(await LandingActionsAsync(Counterexample), a => a.Title.StartsWith("Handle", StringComparison.Ordinal));

        Assert.Equal("Handle `WireId.OutOfRange`: wrap `i` in `match WireId(…)`", action.Title);
        Assert.Equal(
            """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
              verify "rows" {
                (1) == 1
              }
            {
              let w: WireId = match WireId(i) {
                WireId.OutOfRange => 0
                landed => landed
              };
              return w.Value;
            }
            """,
            Apply(Source, action));
        AssertBuilds(Apply(Source, action));
    }

    [Fact]
    public async Task TheMatchsFallback_IsAValueTheChecksAccept()
    {
        // 0 is no positive WireId: a fallback of 0 would be a sure failure
        // (TRULIC2173), so the fix writes the nearest value the checks accept.
        var source = Source.Replace("check value >= 0 rejects OutOfRange(\"a wire id is not negative\")",
            "check value > 0 rejects OutOfRange(\"a wire id is positive\")", StringComparison.Ordinal);
        var message = Counterexample.Replace("`value >= 0`", "`value > 0`", StringComparison.Ordinal)
            .Replace("it can be -1", "it can be 0", StringComparison.Ordinal);

        var action = Assert.Single(await LandingActionsAsync(message, source, new Position(10, 18)),
            a => a.Title.StartsWith("Handle", StringComparison.Ordinal));
        var fixedSource = Apply(source, action);

        Assert.Contains("WireId.OutOfRange => 1\n", fixedSource, StringComparison.Ordinal);
        AssertBuilds(fixedSource);
    }

    [Fact]
    public async Task ALandingInALambda_GetsNoDeclareFix()
    {
        // A lambda does not raise through the function's clause, so the gate
        // lists no such remedy and the editor offers none.
        const string source = """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Wires(i: Integer): List<WireId>
              verify "rows" {
                (1) == [1, 1]
              }
            {
              return [1, 2].map(x => WireId(i));
            }
            """;
        const string message =
            "`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).\n"
            + "Remedies, in order: 1) guard the landing with `if (i >= 0) { … }`; "
            + "2) handle it with `match WireId(i) { WireId.OutOfRange => …  w => … }`.";

        var actions = await LandingActionsAsync(message, source, new Position(10, 32));

        Assert.NotEmpty(actions);

        Assert.DoesNotContain(actions, a => a.Title.StartsWith("Declare", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALandingOutsideAFunction_GetsNoDeclareFix()
    {
        // The landing is in a shape's check, after `Echo`, and the field has
        // the name of Echo's parameter (a field name is PascalCase, so the
        // parameter is spelled as one here). The nearest function above the
        // landing is not the code that lands, so no clause is added to it.
        const string source = """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Echo(Raw: Integer): Integer
            {
              return Raw;
            }

            shape Holder {
              Raw: Integer
              check WireId(Raw).Value >= 0 rejects WireId.OutOfRange
            }
            """;

        var actions = await LandingActionsAsync(
            Counterexample.Replace("`i`", "`Raw`", StringComparison.Ordinal)
                .Replace("(i >= 0)", "(Raw >= 0)", StringComparison.Ordinal),
            source, new Position(13, 15));

        Assert.DoesNotContain(actions, a => a.Title.StartsWith("Declare", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALandingZ3CannotRead_GetsNoFix()
    {
        // Without a counterexample there is no rejection to name and no row
        // to witness it; the author chooses the remedy.
        Assert.Empty(await LandingActionsAsync(
            "cannot prove that `i` is a valid WireId: Z3 does not read the condition that leads here."));
    }
}
