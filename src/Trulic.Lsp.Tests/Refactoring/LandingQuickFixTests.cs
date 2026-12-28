using System.IO;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Refactoring;
using Trulic.Verification.Fixes;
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
    [Theory]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    [InlineData("\n", false)]
    [InlineData("\r\n", false)]
    public async Task LandingEdits_UseTheFirstTerminator_AndKeepMixedNewlinesOutsideTheirRanges(string newline, bool declare)
    {
        var other = newline == "\n" ? "\r\n" : "\n";
        var lines = Source.ReplaceLineEndings("\n").Split('\n');
        var source = lines[0] + newline + string.Join(other, lines.Skip(1));
        var action = Assert.Single(await LandingActionsAsync(Counterexample, source, new Position(7, 18)),
            a => a.Title.StartsWith(declare ? "Declare" : "Handle", StringComparison.Ordinal));
        var edits = Assert.Single(action.Edit!.DocumentEdits()).Value.ToArray();
        Assert.Equal(declare ? 2 : 1, edits.Length);
        string expected;
        if (declare)
        {
            Assert.Equal([(6, 0, 6, 0), (12, 0, 12, 0)],
                edits.Select(e => (e.Range.Start.Line, e.Range.Start.Character, e.Range.End.Line, e.Range.End.Character)));
            expected = source.Replace($"pure Bare(i: Integer): Integer{other}{{", $"pure Bare(i: Integer): Integer{other}  rejects WireId.OutOfRange{newline}{{", StringComparison.Ordinal)
                .Replace($"    (1) == 1{other}  }}", $"    (1) == 1{other}    (-1) rejects WireId.OutOfRange{newline}  }}", StringComparison.Ordinal);
        }
        else
        {
            var edit = Assert.Single(edits);
            Assert.Equal((7, 18, 7, 19),
                (edit.Range.Start.Line, edit.Range.Start.Character, edit.Range.End.Line, edit.Range.End.Character));
            expected = source.Replace("  let w: WireId = i",
                $"  let w: WireId = match WireId(i) {{{newline}    WireId.OutOfRange => 0{newline}    landed => landed{newline}  }}", StringComparison.Ordinal);
        }
        var result = Apply(source, action);
        Assert.Equal(expected, result);
        AssertBuildsMatching(result, declare ? Array.Empty<Action<string>>() : [
            MissingWireIdBoundaryMatching("value >= 0", v => v < 0),
            actual => Assert.Equal("TRULIC3005 9:5 Bare: arm `WireId.OutOfRange => 0` (line 9) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested", actual)]);
    }

    [Theory]
    [InlineData("\n", "rows")]
    [InlineData("\r\n", "rows")]
    [InlineData("\n", "inline rows")]
    [InlineData("\r\n", "inline rows")]
    [InlineData("\n", "body")]
    [InlineData("\r\n", "body")]
    [InlineData("\n", "inline body")]
    [InlineData("\r\n", "inline body")]
    public void VerifyRowEdits_PreserveNewlinesAndTheTextOutsideTheirRange(string newline, string placement)
    {
        var (sourceLf, expectedLf) = placement switch
        {
            "rows" => (
                "module Test.Insert\npure Echo(n: Integer): Integer\n{\n  return n\n\n  verify \"v\" {\n    (1) == 1\n  }\n}",
                "module Test.Insert\npure Echo(n: Integer): Integer\n{\n  return n\n\n  verify \"v\" {\n    (1) == 1\n    (2) == 2\n  }\n}"),
            "inline rows" => (
                "module Test.Insert\npure Echo(n: Integer): Integer\n{\n  return n\n\n  verify \"v\" { (1) == 1 }\n}",
                "module Test.Insert\npure Echo(n: Integer): Integer\n{\n  return n\n\n  verify \"v\" {\n    (1) == 1\n    (2) == 2\n  }\n}"),
            "body" => (
                "module Test.Insert\npure Echo(n: Integer): Integer\n{ return n }",
                "module Test.Insert\npure Echo(n: Integer): Integer\n{\n  return n\n\n  verify \"boundary\" {\n    (2) == 2\n  }\n}"),
            _ => (
                "module Test.Insert\npure Echo(n: Integer): Integer { return n }",
                "module Test.Insert\npure Echo(n: Integer): Integer {\n  return n\n\n  verify \"boundary\" {\n    (2) == 2\n  }\n}"),
        };
        var source = sourceLf.ReplaceLineEndings(newline);
        var tree = Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source);
        var function = Assert.Single(Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree)!.Declarations
            .OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>());
        var edit = VerifyRowInsertion.For(tree, function, "(2) == 2");
        Assert.NotNull(edit);
        var protocolEdit = LspTextEdits.From(tree.Lines, edit.Value);
        var action = new CodeAction
        {
            Edit = new WorkspaceEdit
            {
                DocumentChanges = new Container<WorkspaceEditDocumentChange>(new WorkspaceEditDocumentChange(new TextDocumentEdit
                {
                    TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                    Edits = new TextEditContainer(protocolEdit),
                })),
            },
        };
        var result = Apply(source, action);
        Assert.Equal(expectedLf.ReplaceLineEndings(newline), result);
        AssertBuilds(result);
    }

    [Fact]
    public void VerifyRowEdits_DefaultToLf_WhenTheSourceHasNoNewline()
    {
        const string source = "module Test.Insert pure Echo(n: Integer): Integer { return n }";
        var tree = Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source);
        var function = Assert.Single(Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree)!.Declarations
            .OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>());
        var edit = VerifyRowInsertion.For(tree, function, "(2) == 2");
        Assert.NotNull(edit);
        var protocolEdit = LspTextEdits.From(tree.Lines, edit.Value);
        Assert.Equal((0, 51, 0, 62, "\n  return n\n\n  verify \"boundary\" {\n    (2) == 2\n  }\n}"),
            ((int)protocolEdit.Range.Start.Line, (int)protocolEdit.Range.Start.Character,
                (int)protocolEdit.Range.End.Line, (int)protocolEdit.Range.End.Character, protocolEdit.NewText));
    }

    private const string Uri = "file:///landing.trulic";

    // As the editor shows it: the gate's row carries the remedies after the
    // first line, and the reading stops at that line.
    private const string Counterexample =
        "`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).\n"
        + "Remedies, in order: 1) take `i` as a `WireId` parameter, so the caller lands it; "
        + "2) guard the landing with `if (i >= 0) { … }`; "
        + "3) handle it with `match WireId(i) { WireId.OutOfRange => …  w => … }`; "
        + "4) declare the rejection: `rejects WireId.OutOfRange`.";

    // The landing `i` is on (1-based) line 8, column 19: LSP (7, 18).
    private const string Source = """
        module Test.Landing

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Bare(i: Integer): Integer
        {
          let w: WireId = i
          return w.Value

          verify "rows" {
            (1) == 1
          }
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
    public void ARecordsCounterexample_IsRead()
    {
        // A record's counterexample names the inputs and the check it fails,
        // not the record Z3 built (#751).
        var reading = LandingQuickFixes.Read(
            "`Account { Balance: n, Limit: 10 }` may not be a valid Account: Z3 found that for n = -1 it fails `Balance >= 0` (Account.Negative).");

        Assert.NotNull(reading);
        Assert.Equal("Account { Balance: n, Limit: 10 }", reading.Expression);
        Assert.Equal("Account", reading.Alias);
        Assert.Equal("Account.Negative", reading.Rejection);
        Assert.Equal("-1", reading.Inputs["n"]);
    }

    [Theory]
    // A transition arrow's update owes its record's checks (S6b); the
    // remedies are the arrow's own `when` or `check … rejects`, so no fix
    // reads its message as a function's landing.
    [InlineData("`Deposit`'s `with { Balance: Balance + amount }` may not be a valid Wallet: Z3 found that for amount = -1, Balance = 0 it fails `Balance >= 0` (Wallet.Overdrawn).")]
    [InlineData("cannot prove that `Deposit`'s `with { Items: Items.map(i => i) }` is a valid Wallet: Z3 does not read `Items`.")]
    // A record a nested or an indexed path rebuilds keeps its throw (Codex
    // round 3 on #1286): declaring its rejection does not help, and the value
    // is no text at the diagnostic to wrap.
    [InlineData("`p.Home with { Zip: z }`, which the `with` rebuilds, may not be a valid Address: Z3 found that for z = 0 it fails `Zip > 0` (Address.NoZip).")]
    [InlineData("`Home with { Zip: z }`, which the `with` rebuilds, may not be a valid Address: Z3 found that for z = 0 it fails `Zip > 0` (Address.NoZip).")]
    [InlineData("cannot prove that `l.Items[0] with { Balance: n }`, which the `with` rebuilds, is a valid Account: Z3 does not read an item of `l.Items`.")]
    public void AnArrowsMessage_IsNoLandingToFix(string message) =>
        Assert.Null(LandingQuickFixes.Read(message));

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
        LandingActionsAsync(message, Source, new Position(7, 18));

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
    /// each edit's range still names the text it replaces. Two inserts at one
    /// position land in the order the action lists them, as LSP states.</summary>
    private static string Apply(string source, CodeAction action)
    {
        var edits = Assert.Single(action.Edit!.DocumentEdits()).Value
            .Select((edit, order) => (Edit: edit, Order: order))
            .OrderByDescending(e => e.Edit.Range.Start.Line)
            .ThenByDescending(e => e.Edit.Range.Start.Character)
            .ThenByDescending(e => e.Order)
            .Select(e => e.Edit);
        foreach (var edit in edits)
        {
            var lines = source.Split('\n');
            int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
            var start = Offset(edit.Range.Start);
            source = source[..start] + edit.NewText + source[Offset(edit.Range.End)..];
        }
        return source;
    }

    /// <summary>
    /// The fixed module builds as <c>trulic compile</c> builds it: no error,
    /// from the analysis, the landing gate or a row. A fix that wraps the value in a match adds a
    /// rejection arm no existing row takes. The build names that arm and
    /// the alias check side it reaches until the author writes the row.
    /// </summary>
    private static void AssertBuilds(string source, params string[] expectedErrors) =>
        AssertBuildsMatching(source, expectedErrors.Select<string, Action<string>>(expected => actual => Assert.Equal(expected, actual)).ToArray());

    private static void AssertBuildsMatching(string source, params Action<string>[] expectedErrors)
    {
        var directory = Path.Combine(Path.GetTempPath(), "trulic-landing-fix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Fixed.trulic"), source);
            var run = Trulic.Verification.VerifyRunner.Run(directory);
            var actualErrors = run.Diagnostics
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}").ToArray();
            Assert.True(expectedErrors.Length == actualErrors.Length, string.Join("\n", actualErrors));
            for (var i = 0; i < expectedErrors.Length; i++)
                expectedErrors[i](actualErrors[i]);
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

    private static Action<string> MissingWireIdBoundaryMatching(string checkExpr, Func<long, bool> witnessPredicate) =>
        actual =>
        {
            var escapedCheck = System.Text.RegularExpressions.Regex.Escape(checkExpr);
            var match = System.Text.RegularExpressions.Regex.Match(
                actual,
                $@"^TRULIC3005 4:9 WireId: the false side of check `{escapedCheck}` \(line 4\) is reached by no verify row\. The inputs \(value = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
            Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
            Assert.True(witnessPredicate(long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)));
        };

    /// <summary>A body that opens on the signature line moves below the new clause.</summary>
    [Theory]
    [InlineData("\n", false)]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    public async Task DeclaringTheRejection_AddsTheClauseAndTheWitnessRow(string newline, bool braceOnSignature)
    {
        var written = braceOnSignature
            ? Source.Replace("pure Bare(i: Integer): Integer\n{", "pure Bare(i: Integer): Integer {", StringComparison.Ordinal)
            : Source;
        Assert.NotEqual(braceOnSignature, written == Source);
        var source = written.ReplaceLineEndings(newline);
        var action = Assert.Single(await LandingActionsAsync(Counterexample, source, new Position(braceOnSignature ? 6 : 7, 18)),
            a => a.Title.StartsWith("Declare", StringComparison.Ordinal));

        Assert.Equal("Declare `rejects WireId.OutOfRange` on Bare and add the row `(-1) rejects WireId.OutOfRange`", action.Title);
        Assert.Equal(
            """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
              rejects WireId.OutOfRange
            {
              let w: WireId = i
              return w.Value

              verify "rows" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            }
            """.ReplaceLineEndings(newline),
            Apply(source, action));
        AssertBuilds(Apply(source, action));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task HandlingTheRejection_WrapsTheValueInAMatch(string newline)
    {
        var source = Source.ReplaceLineEndings(newline);
        var action = Assert.Single(await LandingActionsAsync(Counterexample, source, new Position(7, 18)), a => a.Title.StartsWith("Handle", StringComparison.Ordinal));

        Assert.Equal("Handle `WireId.OutOfRange`: wrap `i` in `match WireId(…)`", action.Title);
        Assert.Equal(
            """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
            {
              let w: WireId = match WireId(i) {
                WireId.OutOfRange => 0
                landed => landed
              }
              return w.Value

              verify "rows" {
                (1) == 1
              }
            }
            """.ReplaceLineEndings(newline),
            Apply(source, action));
        AssertBuildsMatching(Apply(source, action),
            MissingWireIdBoundaryMatching("value >= 0", v => v < 0),
            actual => Assert.Equal("TRULIC3005 9:5 Bare: arm `WireId.OutOfRange => 0` (line 9) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested", actual));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task TheMatchsFallback_IsAValueTheChecksAccept(string newline)
    {
        // 0 is no positive WireId: a fallback of 0 would be a sure failure
        // (TRULIC2173), so the fix writes the nearest value the checks accept.
        var source = Source.ReplaceLineEndings(newline).Replace("check value >= 0 rejects OutOfRange(\"a wire id is not negative\")",
            "check value > 0 rejects OutOfRange(\"a wire id is positive\")", StringComparison.Ordinal);
        var message = Counterexample.Replace("`value >= 0`", "`value > 0`", StringComparison.Ordinal)
            .Replace("it can be -1", "it can be 0", StringComparison.Ordinal);

        var action = Assert.Single(await LandingActionsAsync(message, source, new Position(7, 18)),
            a => a.Title.StartsWith("Handle", StringComparison.Ordinal));
        var fixedSource = Apply(source, action);

        Assert.Equal(1, source.Split("  let w: WireId = i", StringSplitOptions.None).Length - 1);
        Assert.Equal(source.Replace("  let w: WireId = i",
            $"  let w: WireId = match WireId(i) {{{newline}    WireId.OutOfRange => 1{newline}    landed => landed{newline}  }}", StringComparison.Ordinal), fixedSource);
        AssertBuildsMatching(fixedSource,
            MissingWireIdBoundaryMatching("value > 0", v => v <= 0),
            actual => Assert.Equal("TRULIC3005 9:5 Bare: arm `WireId.OutOfRange => 1` (line 9) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested", actual));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task ABooleanAliasFallback_IsTheBooleanItsCheckAccepts(string newline)
    {
        // `false` fails `value`, so the rejection arm returns `true`.
        var source = """
            module Test.Landing

            type On: Boolean
              check value rejects IsOff("the switch is on")

            pure Lit(b: Boolean): Boolean
            {
              let o: On = b
              return o.Value

              verify "rows" {
                (true) == true
              }
            }
            """.ReplaceLineEndings(newline);
        const string message =
            "`b` may not be a valid On: Z3 found it can be false, which fails `value` (On.IsOff).";

        var action = Assert.Single(await LandingActionsAsync(message, source, new Position(7, 14)),
            a => a.Title.StartsWith("Handle", StringComparison.Ordinal));
        var fixedSource = Apply(source, action);

        Assert.Equal(1, source.Split("  let o: On = b", StringSplitOptions.None).Length - 1);
        Assert.Equal(source.Replace("  let o: On = b",
            $"  let o: On = match On(b) {{{newline}    On.IsOff => true{newline}    landed => landed{newline}  }}", StringComparison.Ordinal), fixedSource);
        AssertBuilds(fixedSource,
            "TRULIC3005 4:9 On: the false side of check `value` (line 4) is reached by no verify row. The inputs (value = false) reach it: `trulic compile fix` adds the row `(false) == ___`, and the expected value is yours to state",
            "TRULIC3005 9:5 Lit: arm `On.IsOff => true` (line 9) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested");
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task AFunctionWithAClause_GetsTheRejectionAddedToIt(string newline)
    {
        // The clause is one line, so the rejection joins it as one more
        // channel rather than as a second clause.
        var source = """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            type Small: Integer
              check value <= 10 rejects TooBig("small")

            pure Both(i: Integer): Integer
              rejects Small.TooBig
            {
              let s: Small = i
              let w: WireId = i
              return s.Value + w.Value

              verify "rows" {
                (1) == 2
                (11) rejects Small.TooBig
              }
            }
            """.ReplaceLineEndings(newline);

        var action = Assert.Single(await LandingActionsAsync(Counterexample, source, new Position(12, 18)),
            a => a.Title.StartsWith("Declare", StringComparison.Ordinal));
        var fixedSource = Apply(source, action);

        Assert.Equal(1, source.Split($"  rejects Small.TooBig{newline}", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, source.Split($"    (11) rejects Small.TooBig{newline}", StringSplitOptions.None).Length - 1);

        Assert.Equal(
            source.Replace($"  rejects Small.TooBig{newline}", $"  rejects Small.TooBig | WireId.OutOfRange{newline}", StringComparison.Ordinal)
                .Replace($"    (11) rejects Small.TooBig{newline}", $"    (11) rejects Small.TooBig{newline}    (-1) rejects WireId.OutOfRange{newline}", StringComparison.Ordinal),
            fixedSource);
        AssertBuilds(fixedSource);
    }

    /// <summary>The new kind joins the <c>rejects</c> clause where the clause ends, so a comment after it
    /// stays a comment, and a file whose lines end with a carriage return alone gets the fix too.</summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    public async Task ARejectsClauseWithACommentAfterIt_GetsTheKindBeforeTheComment(string newline)
    {
        var source = """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            type Small: Integer
              check value <= 10 rejects TooBig("small")

            pure Both(i: Integer): Integer
              rejects Small.TooBig // the small channel
            {
              let s: Small = i
              let w: WireId = i
              return s.Value + w.Value

              verify "rows" {
                (1) == 2
                (11) rejects Small.TooBig
              }
            }
            """.ReplaceLineEndings(newline);

        var action = Assert.Single(await LandingActionsAsync(Counterexample, source, new Position(12, 18)),
            a => a.Title.StartsWith("Declare", StringComparison.Ordinal));

        var lines = new Trulic.Compiler.Syntax.Tree.LineMap(source);
        var fixedSource = Trulic.Compiler.Syntax.Tree.TextChange.Apply(source,
            Assert.Single(action.Edit!.DocumentEdits()).Value.Select(edit =>
            {
                var start = lines.GetOffset(new SourceLocation((int)edit.Range.Start.Line + 1, (int)edit.Range.Start.Character + 1));
                var end = lines.GetOffset(new SourceLocation((int)edit.Range.End.Line + 1, (int)edit.Range.End.Character + 1));
                return new Trulic.Compiler.Syntax.Tree.TextChange(new Trulic.Compiler.Syntax.Tree.SourceSpan(start, end - start), edit.NewText);
            }));
        Assert.Equal(
            source.Replace("  rejects Small.TooBig // the small channel", "  rejects Small.TooBig | WireId.OutOfRange // the small channel", StringComparison.Ordinal)
                .Replace($"    (11) rejects Small.TooBig{newline}", $"    (11) rejects Small.TooBig{newline}    (-1) rejects WireId.OutOfRange{newline}", StringComparison.Ordinal),
            fixedSource);
        AssertBuilds(fixedSource);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task AFunctionWithNoVerifyBlock_GetsTheClauseAndABlockBeforeItsBody(string newline)
    {
        var source = """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
            {
              let w: WireId = i
              return w.Value
            }
            """.ReplaceLineEndings(newline);

        var action = Assert.Single(await LandingActionsAsync(Counterexample, source, new Position(7, 18)),
            a => a.Title.StartsWith("Declare", StringComparison.Ordinal));

        Assert.Equal(
            """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Bare(i: Integer): Integer
              rejects WireId.OutOfRange
            {
              let w: WireId = i
              return w.Value

              verify "boundary" {
                (-1) rejects WireId.OutOfRange
              }
            }
            """.ReplaceLineEndings(newline),
            Apply(source, action));
    }

    private sealed class NoDecorations : Trulic.Lsp.Verification.ILiveDecorationPublisher
    {
        public void Publish(Trulic.Lsp.Verification.LiveDecorationsParams payload) { }
    }

    /// <summary>The diagnostic as the live verification finds it and the server publishes it.</summary>
    [Fact]
    public async Task ThePublishedError_OffersBothFixes()
    {
        const string source = """
            module Test.Landing

            type Quantity: Integer
              check value >= 0 rejects BelowZero

            pure Left(stock: Quantity, asked: Quantity): Quantity {
              return stock - asked

              verify "the rest stays" {
                (stock: 5, asked: 2) == 3
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        using var coordinator = new Trulic.Lsp.Verification.LiveVerificationCoordinator(new NoDecorations(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        LspDiagnostic? Published() => TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri)
            .SingleOrDefault(d => d.Code?.String == DiagnosticCodes.UnprovenLanding);
        var deadline = DateTime.UtcNow + Trulic.Testing.HangGuard.Bound;
        while (Published() is null && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        var published = Published();
        Assert.NotNull(published);

        var actions = await LandingActionsAsync(published.Message, source, published.Range.Start);

        Assert.Equal(
            ["Declare `rejects Quantity.BelowZero` on Left and add the row `(0, 1) rejects Quantity.BelowZero`",
             "Handle `Quantity.BelowZero`: wrap `stock - asked` in `match Quantity(…)`"],
            actions.Select(a => a.Title));
    }

    [Theory]
    // The counterexample names `i`; the function also takes `k`, so the row
    // has no value for it.
    [InlineData("`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).")]
    // A value that is no name gives no input at all.
    [InlineData("`i + k` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).")]
    public async Task ACounterexampleWithoutEveryInput_GetsNoDeclareFix(string message)
    {
        const string source = """
            module Test.Landing

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Pair(i: Integer, k: Integer): Integer
            {
              let w: WireId = i
              return w.Value

              verify "rows" {
                (1, 2) == 1
              }
            }
            """;

        var actions = await LandingActionsAsync(message + "\nRemedies, in order: 4) declare the rejection: `rejects WireId.OutOfRange`.",
            source, new Position(7, 18));

        Assert.DoesNotContain(actions, a => a.Title.StartsWith("Declare", StringComparison.Ordinal));
    }

    [Fact]
    public void ARejectionOrAParameterMissing_GivesNoDeclareFix()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        var tree = Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(Source);
        static Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax Function(Trulic.Compiler.Syntax.Tree.SyntaxTree tree) =>
            Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree)!.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single();
        var bare = Function(tree);
        var noParameters = Function(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse("module Test.Landing\npure F(): Integer { return 1 }"));
        var reading = LandingQuickFixes.Read(Counterexample)!;

        Assert.Null(LandingQuickFixes.DeclareRejection(tree, bare, reading with { Rejection = null }));
        Assert.Null(LandingQuickFixes.DeclareRejection(tree, noParameters, reading));
        Assert.NotNull(LandingQuickFixes.DeclareRejection(tree, bare, reading));
    }

    [Theory]
    // The source at the diagnostic is not the value the message names.
    [InlineData(7, 17)]
    // The position is past the line, or before the file.
    [InlineData(7, 30)]
    [InlineData(40, 0)]
    public async Task ASourceThatIsNotTheValue_GetsNoHandleFix(int line, int character)
    {
        var actions = await LandingActionsAsync(Counterexample, Source, new Position(line, character));

        Assert.DoesNotContain(actions, a => a.Title.StartsWith("Handle", StringComparison.Ordinal));
    }

    [Fact]
    public void AnAliasWithNoConstantItsChecksAccept_GetsNoHandleFix()
    {
        // No candidate the check's numbers suggest squares to 7, so no fallback
        // is known to pass; an alias the module does not declare has none either.
        var source = Source.Replace("check value >= 0", "check value * value == 7", StringComparison.Ordinal);
        var module = SourceModule.Parse(source);
        var reading = LandingQuickFixes.Read(Counterexample)!;

        var tree = Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(Source);
        Assert.Null(LandingQuickFixes.WrapInMatch(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source), module, 8, 19, reading));
        Assert.Null(LandingQuickFixes.WrapInMatch(tree, SourceModule.Parse(Source), 11, 19,
            reading with { Alias = "Elsewhere" }));
        Assert.NotNull(LandingQuickFixes.WrapInMatch(tree, SourceModule.Parse(Source), 8, 19, reading));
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
            {
              return [1, 2].map(x => WireId(i))

              verify "rows" {
                (1) == [1, 1]
              }
            }
            """;
        const string message =
            "`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).\n"
            + "Remedies, in order: 1) guard the landing with `if (i >= 0) { … }`; "
            + "2) handle it with `match WireId(i) { WireId.OutOfRange => …  w => … }`.";

        var actions = await LandingActionsAsync(message, source, new Position(7, 32));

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
              return Raw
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
