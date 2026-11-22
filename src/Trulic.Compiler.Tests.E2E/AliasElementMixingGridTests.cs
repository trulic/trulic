using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Alias mixing (<c>TRULIC2093</c>, <c>TRULIC2094</c>) judges the elements
/// of a <c>List</c>, an <c>Option</c> and a <c>Map</c>, at any depth (#1151),
/// through <c>AliasMixingAnalyzer.CheckComparison</c>.
/// <para>
/// The form axis is the operand readings of <c>CheckComparison</c>, each
/// with its <see cref="Reading"/>: a declared container, an alias over a
/// container, a builder that takes the type of the other operand
/// (<c>List.Repeat(…)</c>, a list literal and <c>Some(…)</c>), and a builder
/// over a declared container (<c>Some(xl)</c>, <c>[xl]</c>). Each ordered pair
/// of one container kind is a cell. The kinds are a <c>List</c>, an
/// <c>Option</c>, an <c>Option&lt;List&lt;E&gt;&gt;</c>, a
/// <c>List&lt;List&lt;E&gt;&gt;</c> and a <c>Map&lt;String, E&gt;</c>. The
/// relation axis is the §3.3 lattice: one alias, two distinct aliases, an
/// alias and its base in each order, and two aliases on one chain in each
/// order. <c>Price</c> and <c>Cheap</c> have a check, and each cell runs a
/// value that fails the check of a narrower alias.
/// </para>
/// <para>
/// The bare comparison <c>x == y</c> of the two element types is the oracle.
/// Two declared operands, two builders, or a builder over a declared
/// container compare their elements as the bare operands compare, and the
/// message says "inside its operands". A builder against a declared operand
/// or an alias over a container converts each element it holds to the
/// declared element type (<see cref="Conversion"/>). A clean cell compiles,
/// runs to <c>true</c> over valid values, and runs without a throw over the
/// failing values.
/// </para>
/// <para>
/// An alias over a container against a declared container reports an
/// element clash first, then its outer boundary. Explicitly unwrapped aliases
/// supply clean cells. Two container aliases are omitted: their declared
/// names settle the nominal comparison. <c>Map</c> has no builder reading here, and Result carriers have a separate grid.
/// </para>
/// <para>
/// Both axes are hand-kept, and nothing derives them. A new operand reading in
/// <c>CheckComparison</c> is not crossed here until a form names it, and a new
/// relation of the lattice is not crossed until a row names it.
/// </para>
/// </summary>
public sealed class AliasElementMixingGridTests
{
    /// <summary>The element type of each side, by relation.</summary>
    private static readonly Dictionary<string, (string Left, string Right)> Relations =
        new(StringComparer.Ordinal)
        {
            ["same"] = ("Price", "Price"),
            ["distinct"] = ("Price", "Money"),
            ["alias-base"] = ("Price", "Decimal"),
            ["base-alias"] = ("Decimal", "Price"),
            ["chain-down"] = ("Cheap", "Price"),
            ["chain-up"] = ("Price", "Cheap"),
        };

    /// <summary>A value of each element type that fails the check of each
    /// narrower alias: a negative <c>Decimal</c> is no <c>Price</c>, and a
    /// <c>Price</c> of 20.5 is no <c>Cheap</c>.</summary>
    private static readonly Dictionary<string, decimal> Failing = new(StringComparer.Ordinal)
    {
        ["Decimal"] = -1.5m,
        ["Money"] = -1.5m,
        ["Price"] = 20.5m,
        ["Cheap"] = 5.5m,
    };

    private enum Reading
    {
        Declared,
        Wrapper,
        Builder,
        BuilderOverDeclared,
    }

