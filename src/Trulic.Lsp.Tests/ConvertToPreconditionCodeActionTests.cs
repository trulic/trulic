using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using FormattingOptions = Trulic.Compiler.Formatting.FormattingOptions;
using IndentStyle = Trulic.Compiler.Formatting.IndentStyle;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Tests the LSP "Convert to precondition check" quick-fix (#209): the code
/// action is offered on an auto-applicable <c>if</c>-reject guard and not on
/// clean code, and the single-guard rewrite path produces the precondition.
/// </summary>
public class ConvertToPreconditionCodeActionTests
{
    private const string Uri = "file:///guards.trulic";

    [Theory]
    [MemberData(nameof(Trulic.Testing.PreconditionRefusalCases.Cases), MemberType = typeof(Trulic.Testing.PreconditionRefusalCases))]
    public async Task RefusedGuardOffersNoPreconditionAction(string source, string expectedErrors, string oldSpelling, string newSpelling)
    {
        _ = (expectedErrors, oldSpelling, newSpelling);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var line = source[..source.IndexOf("if (", StringComparison.Ordinal)].Count(c => c == '\n');
        Assert.DoesNotContain("Convert to precondition check", await ActionTitlesAtAsync(workspace, line));
        Assert.Empty(IfRejectRewriter.PlanEdits(source, onlyGuardLine: line + 1).Edits!);
    }

    [Fact]
    public async Task InvalidComputedGuardOffersNoConversion()
    {
        const string source = """
            module P.IntrinsicValid
            error E { Bad }
            pure F(s: String): String
              rejects E
              check s != "" rejects s.contains("a")
              verify "f" {
                ("b") == "b"
              }
            {
              if (s == "x") { reject s.startsWith("x"); }
              return s;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        Assert.DoesNotContain("Convert to precondition check", await ActionTitlesAtAsync(workspace, 9));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("  rejects L.E\n", true)]
    public async Task QualifiedGuardRequiresADeclaredChannel(string clause, bool offered)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///library.trulic", """
            module Test.Library
            error E { Bad }
            pure Copy(e: E): E
              verify "copy" { (E.Bad) == E.Bad }
            { return e; }
            """);
        var source = "module Test.Guard\nimport Test.Library as L\npure F(n: Integer): Integer\n"
            + clause
            + "verify \"ok\" { (1) == 1 }\n{\n  if (n == 7) { reject L.Copy(L.E.Bad); }\n  return n;\n}";
        workspace.OpenDocument(Uri, source);
        var line = source[..source.IndexOf("if (", StringComparison.Ordinal)].Count(c => c == '\n');

        var titles = await ActionTitlesAtAsync(workspace, line);

        Assert.Equal(offered, titles.Contains("Convert to precondition check"));
    }

    [Theory]
    [InlineData("b.Err", false)]
    [InlineData("b.Err", true)]
    [InlineData("b.Inner.Err", false)]
    [InlineData("b.Inner.Err", true)]
    [InlineData("GetBox(n).Err", false)]
    [InlineData("GetBox(n).Err", true)]
    public async Task MemberClauseFieldActionProducesALegalCheck(string value, bool substituted)
    {
        var declarations = "module Test.Guard\nerror E { Bad }\nshape Inner { Err: E }\nshape Box { Err: E, Inner: Inner }\n"
            + "pure GetBox(n: Integer): Box verify \"box\" { (7) == Box { Err: E.Bad, Inner: Inner { Err: E.Bad } } } { return Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }; }\n";
        var signature = "pure F(n: Integer, b: Box): Integer rejects E.Bad\n";
        var rows = "verify \"f\" { (1, Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }) == 1\n(7, Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }) rejects E.Bad }\n";
        var source = declarations + signature + rows + "{\n" + (substituted ? "let local = " + value + ";\n" : "")
            + "if (n == 7) { reject " + (substituted ? "local" : value) + "; }\nreturn n; }";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var line = source[..source.IndexOf("if (", StringComparison.Ordinal)].Count(c => c == '\n');
        var handler = new TrulicCodeActionHandler(workspace);
        var actions = await handler.Handle(new CodeActionParams {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
            Range = new LspRange(new Position(line, 0), new Position(line, 0)),
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>() },
        }, CancellationToken.None);
        var action = Assert.Single(actions!, item => item.IsCodeAction && item.CodeAction?.Title == "Convert to precondition check").CodeAction!;
        Assert.Equal("trulic.convertToPrecondition", action.Command!.Name);
        Assert.Equal(Uri, action.Command.Arguments![0]!.ToString());
        Assert.Equal(line, action.Command.Arguments![1]!.ToObject<int>());
        var rewrite = IfRejectRewriter.Rewrite(source, onlyGuardLine: line + 1);
        var expected = Trulic.Compiler.Formatting.Formatter.Format(declarations + signature + "check n != 7 rejects " + value + "\n" + rows + "{ return n; }").Output;
        Assert.Equal(expected, Trulic.Compiler.Formatting.Formatter.Format(rewrite.Output!).Output);
        Assert.Empty(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(rewrite.Output!)]).Diagnostics);
        workspace.OpenDocument(Uri, rewrite.Output!);
        Assert.DoesNotContain("Convert to precondition check", await ActionTitlesAtAsync(workspace, line));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParameterReject_OffersNoInvalidConversion(bool substituted)
    {
        var source = "module Test.Guard\nerror E { Bad }\npure F(n: Integer, e: E): Integer rejects E\nverify \"f\" { (1, E.Bad) == 1\n(7, E.Bad) rejects E.Bad }\n{\n"
            + (substituted ? "let local = e;\n" : "") + "if (n == 7) { reject " + (substituted ? "local" : "e") + "; }\nreturn n; }";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var line = source[..source.IndexOf("if (", StringComparison.Ordinal)].Count(c => c == '\n');
        var titles = await ActionTitlesAtAsync(workspace, line);
        Assert.DoesNotContain("Convert to precondition check", titles);
    }

    // Guard `if (...)` is on (1-based) line 6 -> LSP line 5.
    private const string Guarded = """
        module Test.CA

        pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
            rejects MoneyError
        {
            if (a.Currency != b.Currency) {
                reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };
            }
            return a;
        }
        shape MoneyValue { Currency: String }
        error MoneyError { CurrencyMismatch(Left: String, Right: String) }
        """;

    private static TrulicWorkspace OpenGuarded()
    {
        var ws = new TrulicWorkspace();
        ws.OpenDocument(Uri, Guarded);
        return ws;
    }

    private static async Task<IReadOnlyList<string>> ActionTitlesAtAsync(TrulicWorkspace ws, int lspLine, string uri = Uri) =>
        (await ActionsAtAsync(ws, lspLine, uri)).Select(action => action.Title).ToList();

    private static async Task<IReadOnlyList<CodeAction>> ActionsAtAsync(TrulicWorkspace ws, int lspLine, string uri)
    {
        var handler = new TrulicCodeActionHandler(ws);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(uri) },
                Range = new LspRange(new Position(lspLine, 4), new Position(lspLine, 4)),
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>() },
            },
            CancellationToken.None);

        return (result ?? new CommandOrCodeActionContainer()).Where(item => item.IsCodeAction)
            .Select(item => item.CodeAction!).ToList();
    }

    [Theory]
    [InlineData(false, " {}")]
    [InlineData(true, " {}")]
    [InlineData(false, "(\"x\")")]
    [InlineData(true, "(\"x\")")]
    public async Task RefusedAliasApplications_OfferNoConversion(bool imported, string application)
    {
        var ws = new TrulicWorkspace();
        if (imported)
            ws.OpenDocument("file:///library.trulic", "module Test.Library\ntype Code: Integer check value > 0 rejects Worse");
        ws.OpenDocument(Uri, "module Test.Fix\n" + (imported ? "import Test.Library\n" : "type Code: Integer check value > 0 rejects Worse\n")
            + $"pure F(n: Integer): Integer rejects Code.Worse\n{{\n  if (n == 7) {{ reject Code.Worse{application}; }}\n  return n;\n}}");
        var titles = await ActionTitlesAtAsync(ws, 4);
        Assert.DoesNotContain("Convert to precondition check", titles);
    }

    [Fact]
    public async Task QuickFix_IsOffered_OnGuardLine()
    {
        var titles = await ActionTitlesAtAsync(OpenGuarded(), lspLine: 5);
        Assert.Contains("Convert to precondition check", titles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuardActionsStayWithTheirOwnDocument(bool reverse)
    {
        const string first = """
            module Test.Dup
            error E { Bad }
            pure F(n: Integer): Integer rejects E
              verify "f" { (1) == 1
                (2) rejects E.Bad }
            {
              if (n == 2) { reject E.Bad; }
              return n;
            }
            error W { Worse }
            """;
        const string secondUri = "file:///second.trulic";
        const string uniqueUri = "file:///unique.trulic";
        const string second = """
            module Test.Dup
            error W { Worse }
            pure G(n: Integer, k: Integer): Integer rejects W
              verify "g" { (1, 1) == 1
                (1, 9) rejects W.Worse }
            {
              let m = k; if (m == 9) { reject W.Worse; }
              return n;
            }
            error E { Bad }
            """;
        var unique = first.Replace("module Test.Dup", "module Test.Unique", StringComparison.Ordinal);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(reverse ? secondUri : Uri, reverse ? second : first);
        workspace.OpenDocument(reverse ? Uri : secondUri, reverse ? first : second);
        workspace.OpenDocument(uniqueUri, unique);

        foreach (var (uri, source) in new[] { (secondUri, second), (Uri, first) })
        {
            Assert.DoesNotContain("Convert to precondition check", await ActionTitlesAtAsync(workspace, 6, uri));
            var state = workspace.PreconditionsOf(uri)!.Value;
            Assert.Equal(source, state.Source);
            Assert.Empty(state.Rewrites);
        }

        var action = Assert.Single(await ActionsAtAsync(workspace, 6, uniqueUri),
            item => item.Title == "Convert to precondition check");
        Assert.Equal("trulic.convertToPrecondition", action.Command!.Name);
        Assert.Equal(uniqueUri, action.Command.Arguments![0]!.ToString());
        Assert.Equal(6, action.Command.Arguments![1]!.ToObject<int>());
        var uniqueState = workspace.PreconditionsOf(uniqueUri)!.Value;
        Assert.Equal(unique, uniqueState.Source);
        var rewrite = Assert.Single(uniqueState.Rewrites);
        var condition = Assert.IsType<Trulic.Compiler.Ast.BinaryExpr>(rewrite.NewCheck.Condition);
        Assert.Equal("n", Assert.IsType<Trulic.Compiler.Ast.IdentifierExpr>(condition.Left).Name);
        Assert.Equal("!=", condition.Operator);
        Assert.Equal("2", Assert.IsType<Trulic.Compiler.Ast.LiteralExpr>(condition.Right).RawValue);
        Assert.Equal(["E", "Bad"], Assert.IsType<Trulic.Compiler.Ast.QualifiedIdentifierExpr>(rewrite.NewCheck.RejectsExpr).Parts);
    }

    [Fact]
    public async Task SilencedGuardAdviceStillOffersConversion()
    {
        var workspace = OpenGuarded();
        workspace.ProjectConfig = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                ["TRULIC6001"] = Trulic.Compiler.Config.ConfigSeverityOverride.None,
                ["TRULIC6002"] = Trulic.Compiler.Config.ConfigSeverityOverride.None,
            },
        };
        Assert.Contains("Convert to precondition check", await ActionTitlesAtAsync(workspace, 5));
    }

    [Fact]
    public async Task QuickFix_IsNotOffered_OnReturnLine()
    {
        // The `return a;` line (1-based 9 -> LSP 8) is not a guard.
        var titles = await ActionTitlesAtAsync(OpenGuarded(), lspLine: 8);
        Assert.DoesNotContain("Convert to precondition check", titles);
    }

    [Fact]
    public void SingleGuardRewrite_ConvertsOnlyTheTargetedGuard()
    {
        const string twoGuards = """
            module Test.CA

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer
                rejects RangeError
            {
                if (value < min) {
                    reject RangeError.TooLow(value);
                }
                if (value > max) {
                    reject RangeError.TooHigh(value);
                }
                return value;
            }
            error RangeError { TooLow(Value: Integer), TooHigh(Value: Integer) }
            """;

        // The second guard's `if` is on 1-based line 9.
        var result = IfRejectRewriter.Rewrite(
            twoGuards, new FormattingOptions(IndentStyle: IndentStyle.Spaces2), onlyGuardLine: 9);

        Assert.Equal(1, result.Applied);
        Assert.Contains("check value <= max rejects RangeError.TooHigh(value)", result.Output);
        // The first guard is untouched.
        Assert.Contains("if (value < min)", result.Output);
        Assert.DoesNotContain("check value >= min", result.Output);
    }
}
