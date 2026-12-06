using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class GenericPayloadLandingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void IssueForms_AndIndependentShapeControls(bool checkedAlias, bool holder)
    {
        var target = checkedAlias ? "Prices" : "Map<String, Integer>";
        var source = $$"""
            module Test.IssuePayload
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Count: Integer
            type Prices: Map<String, BA>
              check value.Length > 1 rejects E.Bad
            union Box<T> { Full(V: T) }
            shape Holder<T> { V: T }
            pure F(m: {{(checkedAlias ? "Map<String, B>" : "Map<String, Count>")}}): {{(holder ? "Holder" : "Box")}}<{{target}}>
              verify "v" { (Map {}) == {{(holder ? $"Holder<{target}> {{ V: Map {{}} }}" : "Box.Full(Map {})")}} }
            { return {{(holder ? $"Holder<{target}> {{ V: m }}" : checkedAlias ? "Box<Prices>.Full(m)" : "Box.Full(m)")}}; }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d =>
            $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")));
    }

    [Theory]
    [InlineData("Map<String, Count>", "Map<String, Other>", "TRULIC2147")]
    [InlineData("Map<Integer, Integer>", "Map<String, Integer>", "TRULIC2146")]
    [InlineData("Map<String, String>", "Map<String, Integer>", "TRULIC2146")]
    [InlineData("List<Integer>", "List<Decimal>", "TRULIC2146")]
    [InlineData("Map<String, Integer>", "Map<String, Decimal>", "TRULIC2146")]
    [InlineData("Set<Integer>", "Set<Decimal>", "TRULIC2001")]
    [InlineData("Inner<Count>", "Inner<Integer>", null)]
    [InlineData("Inner<Integer>", "Inner<Count>", "TRULIC2146")]
    [InlineData("Inner<Decimal>", "Inner<Integer>", "TRULIC2146")]
    [InlineData("Different", "Inner<Integer>", "TRULIC2147")]
    public void ExistingRelationsFollowCurrentMainAndPayloadRules(string source, string target, string? code)
    {
        foreach (var braces in new[] { false, true })
        {
            var construction = braces ? "Box.Full { V: m }" : "Box.Full(m)";
            var input = source.StartsWith("Map", System.StringComparison.Ordinal) ? "Map {}"
                : source.StartsWith("List", System.StringComparison.Ordinal) ? "[]"
                : source.StartsWith("Set", System.StringComparison.Ordinal) ? "Set {}"
                : source == "Different" ? "Different { V: 1 }" : $"{source} {{ V: 1 }}";
            var text = $$"""
                module Test.PayloadRefusal
                type Count: Integer
                type Other: Integer
                shape Inner<T> { V: T }
                shape Different { V: Integer }
                union Box<T> { Full(V: T) }
                pure F(m: {{source}}): Integer
                  verify "v" { ({{input}}) == 0 }
                { let b: Box<{{target}}> = {{construction}}; return 0; }
                """;
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(text)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            if (code is null)
            {
                Assert.Empty(errors);
                continue;
            }
            Assert.Equal(Enumerable.Repeat(code, source.StartsWith("Set", System.StringComparison.Ordinal) ? 3 : 1), errors.Select(d => d.Code));
            Assert.All(errors, error => Assert.Contains(source.StartsWith("Set", System.StringComparison.Ordinal) ? "Set" : target, error.Message, System.StringComparison.Ordinal));
            Assert.True(errors[0].Location.Line > 0 && errors[0].Location.Column > 0);
            if (code == "TRULIC2146" && (source.StartsWith("Map", System.StringComparison.Ordinal) || source.StartsWith("List", System.StringComparison.Ordinal)))
                Assert.Equal($"A value of type `{source}` cannot fill the `{target}` slot required here by payload field 'V' of variant 'Box.Full': "
                    + "its type arguments do not permit this stored container landing. "
                    + $"Pass a value of type `{target}`.", Assert.Single(errors).Message);
        }
    }

    [Theory]
    [InlineData("Box.Full(n, m)")]
    [InlineData("Box.Full { Seed: n, V: m }")]
    public void InferredInstance_RecordsLaterStoredPayloadSlot(string construction)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Recheck
            error E { Bad }
            type Count: Integer
              check value > 0 rejects E.Bad
            union Box<T> { Full(Seed: T, V: Map<String, T>) }
            pure F(n: Count, m: Map<String, Integer>): Integer
            { let b = {{construction}}; return 0; }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var constructed = ((LetStatement)function.Body!.Statements[0]).Value;
        var value = constructed is CallExpr call ? call.Arguments[1] : ((ConstructExpr)constructed).Assignments[1].Value;
        Assert.Equal("Map<String, Integer>", analysis.Typed.TypeOf(value)!.Type.Format());
        Assert.Null(analysis.Typed.SlotAt(value));
        var slot = analysis.Typed.MisfitSlotAt(value);
        Assert.NotNull(slot);
        Assert.Equal("Map<String, Count>", slot.Type.Format());
        Assert.Empty(LandingSites.ConversionLandingsAt(value, analysis));
        Assert.Equal(new[] { "Count" }, LandingSites.StoredContainerLandingsAt(value, analysis).Select(l => l.Alias.Name));
    }

    [Theory]
    [InlineData("9223372036854775808", true)]
    [InlineData("-9223372036854775809", true)]
    [InlineData("9223372036854775807", false)]
    [InlineData("-9223372036854775808", false)]
    public void InferredIntegerPayload_KeepsItsRangeDiagnostic(string value, bool outside)
    {
        foreach (var later in new[] { false, true })
        {
            var source = $$"""
                module Test.InferredRange
                union Box<T> { Full(V: T) }
                union Later<T> { Full(Seed: T, V: Map<String, T>) }
                pure F(m: Map<String, Integer>): Integer
                  verify "v" { (Map {}) == 0 }
                { let b = {{(later ? $"Later.Full({value}, m)" : $"Box.Full({value})")}}; return 0; }
                """;
            var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            var expected = (later ? new[] { "TRULIC2067" } : System.Array.Empty<string>())
                .Concat(outside ? new[] { "TRULIC2054" } : []).OrderBy(c => c);
            Assert.Equal(expected, errors.Select(d => d.Code).OrderBy(c => c));
            if (outside)
            {
                var range = Assert.Single(errors, d => d.Code == "TRULIC2054");
                Assert.Equal(6, range.Location.Line);
                Assert.Contains("Integer", range.Message, System.StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("Count", "9223372036854775808", true)]
    [InlineData("Count", "-9223372036854775809", true)]
    [InlineData("Plain", "9223372036854775808", true)]
    [InlineData("Decimal", "9223372036854775808", true)]
    [InlineData("Integer", "9223372036854775808", true)]
    [InlineData("Count", "9223372036854775807", false)]
    public void InferredLaterIntegerPayload_KeepsItsRangeDiagnostic(string seedType, string value, bool outside)
    {
        var source = $$"""
            module Test.InferredLaterRange
            error E { Bad }
            type Count: Integer
              check value > 0 rejects E.Bad
              verify "zero" { (0) rejects E.Bad }
            type Plain: Integer
            union Two<T> { Full(Seed: T, V: T) }
            pure F(n: {{seedType}}): Integer
              verify "v" { (1) == 0 }
            { let b = Two.Full(n, {{value}}); return 0; }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(outside ? ["TRULIC2054", "TRULIC2067"] : new[] { "TRULIC2067" },
            errors.Select(d => d.Code).OrderBy(c => c));
        if (outside)
        {
            var range = Assert.Single(errors, d => d.Code == "TRULIC2054");
            Assert.Equal(10, range.Location.Line);
            Assert.Equal(23, range.Location.Column);
            Assert.Contains($"integer literal `{value}` is outside the runtime range", range.Message, System.StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Integer", "Count", true)]
    [InlineData("List<String>", "List<Integer>", false)]
    public void RecheckedScalarSlots_DistinguishConversionsAndRefusals(string source, string target, bool converts)
    {
        var module = TrulicParser.Parse($$"""
            module Test.RecheckedScalar
            type Count: Integer
            union Box<T> { Full(Seed: T, V: T) }
            pure F(seed: {{target}}, value: {{source}}): Integer
              verify "v" { ({{(target == "Count" ? "1, 2" : "[], []")}}) == 0 }
            { let b = Box.Full(seed, value); return 0; }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var call = (CallExpr)((LetStatement)function.Body!.Statements[0]).Value;
        var argument = call.Arguments[1];
        Assert.Equal(source, analysis.Typed.TypeOf(argument)!.Type.Format());
        Assert.Equal(converts ? target : null, analysis.Typed.SlotAt(argument)?.Type.Format());
        Assert.Equal(converts ? null : target, analysis.Typed.MisfitSlotAt(argument)?.Type.Format());
        var codes = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code).OrderBy(c => c);
        Assert.Equal(new[] { "TRULIC2067" }, codes);
    }

    [Theory]
    [InlineData("if (flag) { m } else { m }")]
    [InlineData("match flag { true => m, false => m }")]
    public void RecheckedCompositePayload_WalksEachLeafAtTheInferredSlot(string expression)
    {
        var module = TrulicParser.Parse($$"""
            module Test.RecheckedComposite
            error E { Bad }
            type Count: Integer check value > 0 rejects E.Bad
            union Box<T> { Full(Seed: T, V: Map<String, T>) }
            pure F(n: Count, m: Map<String, Integer>, flag: Boolean): Integer
            { let b = Box.Full(n, {{expression}}); return 0; }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var call = (CallExpr)((LetStatement)function.Body!.Statements[0]).Value;
        var slot = analysis.BindType(TrulicParser.ParseTypeRef("Map<String, Count>"))!;
        var leaves = analysis.Typed.ResultsAt(call.Arguments[1], slot, analysis).ToArray();
        Assert.Equal(2, leaves.Length);
        Assert.Empty(LandingSites.StoredContainerLandingsAt(call.Arguments[1], analysis));
        foreach (var leaf in leaves)
        {
            Assert.Equal("Map<String, Integer>", analysis.Typed.TypeOf(leaf.Node)!.Type.Format());
            Assert.Null(analysis.Typed.SlotAt(leaf.Node));
            Assert.Equal("Map<String, Count>", analysis.Typed.MisfitSlotAt(leaf.Node)!.Type.Format());
            Assert.Equal(new[] { "Count" }, LandingSites.StoredContainerLandingsAt(leaf.Node, analysis).Select(l => l.Alias.Name));
        }
    }

    [Theory]
    [InlineData("L.Box.Full(m)", false)]
    [InlineData("L.Make(m)", true)]
    public void AQualifiedValueHeadOrFunction_DoesNotBecomeTheExpectedVariant(string expression, bool function)
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib
            union Box<T> { Full(V: T) }
            pure Make(m: Integer): Integer { return m; }
            """);
        var app = TrulicParser.Parse($$"""
            module Test.App
            import Test.Lib as L
            pure F({{(function ? "" : "L: Integer, ")}}m: Integer): Box<String>
            { return {{expression}}; }
            """);
        var analysis = ModuleAnalysis.Build(app, [app, lib]);
        var call = (CallExpr)((ReturnStatement)app.Declarations.OfType<FunctionDecl>().Single().Body!.Statements[0]).Value;
        Assert.IsNotType<Trulic.Compiler.Analysis.Binding.Symbol.Variant>(analysis.Typed.SymbolOf(call.Target));
        if (function) Assert.IsType<Trulic.Compiler.Analysis.Binding.Symbol.Declaration>(analysis.Typed.SymbolOf(call.Target));
    }

    [Theory]
    [InlineData("Box.Full(d)")]
    [InlineData("Test.SelfQual.Box.Full(d)")]
    public void ResolvedQualifiedScalarPayload_RetainsItsSourceDiagnostic(string expression)
    {
        var source = $$"""
            module Test.SelfQual
            union Box<T> { Full(V: T) }
            pure F(d: Decimal): Box<Integer>
              verify "v" { (1.5) == Box.Full(1) }
            { return {{expression}}; }
            """;
        var error = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("TRULIC2076", error.Code);
        Assert.Contains("Decimal", error.Message, System.StringComparison.Ordinal);
        Assert.Contains("Integer", error.Message, System.StringComparison.Ordinal);
        Assert.Equal((5, source.Split('\n')[4].IndexOf("d)", System.StringComparison.Ordinal) + 1),
            (error.Location.Line, error.Location.Column));
    }

    public static System.Collections.Generic.IEnumerable<object[]> ResultBoundaryCells =>
        from pair in new (string Source, string Target, bool Refused)[]
        {
            ("List<Result<Count, String>>", "List<Result<Integer, String>>", true),
            ("List<Result<Integer, Name>>", "List<Result<Integer, String>>", true),
            ("List<Result<Result<Count, String>, Name>>", "List<Result<Result<Integer, String>, String>>", true),
            ("Map<String, Result<Count, String>>", "Map<String, Result<Integer, String>>", true),
            ("List<Option<Result<Count, String>>>", "List<Option<Result<Integer, String>>>", true),
            ("Map<Count, Result<Integer, String>>", "Map<Integer, Result<Integer, String>>", false),
            ("Map<Count, Result<Count, String>>", "Map<Integer, Result<Count, String>>", false),
            ("List<Result<Count, String>>", "List<Result<Count, String>>", false),
            ("List<Count>", "List<Integer>", false),
            ("Map<String, Count>", "Map<String, Integer>", false),
            ("Option<List<Count>>", "Option<List<Integer>>", false),
            ("Result<Count, String>", "Result<Integer, String>", false),
        }
        from chain in new[] { "none", "elements", "source", "target" }
        from route in new[] { "explicit", "context", "context-named", "holder", "later-named" }
        select new object[] { pair.Source, pair.Target, pair.Refused, chain, route };

    // Explicit typed brace heads do not parse; multi-field positional payloads are refused by ADR-0013.
    [Fact]
    public void ResultBoundaryPopulation_IsTheDeclaredCross()
    {
        Assert.Equal(240, ResultBoundaryCells.Count());
        Assert.Equal(80, ResultBoundaryCells.Count(c => (bool)c[2] && (string)c[4] != "holder"));
        Assert.Equal(160, ResultBoundaryCells.Count(c => !(bool)c[2] || (string)c[4] == "holder"));
    }

    [Theory]
    [MemberData(nameof(ResultBoundaryCells))]
    public void ResultDependentPayloadAdmission_StaysWithinItsBoundary(
        string sourceType, string targetType, bool refused, string chain, string route)
    {
        var source = chain == "source" ? "Source" : sourceType;
        var target = chain == "target" ? "Target" : targetType;
        var expression = route switch
        {
            "explicit" => $"Box<{target}>.Full(m)",
            "context" => "Box.Full(m)",
            "context-named" => "Box.Full { V: m }",
            "holder" => $"Holder<{target}> {{ V: m }}",
            _ => "Later.Full { Seed: seed, V: m }",
        };
        var later = route.StartsWith("later", System.StringComparison.Ordinal);
        var text = $$"""
            module Test.ResultBoundary
            type CountRoot: Integer
            type Count: {{(chain == "elements" ? "CountRoot" : "Integer")}}
            type Name: String
            type SourceRoot: {{sourceType}}
            type Source: SourceRoot
            type TargetRoot: {{targetType}}
            type Target: TargetRoot
            union Box<T> { Full(V: T) }
            union Later<T> { Full(Seed: T, V: T) }
            shape Holder<T> { V: T }
            private pure F({{(later ? $"seed: {target}, " : "")}}m: {{source}}): {{(later ? "Integer" : $"{(route == "holder" ? "Holder" : "Box")}<{target}>")}}
            { {{(later ? $"let b = {expression}; return 0;" : $"return {expression};")}} }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(text)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (!refused || route == "holder")
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal("TRULIC2146", error.Code);
        Assert.Equal($"A value of type `{source}` cannot fill the `{target}` slot required here by payload field 'V' of variant '{(later ? "Later" : "Box")}.Full': "
            + "its type arguments do not permit this stored container landing. "
            + $"Pass a value of type `{target}`.", error.Message);
        var at = text.LastIndexOf('m');
        Assert.Equal(text[..at].Count(c => c == '\n') + 1, error.Location.Line);
        Assert.Equal(at - text.LastIndexOf('\n', at), error.Location.Column);
    }

    public static System.Collections.Generic.IEnumerable<object[]> WidthAndCaseCells =>
        from pair in new[]
        {
            ("List<Integer>", "List<Decimal>", true),
            ("Map<String, Integer>", "Map<String, Decimal>", true),
            ("List<Card>", "List<Choice>", true),
            ("Map<String, Card>", "Map<String, Choice>", true),
            ("Option<List<Integer>>", "Option<List<Decimal>>", false),
        }
        from route in new[] { "explicit", "context", "named", "later-named", "holder", "ordinary" }
        select new object[] { pair.Item1, pair.Item2, pair.Item3, route };

    [Theory]
    [MemberData(nameof(WidthAndCaseCells))]
    public void WidthAndCaseAdmission_KeepsTheExistingRouteBoundary(string sourceType, string targetType, bool refused, string route)
    {
        var later = route == "later-named";
        var independent = !refused || route is "holder" or "ordinary";
        var expression = route switch
        {
            "explicit" => $"Box<{targetType}>.Full(m)",
            "context" => "Box.Full(m)",
            "named" => "Box.Full { V: m }",
            "later-named" => "Later.Full { Seed: seed, V: m }",
            "holder" => $"Holder<{targetType}> {{ V: m }}",
            _ => "m",
        };
        var returns = later ? "Integer" : route == "ordinary" ? targetType
            : $"{(route == "holder" ? "Holder" : "Box")}<{targetType}>";
        var text = $$"""
            module Test.WidthCaseBoundary
            shape Card { N: Integer }
            union Choice(Card, String)
            union Box<T> { Full(V: T) }
            union Later<T> { Full(Seed: T, V: T) }
            shape Holder<T> { V: T }
            private pure F({{(later ? $"seed: {targetType}, " : "")}}m: {{sourceType}}): {{returns}}
            { {{(later ? $"let b = {expression}; return 0;" : $"return {expression};")}} }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(text)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (independent)
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal("TRULIC2146", error.Code);
        Assert.Equal($"A value of type `{sourceType}` cannot fill the `{targetType}` slot required here by payload field 'V' of variant '{(later ? "Later" : "Box")}.Full': "
            + "its type arguments do not permit this stored container landing. "
            + $"Pass a value of type `{targetType}`.", error.Message);
        var at = text.LastIndexOf('m');
        Assert.Equal((text[..at].Count(c => c == '\n') + 1, at - text.LastIndexOf('\n', at)),
            (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void WidthAndCasePopulation_IsTheDeclaredCross()
    {
        Assert.Equal(30, WidthAndCaseCells.Count());
        Assert.Equal(16, WidthAndCaseCells.Count(c => (bool)c[2] && (string)c[3] is not ("holder" or "ordinary")));
        Assert.Equal(14, WidthAndCaseCells.Count(c => !(bool)c[2] || (string)c[3] is "holder" or "ordinary"));
    }

    /// <summary>The routes a literal reaches a case payload by (#1536): a
    /// generic case with its type arguments written, read from the slot it
    /// fills, or inferred from the literal, written positionally or by name,
    /// and a non-generic case as the control, each declared in the module
    /// that builds it or in an imported one. A brace head with written type
    /// arguments does not parse.</summary>
    public static System.Collections.Generic.IEnumerable<object[]> PayloadLiteralCells =>
        from route in new[]
        {
            "explicit", "let", "return", "inferred",
            "named-let", "named-return", "named-inferred", "ordinary", "ordinary-named",
        }
        from slot in new[] { "Integer", "Decimal" }
        where slot == "Integer" || !route.EndsWith("inferred", System.StringComparison.Ordinal)
        from literal in new[] { "9223372036854775808", "-9223372036854775809", "9223372036854775807", "-9223372036854775808" }
        from imported in new[] { false, true }
        select new object[] { route, slot, literal, imported };

    [Fact]
    public void PayloadLiteralPopulation_IsTheDeclaredCross() =>
        Assert.Equal((9 + 7) * 4 * 2, PayloadLiteralCells.Count());

    [Theory]
    [MemberData(nameof(PayloadLiteralCells))]
    public void APayloadLiteral_IsJudgedAtTheSlotItsCaseResolvesTo(string route, string slot, string literal, bool imported)
    {
        var ordinary = route.StartsWith("ordinary", System.StringComparison.Ordinal);
        var named = route.EndsWith("named", System.StringComparison.Ordinal) || route.StartsWith("named", System.StringComparison.Ordinal);
        var head = ordinary ? "Plain.Full" : route == "explicit" ? $"Box<{slot}>.Full" : "Box.Full";
        var value = named ? $"{head} {{ V: {literal} }}" : $"{head}({literal})";
        var type = ordinary ? "Plain" : $"Box<{slot}>";
        var body = route switch
        {
            "let" or "named-let" => $"let b: {type} = {value}; return 0;",
            "return" or "named-return" or "ordinary" or "ordinary-named" => $"return {value};",
            _ => $"let b = {value}; return 0;",
        };
        var returns = body.StartsWith("return", System.StringComparison.Ordinal) ? type : "Integer";
        var declarations = $$"""
            union Box<T> { Full(V: T) }
            union Plain { Full(V: {{slot}}) }
            """;
        var source = $$"""
            module Test.PayloadLiteral
            {{(imported ? "import Test.PayloadLib\n" : declarations)}}
            private pure F(k: Integer): {{returns}}
            { {{body}} }
            """;
        ModuleDecl[] modules = imported
            ? [TrulicParser.Parse(source), TrulicParser.Parse("module Test.PayloadLib\n" + declarations)]
            : [TrulicParser.Parse(source)];
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var outside = literal is "9223372036854775808" or "-9223372036854775809";
        if (slot == "Decimal" || !outside)
        {
            Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d =>
                $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")));
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, error.Code);
        Assert.Equal($"integer literal `{literal}` is outside the runtime range "
            + "[-9223372036854775808, 9223372036854775807] of the `Integer` slot required here", error.Message);
        var line = source.Split('\n')[4];
        Assert.Equal((5, line.IndexOf(literal, System.StringComparison.Ordinal) + 1),
            (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void TheIssueForms_EachReportOneRangeErrorAtTheLiteral()
    {
        var source = """
            module Probe.PayloadRange

            union Box<T> { Full(V: T) }

            pure Explicit(k: Integer): Integer
              verify "ok" { (1) == 0 }
            { let b = Box<Integer>.Full(9223372036854775808); return 0; }

            pure Context(k: Integer): Integer
              verify "ok" { (1) == 0 }
            { let b: Box<Integer> = Box.Full(9223372036854775808); return 0; }

            pure Return(k: Integer): Box<Integer>
              verify "ok" { (1) == Box.Full(1) }
            { return Box.Full(9223372036854775808); }

            pure Named(k: Integer): Integer
              verify "ok" { (1) == 0 }
            { let b = Box.Full { V: 9223372036854775808 }; return 0; }
            """;
        var lines = source.Split('\n');
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column));
        Assert.Equal(
            new[] { 7, 11, 15, 19 }.Select(line => (DiagnosticCodes.IntegerCheckOutOfRange, line,
                lines[line - 1].IndexOf("9223372036854775808", System.StringComparison.Ordinal) + 1)),
            errors.OrderBy(e => e.Line));
    }

    [Theory]
    [InlineData("Full(9223372036854775808)", true)]
    [InlineData("Box.Full(-9223372036854775809)", true)]
    [InlineData("Box.Full { V: 9223372036854775808 }", true)]
    [InlineData("Full(-9223372036854775808)", false)]
    [InlineData("Box.Full(9223372036854775807)", false)]
    public void ATransitionTargetPayload_IsJudgedAtTheStateInstance(string target, bool outside)
    {
        var source = $$"""
            module Test.TargetPayload
            union Box<T> {
              Empty
              Full(V: T)
            }
            shape Holder {
              Status: Box<Integer>
              transitions on Status {
                init Empty
                Fill: Empty => {{target}}
              }
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (!outside)
        {
            Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")));
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, error.Code);
        var line = source.Split('\n')[9];
        var literal = target.Contains("-9", System.StringComparison.Ordinal) ? "-9223372036854775809" : "9223372036854775808";
        Assert.Equal((10, line.IndexOf(literal, System.StringComparison.Ordinal) + 1), (error.Location.Line, error.Location.Column));
    }

    /// <summary>A <c>forall</c> row is not emitted and its integers are
    /// unbounded, so a payload literal past the host range there stays legal
    /// (ADR-0008).</summary>
    [Theory]
    [InlineData("Box<Integer>.Full(9223372036854775808)")]
    [InlineData("Box.Full { V: -9223372036854775809 }")]
    public void AForallRowPayloadLiteral_IsNotJudged(string value)
    {
        var source = $$"""
            module Test.ForallPayload
            union Box<T> { Full(V: T) }
            pure Echo(b: Box<Integer>): Box<Integer>
              verify "sample" { (Box.Full(1)) == Box.Full(1) }
              verify "unbounded" forall (n: Integer) {
                ({{value}}) == {{value}}
              }
            { return b; }
            """;
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>A list literal at a payload field that a type parameter's list
    /// types takes the field's list type, so elements of an alias and its base
    /// mix there as at a declared list slot.</summary>
    [Theory]
    [InlineData("Box<Integer>.Full([1, q])")]
    [InlineData("Box.Full([1, q])")]
    [InlineData("Box.Full { V: [1, q] }")]
    public void AListLiteralAtATypeParameterPayload_TakesTheFieldsListType(string value)
    {
        var source = $$"""
            module Test.ListPayload
            type Quantity: Integer
            union Box<T> { Full(V: List<T>) }
            private pure F(q: Quantity): Box<Integer> { return {{value}}; }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")));
    }

    /// <summary>No emitter lowers a tag expectation, so a payload literal
    /// past the host range there is not judged.</summary>
    [Theory]
    [InlineData("Box<Integer>.Full(9223372036854775808)")]
    [InlineData("Box.Full { V: -9223372036854775809 }")]
    public void ATagExpectationPayloadLiteral_IsNotJudged(string value)
    {
        var source = $$"""
            module Test.TagPayload
            union Box<T> { Full(V: T) }
            tag Level { N: Integer }
            shape Widget {
              @Level(N: 1)
              Size: Integer
              example Small { Size: 1 }
            }
            private pure SizeOf(b: Box<Integer>): Integer { return 1; }
            pure Read(w: Widget): Integer
              verify "tagged" { (Widget.Small) is 1 tagged [@Level(N: SizeOf({{value}}))] }
            { return w.Size; }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}")));
    }

    /// <summary>A literal's range explains no typing error, so a payload
    /// literal's range error stands beside a typing error in the same
    /// statement or row, as it does in another statement.</summary>
    [Theory]
    [InlineData("return", "Pair.Full { V: \"wrong\", N: 9223372036854775808 }")]
    [InlineData("return", "Box.Full(if (k) { \"wrong\" } else { 9223372036854775808 })")]
    [InlineData("return", "Box.Full { V: if (k) { \"wrong\" } else { 9223372036854775808 } }")]
    [InlineData("row", "Pair.Full { V: \"wrong\", N: 9223372036854775808 }")]
    [InlineData("condition", "Box<Integer>.Full(9223372036854775808)")]
    public void ATypingErrorBesideAPayloadLiteral_KeepsBothErrors(string position, string value)
    {
        var box = value.StartsWith("Box", System.StringComparison.Ordinal);
        var function = position switch
        {
            "return" => $"private pure F(k: Boolean): {(box ? "Box" : "Pair")}<Integer> {{ return {value}; }}",
            "row" => $"pure F(p: Pair<Integer>): Integer verify \"row\" {{ ({value}) is 1 }} {{ return 1; }}",
            _ => $"private pure F(): Integer {{ if (Gate({value})) {{ let bad: Box<Integer> = Box.Full(\"wrong\"); return 1; }} return 0; }}",
        };
        var source = $$"""
            module Test.MixedPayload
            union Box<T> { Full(V: T) }
            union Pair<T> { Full(V: T, N: T) }
            private pure Gate(b: Box<Integer>): Boolean { return true; }
            {{function}}
            private pure G(): Box<Integer> { return Box.Full(-9223372036854775809); }
            """;
        var lines = source.Split('\n');
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column)).OrderBy(e => e.Line).ThenBy(e => e.Column);
        Assert.Equal(
            new[]
            {
                ("TRULIC2115", 5, lines[4].IndexOf("\"wrong\"", System.StringComparison.Ordinal) + 1),
                (DiagnosticCodes.IntegerCheckOutOfRange, 5, lines[4].IndexOf("9223372036854775808", System.StringComparison.Ordinal) + 1),
                (DiagnosticCodes.IntegerCheckOutOfRange, 6, lines[5].IndexOf("-9223372036854775809", System.StringComparison.Ordinal) + 1),
            }.OrderBy(e => e.Item2).ThenBy(e => e.Item3),
            errors);
    }

    /// <summary>A field of an imported generic case that no type parameter
    /// types keeps the typing pass's diagnostic, and a computed constant
    /// there is no range error before verification.</summary>
    [Theory]
    [InlineData("x", "TRULIC2076")]
    [InlineData("9223372036854775807 + 1", null)]
    [InlineData("9223372036854775808", "TRULIC2054")]
    public void AnImportedCaseFieldWithoutATypeParameter_KeepsItsRule(string value, string? code)
    {
        var lib = TrulicParser.Parse("""
            module Test.PairLib
            union Pair<T> { Full(V: T, N: Integer) }
            """);
        var app = TrulicParser.Parse($$"""
            module Test.PairApp
            import Test.PairLib
            private pure F(x: Decimal): Pair<Integer> { return Test.PairLib.Pair.Full { V: 1, N: {{value}} }; }
            """);
        var errors = SemanticAnalyzer.Analyze([app, lib]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code);
        Assert.Equal(code is null ? [] : new[] { code }, errors);
    }
}
