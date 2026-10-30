using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A literal the slot types as an alias itself lands at it (#751): <c>[]</c>,
/// a list literal, <c>None</c> and <c>Some(…)</c> at an alias over a container
/// take the slot's type, so no conversion is recorded for them, yet the host
/// builds the alias from them and runs its checks. Each is a landing like
/// any other: the constant judge decides it where it reads every check
/// (<c>TRULIC2173</c> when one fails), it counts as raising the rejections it
/// can, and any other is the gate's. An operand of a comparison takes the
/// other operand's type and builds no alias value, so it is no landing.
/// </summary>
public class LiteralLandingTests
{
    // The codes are spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string SureFailure = "TRULIC2173";
    private const string NeverRaised = "TRULIC3003";

    private const string Header = """
        module Ll.Sites

        type Busy: List<Integer>
          check value.count(x => x > 0) > 0 rejects Idle("a busy list holds a positive item")

        type Items: List<Integer>
          check value.length > 0 rejects NoItems("a list of items is not empty")

        type Positives: List<Integer>
          check value.all(x => x > 0) rejects NotPositive("every item is positive")

        type NotZero: Option<Integer>
          check value != Some(0) rejects Zeroed("not a zero")

        type Present: Option<Integer>
          check value != None rejects Absent("a value is present")

        shape BusyBox {
          V: Busy
        }

        shape ItemsBox {
          V: Items
        }

        pure Take(v: Busy): Integer
          verify "rows" { ([1]) == 1 }
        {
          return 1;
        }

        """;

    private const string Sites = """
        pure Sites(n: Integer): Busy
          verify "rows" { (1) == [1] }
        {
          let annotated: Busy = [];
          let boxed = BusyBox { V: [] };
          let passed = Take([]);
          let some: NotZero = Some(n);
          let listed: Busy = [n];
          let compared = annotated == [];
          let branched: Busy = if (n > 0) { [] } else { [n] };
          let matched: NotZero = match n { 0 => None, _ => Some(n) };
          return [];
        }
        """;

    private static (ModuleDecl Module, ModuleAnalysis Analysis) Build(string body)
    {
        var module = TrulicParser.Parse(Header + body);
        return (module, ModuleAnalysis.Build(module, [module]));
    }

    private static List<Diagnostic> Errors(string body, string code) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Header + body)]).Diagnostics
            .Where(d => d.Code == code)
            .ToList();

    /// <summary>The line and column of <paramref name="literal"/> on the
    /// first line that holds <paramref name="line"/>.</summary>
    private static (int Line, int Column) At(string body, string line, string literal)
    {
        var lines = (Header + body).ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
            if (lines[i].IndexOf(line, StringComparison.Ordinal) is var start and >= 0)
                return (i + 1, lines[i].IndexOf(literal, start, StringComparison.Ordinal) + 1);
        throw new InvalidOperationException($"`{line}` is not in the source");
    }

    [Theory]
    [InlineData("let annotated: Busy = [];", "[]", "Busy")]
    [InlineData("let boxed = BusyBox { V: [] };", "[]", "Busy")]
    [InlineData("let passed = Take([]);", "[]", "Busy")]
    [InlineData("let some: NotZero = Some(n);", "Some(n)", "NotZero")]
    [InlineData("let listed: Busy = [n];", "[n]", "Busy")]
    [InlineData("return [];", "[]", "Busy")]
    // Each result of a branch lands on its own.
    [InlineData("let branched: Busy = if (n > 0) { [] } else { [n] };", "[]", "Busy")]
    [InlineData("let branched: Busy = if (n > 0) { [] } else { [n] };", "[n]", "Busy")]
    [InlineData("let matched: NotZero = match n { 0 => None, _ => Some(n) };", "None", "NotZero")]
    [InlineData("let matched: NotZero = match n { 0 => None, _ => Some(n) };", "Some(n)", "NotZero")]
    public void ALiteralTheSlotTypesAsAnAlias_LandsThere(string line, string literal, string alias)
    {
        var (module, analysis) = Build(Sites);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Sites");
        var landings = LandingSites.InFunction(function, analysis);

        var at = At(Sites, line, literal);
        var landing = Assert.Single(landings, l => (l.Node.Location.Line, l.Node.Location.Column) == at);
        Assert.Equal(alias, landing.Alias.Name);
    }

    [Fact]
    public void AnOperandOfAComparison_IsNoLanding()
    {
        var (module, analysis) = Build(Sites);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Sites");
        var line = At(Sites, "let compared = annotated == [];", "[]").Line;

        Assert.DoesNotContain(LandingSites.InFunction(function, analysis), l => l.Node.Location.Line == line);
    }

    [Theory]
    [InlineData("let none: Present = None;", "`None` is not a valid Present: it fails `value != None` (Present.Absent).")]
    [InlineData("let zero: NotZero = Some(0);", "`Some(0)` is not a valid NotZero: it fails `value != Some(0)` (NotZero.Zeroed).")]
    [InlineData("let empty: Items = [];", "`[]` is not a valid Items: it fails `value.length > 0` (Items.NoItems).")]
    [InlineData("let boxed = ItemsBox { V: [] };", "`[]` is not a valid Items: it fails `value.length > 0` (Items.NoItems).")]
    [InlineData("let constant: Positives = [1, 0];", "`[1, 0]` is not a valid Positives: it fails `value.all(x => x > 0)` (Positives.NotPositive).")]
    [InlineData("let known: Positives = [n, 0];", "`[n, 0]` is not a valid Positives: it fails `value.all(x => x > 0)` (Positives.NotPositive).")]
    public void ALiteralTheJudgeReads_ThatFailsACheck_IsASureFailure(string line, string message)
    {
        var body = $$"""
            pure Build(n: Integer): Integer
              verify "rows" { (1) == 1 }
            {
              {{line}}
              return n;
            }
            """;

        var error = Assert.Single(Errors(body, SureFailure));
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    // `all` over no item holds, `any` item that is no constant is unknown.
    [InlineData("let empty: Positives = [];")]
    [InlineData("let unknown: Positives = [n];")]
    [InlineData("let present: Present = Some(n);")]
    [InlineData("let absent: NotZero = None;")]
    // The judge does not read `count`: the gate's question.
    [InlineData("let busy: Busy = [];")]
    public void ALiteralTheJudgeAcceptsOrCannotDecide_IsNoSureFailure(string line)
    {
        var body = $$"""
            pure Build(n: Integer): Integer
              verify "rows" { (1) == 1 }
            {
              {{line}}
              return n;
            }
            """;

        Assert.Empty(Errors(body, SureFailure));
    }

    [Fact]
    public void ALiteralsLanding_RaisesTheRejectionsItsChecksName()
    {
        const string body = """
            pure Start(n: Integer): Integer
              rejects Busy.Idle
              verify "rows" {
                (0) == 0
                (1) rejects Busy.Idle
              }
            {
              if (n > 0) {
                let busy: Busy = [];
                return 1;
              }
              return 0;
            }
            """;

        Assert.Empty(Errors(body, NeverRaised));
    }
}