    /// <summary>
    /// The operand forms: the container kind they make, the spelling over a
    /// side's names, and the reading. <c>e</c> is the element value, <c>l</c> a
    /// declared <c>List</c>, <c>o</c> a declared <c>Option</c>, <c>n</c> a
    /// declared <c>Option&lt;List&lt;E&gt;&gt;</c>, <c>ll</c> a declared
    /// <c>List&lt;List&lt;E&gt;&gt;</c>, <c>m</c> a declared
    /// <c>Map&lt;String, E&gt;</c>, and <c>wl</c> and <c>wo</c> an alias over a
    /// <c>List</c> and over an <c>Option</c>.
    /// </summary>
    private static readonly Dictionary<string, (string Kind, string Spelling, Reading Reading)> Forms =
        new(StringComparer.Ordinal)
        {
            ["declared-list"] = ("List", "{0}l", Reading.Declared),
            ["unwrapped-list"] = ("List", "{0}wl.Value", Reading.Declared),
            ["wrapped-list"] = ("List", "{0}wl", Reading.Wrapper),
            ["repeat"] = ("List", "List.Repeat({0}e, 1)", Reading.Builder),
            ["literal"] = ("List", "[{0}e]", Reading.Builder),
            ["declared-option"] = ("Option", "{0}o", Reading.Declared),
            ["unwrapped-option"] = ("Option", "{0}wo.Value", Reading.Declared),
            ["wrapped-option"] = ("Option", "{0}wo", Reading.Wrapper),
            ["some"] = ("Option", "Some({0}e)", Reading.Builder),
            ["declared-nested"] = ("Nested", "{0}n", Reading.Declared),
            ["some-literal"] = ("Nested", "Some([{0}e])", Reading.Builder),
            ["some-declared"] = ("Nested", "Some({0}l)", Reading.BuilderOverDeclared),
            ["declared-lists"] = ("Lists", "{0}ll", Reading.Declared),
            ["literal-literal"] = ("Lists", "[[{0}e]]", Reading.Builder),
            ["literal-declared"] = ("Lists", "[{0}l]", Reading.BuilderOverDeclared),
            ["declared-map"] = ("Map", "{0}m", Reading.Declared),
            ["wrapped-map"] = ("Map", "{0}wm", Reading.Wrapper),
            ["unwrapped-map"] = ("Map", "{0}wm.Value", Reading.Declared),
        };

    private static bool IsNamed(string form) => Forms[form].Reading is Reading.Declared or Reading.Wrapper;

    /// <summary>One container kind, excluding two container aliases.</summary>
    private static bool IsCell(string left, string right) =>
        Forms[left].Kind == Forms[right].Kind
        && !(Forms[left].Reading == Reading.Wrapper && Forms[right].Reading == Reading.Wrapper);

