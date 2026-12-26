using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="AliasMixingAnalyzer"/> (#374, TRULIC2093/TRULIC2094):
/// nominal isolation of constrained aliases. <c>==</c>/<c>!=</c> mixing two
/// distinct aliases, an alias with its base, or a numeric alias with another
/// raw numeric representation, and a call argument
/// passing one alias where a distinct alias is declared, are refused.
/// Alias→base widening stays implicit and legal, chain-related aliases widen
/// (<c>type A: B</c> is not a sibling of <c>B</c>), and an unresolvable
/// operand type stays silent — honest refusal, never a false positive.
/// </summary>
public class AliasMixingAnalyzerTests
{
    public static IEnumerable<object[]> NumericAliasComparisons()
    {
        foreach (var alias in SymbolTable.BuiltInTypeNames.Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric))
        foreach (var raw in SymbolTable.BuiltInTypeNames.Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric))
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        foreach (var carrier in new[] { "scalar", "List", "Option", "Map", "MapKey", "Nested" })
            yield return new object[] { alias, raw, reverse, op, carrier };
    }

    [Theory]
    [InlineData("Add(m, f)", 17)]
    public void ACallArgument_IsJudgedAgainstTheFunctionsParameter(string call, int column)
    {
        var source = $$"""
            module Probe

            type Meters: Integer
            type Feet: Integer

            pure Add(a: Meters, b: Meters): Integer
            {
              return a + b

              verify "adds" {
                (1, 1) == 2
              }
            }

            pure Host(m: Meters, f: Feet): Integer
            {
              return {{call}}

              verify "host" {
                (1, 1) == 2
              }
            }
            """;

        var error = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, error.Code);
        Assert.Equal(
            "argument 2 of `Add` has type `Feet`, but parameter `b` is declared `Meters` — distinct constrained "
            + "aliases never coerce to each other",
            error.Message);
        Assert.Equal(new SourceLocation(17, column), error.Location);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TransitiveRowProbe_UsesBoundIdentity(bool direct, bool body)
    {
        var c = TrulicParser.Parse("module C\ntype UserId: Integer\ntype OrderId: Integer");
        var b = TrulicParser.Parse("""
            module B
            import C
            pure Other(o: OrderId): OrderId
            {
              return o

              verify "other" { (1) == 1 }
            }
            """);
        var a = TrulicParser.Parse($$"""
            module A
            import B
            {{(direct ? "import C" : "")}}
            type Mine: Integer
            pure Same(m: Mine): {{(body ? "Boolean" : "Mine")}}
            {
              return {{(body ? "m == Other(1)" : "m")}}

              verify "mixed" { (1) == {{(body ? "true" : "Other(1)")}} }
            }
            """);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([c, b, a]).Diagnostics, d => d.Code != DiagnosticCodes.UnusedImport);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var function = Assert.Single(a.Declarations.OfType<FunctionDeclarationSyntax>());
        var location = body
            ? Assert.Single(HirReader.After.Collect(Assert.Single(CodeRootEnumerator.Enumerate(a, [c, b, a])),
                ModuleAnalysis.Build(a, [c, b, a]), n => n is BinaryExpressionSyntax)).Node.Location
            : function.VerifyBlocks[0].Assertions[0].Location;
        Assert.Equal(location, diagnostic.Location);
        Assert.Equal($"operator `==` mixes distinct constrained aliases `Mine` and `{(direct ? "OrderId" : "C.OrderId")}` \u2014 sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create", diagnostic.Message);
    }

    [Fact]
    public void SameSpellingProbe_NamesBothDeclaringModules()
    {
        var c = TrulicParser.Parse("module C\ntype UserId: Integer\nshape Pair { Item: UserId }");
        var d = TrulicParser.Parse("module D\ntype UserId: Integer\nshape Other { Item: UserId }");
        var a = TrulicParser.Parse("""
            module A
            import C { Pair }
            import D { Other }
            pure Same(p: Pair, q: Other): Boolean
            {
              return p.Item == q.Item

              verify "same" { (Pair { Item: 1 }, Other { Item: 1 }) == true }
            }
            """);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([c, d, a]).Diagnostics);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(6, diagnostic.Location.Line);
        Assert.Equal(10, diagnostic.Location.Column);
        Assert.Equal("operator `==` mixes distinct constrained aliases `C.UserId` and `D.UserId` \u2014 sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create", diagnostic.Message);
    }

    [Fact]
    public void ShadowedSpellingProbe_NamesTheForeignAlias()
    {
        var b = TrulicParser.Parse("""
            module B.Lib
            type Bit: Boolean
            type Flag: Bit
            shape Row { F: Flag }
            """);
        var a = TrulicParser.Parse("""
            module App.Uses
            import B.Lib { Row }
            type Bit: Integer
            pure Get(r: Row): Boolean
            {
              return r.F.Value == true

              verify "set" { (Row { F: true }) == true }
            }
            """);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([b, a]).Diagnostics);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(6, diagnostic.Location.Line);
        Assert.Equal(10, diagnostic.Location.Column);
        Assert.Equal("operator `==` compares `B.Lib.Bit` with its base type `Boolean` \u2014 the base operand has not passed `B.Lib.Bit`'s validation, so the comparison crosses the alias's nominal boundary", diagnostic.Message);
    }

    [Fact]
    public void SynthesizedRowOperands_UseSuppliedTypes()
    {
        var module = TrulicParser.Parse("""
            module Test.Row
            type UserId: Integer
            type OrderId: Integer
            pure Other(o: OrderId): OrderId
            {
              return o

              verify "other" { (1) == 1 }
            }
            pure Same(u: UserId): UserId
            {
              return u

              verify "mixed" { (1) == Other(1) }
            }
            """);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("operator `==` mixes distinct constrained aliases `UserId` and `OrderId` \u2014 sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create", diagnostic.Message);
        var function = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Same");
        Assert.Equal(function.VerifyBlocks[0].Assertions[0].Location, diagnostic.Location);
    }

    public static IEnumerable<object[]> ImportedOperandCases()
    {
        foreach (var direct in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        foreach (var relation in new[] { "sibling", "same", "ancestor" })
        foreach (var carrier in new[] { "scalar", "List", "Option", "Map", "nested", "builder", "someBuilder", "repeatBuilder", "MapKey" })
            yield return [direct, op, relation, carrier];
    }

    [Fact]
    public void ImportedOperandCases_Population() => Assert.Equal(108, ImportedOperandCases().Count());

    [Theory]
    [MemberData(nameof(ImportedOperandCases))]
    public void ImportedOperands_UseDeclaredIdentity(bool direct, string op, string relation, string carrier)
        => CheckImportedOperands(direct, op, relation, carrier);

    [Theory]
    [InlineData(false, "sibling")]
    [InlineData(true, "sibling")]
    [InlineData(false, "same")]
    [InlineData(true, "same")]
    [InlineData(false, "ancestor")]
    [InlineData(true, "ancestor")]
    public void ImportedArguments_UseDeclaredIdentity(bool direct, string relation)
        => CheckImportedOperands(direct, "==", relation, "call");

    private static void CheckImportedOperands(bool direct, string op, string relation, string carrier)
    {
        var other = relation switch { "same" => "UserId", "ancestor" => "BaseId", _ => "OrderId" };
        var wrap = carrier switch
        {
            "List" or "builder" or "repeatBuilder" => "List<{0}>",
            "someBuilder" => "Option<{0}>",
            "MapKey" => "Map<{0}, String>",
            "Option" => "Option<{0}>",
            "Map" => "Map<String, {0}>",
            "nested" => "Option<List<{0}>>",
            _ => "{0}",
        };
        var c = TrulicParser.Parse("""
            module C
            type BaseId: Integer
            type UserId: BaseId
            type OrderId: BaseId
            """);
        var b = TrulicParser.Parse($$"""
            module B
            import C
            shape Pair {
                User: {{string.Format(wrap, "UserId")}}
                Order: {{string.Format(wrap, other)}}
                Scalar: UserId
            }
            pure Takes(_x: {{other}}): Boolean
            {
              return true

              verify "takes" { (1) == true }
            }
            """);
        var value = carrier switch
        {
            "List" or "builder" or "repeatBuilder" => "[1]",
            "Option" or "someBuilder" => "Some(1)",
            "Map" => "Map { \"key\": 1 }",
            "nested" => "Some([1])",
            "MapKey" => "Map { 1: \"key\" }",
            _ => "1",
        };
        var left = carrier switch
        {
            "builder" => "[p.Scalar]",
            "someBuilder" => "Some(p.Scalar)",
            "repeatBuilder" => "List.Repeat(p.Scalar, 1)",
            _ => "p.User",
        };
        var expression = carrier == "call" ? "Takes(p.Scalar)" : $"{left} {op} p.Order";
        var a = TrulicParser.Parse($$"""
            module A
            import B
            {{(direct ? "import C" : "")}}
            pure Same(p: Pair): Boolean
            {
              return {{expression}}

              verify "same" { (Pair { User: {{value}}, Order: {{value}}, Scalar: 1 }) == {{(carrier == "call" || op == "==" ? "true" : "false")}} }
            }
            """);
        var modules = new[] { c, b, a };
        var result = SemanticAnalyzer.Analyze(modules);
        var analysis = ModuleAnalysis.Build(a, modules);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(a, modules));
        var sites = HirReader.After.Collect(root, analysis,
            n => n is MemberAccessExpressionSyntax);
        foreach (var site in sites)
        {
            var bound = analysis.Facts.TypeOf(site.Node);
            Assert.NotNull(bound);
            while (bound.TypeArguments.Count > 0) bound = bound.TypeArguments[carrier == "MapKey" ? 0 : bound.TypeArguments.Count - 1];
            var member = (MemberAccessExpressionSyntax)site.Node;
            Assert.Equal(new BoundTypeIdentity.Declared("C", member.MemberName == "Order" ? other : "UserId"), bound.Identity);
        }
        Assert.Equal(carrier == "call" ? 1 : 2, sites.Count);
        var findings = result.Diagnostics.Where(d => d.Code != DiagnosticCodes.UnusedImport);
        if (relation != "sibling")
        {
            Assert.Empty(findings);
            return;
        }
        var diagnostic = Assert.Single(findings);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var siteNode = carrier == "call" ? sites[0].Node
            : Assert.Single(HirReader.After.Collect(root, analysis,
                n => n is BinaryExpressionSyntax)).Node;
        Assert.Equal(siteNode.Location, diagnostic.Location);
        var userName = direct ? "UserId" : "C.UserId";
        var orderName = direct ? "OrderId" : "C.OrderId";
        var expected = carrier == "call"
            ? $"argument 1 of `Takes` has type `{userName}`, but parameter `_x` is declared `{orderName}` — distinct constrained aliases never coerce to each other"
            : carrier is "builder" or "someBuilder" or "repeatBuilder"
                ? $"operator `{op}` converts `{userName}` to `{orderName}` inside its operands, because the {(carrier == "builder" ? "list literal" : carrier == "someBuilder" ? "`Some(…)`" : "`List.Repeat(…)`")} takes the type of the other operand — distinct constrained aliases never coerce to each other"
                : $"operator `{op}` mixes distinct constrained aliases `{userName}` and `{orderName}`{(carrier == "scalar" ? "" : " inside its operands")} — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create";
        Assert.Equal(expected, diagnostic.Message);
    }

    [Fact]
    public void NumericAliasComparisons_Population() => Assert.Equal(216, NumericAliasComparisons().Count());

    [Theory]
    [MemberData(nameof(NumericAliasComparisons))]
    public void NumericAliasComparisons_ProtectEveryRepresentation(string alias, string raw, bool reverse, string op, string carrier)
    {
        string Wrap(string t) => carrier switch { "scalar" => t, "Map" => $"Map<String, {t}>", "MapKey" => $"Map<{t}, String>", "Nested" => $"List<Option<{t}>>", _ => $"{carrier}<{t}>" };
        var comparison = reverse ? $"b {op} a" : $"a {op} b";
        var diagnostics = Analyze($"module Test.NumericAlias\ntype Price: {alias}\npure Equal(a: {Wrap("Price")}, b: {Wrap(raw)}): Boolean {{ return {comparison} }}");
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var inside = carrier != "scalar";
        Assert.Equal($"operator `{op}` compares `Price` with {(alias == raw ? "its base type" : "raw numeric type")} `{raw}`{(inside ? " inside its operands" : "")} — the base {(inside ? "value" : "operand")} has not passed `Price`'s validation, so the comparison crosses the alias's nominal boundary", diagnostic.Message);
        Assert.Equal(inside
            ? "unwrap the contained alias values through every alias layer before comparing the containers"
            : "unwrap every alias layer before comparing the underlying values", diagnostic.Help);
        Assert.Equal(3, diagnostic.Location.Line);
        var line = $"pure Equal(a: {Wrap("Price")}, b: {Wrap(raw)}): Boolean {{ return {comparison} }}";
        Assert.Equal(line.IndexOf(comparison, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
    }

    public static IEnumerable<object[]> NumericAliasBuilderComparisons()
    {
        foreach (var cell in NumericAliasComparisons().Where(cell => (string)cell[4] is "List" or "Option" or "Nested"))
        {
            yield return cell;
            if ((string)cell[4] == "List")
                yield return new object[] { cell[0], cell[1], cell[2], cell[3], "ListRepeat" };
        }
    }

    [Fact]
    public void NumericAliasBuilderComparisons_Population() => Assert.Equal(144, NumericAliasBuilderComparisons().Count());

    [Theory]
    [MemberData(nameof(NumericAliasBuilderComparisons))]
    public void NumericAliasBuilderComparisons_NameTheActualRelationship(string alias, string raw, bool reverse, string op, string carrier)
    {
        string Build(string value) => carrier switch
        {
            "List" => $"[{value}]",
            "ListRepeat" => $"List.Repeat({value}, 1)",
            "Nested" => $"[Some({value})]",
            _ => $"Some({value})",
        };
        var built = Build("p");
        var expression = reverse ? $"xs {op} {built}" : $"{built} {op} xs";
        var slot = carrier switch { "Nested" => $"List<Option<{raw}>>", "ListRepeat" => $"List<{raw}>", _ => $"{carrier}<{raw}>" };
        var line = $"pure Equal(p: Price, xs: {slot}): Boolean {{\n  return {expression}\n\n  verify \"one\" {{ (1, {Build("1")}) == {(op == "==" ? "true" : "false")} }}\n}}";
        var source = $"module BuilderComparison\ntype Price: {alias}\n{line}";
        var diagnostic = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var form = carrier switch { "List" => "list literal", "ListRepeat" => "`List.Repeat(…)`", _ => "`Some(…)`" };
        Assert.Equal($"operator `{op}` converts `Price` to {(alias == raw ? "its base type" : "raw numeric type")} `{raw}` inside its operands, because the {form} takes the type of the other operand — the `{raw}` values have not passed `Price`'s validation, so the comparison crosses the alias's nominal boundary", diagnostic.Message);
        Assert.Equal("unwrap every alias layer on the source value before building the operand", diagnostic.Help);
        Assert.Equal(4, diagnostic.Location.Line);
        Assert.Equal(line.Split('\n')[1].IndexOf(expression, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
        var remedy = source.Replace(built, Build("p.Value"), StringComparison.Ordinal);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(remedy)]).Diagnostics);
    }

    private static List<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return AliasMixingAnalyzer.Analyze(module, new[] { module }, symbols).ToList();
    }

    // --- Error path: distinct aliases at `==` / `!=` -------------------------

    [Fact]
    public void SiblingAliasComparison_IsError_NamingBothTypesAndUnwrap()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Same(a: UserId, b: OrderId): Boolean
            { return a == b }
            """);

        Assert.Equal([new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "operator `==` mixes distinct constrained aliases `UserId` and `OrderId` — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            DiagnosticSeverity.Error, new SourceLocation(7, 10))
            { Help = "unwrap every alias layer on both operands before comparing the underlying values" }], diags);
    }

    [Theory]
    [InlineData("==")]
    [InlineData("!=")]
    public void BothEqualityOperators_AreFlagged(string op)
    {
        var diags = Analyze($$"""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Same(a: UserId, b: OrderId): Boolean
            { return a {{op}} b; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains($"`{op}`", d.Message);
    }

    [Fact]
    public void DistinctAliasesOfDifferentBases_Comparison_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String
            type UserId: Integer

            pure Cmp(e: Email, u: UserId): Boolean
            { return e == u }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains("`Email`", d.Message);
        Assert.Contains("`UserId`", d.Message);
    }

    // --- Error path: alias vs its own base at `==` / `!=` --------------------

    [Fact]
    public void AliasBaseComparison_IsError_NamingAliasAndBase()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Check(e: Email, s: String): Boolean
            { return e == s }
            """);

        Assert.Equal([new Diagnostic(DiagnosticCodes.AliasBaseComparison,
            "operator `==` compares `Email` with its base type `String` — the base operand has not passed `Email`'s validation, so the comparison crosses the alias's nominal boundary",
            DiagnosticSeverity.Error, new SourceLocation(6, 10))
            { Help = "unwrap every alias layer before comparing the underlying values" }], diags);
    }

    [Fact]
    public void AliasComparedToBaseLiteral_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Check(e: Email): Boolean
            { return e == "junk" }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, d.Code);
        Assert.Contains("`Email`", d.Message);
        Assert.Contains("`String`", d.Message);
    }

    // --- Error path: distinct alias in argument position ---------------------

    [Fact]
    public void SiblingAliasArgument_IsError_NamingFunctionParameterAndTypes()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Find(user: UserId): Boolean
            { return true }

            pure Caller(o: OrderId): Boolean
            { return Find(o) }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("`Find`", d.Message);
        Assert.Contains("`user`", d.Message);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.Equal(10, d.Location.Line);
        Assert.Equal(15, d.Location.Column);
    }

    // --- Error path: every mix is reported, with exact counts ----------------

    [Fact]
    public void AllMixesReported_WithExactCodesAndLocations()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Multi(a: UserId, b: OrderId, n: Integer): Boolean
            {
              let first = a == b
              let second = a == n
              return first && second
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diags[0].Code);
        Assert.Equal(8, diags[0].Location.Line);
        Assert.Equal(15, diags[0].Location.Column);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, diags[1].Code);
        Assert.Equal(9, diags[1].Location.Line);
        Assert.Equal(16, diags[1].Location.Column);
    }

    // --- Error path: non-function code roots ---------------------------------

    [Fact]
    public void ShapeCheckComparison_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            shape Link {
              A: UserId
              B: OrderId
              check A == B rejects Mismatch("ids must match")
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.Equal(9, d.Location.Line);
        Assert.Equal(9, d.Location.Column);
    }

    [Fact]
    public void MatchArmBinding_ComparedToDistinctAlias_IsError()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            union Ref {
              ById(Id: UserId)
              Anonymous
            }

            pure Matches(r: Ref, o: OrderId): Boolean
            {
              return match r {
                ById(id) => id == o
                Anonymous => false
              }
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, d.Code);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.Equal(14, d.Location.Line);
        Assert.Equal(17, d.Location.Column);
    }

    // --- Negative path: legal comparisons stay silent ------------------------

    [Fact]
    public void SameAliasComparison_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type UserId: Integer

            pure Same(a: UserId, b: UserId): Boolean
            { return a == b }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void BaseOnlyComparison_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            pure Same(a: Integer, b: Integer): Boolean
            { return a == b }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void WideningViaLet_ThenBaseComparison_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Widen(e: Email, s: String): Boolean
            {
              let raw: String = e
              return raw == s
            }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void ChainAliasComparedToItsAliasedBase_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type B: Integer
            type A: B

            pure Chain(a: A, b: B): Boolean
            { return a == b }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void ChainAliasArgument_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type B: Integer
            type A: B

            pure TakesBase(b: B): Boolean
            { return true }

            pure Caller(a: A): Boolean
            { return TakesBase(a) }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void AliasToItsBaseArgument_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure TakesString(s: String): Boolean
            { return true }

            pure Caller(e: Email): Boolean
            { return TakesString(e) }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void BaseToAliasArgument_NoDiagnostic()
    {
        // Base→alias narrowing at a call is the construction seam's concern
        // (#371: the emitted conversion validates); the first slice flags only
        // the distinct-alias mix here.
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure TakesEmail(e: Email): Boolean
            { return true }

            pure Caller(s: String): Boolean
            { return TakesEmail(s) }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void ExplicitValueUnwrap_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Alias

            type Email: String

            pure Check(e: Email, s: String): Boolean
            { return e.Value == s }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void LetFromCall_ComparisonMixesTheCalleesDeclaredAlias()
    {
        // #603: a call result carries the callee's DECLARED return type, so the
        // `let` binds `OrderId` and comparing it to a `UserId` is the very mix
        // TRULIC2093 exists to refuse.
        var diag = Assert.Single(Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Get(o: OrderId): OrderId
            { return o }

            pure Cmp(u: UserId, o: OrderId): Boolean
            {
              let x = Get(o)
              return x == u
            }
            """));

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diag.Code);
        Assert.Contains("OrderId", diag.Message, StringComparison.Ordinal);
        Assert.Contains("UserId", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CallResultComparison_MixesDistinctAliases()
    {
        var diag = Assert.Single(Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Get(o: OrderId): OrderId
            { return o }

            pure Cmp(u: UserId, o: OrderId): Boolean
            { return Get(o) == u }
            """));

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diag.Code);
    }

    [Fact]
    public void CallResultComparison_SameAlias_StaysSilent()
    {
        // The differential companion: typing the call did not turn the rule into
        // "any call comparison is a mix" — the same alias on both sides is legal.
        Assert.Empty(Analyze("""
            module Test.Alias

            type OrderId: Integer

            pure Get(o: OrderId): OrderId
            { return o }

            pure Cmp(a: OrderId, o: OrderId): Boolean
            { return Get(o) == a }
            """));
    }

    [Fact]
    public void UntypeableCallResult_ComparisonStaysSilent()
    {
        // The residual: an unresolvable callee leaves the result untyped, so the
        // shadowing `let` drops the name and the comparison stays silent rather
        // than reasoning over a stale type.
        Assert.Empty(Analyze("""
            module Test.Alias

            type UserId: Integer
            type OrderId: Integer

            pure Cmp(u: UserId, o: OrderId): Boolean
            {
              let x = Nowhere(o)
              return x == u
            }
            """));
    }

    // --- Ambiguity poison: cross-module alias-name clashes refuse ------------

    [Fact]
    public void OwnerScopedAliasChain_ProtectsNumericComparisonDespiteForeignNames()
    {
        // A's base binds in ModA, even though the consumer imports ModB.Amount.
        var modB = TrulicParser.Parse("""
            module Test.ModB

            type Amount: Decimal
            """);
        var modA = TrulicParser.Parse("""
            module Test.ModA

            type Amount: Integer
            type A: Amount
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.ModB { Amount }
            import Test.ModA { A }

            pure H(a: A): Boolean
            { return a == 0.0 }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { modB, modA, consumer });

        var analysis = ModuleAnalysis.Build(consumer, [modB, modA, consumer]);
        var function = Assert.Single(consumer.Declarations.OfType<FunctionDeclarationSyntax>());
        var parameter = analysis.BindType(function.Params[0].Type!)!;
        Assert.Equal("Integer", analysis.ResolveBaseType(parameter)!.Base.Name.Head);
        var nominal = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.AliasBaseComparison);
        Assert.Equal(DiagnosticSeverity.Error, nominal.Severity);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.DistinctAliasMixing);
    }

    [Fact]
    public void UnambiguousCrossModuleChain_StillResolves()
    {
        // Companion pin: with a single visible `Amount`, the imported chain
        // A → Amount → Integer resolves and alias-vs-base still fires — the
        // ambiguity refusal must not over-silence unpoisoned chains.
        var shared = TrulicParser.Parse("""
            module Test.Shared

            type Amount: Integer
            type A: Amount
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Shared { A }

            pure H(a: A, n: Integer): Boolean
            { return a == n }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { shared, consumer });

        var d = Assert.Single(
            result.Diagnostics, x => x.Code == DiagnosticCodes.AliasBaseComparison);
        Assert.Contains("`A`", d.Message);
        Assert.Contains("`Integer`", d.Message);
    }

    // --- Wiring: SemanticAnalyzer phase, cross-module aliases ----------------

    [Fact]
    public void ImportedAliases_MixedInConsumerModule_IsReportedThroughSemanticAnalyzer()
    {
        var shared = TrulicParser.Parse("""
            module Test.Shared

            type UserId: Integer
            type OrderId: Integer
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Shared { UserId, OrderId }

            pure Same(a: UserId, b: OrderId): Boolean
            { return a == b }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { shared, consumer });

        var mixing = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DistinctAliasMixing)
            .ToList();
        var d = Assert.Single(mixing);
        Assert.Contains("`UserId`", d.Message);
        Assert.Contains("`OrderId`", d.Message);
        Assert.DoesNotContain(result.Diagnostics, x => x.Code == DiagnosticCodes.AliasBaseComparison);
    }

    [Fact]
    public void AnAliasThatNamesItself_IsReadOnce_WhereItIsCompared()
    {
        // `type Pile: List<Option<Pile>>` read as an operand was expanded
        // without end, and the build died of a stack overflow (#751): a
        // recurring alias is read by its name alone.
        var diags = Analyze("""
            module Test.Recursive

            type Pile: List<Option<Pile>>

            type Ledger: Map<String, Result<Integer, Ledger>>

            pure Same(p: Pile, q: Pile, l: Ledger, m: Ledger): Boolean
            { return p == q && l == m && p == [Some([None]), None] }
            """);

        Assert.Empty(diags);
    }

    // --- Siblings inside a user-declared generic (#1493) ----------------------

    private const string Generics = """
        module Test.Generic

        type UserId: Integer
        type OrderId: Integer
        type AdminId: UserId
        shape Box<T> { V: T }
        shape Pair<T> { A: T, B: T }
        shape Fixed<T> { V: T, Owner: OrderId }
        union Held<T> { One(Item: T), Nothing }
        union Either<L, R> { Left(Item: L), Right(Item: R) }

        """;

    private static string[] GenericErrors(string function) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(Generics + function)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)];

    public static TheoryData<string, string, bool> SiblingMerges()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var carrier in new[] { "[#]|List<#>", "Some(#)|Option<#>", "Box { V: # }|Box<#>", "Held.One(#)|Held<#>", "Held.One { Item: # }|Held<#>", "Box { V: [#] }|Box<List<#>>",
                     "Map { \"a\": # }|Map<String, #>", "List.Repeat(Box { V: # }, 2)|List<Box<#>>",
                     // A part that takes any type its slot gives says nothing about the alias.
                     "Pair { A: Held.Nothing, B: Held.One(#) }|Pair<Held<#>>", "Pair { A: None, B: Some(#) }|Pair<Option<#>>", "Pair { A: [], B: [#] }|Pair<List<#>>" })
        foreach (var merge in new[]
                 {
                     "c ? {0} : {1}|#", "[{0}, {1}]|List<#>", "match n { 1 => {0}, _ => {1} }|#",
                     "Map {{ \"a\": {0}, \"b\": {1} }}|Map<String, #>", "Pair {{ A: {0}, B: {1} }}|Pair<#>",
                     "ns.fold({0}, (a, x) => {1})|#",
                     "Box {{ V: c ? {0} : {1} }}|Box<#>",
                 })
        foreach (var read in new[] { false, true })
            data.Add(carrier, merge, read);
        return data;
    }

    /// <summary>Two values that hold sibling aliases have no common type, whatever holds the aliases, and a later
    /// read at the base type gives them none.</summary>
    [Theory]
    [MemberData(nameof(SiblingMerges))]
    public void SiblingsInAMerge_AreRefused_ForEachCarrierReadOrUnread(string carrier, string merge, bool read)
    {
        var (value, type) = (carrier.Split('|')[0], carrier.Split('|')[1]);
        var (merged, result) = (merge.Split('|')[0], merge.Split('|')[1]);
        var initializer = merged.Replace("{0}", value.Replace("#", "u")).Replace("{1}", value.Replace("#", "o"))
            .Replace("{{", "{").Replace("}}", "}");

        Assert.Equal([DiagnosticCodes.DistinctAliasMixing], GenericErrors($$"""
            pure F(c: Boolean, n: Integer, ns: List<Integer>, u: UserId, o: OrderId): {{(read ? result.Replace("#", type.Replace("#", "Integer")) : "Integer")}} {
              let r = {{initializer}}
              return {{(read ? "r" : "1")}}
            }
            """));
    }

    /// <summary>A written target takes each part on its own, and siblings in separate or fixed fields do not meet.</summary>
    [Theory]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Box<Integer> { return c ? Box { V: u } : Box { V: o } }")]
    [InlineData("pure F(u: Box<UserId>, o: Box<OrderId>): List<Box<Integer>> { return [u, o] }")]
    [InlineData("pure F(u: UserId, o: OrderId): List<Pair<Box<Integer>>> { let r: List<Pair<Box<Integer>>> = [].add(Pair { A: Box { V: u }, B: Box { V: o } }); return r }")]
    [InlineData("pure F(u: UserId, o: OrderId): Fixed<UserId> { return Fixed { V: u, Owner: o } }")]
    [InlineData("pure F(a: Box<AdminId>): Box<UserId> { return a }")]
    [InlineData("pure F(u: Box<UserId>, n: UserId): Boolean { return u == Box { V: n } }")]
    [InlineData("pure F(u: Held<UserId>, a: AdminId): Boolean { return u == Held.One(a) }")]
    [InlineData("pure F(u: UserId, a: AdminId, ns: List<Integer>): Integer { let r = ns.fold(Box { V: u }, (b, x) => Box { V: a }); return 1 }")]
    [InlineData("pure F(c: Boolean, u: Box<UserId>, a: Box<AdminId>): Box<UserId> { return c ? u : a }")]
    [InlineData("pure F(c: Boolean, v: Held<Held<Integer>>, u: UserId, o: OrderId): Boolean { return v == Held.One(Held<Integer>.One(c ? u : o)) }")]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Either<Integer, Integer> { let r = c ? Either.Left(u) : Either.Right(o); return r }")]
    [InlineData("pure F(c: Boolean, ns: List<Integer>, u: UserId, o: OrderId): List<Integer> { let r = c ? ns.fold([u], (a, n) => a.add(n)) : [o]; return r }")]
    [InlineData("pure F(c: Boolean, ns: List<Integer>, u: UserId, o: OrderId): List<Integer> { let r = c ? ns.fold([u], (a, n) => { let b = a; return b.set(0, n) }) : [o]; return r }")]
    [InlineData("pure F(c: Boolean, us: List<UserId>, os: List<OrderId>): Integer { let r = c ? us.fold(0, (a, u) => u > a ? u : a) : os.fold(0, (a, o) => o > a ? o : a); return r }")]
    [InlineData("pure F(c: Boolean, us: List<UserId>, os: List<OrderId>): List<Integer> { let r = c ? us.fold([], (a, u) => a.add(u)) : os; return r }")]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Pair<Rational> { let r = c ? Pair { A: u, B: 1.5 } : Pair { A: o, B: 1.5 }; return r }")]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Box<Rational> { let r = c ? Box { V: c ? u : -1.5 } : Box { V: o }; return r }")]
    [InlineData("shape Rest<T> { A: T, B: List<T> }\npure F(c: Boolean, u: UserId, o: OrderId): Rest<Rational> { let r = c ? Rest { A: u, B: [1.5] } : Rest { A: o, B: [1.5] }; return r }")]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Pair<List<Rational>> { let r = c ? Pair { A: [u], B: [1.5] } : Pair { A: [o], B: [1.5] }; return r }")]
    [InlineData("type Created: Instant\ntype Updated: Instant\npure F(c: Boolean, a: Created, b: Updated, d: Duration): Instant { let r = c ? a.add(d) : b; return r }")]
    [InlineData("pure F(c: Boolean, n: Integer, u: UserId, o: OrderId): Pair<Integer> { let r = c ? Pair { A: u, B: n } : Pair { A: o, B: n }; return r }")]
    [InlineData("pure F(c: Boolean, u: UserId, a: AdminId): Pair<Held<Integer>> { let r = c ? Pair { A: Held.Nothing, B: Held.One(u) } : Pair { A: Held.Nothing, B: Held.One(a) }; return r }")]
    public void GenericsWithoutSiblingsAtOneType_AreAccepted(string function) => Assert.Empty(GenericErrors(function));

    /// <summary>A value that a callback or a builder computes takes the slot of a later read, whether it holds the alias in
    /// a list alone or in a generic.</summary>
    [Theory]
    [InlineData("ns.map(n => {0})")]
    [InlineData("[].add({0})")]
    [InlineData("[].add({0}).add({0})")]
    [InlineData("ns.fold([{0}], (a, n) => a)")]
    public void AComputedList_TakesTheSlotOfALaterRead_ForEachItemAlike(string computed)
    {
        foreach (var (item, type) in new[] { ("{0}", "Integer"), ("Box { V: {0} }", "Box<Integer>") })
        {
            string At(string alias) => computed.Replace("{0}", item.Replace("{0}", alias));
            Assert.Empty(GenericErrors(
                $"pure F(c: Boolean, ns: List<Integer>, u: UserId, o: OrderId): List<{type}> {{ let r = c ? {At("u")} : {At("o")}; return r }}"));
        }
    }

    [Theory]
    [InlineData("pure F(o: Box<OrderId>): Box<UserId> { return o }", DiagnosticCodes.DeclaredTypeMismatch)]
    [InlineData("pure G(u: Box<UserId>): Integer { return 1 }\npure F(o: Box<OrderId>): Integer { return G(o) }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: Box<UserId>, o: Box<OrderId>): Boolean { return u == o }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: Box<UserId>, o: OrderId): Boolean { return u != Box { V: o } }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: List<Held<UserId>>, o: List<Held<OrderId>>): Boolean { return u == o }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: Held<UserId>, o: OrderId): Boolean { return u == Held.One(o) }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: Held<UserId>, o: OrderId): Boolean { return Held.One(o) != u }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: Held<UserId>, o: OrderId, ns: List<Integer>): Boolean { return u == ns.fold(Held.One(o), (a, x) => Held.One(o)) }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: Fixed<UserId>, o: Fixed<OrderId>): Boolean { return u == o }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: UserId, o: OrderId, ns: List<Integer>): Either<Integer, String> { let r = ns.fold(Either.Left(u), (a, x) => Either.Left(o)); return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Pair<Integer> { let r = c ? Pair { A: u, B: 1 } : Pair { A: o, B: 1 }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("shape Line<O, A> { Owner: O, Amount: A }\npure F(c: Boolean, u: UserId, o: OrderId): Line<Integer, Decimal> { let r = c ? Line { Owner: u, Amount: 1.5 } : Line { Owner: o, Amount: 1.5 }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Box<Map<Decimal, Integer>> { let r = c ? Box { V: Map { 1.5: u } } : Box { V: Map { 1.5: o } }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("shape Line<O, A> { Owner: O, Amount: A }\npure F(c: Boolean, u: UserId, o: OrderId): Box<Line<Integer, Decimal>> { let r = c ? Box { V: Line { Owner: u, Amount: 1.5 } } : Box { V: Line { Owner: o, Amount: 1.5 } }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: Map<Integer, UserId>, o: Map<Integer, OrderId>): Pair<Map<Rational, Integer>> { let r = c ? Pair { A: u, B: Map { 1.5: 2 } } : Pair { A: o, B: Map { 1.5: 2 } }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("shape Line<O, A> { Owner: O, Amount: A }\npure F(c: Boolean, u: Line<UserId, Integer>, o: Line<OrderId, Integer>): Box<List<Line<Integer, Decimal>>> { let r = c ? Box { V: [Line { Owner: 2, Amount: 1.5 }, u] } : Box { V: [Line { Owner: 2, Amount: 1.5 }, o] }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: UserId, a: AdminId, o: OrderId): Pair<Integer> { let r = c ? Pair { A: u, B: a } : Pair { A: o, B: o }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(u: UserId, o: OrderId): List<Pair<Held<Integer>>> { let r = [Pair { A: Held.Nothing, B: Held.One(u) }, Pair { A: Held.Nothing, B: Held.One(o) }]; let s = r; return s }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): List<Held<Integer>> { let r = c ? [Held.Nothing, Held.One(u)] : [Held.Nothing, Held.One(o)]; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Box<Either<Integer, String>> { let r = Box { V: c ? Either.Left(u) : Either.Left(o) }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: UserId, o: OrderId): Integer { let r = Box { V: c ? [Held.Nothing, Held.One(u)] : [Held.Nothing, Held.One(o)] }; return 1 }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, ns: List<Integer>, u: UserId, o: OrderId): Integer { let r = ns.fold(Some(c ? None : Some(u)), (a, x) => Some(c ? None : Some(o))); return 1 }", DiagnosticCodes.DistinctAliasMixing)]
    [InlineData("pure F(c: Boolean, u: UserId, a: AdminId, o: OrderId): Map<String, Integer> { let r = c ? Map { \"a\": u, \"b\": a } : Map { \"a\": o }; return r }", DiagnosticCodes.DistinctAliasMixing)]
    public void AGenericOfASibling_IsRefusedAtASlotAndAnEquality(string function, string code) =>
        Assert.Equal([code], GenericErrors(function));

    /// <summary>The step gives back what it is given, so the siblings meet at the comparison and not in the fold.</summary>
    [Theory]
    [InlineData("u == ns.fold(Held.One(o), (a, n) => a)")]
    [InlineData("ns.fold(Held.One(o), (a, n) => a) == u")]
    public void AFoldThatKeepsItsSeed_IsRefusedAtTheComparison(string comparison)
    {
        var refusal = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(
                $"{Generics}pure F(u: Held<UserId>, ns: List<Integer>, o: OrderId): Boolean {{ return {comparison} }}")]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, refusal.Code);
        Assert.StartsWith("operator `==` mixes distinct constrained aliases", refusal.Message);
    }

    /// <summary>The refusal of a merge replaces the refusals of the parts that make it, not one at a field with a type of
    /// its own, in either part.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ASiblingAtAFixedFieldOfAMerge_KeepsItsReport(bool inTheFirst, bool inAList)
    {
        string Part(string value, bool fault) => $"Fixed {{ V: {value}, Owner: {(fault ? "u" : "o")} }}";
        var (first, second, type) = (Part("u", inTheFirst), Part("o", !inTheFirst), "Fixed<Integer>");
        if (inAList) (first, second, type) = ($"[{first}]", $"[{second}]", $"List<{type}>");

        Assert.Equal([DiagnosticCodes.DistinctAliasMixing, DiagnosticCodes.DeclaredTypeMismatch], GenericErrors(
            $"pure F(c: Boolean, u: UserId, o: OrderId): {type} {{ let r = c ? {first} : {second}; return r }}").Order());
    }

    /// <summary>Unwrapping the two operands leaves siblings where the aliases hold a list or a generic of siblings, so
    /// the help names the elements too.</summary>
    [Theory]
    [InlineData("List<UserId>", "List<OrderId>")]
    [InlineData("Box<UserId>", "Box<OrderId>")]
    [InlineData("Held<List<UserId>>", "Held<List<OrderId>>")]
    public void AliasesOverContainersOfSiblings_AreToldToUnwrapTheElements(string left, string right)
    {
        var refusal = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            {{Generics}}
            type Left: {{left}}
            type Right: {{right}}
            pure F(l: Left, r: Right): Boolean { return l == r }
            """)]).Diagnostics, d => d.Code == DiagnosticCodes.DistinctAliasMixing);

        Assert.Equal("unwrap every alias layer on both operands and on each element they hold before comparing the underlying values", refusal.Help);
    }
}
