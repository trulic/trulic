using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SiblingLandingEvidenceTests
{
    [Fact]
    public void Population_CoversEveryDeclaredCase()
    {
        Assert.Equal(768, EvidenceCases().Count());
        Assert.Equal(72, ConstructorCases().Count());
        Assert.Equal(36, MapGroups().Count());
    }

    public static IEnumerable<object[]> MapGroups() =>
        from shape in ConstructorCases().Select(row => (string)row[0]).Distinct()
        from reverseKeys in new[] { false, true }
        from reverseValues in new[] { false, true }
        select new object[] { shape, reverseKeys, reverseValues };

    [Theory]
    [MemberData(nameof(MapGroups))]
    public void AnExplicitMap_LandsKeysAndValuesAtTheirBaseSlots(string shape, bool reverseKeys, bool reverseValues)
    {
        string Type(string element) => string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, element);
        var keyFirst = reverseKeys ? "UserId" : "OrderId";
        var keySecond = reverseKeys ? "OrderId" : "UserId";
        var valueFirst = reverseValues ? "FloorId" : "RoomId";
        var valueSecond = reverseValues ? "RoomId" : "FloorId";
        var map = $"Map<Integer, {Type("Integer")}>";
        var marked = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\ntype RoomId: Integer\ntype FloorId: Integer\n"
            + $"private pure Same(o: {keyFirst}, u: {keySecond}, r: {Type(valueFirst)}, f: {Type(valueSecond)}): Integer "
            + $"{{ let map = {map} {{ (o): r, (u): f }}; return 1; }}";
        Assert.Empty(Analyze(marked));
    }

    public static IEnumerable<object[]> MapValueJoins() =>
        from shape in ConstructorCases().Select(row => (string)row[0]).Distinct()
        from reverse in new[] { false, true }
        select new object[] { shape, reverse };

    [Theory]
    [MemberData(nameof(MapValueJoins))]
    public void AnInferredMap_RefusesSiblingValues(string shape, bool reverse)
    {
        var first = reverse ? "FloorId" : "RoomId";
        var second = reverse ? "RoomId" : "FloorId";
        var marked = "module Probe\ntype RoomId: Integer\ntype FloorId: Integer\n"
            + $"private pure Same(r: {string.Format(shape, first)}, f: {string.Format(shape, second)}): Integer "
            + "{ let map = Map { \"a\": r, \"b\": @@f }; return 1; }";
        Assert.Equal([AtMarker(marked, DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them")], Analyze(marked));
    }

    public static IEnumerable<object[]> ConstructorCases() => SiblingSlotMatrixTests.Cases()
        .Where(row => (string)row[1] == "field")
        .Select(row => new object[] { row[0], row[2], row[3], row[4] });

    [Theory]
    [MemberData(nameof(ConstructorCases))]
    public void AnAliasConstructor_RefusesItsOriginalSiblingArgument(string shape, bool reverse, bool imported, bool differentBase)
    {
        var target = reverse ? "OrderId" : "UserId";
        var source = reverse ? "UserId" : "OrderId";
        var slot = string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, target);
        var actual = string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, source);
        var constructor = shape == "{0}" ? target : "Landing";
        var aliases = "type UserId: Integer\ntype OrderId: " + (differentBase ? "String" : "Integer");
        var marked = $"module Probe\n{(imported ? "import Ids" : aliases)}\n"
            + (shape == "{0}" ? "" : $"type Landing: {slot}\n")
            + $"private pure Same(o: {actual}): Integer {{ let x = {constructor}(@@o); return 1; }}";
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), Parse(marked) } : new[] { Parse(marked) };
        if (differentBase)
        {
            DifferentBaseAliasDiagnostics.AssertBaseline($"constructor|{shape}|{reverse}|{imported}", SemanticAnalyzer.Analyze(modules).Diagnostics);
            return;
        }
        var message = $"`o` cannot land at `{constructor}`: sibling aliases `{source}` and `{target}` never coerce to each other";
        Assert.Equal([AtMarker(marked, DiagnosticCodes.DeclaredTypeMismatch, message)], SemanticAnalyzer.Analyze(modules).Diagnostics);
    }

    [Theory]
    [MemberData(nameof(ConstructorCases))]
    public void ARefusedConstructor_DoesNotHideAnIndependentMemberError(string shape, bool reverse, bool imported, bool differentBase)
    {
        var target = reverse ? "OrderId" : "UserId";
        var source = reverse ? "UserId" : "OrderId";
        var slot = string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, target);
        var actual = string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, source);
        var constructor = shape == "{0}" ? target : "Landing";
        var aliases = "type UserId: Integer\ntype OrderId: " + (differentBase ? "String" : "Integer");
        var marked = $"module Probe\n{(imported ? "import Ids" : aliases)}\n"
            + (shape == "{0}" ? "" : $"type Landing: {slot}\n")
            + $"private pure Same(o: {actual}): Integer {{ let x = {constructor}(@@o); return x.@@Missing; }}";
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), Parse(marked) } : new[] { Parse(marked) };
        if (differentBase)
        {
            DifferentBaseAliasDiagnostics.AssertBaseline($"constructor-member|{shape}|{reverse}|{imported}", SemanticAnalyzer.Analyze(modules).Diagnostics);
            return;
        }
        var secondMarker = marked.Remove(marked.IndexOf("@@", StringComparison.Ordinal), 2);
        Assert.Equal(new[] {
            AtMarker(secondMarker, DiagnosticCodes.UndeclaredMember, "Member 'Missing' is not declared for this value"),
            AtMarker(marked, DiagnosticCodes.DeclaredTypeMismatch,
                $"`o` cannot land at `{constructor}`: sibling aliases `{source}` and `{target}` never coerce to each other") },
            SemanticAnalyzer.Analyze(modules).Diagnostics);
    }

    public static IEnumerable<object[]> EvidenceCases()
    {
        foreach (var shape in new[] { "{0}", "List<{0}>", "Option<{0}>", "Map<{0}, String>",
                     "Map<String, {0}>", "List<Result<{0}, String>>", "List<Result<String, {0}>>",
                     "Option<Map<String, List<{0}>>>" })
        foreach (var order in new[] { "bou", "buo", "obu", "oub", "ubo", "uob" })
        foreach (var form in new[] { "shape", "union-brace" })
        foreach (var nested in new[] { false, true })
        foreach (var reader in new[] { "unused", "member", "alias", "direct" })
            yield return [shape, order, form, nested, reader];
    }

    [Theory]
    [MemberData(nameof(EvidenceCases))]
    public void EveryOriginalGenericArgument_TakesPartInTheSiblingJoin(string shape, string order, string form, bool nested, string reader)
    {
        string Type(string element) => string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, element);
        var literal = shape switch
        {
            "{0}" => "1",
            "Option<{0}>" => "Some(1)",
            "Map<{0}, String>" => "Map { 1: \"one\" }",
            "Map<String, {0}>" => "Map { \"one\": 1 }",
            "Option<Map<String, List<{0}>>>" => "Some(Map { \"one\": [1] })",
            _ when shape.Contains("Result", StringComparison.Ordinal) => "[]",
            _ => "[1]",
        };
        var pattern = nested ? "List<T>" : "T";
        var fields = $"A: {pattern}, B: {pattern}, C: {pattern}";
        var declaration = form == "shape" ? $"shape Triple<T> {{ {fields} }}"
            : $"union Triple<T> {{ All({fields}) }}";
        var first = order.IndexOf('o') < order.IndexOf('u') ? "OrderId" : "UserId";
        var second = first == "OrderId" ? "UserId" : "OrderId";
        var later = Math.Max(order.IndexOf('o'), order.IndexOf('u'));
        var values = order.Select((item, index) =>
        {
            var value = item switch { 'b' => shape == "{0}" ? "1" : "Base()", 'o' => "Other()", _ => "Valid()" };
            if (nested) value = $"[{value}]";
            return (index == later ? "@@" : "") + value;
        }).ToArray();
        var construct = $"{(form == "shape" ? "Triple" : "Triple.All")} {{ A: {values[0]}, B: {values[1]}, C: {values[2]} }}";
        var firstType = Type(order[0] switch { 'b' => "Integer", 'o' => "OrderId", _ => "UserId" });
        if (nested) firstType = $"List<{firstType}>";
        var consume = reader switch { "member" => "return Done(x.C);", "alias" => "let y = x; return Done(y.C);", _ => "return 1;" };
        var body = reader == "direct" ? $"return Done(({construct}).C);" : $"let x = {construct}; {consume}";
        var marked = $"module Probe\ntype UserId: Integer\ntype OrderId: Integer\nshape Box<T> {{ Value: T }}\n{declaration}\n"
            + $"private pure Base(): {Type("Integer")} {{ return {literal}; }}\n"
            + $"private pure Other(): {Type("OrderId")} {{ return {literal}; }}\n"
            + $"private pure Valid(): {Type("UserId")} {{ return {literal}; }}\n"
            + $"private pure Done(x: {firstType}): Integer {{ return 1; }}\n"
            + $"private pure Same(): Integer {{ {body} }}";
        Assert.Equal([AtMarker(marked, DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them")], Analyze(marked));
    }

    private static IReadOnlyList<Diagnostic> Analyze(string marked) =>
        SemanticAnalyzer.Analyze([Parse(marked)]).Diagnostics;

    private static ModuleDecl Parse(string marked) => TrulicParser.Parse(marked.Replace("@@", "", StringComparison.Ordinal));

    private static Diagnostic AtMarker(string source, string code, string message)
    {
        var at = source.IndexOf("@@", StringComparison.Ordinal);
        return new Diagnostic(code, message, DiagnosticSeverity.Error,
            new SourceLocation(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)));
    }
}