    private static bool HasOuterBoundary(string left, string right) =>
        IsNamed(left) && IsNamed(right)
        && (Forms[left].Reading == Reading.Wrapper || Forms[right].Reading == Reading.Wrapper);

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var relation in Relations.Keys.Order(StringComparer.Ordinal))
            foreach (var left in Forms.Keys.Order(StringComparer.Ordinal))
                foreach (var right in Forms.Keys.Order(StringComparer.Ordinal))
                    if (IsCell(left, right))
                        data.Add(relation, left, right);
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell()
    {
        Assert.Equal(6 * (24 + 15 + 9 + 9 + 8), Cells().Count);
        Assert.Equal(40, ResultCells().Count());
        Assert.Equal(16, ResultCells().Count(row => (string)row[1] is "same" or "unwrap"));
    }

    private static string Source(string module, string relation, string body)
    {
        var (left, right) = Relations[relation];
        return $$"""
            module Probe.{{module}}

            error E {
              Bad
            }

            type Price: Decimal
              check value > 0 rejects E.Bad

            type Money: Decimal

            type Cheap: Price
              check value < 10 rejects E.Bad

            type XList: List<{{left}}>

            type YList: List<{{right}}>

            type XOption: Option<{{left}}>

            type YOption: Option<{{right}}>

            type XMap: Map<String, {{left}}>

            type YMap: Map<String, {{right}}>

            pure F(xe: {{left}}, ye: {{right}}, xl: List<{{left}}>, yl: List<{{right}}>, xo: Option<{{left}}>, yo: Option<{{right}}>, xn: Option<List<{{left}}>>, yn: Option<List<{{right}}>>, xll: List<List<{{left}}>>, yll: List<List<{{right}}>>, xm: Map<String, {{left}}>, ym: Map<String, {{right}}>, xwl: XList, ywl: YList, xwo: XOption, ywo: YOption, xwm: XMap, ywm: YMap): Boolean {
              return {{body}};
            }

            pure Run(): Boolean {
              return Over(1.5, 1.5);
            }

            pure Edge(): Boolean {
              return Over({{Failing[left].ToString(CultureInfo.InvariantCulture)}}, {{Failing[right].ToString(CultureInfo.InvariantCulture)}});
            }

            pure Over(x: {{left}}, y: {{right}}): Boolean {
              let xwl: XList = List.Repeat(x, 1);
              let ywl: YList = List.Repeat(y, 1);
              let xwo: XOption = Some(x);
              let ywo: YOption = Some(y);
              let xwm: XMap = Map<String, {{left}}> { "a": x };
              let ywm: YMap = Map<String, {{right}}> { "a": y };
              return F(x, y, List.Repeat(x, 1), List.Repeat(y, 1), Some(x), Some(y), Some(List.Repeat(x, 1)), Some(List.Repeat(y, 1)), List.Repeat(List.Repeat(x, 1), 1), List.Repeat(List.Repeat(y, 1), 1), Map<String, {{left}}> { "a": x }, Map<String, {{right}}> { "a": y }, xwl, ywl, xwo, ywo, xwm, ywm);
            }
            """;
    }

    /// <summary>Each error as its code and its whole message.</summary>
    private static List<string> Errors(Trulic.Compiler.Ast.ModuleDecl module) =>
        SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();

    /// <summary>Whether a builder's elements convert: a builder against a
    /// named operand. A builder over a declared container converts nothing.</summary>
    private static bool Converts(string left, string right) =>
        Forms[left].Reading == Reading.Builder && IsNamed(right)
        || Forms[right].Reading == Reading.Builder && IsNamed(left);

    /// <summary>
    /// The cells on one alias chain that require a recursive common container
    /// type rather than a builder conversion.
    /// </summary>
    private static bool RequiresContainerJoin(string relation, string left, string right)
    {
        return relation.StartsWith("chain", StringComparison.Ordinal) && !Converts(left, right) && !HasOuterBoundary(left, right);
    }

    [Fact]
    public void TheRecursiveContainerJoinPopulation_IsCounted() =>
        Assert.Equal(62, Cells().Count(row =>
            RequiresContainerJoin((string)row[0], (string)row[1], (string)row[2])));

    /// <summary>
    /// The refusal of one conversion, or none. Only a widening from one alias
    /// to an alias on its chain, or a conversion to the same type, is legal.
    /// Two distinct aliases are <c>TRULIC2093</c>. A narrowing runs the
    /// target's check and can throw, and a widening to the base crosses the
    /// alias's boundary, as <c>Price == Decimal</c> does: both are
    /// <c>TRULIC2094</c>.
    /// </summary>
    private static List<string> Conversion(string source, string target, string form)
    {
        var because = $"because the {Spelled(form)} takes the type of the other operand";
        bool Alias(string type) => type != "Decimal";
        bool Below(string narrow, string wide) => narrow == wide
            || narrow == "Cheap" && wide is "Price" or "Decimal"
            || narrow is "Price" or "Money" && wide == "Decimal";
        if (source == target || Alias(source) && Alias(target) && Below(source, target)) return [];
        if (Alias(source) && Alias(target) && !Below(target, source))
            return [$"{DiagnosticCodes.DistinctAliasMixing}: operator `==` converts `{source}` to `{target}` inside "
                    + $"its operands, {because} — distinct constrained aliases never coerce to each other"];
        if (Below(target, source))
            return [$"{DiagnosticCodes.AliasBaseComparison}: operator `==` converts `{source}` to `{target}` inside "
                    + $"its operands, {because} — the `{source}` value has not passed `{target}`'s validation, so "
                    + "the conversion can fail at run time"];
        return [$"{DiagnosticCodes.AliasBaseComparison}: operator `==` converts `{source}` to its base type "
                + $"`{target}` inside its operands, {because} — the `{target}` values have not passed "
                + $"`{source}`'s validation, so the comparison crosses the alias's nominal boundary"];
    }

    internal static void ContainerComparisons_JudgeElementsAndOuterAliases(string relation, string left, string right)
    {
        var body = string.Format(Forms[left].Spelling, "x") + " == " + string.Format(Forms[right].Spelling, "y");
        var oracle = Errors(TrulicParser.Parse(Source("Oracle", relation, "xe == ye")))
            .Select(error => error.Replace(" — ", " inside its operands — ", StringComparison.Ordinal)
                .Replace("the base operand", "the base value", StringComparison.Ordinal))
            .ToList();
        var (leftType, rightType) = Relations[relation];
        var builderIsLeft = Forms[left].Reading == Reading.Builder;
        List<string> expected = Converts(left, right)
            ? Conversion(builderIsLeft ? leftType : rightType, builderIsLeft ? rightType : leftType,
                builderIsLeft ? left : right)
            : oracle;

        if (expected.Count == 0 && HasOuterBoundary(left, right))
        {
            var (prefix, kind, element) = Forms[left].Reading == Reading.Wrapper
                ? ("X", Forms[left].Kind, leftType)
                : ("Y", Forms[right].Kind, rightType);
            var alias = prefix + kind;
            var otherElement = Forms[left].Reading == Reading.Wrapper ? rightType : leftType;
            var actualBase = kind == "Map" ? $"Map<String, {otherElement}>" : $"{kind}<{otherElement}>";
            var qualifier = element == otherElement ? "its base type " : "";
            expected = [$"TRULIC2094: operator `==` compares `{alias}` with {qualifier}`{actualBase}` — the base operand has not passed `{alias}`'s validation, so the comparison crosses the alias's nominal boundary"];
        }

        var text = Source("AliasElement", relation, body);
        var module = TrulicParser.Parse(text);
        var actual = Errors(module);
        Assert.True(expected.SequenceEqual(actual),
            $"`{body}` over {relation}: analysis gives\n  {string.Join("\n  ", actual)}\nand expected is\n  "
            + $"{string.Join("\n  ", expected)}\n{text}");
        if (expected.Count > 0) return;

        var (failures, run) = Compile(module);
        Assert.True(failures.Count == 0, $"`{body}` over {relation} fails in the host: {string.Join(", ", failures)}\n{text}");
        Assert.True(run!("Run"), $"`{body}` over {relation} runs to false.\n{text}");
        var edge = Record.Exception(() => run!("Edge"));
        Assert.True(edge is null, $"`{body}` over {relation} throws over a failing value: {edge?.InnerException?.Message}\n{text}");
    }

    /// <summary>The builder that holds the element directly.</summary>
    private static string Spelled(string form) => Forms[form].Spelling switch
    {
        var s when s.StartsWith("List.Repeat", StringComparison.Ordinal) => "`List.Repeat(…)`",
        var s when s.Contains('[', StringComparison.Ordinal) => "list literal",
        _ => "`Some(…)`",
    };

    /// <summary>
    /// A constant takes the type of the other operand, signed or computed, as
    /// the emitter converts it (<c>NumericNarrowingAnalyzer.IsConstant</c>).
    /// Each cell is clean, compiles and runs to <c>true</c>.
    /// </summary>
    [Theory]
    [InlineData("same", "Some(xe) == Some(1.0 + 0.5)")]
    [InlineData("same", "[xe] == [3.0 * 0.5]")]
    [InlineData("same", "xl == List.Repeat(2.0 - 0.5, 1)")]
    [InlineData("distinct", "Some(ye) != Some(-1.5)")]
    [InlineData("distinct", "[ye] != [-1.5]")]
    [InlineData("distinct", "List.Repeat(ye, 1) != List.Repeat(0.0 - 1.5, 1)")]
    public void AConstant_TakesTheOtherOperandsType(string relation, string body)
    {
        var text = Source("AliasElement", relation, body);
        var module = TrulicParser.Parse(text);
        Assert.Equal([], Errors(module));
        var (failures, run) = Compile(module);
        Assert.True(failures.Count == 0, $"`{body}` fails in the host: {string.Join(", ", failures)}\n{text}");
        Assert.True(run!("Run"), $"`{body}` runs to false.\n{text}");
    }

    /// <summary>The refusal shapes, pinned whole on one cell each.</summary>
    [Fact]
    public void TheMessages_ArePinned()
    {
        string Body(string relation, string body) =>
            string.Join(" | ", Errors(TrulicParser.Parse(Source("Pinned", relation, body))));
        Assert.Equal(
            "TRULIC2093: operator `==` mixes distinct constrained aliases `Price` and `Money` inside its operands "
            + "— sibling aliases are nominally distinct even when they share a base type, so comparing them "
            + "defeats the distinction the aliases exist to create",
            Body("distinct", "List.Repeat(xe, 1) == List.Repeat(ye, 1)"));
        Assert.Equal(
            "TRULIC2094: operator `==` compares `Price` with its base type `Decimal` inside its operands — the "
            + "base value has not passed `Price`'s validation, so the comparison crosses the alias's nominal "
            + "boundary",
            Body("alias-base", "xn == yn"));
        Assert.Equal(
            "TRULIC2093: operator `==` converts `Money` to `Price` inside its operands, because the `Some(…)` "
            + "takes the type of the other operand — distinct constrained aliases never coerce to each other",
            Body("distinct", "xo == Some(ye)"));
        Assert.Equal(
            "TRULIC2094: operator `==` converts `Price` to `Cheap` inside its operands, because the list literal "
            + "takes the type of the other operand — the `Price` value has not passed `Cheap`'s validation, so "
            + "the conversion can fail at run time",
            Body("chain-up", "[xe] == yl"));
        Assert.Equal(
            "TRULIC2094: operator `==` converts `Price` to its base type `Decimal` inside its operands, because "
            + "the `List.Repeat(…)` takes the type of the other operand — the `Decimal` values have not passed "
            + "`Price`'s validation, so the comparison crosses the alias's nominal boundary",
            Body("alias-base", "List.Repeat(xe, 1) == ywl"));
        Assert.Equal(
            "TRULIC2093: operator `==` mixes distinct constrained aliases `Price` and `Money` inside its operands "
            + "— sibling aliases are nominally distinct even when they share a base type, so comparing them "
            + "defeats the distinction the aliases exist to create",
            Body("distinct", "xm == ym"));
    }

    public static IEnumerable<object[]> UnwrapCells()
    {
        foreach (var container in new[] { "List<{0}>", "Option<{0}>", "Map<String, {0}>", "Map<{0}, String>", "Map<String, List<{0}>>", "List<Option<{0}>>" })
        foreach (var relation in new[] { "base", "chain-down", "chain-up", "numeric" })
        foreach (var chain in new[] { false, true })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [container, relation, chain, reverse, op];
    }

    [Theory]
    [MemberData(nameof(UnwrapCells))]
    public void ExplicitContainerUnwrap_CompilesAndRuns(string container, string relation, bool chain, bool reverse, string op)
    {
        string Wrap(string element) => string.Format(CultureInfo.InvariantCulture, container, element);
        var baseType = Wrap(relation == "numeric" ? "Integer" : relation == "chain-up" ? "SubUserId" : "UserId");
        var otherType = Wrap(relation == "numeric" ? "Decimal" : relation == "chain-down" ? "SubUserId" : "UserId");
        var unwrapped = chain ? "users.Value.Value" : "users.Value";
        var expression = reverse ? $"subs {op} {unwrapped}" : $"{unwrapped} {op} subs";
        var expected = op == "==";
        var literal = container switch
        {
            "List<{0}>" => "[1]",
            "Option<{0}>" => "Some(1)",
            "Map<String, {0}>" => "Map { \"key\": 1 }",
            "Map<{0}, String>" => "Map { 1: \"key\" }",
            "Map<String, List<{0}>>" => "Map { \"key\": [1] }",
            _ => "[Some(1)]",
        };
        var module = TrulicParser.Parse($$"""
            module Probe.AliasElement
            type UserId: Integer
            type SubUserId: UserId
            type Inner: {{baseType}}
            type Users: {{(chain ? "Inner" : baseType)}}
            pure Equal(users: Users, subs: {{otherType}}): Boolean
            verify "equal" { (users: {{literal}}, subs: {{literal}}) == {{(expected ? "true" : "false")}} }
            { return {{expression}}; }
            pure Run(): Boolean
            verify "run" { () == {{(expected ? "true" : "false")}} }
            { return Equal({{literal}}, {{literal}}); }
            """);
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
        var (failures, run) = Compile(module);
        Assert.Equal([], failures);
        Assert.Equal(expected, run!("Run"));
    }

    public static IEnumerable<object[]> ResultCells()
    {
        foreach (var carrier in new[] { "Result<{0}, String>", "Result<String, {0}>" })
        foreach (var relation in new[] { "base", "chain", "numeric", "same", "unwrap" })
        foreach (var reverse in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
            yield return [carrier, relation, reverse, op];
    }

    [Theory]
    [MemberData(nameof(ResultCells))]
    public void ResultBoundary_RefusesOrCompilesAndRuns(string carrier, string relation, bool reverse, string op)
    {
        string Wrap(string element) => string.Format(CultureInfo.InvariantCulture, carrier, element);
        var element = relation == "numeric" ? "Integer" : "UserId";
        var other = relation == "numeric" ? "Decimal" : relation == "chain" ? "SubUserId" : element;
        var otherType = relation == "same" ? "Users" : Wrap(other);
        var left = relation == "unwrap" ? "a.map(item => item.Value)" : "a";
        var expression = reverse ? $"b {op} {left}" : $"{left} {op} b";
        var module = TrulicParser.Parse($$"""
            module Probe.AliasElement
            type UserId: Integer
            type SubUserId: UserId
            type Users: {{Wrap(element)}}
            pure Equal(a: List<Users>, b: List<{{otherType}}>): Boolean
            verify "empty" { (a: [], b: []) == {{(op == "==" ? "true" : "false")}} }
            { return {{expression}}; }
            pure Run(): Boolean
            verify "run" { () == {{(op == "==" ? "true" : "false")}} }
            { return Equal([], []); }
            """);
        if (relation is "same" or "unwrap")
        {
            Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
            var (failures, run) = Compile(module);
            Assert.Equal([], failures);
            Assert.Equal(op == "==", run!("Run"));
        }
        else
            Assert.Equal([$"TRULIC2094: operator `{op}` compares `Users` with {(relation == "base" ? "its base type " : "")}`{Wrap(other)}` inside its operands — the base value has not passed `Users`'s validation, so the comparison crosses the alias's nominal boundary"], Errors(module));
    }

    private static (List<string> Failures, Func<string, bool>? Run) Compile(Trulic.Compiler.Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module, [module]).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        if (!result.Success)
            return (result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id).Distinct().Order(StringComparer.Ordinal).ToList(), null);
        var assembly = Assembly.Load(pe.ToArray());
        return ([], method => (bool)assembly.GetType("Probe.AliasElement.AliasElementFunctions")!
            .GetMethod(method, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [])!);
    }

    [GridPart]
    public sealed class ContainerComparisons_JudgeElementsAndOuterAliases_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(AliasElementMixingGridTests.Cells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void ContainerComparisons_JudgeElementsAndOuterAliases(string relation, string left, string right) =>
            AliasElementMixingGridTests.ContainerComparisons_JudgeElementsAndOuterAliases(relation, left, right);
    }

    [GridPart]
    public sealed class ContainerComparisons_JudgeElementsAndOuterAliases_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(AliasElementMixingGridTests.Cells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void ContainerComparisons_JudgeElementsAndOuterAliases(string relation, string left, string right) =>
            AliasElementMixingGridTests.ContainerComparisons_JudgeElementsAndOuterAliases(relation, left, right);
    }

    [GridPart]
    public sealed class ContainerComparisons_JudgeElementsAndOuterAliases_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(AliasElementMixingGridTests.Cells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void ContainerComparisons_JudgeElementsAndOuterAliases(string relation, string left, string right) =>
            AliasElementMixingGridTests.ContainerComparisons_JudgeElementsAndOuterAliases(relation, left, right);
    }

    [GridPart]
    public sealed class ContainerComparisons_JudgeElementsAndOuterAliases_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(AliasElementMixingGridTests.Cells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void ContainerComparisons_JudgeElementsAndOuterAliases(string relation, string left, string right) =>
            AliasElementMixingGridTests.ContainerComparisons_JudgeElementsAndOuterAliases(relation, left, right);
    }
}
