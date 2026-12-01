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
          check value.Length > 0 rejects NoItems("a list of items is not empty")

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
        Assert.Equal(alias, landing.Type.Name);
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
    [InlineData("let none: Present = None;", "None", "`None` is not a valid Present: it fails `value != None` (Present.Absent).")]
    [InlineData("let zero: NotZero = Some(0);", "Some(0)", "`Some(0)` is not a valid NotZero: it fails `value != Some(0)` (NotZero.Zeroed).")]
    [InlineData("let empty: Items = [];", "[]", "`[]` is not a valid Items: it fails `value.Length > 0` (Items.NoItems).")]
    [InlineData("let boxed = ItemsBox { V: [] };", "[]", "`[]` is not a valid Items: it fails `value.Length > 0` (Items.NoItems).")]
    [InlineData("let constant: Positives = [1, 0];", "[1, 0]", "`[1, 0]` is not a valid Positives: it fails `value.all(x => x > 0)` (Positives.NotPositive).")]
    [InlineData("let known: Positives = [n, 0];", "[n, 0]", "`[n, 0]` is not a valid Positives: it fails `value.all(x => x > 0)` (Positives.NotPositive).")]
    [InlineData("let h: OptBA = Some(b);", "Some(b)", "`Some(b)` is not a valid OptBA: it fails `value == None` (E.Bad).")]
    public void ALiteralTheJudgeReads_ThatFailsACheck_IsASureFailure(string line, string literal, string message)
    {
        var body = $$"""
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type OptBA: Option<BA>
              check value == None rejects E.Bad
            pure Build(n: Integer, b: B): Integer
              verify "rows" { (1, B { N: 1 }) == 1 }
            {
              {{line}}
              return n;
            }
            """;

        var error = Assert.Single(Errors(body, SureFailure));
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        Assert.Equal(At(body, line, literal), (error.Location.Line, error.Location.Column));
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

    private const string ConvertingSomeHeader = """
        module Ll.SomeOuter
        error E { Bad }
        shape B { N: Integer }
        type BA: B
        type OtherB: B
        type OptBA: Option<BA>
          check match value { Some(x) => x.N > 0, None => false } rejects E.Bad
        type OuterOptBA: OptBA
          check value != None rejects E.Bad
        union Box<T> { Full(V: T) }
        shape Holder<T> { V: T }
        shape Wrap { V: OptBA }
        pure Use(o: OptBA): Integer
          verify "v" { (Some(BA(B { N: 1 }))) == 1 }
        { return 1; }

        """;

    [Theory]
    [InlineData("Integer", "let h = Box<OptBA>.Full(Some(b)); return 1;")]
    [InlineData("Integer", "let h = Holder<OptBA> { V: Some(b) }; return 1;")]
    [InlineData("Integer", "let h: OptBA = Some(b); return 1;")]
    [InlineData("OptBA", "return Some(b);")]
    [InlineData("Integer", "let n = Use(Some(b)); return n;")]
    [InlineData("Integer", "let h = Wrap { V: Some(b) }; return 1;")]
    [InlineData("Integer", "let xs: List<OptBA> = [Some(b)]; return 1;")]
    [InlineData("Integer", "let m: Map<String, OptBA> = Map { \"k\": Some(b) }; return 1;")]
    public void AConstructedSomeWithConvertingPayload_LandsAtTheOuterAlias(string returnType, string body)
    {
        var source = ConvertingSomeHeader + $$"""
            pure F(b: B): {{returnType}}
            { {{body}} }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");

        var landing = Assert.Single(LandingSites.InFunction(function, analysis));
        var some = Assert.IsType<SomeExpr>(landing.Node);
        Assert.Equal("OptBA", landing.Type.Name);

        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var lineIndex = lines.Length - 1;
        var expectedCol = lines[lineIndex].IndexOf("Some(b)", StringComparison.Ordinal) + 1;
        Assert.Equal((lineIndex + 1, expectedCol), (some.Location.Line, some.Location.Column));
        Assert.Empty(LandingSites.StoredContainerLandingsAt(some, analysis));
    }

    [Theory]
    [InlineData("B", "T", "Some(x)")]
    [InlineData("Integer", "Decimal", "Some(x)")]
    [InlineData("Integer", "WidenedChoice", "Some(x)")]
    [InlineData("Integer", "AliasChoice", "Some(x)")]
    [InlineData("B", "TraitChoice", "Some(x)")]
    [InlineData("Integer", "Choice", "Some(x)")]
    [InlineData("Integer", "Option<Choice>", "Some(Some(x))")]
    public void AConstructedSomeWithConvertingPayload_LandsAtTheOuterAliasAcrossPayloadKinds(
        string parameterType, string elementType, string expression)
    {
        var source = $$"""
            module Ll.SomePayloadKinds
            error E { Bad }
            trait T { N: Integer }
            shape B: T { N: Integer }
            type Qty: Integer
            union WidenedChoice(Decimal, String)
            union AliasChoice(Qty, String)
            union TraitChoice(T, String)
            union Choice(Integer, String)
            type Opt: Option<{{elementType}}>
              check value != None rejects E.Bad
            private pure F(x: {{parameterType}}): Integer
            { let h: Opt = {{expression}}; return 1; }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single();

        var landing = Assert.Single(LandingSites.InFunction(function, analysis));
        var some = Assert.IsType<SomeExpr>(landing.Node);
        Assert.Equal("Opt", landing.Type.Name);

        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var lineIndex = lines.Length - 1;
        var expectedCol = lines[lineIndex].IndexOf(expression, StringComparison.Ordinal) + 1;
        Assert.Equal((lineIndex + 1, expectedCol), (some.Location.Line, some.Location.Column));
        Assert.Empty(LandingSites.StoredContainerLandingsAt(some, analysis));
    }

    [Fact]
    public void AConstructedSomeWithConvertingPayload_LandsThroughAnAliasChain_InnermostFirst()
    {
        var source = ConvertingSomeHeader + """
            pure F(b: B): Integer
            { let h: OuterOptBA = Some(b); return 1; }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");

        var landings = LandingSites.InFunction(function, analysis);
        Assert.Equal(new[] { "OptBA", "OuterOptBA" }, landings.Select(l => l.Type.Name));
        Assert.IsType<SomeExpr>(landings[0].Node);
        Assert.Same(landings[0].Node, landings[1].Node);
    }

    [Fact]
    public void AConstructedSomeWithConvertingPayload_RespectsControlsAndRuleBoundary()
    {
        var cleanSource = ConvertingSomeHeader + """
            type OptD: Option<Decimal>
              check match value { Some(x) => x > 0, None => false } rejects E.Bad
            private pure AlreadyValid(o: OptBA): Integer
            {
              let a = Box<OptBA>.Full(o);
              let b = Holder<OptBA> { V: o };
              return 1;
            }
            private pure PlainOption(b: B): Integer
            {
              let a = Box<Option<BA>>.Full(Some(b));
              let c = Holder<Option<BA>> { V: Some(b) };
              return 1;
            }
            private pure OperandAndFoldAndMap(od: OptD, n: Integer, b: B, bs: List<B>): List<OptBA>
            {
              let eq = od == Some(n);
              let folded: OptBA = bs.fold(Some(b), acc => x => Some(x));
              return bs.map(x => Some(x));
            }
            private pure ExplicitCall(b: B): Integer
            {
              let c = OptBA(Some(b));
              return match OptBA(Some(b)) { E.Bad => 0, _ => 1 };
            }
            """;
        var module = TrulicParser.Parse(cleanSource);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var analysis = ModuleAnalysis.Build(module, [module]);

        Assert.Empty(LandingSites.InFunction(module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "AlreadyValid"), analysis));
        Assert.Empty(LandingSites.InFunction(module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "PlainOption"), analysis));

        var boundary = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "OperandAndFoldAndMap");
        var boundaryLandings = LandingSites.InFunction(boundary, analysis);
        // Only the completed fold call lands at OptBA; neither the operand, the own-type fold seed, nor the deferred map body lands.
        var foldLanding = Assert.Single(boundaryLandings);
        Assert.IsType<CallExpr>(foldLanding.Node);
        Assert.Equal("OptBA", foldLanding.Type.Name);
        var eqSome = (SomeExpr)((BinaryExpr)((LetStatement)boundary.Body!.Statements[0]).Value).Right;
        Assert.Empty(LandingSites.LandingsAt(eqSome, analysis));
        var mapCall = (CallExpr)((ReturnStatement)boundary.Body.Statements[2]).Value;
        var mapSome = (SomeExpr)((LambdaExpr)mapCall.Arguments[0]).Body;
        Assert.Empty(LandingSites.LandingsAt(mapSome, analysis));
        Assert.Equal(new[] { "OptBA" }, LandingSites.StoredContainerLandingsAt(mapCall, analysis).Select(l => l.Alias.Name));

        var explicitCall = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "ExplicitCall");
        var callLanding = Assert.Single(LandingSites.InFunction(explicitCall, analysis));
        Assert.IsType<CallExpr>(callLanding.Node);
        Assert.Equal("OptBA", callLanding.Type.Name);

        var incompatibleSource = ConvertingSomeHeader + """
            private pure Incompatible(other: OtherB, s: String): Integer
            {
              let a: OptBA = Some(other);
              let c: OptBA = Some(s);
              return 1;
            }
            """;
        var incompatibleModule = TrulicParser.Parse(incompatibleSource);
        var incompatibleErrors = SemanticAnalyzer.Analyze([incompatibleModule]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "TRULIC2147", "TRULIC2147" }, incompatibleErrors);
        var incompatibleAnalysis = ModuleAnalysis.Build(incompatibleModule, [incompatibleModule]);
        var incompatible = incompatibleModule.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Incompatible");
        Assert.Empty(LandingSites.InFunction(incompatible, incompatibleAnalysis));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AConstructedSomeWithConvertingPayload_CarriedClause_CountsAsRaised(bool hasRejectsRow)
    {
        var rejectsRow = hasRejectsRow ? "\n                (B { N: 0 }) rejects E.Bad" : "";
        var source = ConvertingSomeHeader + $$"""
            pure F(b: B): Integer
              rejects E.Bad
              verify "ok" {
                (B { N: 3 }) == 1{{rejectsRow}}
              }
            { let h = Box<OptBA>.Full(Some(b)); return 1; }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == NeverRaised);
        if (hasRejectsRow)
            Assert.DoesNotContain(diagnostics, d => d.Code == "TRULIC3002");
        else
            Assert.Single(diagnostics, d => d.Code == "TRULIC3002");
    }
}
