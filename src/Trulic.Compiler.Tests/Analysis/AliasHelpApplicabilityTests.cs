using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.AliasHelpPolicy;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Each route of a constrained-alias refusal gives the advice its facts call for, and
/// following the advice analyzes (#1446): the rewrite applies the whole advice to the
/// original operands, and a conversion it offers converts the original source value and
/// takes its place in the original operation. Where no operation helps, the help names
/// none and says why.
/// </summary>
public class AliasHelpApplicabilityTests
{
    private static IEnumerable<string> Scenarios()
    {
        foreach (var carrier in new[] { "scalar", "list", "option", "nested", "map-key", "map-value" })
        foreach (var relation in new[] { "sibling", "base" })
            yield return carrier + "/" + relation;
        yield return "scalar/numeric";
        yield return "scalar/unlike";
        yield return "result-ok/base";
        yield return "result-error/base";
        yield return "outer/base";
        yield return "outer/sibling";
        yield return "outer/typecase";
        yield return "outer-nested/base";
        yield return "outer-nested/sibling";
        yield return "payload/base";
        yield return "argument/sibling";
        yield return "argument/unlike";
        yield return "argument/outer";
        foreach (var builder in new[] { "literal", "some", "repeat" })
        foreach (var relation in new[] { "sibling", "narrow-base", "narrow-alias", "widen", "numeric" })
            yield return builder + "/" + relation;
        yield return "literal/unlike";
        yield return "literal/decimal";
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var scenario in Scenarios())
        foreach (var route in new[] { "local", "imported", "selective" })
        foreach (var chain in new[] { false, true })
        foreach (var op in scenario.StartsWith("argument/", StringComparison.Ordinal) ? new[] { "==" } : new[] { "==", "!=" })
        foreach (var reverse in scenario.StartsWith("argument/", StringComparison.Ordinal) ? new[] { false } : new[] { false, true })
            yield return [scenario, route, chain, op, reverse];
    }

    /// <summary>A route: the refused expression, the advice and its reason, and the
    /// rewrite that follows the advice, or null where the advice names no operation.</summary>
    private sealed record Expectation(string Expression, string? Rewrite, AliasAdvice Advice, string Reason = "");

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryAdviceRoute_AnalyzesWhenFollowed(string scenario, string route, bool chain, string op, bool reverse)
    {
        var prefix = route == "selective" ? "Base.Ids." : "";
        var expected = Expect(scenario, prefix, chain, op, reverse);
        var (result, location) = AnalyzeCase(expected.Expression, route, chain, op);
        var code = scenario.Split('/')[1] is "sibling" or "unlike" or "typecase" or "outer"
            ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.AliasBaseComparison;
        Assert.Equal([new Diagnostic(code, Message(scenario, prefix, chain, op, reverse), DiagnosticSeverity.Error, location)
            { Help = AliasHelpPolicyFunctions.Text(expected.Advice, expected.Reason) }],
            result.Diagnostics.Where(d => d.Code != DiagnosticCodes.MismatchedScalarEquality));
        // The list equality of `[b]` beside a `List<UserId>` stays refused on its own.
        Assert.Equal(scenario == "literal/unlike" ? 1 : 0, result.Diagnostics.Count(d => d.Code == DiagnosticCodes.MismatchedScalarEquality));

        if (expected.Rewrite is { } rewrite)
        {
            Assert.Empty(AnalyzeCase(rewrite, route, chain, op).Result.Diagnostics);
            return;
        }
        // Unwrapping both operands would give an equality this language does not define.
        var suffix = chain ? ".Value.Value" : ".Value";
        Assert.Contains(AnalyzeCase($"d.A{suffix} {op} d.Label{suffix}", route, chain, op).Result.Diagnostics,
            d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
    }

    /// <summary>Every advice the policy declares is given by a route above.</summary>
    [Fact]
    public void EveryAdvice_IsGivenByARoute()
    {
        Assert.Equal(Enum.GetValues<AliasAdvice>().Order(),
            Scenarios().Select(scenario => Expect(scenario, "", chain: false, "==", reverse: false).Advice).Distinct().Order());
    }

    private static Expectation Expect(string scenario, string prefix, bool chain, string op, bool reverse)
    {
        var parts = scenario.Split('/');
        var carrier = parts[0];
        var relation = parts[1];
        var suffix = chain ? ".Value.Value" : ".Value";
        var alias = prefix + (chain ? "SubUserId" : "UserId");
        string Compare(string left, string right) => reverse ? $"{right} {op} {left}" : $"{left} {op} {right}";
        if (carrier.StartsWith("result-", StringComparison.Ordinal))
        {
            var field = carrier == "result-ok" ? "ResultOk" : "ResultError";
            return new(Compare("d." + field, "d.Raw" + field), Compare($"d.{field}.map(item => item{suffix})", "d.Raw" + field), AliasAdvice.UnwrapContainedBase);
        }
        if (carrier == "argument")
            return relation switch
            {
                "sibling" => new("Takes(d.B)", $"let converted: UserId = d.B{suffix}; return Takes(converted)", AliasAdvice.PassOrRevalidate),
                "outer" => new("TakesUsers(d.Orders)", $"let converted: Users = d.Orders{suffix}.map(item => item.Value); return TakesUsers(converted)",
                    AliasAdvice.PassOrRevalidateElements),
                _ => new("Takes(d.Label)", "Takes(d.One)", AliasAdvice.PassExpected, $"a `String` does not convert to `{prefix}UserId`"),
            };
        if (carrier == "payload")
        {
            var raw = Compare("d.Adult.Value" + suffix, "18");
            var rewritten = op == "==" ? $"d.Adult != None && {raw}" : $"d.Adult == None || {raw}";
            return new(Compare("d.Adult", "Some(18)"), rewritten, AliasAdvice.UnwrapContainedBase);
        }
        if (carrier is "literal" or "some" or "repeat")
        {
            string Build(string value) => carrier switch { "literal" => $"[{value}]", "some" => $"Some({value})", _ => $"List.Repeat({value}, 1)" };
            if (relation == "unlike")
                return new(Compare("d.Ids", Build("d.Label")), Compare("d.Ids", Build("d.A")), AliasAdvice.UseExpected, $"a `String` does not convert to `{alias}`");
            if (relation == "decimal")
                return new(Compare("d.Adults", Build("d.D")), Compare("d.Adults", Build("d.AdultValue")), AliasAdvice.UseExpected,
                    $"a `Decimal` does not convert to `{prefix}{(chain ? "AdultLayer" : "Adult")}`");
            var target = carrier == "some" ? relation switch { "narrow-alias" => "d.NarrowMaybe", "widen" => "d.RawMaybe", "numeric" => "d.DecimalMaybe", _ => "d.Maybe" }
                : relation switch { "narrow-alias" => "d.NarrowIds", "widen" => "d.Raw", "numeric" => "d.Decimals", _ => "d.Ids" };
            var source = relation switch { "sibling" => "d.B", "narrow-base" => "d.N", _ => "d.A" };
            string Converted(string type, string value) => $"let converted: {type} = {value}; return {Compare(target, Build("converted"))}";
            return relation switch
            {
                "sibling" => new(Compare(target, Build(source)), Converted(alias[prefix.Length..], "d.B" + suffix), AliasAdvice.UseOrRevalidate),
                "narrow-base" => new(Compare(target, Build(source)), Converted(alias[prefix.Length..], "d.N"), AliasAdvice.UseOrValidate),
                "narrow-alias" => new(Compare(target, Build(source)), Converted("Narrow", "d.A" + suffix), AliasAdvice.UseOrRevalidate),
                _ => new(Compare(target, Build(source)), Compare(target, Build("d.A" + suffix)), AliasAdvice.UnwrapBuilderSource),
            };
        }
        if (carrier == "outer")
            return relation switch
            {
                "base" => new(Compare("d.Users", "d.UserBase"), Compare("d.Users" + suffix, "d.UserBase"), AliasAdvice.UnwrapContainerAlias),
                // A `UserId` element compares with a `Choice` element, which has a `UserId` case.
                "typecase" => new(Compare("d.Users", "d.Choices"), Compare("d.Users" + suffix, "d.Choices.Value"), AliasAdvice.UnwrapOperands),
                _ => new(Compare("d.Users", "d.Orders"), Compare($"d.Users{suffix}.map(item => item.Value)", $"d.Orders{suffix}.map(item => item.Value)"),
                    AliasAdvice.UnwrapOperandsAndElements),
            };
        if (carrier == "outer-nested")
            return relation == "base"
                ? new(Compare("d.ManyUsers", "d.ManyBase"), Compare($"d.ManyUsers.map(item => item{suffix})", "d.ManyBase"), AliasAdvice.UnwrapContainedBase)
                : new(Compare("d.ManyUsers", "d.ManyOrders"),
                    Compare($"d.ManyUsers.map(items => items{suffix}.map(item => item.Value))", $"d.ManyOrders.map(items => items{suffix}.map(item => item.Value))"),
                    AliasAdvice.UnwrapContainedAndElements);
        if (carrier == "scalar")
            return relation switch
            {
                "sibling" => new(Compare("d.A", "d.B"), Compare("d.A" + suffix, "d.B" + suffix), AliasAdvice.UnwrapOperands),
                "unlike" => new(Compare("d.A", "d.Label"), null, AliasAdvice.NoEquality,
                    reverse ? "a `String` and an `Integer`" : "an `Integer` and a `String`"),
                "numeric" => new(Compare("d.A", "d.D"), Compare("d.A" + suffix, "d.D"), AliasAdvice.UnwrapBase),
                _ => new(Compare("d.A", "d.N"), Compare("d.A" + suffix, "d.N"), AliasAdvice.UnwrapBase),
            };
        var (left, right) = carrier switch
        {
            "list" => ("d.Ids", relation == "sibling" ? "d.OtherIds" : "d.Raw"),
            "option" => ("d.Maybe", relation == "sibling" ? "d.OtherMaybe" : "d.RawMaybe"),
            "nested" => ("d.Nested", relation == "sibling" ? "d.OtherNested" : "d.RawNested"),
            "map-key" => ("d.Keys", relation == "sibling" ? "d.OtherKeys" : "d.RawKeys"),
            _ => ("d.Values", relation == "sibling" ? "d.OtherValues" : "d.RawValues"),
        };
        string Unwrap(string value) => carrier switch
        {
            "list" => $"{value}.map(item => item{suffix})",
            "nested" => $"{value}.map(items => items.map(item => item{suffix}))",
            "map-key" => $"{value}.fold(Map<Integer, String> {{}}, acc => entry => acc.set(entry.Key{suffix}, entry.Value))",
            _ => $"{value}.fold(Map<String, Integer> {{}}, acc => entry => acc.set(entry.Key, entry.Value{suffix}))",
        };
        var rewrite = carrier == "option"
            ? $"({left} == None && {right} == None || {left} != None && {right} != None && {left}.Value{suffix} == {right}.Value{(relation == "sibling" ? suffix : "")})"
            : Compare(Unwrap(left), relation == "sibling" ? Unwrap(right) : right);
        if (carrier == "option" && op == "!=") rewrite = "!" + rewrite;
        return new(Compare(left, right), rewrite, relation == "sibling" ? AliasAdvice.UnwrapContained : AliasAdvice.UnwrapContainedBase);
    }

    private static string Message(string scenario, string prefix, bool chain, string op, bool reverse)
    {
        var parts = scenario.Split('/');
        var carrier = parts[0];
        var relation = parts[1];
        var alias = prefix + (chain ? "SubUserId" : "UserId");
        var sibling = prefix + (relation == "unlike" ? chain ? "SubLabel" : "Label" : chain ? "SubOrderId" : "OrderId");
        if (carrier == "argument")
            return relation == "outer"
                ? $"argument 1 of `TakesUsers` has type `{prefix}{(chain ? "AllOrders" : "Orders")}`, but parameter `users` is declared `{prefix}Users` — distinct constrained aliases never coerce to each other"
                : $"argument 1 of `Takes` has type `{sibling}`, but parameter `user` is declared `{prefix}UserId` — distinct constrained aliases never coerce to each other";
        if (carrier is "literal" or "some" or "repeat")
        {
            var adult = prefix + (chain ? "AdultLayer" : "Adult");
            var source = relation switch { "sibling" or "unlike" => sibling, "narrow-base" => "Integer", "decimal" => "Decimal", _ => alias };
            var target = relation switch { "narrow-alias" => prefix + "Narrow", "widen" => "Integer", "numeric" => "Decimal", "decimal" => adult, _ => alias };
            var spelled = carrier switch { "literal" => "list literal", "some" => "`Some(…)`", _ => "`List.Repeat(…)`" };
            var because = $"because the {spelled} takes the type of the other operand";
            return relation switch
            {
                "sibling" or "unlike" => $"operator `{op}` converts `{source}` to `{target}` inside its operands, {because} — distinct constrained aliases never coerce to each other",
                "widen" or "numeric" => $"operator `{op}` converts `{source}` to {(relation == "widen" ? "its base type" : "raw numeric type")} `{target}` inside its operands, {because} — the `{target}` values have not passed `{source}`'s validation, so the comparison crosses the alias's nominal boundary",
                _ => $"operator `{op}` converts `{source}` to `{target}` inside its operands, {because} — the `{source}` value has not passed `{target}`'s validation, so the conversion can fail at run time",
            };
        }
        var inside = carrier != "scalar" && carrier != "outer";
        var where = inside ? " inside its operands" : "";
        if (carrier is "outer" or "outer-nested" && relation is "sibling" or "typecase")
        {
            alias = prefix + (chain ? "AllUsers" : "Users");
            sibling = prefix + (relation == "typecase" ? "Choices" : chain ? "AllOrders" : "Orders");
        }
        if (relation is "sibling" or "unlike" or "typecase")
            return $"operator `{op}` mixes distinct constrained aliases `{(reverse ? sibling : alias)}` and `{(reverse ? alias : sibling)}`{where} — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create";
        var raw = relation == "numeric" ? "Decimal" : "Integer";
        if (carrier is "outer" or "outer-nested") { alias = prefix + (chain ? "AllUsers" : "Users"); raw = $"List<{prefix}UserId>"; }
        if (carrier.StartsWith("result-", StringComparison.Ordinal)) { alias = prefix + (chain ? "MoreResult" : "ResultAlias") + (carrier == "result-ok" ? "Ok" : "Error"); raw = carrier == "result-ok" ? $"Result<{prefix}UserId, String>" : $"Result<String, {prefix}UserId>"; }
        if (carrier == "payload") alias = prefix + (chain ? "AdultLayer" : "Adult");
        return $"operator `{op}` compares `{alias}` with {(relation == "numeric" ? "raw numeric type" : "its base type")} `{raw}`{where} — the base {(inside ? "value" : "operand")} has not passed `{alias}`'s validation, so the comparison crosses the alias's nominal boundary";
    }

    private static (AnalysisResult Result, SourceLocation Location) AnalyzeCase(string expression, string route, bool chain, string op)
    {
        var alias = chain ? "SubUserId" : "UserId";
        var sibling = chain ? "SubOrderId" : "OrderId";
        var outer = chain ? "AllUsers" : "Users";
        var outerOrders = chain ? "AllOrders" : "Orders";
        (string Name, string Type, string Value)[] fields =
        [
            ("ResultOk", "List<" + (chain ? "MoreResultOk" : "ResultAliasOk") + ">", "[]"), ("RawResultOk", "List<Result<UserId, String>>", "[]"),
            ("ResultError", "List<" + (chain ? "MoreResultError" : "ResultAliasError") + ">", "[]"), ("RawResultError", "List<Result<String, UserId>>", "[]"),
            ("A", alias, "1"), ("B", sibling, "1"), ("N", "Integer", "1"), ("D", "Decimal", "1"), ("One", "UserId", "1"), ("Narrow", "Narrow", "1"),
            ("Label", chain ? "SubLabel" : "Label", "\"x\""),
            ("Ids", $"List<{alias}>", "[1]"), ("OtherIds", $"List<{sibling}>", "[1]"), ("Raw", "List<Integer>", "[1]"), ("Decimals", "List<Decimal>", "[1]"), ("NarrowIds", "List<Narrow>", "[1]"),
            ("Maybe", $"Option<{alias}>", "Some(1)"), ("OtherMaybe", $"Option<{sibling}>", "Some(1)"), ("RawMaybe", "Option<Integer>", "Some(1)"), ("DecimalMaybe", "Option<Decimal>", "Some(1)"), ("NarrowMaybe", "Option<Narrow>", "Some(1)"),
            ("Nested", $"List<List<{alias}>>", "[[1]]"), ("OtherNested", $"List<List<{sibling}>>", "[[1]]"), ("RawNested", "List<List<Integer>>", "[[1]]"),
            ("Keys", $"Map<{alias}, String>", "Map { 1: \"k\" }"), ("OtherKeys", $"Map<{sibling}, String>", "Map { 1: \"k\" }"), ("RawKeys", "Map<Integer, String>", "Map { 1: \"k\" }"),
            ("Values", $"Map<String, {alias}>", "Map { \"k\": 1 }"), ("OtherValues", $"Map<String, {sibling}>", "Map { \"k\": 1 }"), ("RawValues", "Map<String, Integer>", "Map { \"k\": 1 }"),
            ("Users", outer, "[1]"), ("UserBase", "List<UserId>", "[1]"), ("ManyUsers", $"List<{outer}>", "[[1]]"), ("ManyBase", "List<List<UserId>>", "[[1]]"),
            ("Orders", outerOrders, "[1]"), ("ManyOrders", $"List<{outerOrders}>", "[[1]]"), ("Choices", "Choices", "[]"),
            ("Adult", chain ? "Option<AdultLayer>" : "Option<Adult>", "Some(18)"),
            ("Adults", chain ? "List<AdultLayer>" : "List<Adult>", "[18]"), ("AdultValue", chain ? "AdultLayer" : "Adult", "18"),
        ];
        var body = expression.StartsWith("let ", StringComparison.Ordinal) ? expression : "return " + expression;
        var function = $$"""
            pure Equal(d: Data): Boolean
            verify "example" { (Data { {{string.Join(", ", fields.Select(field => field.Name + ": " + field.Value))}} }) == {{(op == "==" ? "true" : "false")}} }
            { {{body}}; }
            """;
        var core = TrulicParser.Parse($$"""
            module Base.Ids
            type ResultAliasOk: Result<UserId, String>
            type MoreResultOk: ResultAliasOk
            type ResultAliasError: Result<String, UserId>
            type MoreResultError: ResultAliasError
            type UserId: Integer
            type SubUserId: UserId
            type OrderId: Integer
            type SubOrderId: OrderId
            type Label: String
            type SubLabel: Label
            type Narrow: {{alias}}
            type Users: List<UserId>
            type AllUsers: Users
            type Orders: List<OrderId>
            type AllOrders: Orders
            union Choice(UserId, String)
            type Choices: List<Choice>
            type Adult: Integer
              check value >= 18 rejects UnderAge("under age")
            type AdultLayer: Adult
            shape Data {
                {{string.Join("\n", fields.Select(field => field.Name + ": " + field.Type))}}
            }
            pure Takes(user: UserId): Boolean
            verify "takes" { (1) == true }
            { return true; }
            pure TakesUsers(users: Users): Boolean
            verify "takes users" { ([1]) == true }
            { return true; }
            {{(route == "local" ? function : "")}}
            """);
        // A conversion names its target alias, which a selective import then lists.
        var listed = expression.StartsWith("let converted: ", StringComparison.Ordinal)
            ? $"{{ Data, Takes, TakesUsers, {expression["let converted: ".Length..expression.IndexOf(' ', "let converted: ".Length)]} }}"
            : "{ Data, Takes, TakesUsers }";
        var consumer = route == "local" ? core : TrulicParser.Parse("module Consumer\nimport Base.Ids " + (route == "selective" ? listed : "") + "\n" + function);
        var node = consumer.Declarations.OfType<FunctionDecl>().Single(declaration => declaration.Name == "Equal").Body!.Statements
            .OfType<ReturnStatement>().Single().Value;
        var location = node is CallExpr call ? call.Arguments[0].Location : node.Location;
        return (SemanticAnalyzer.Analyze(route == "local" ? [core] : new[] { core, consumer }), location);
    }

    /// <summary>A case's alias beside its union's alias: the raw values
    /// compare where the case's value comes first, as an equality of two
    /// declared values reads them, and as elements of two lists in either
    /// order. There the help unwraps, and the unwrapped comparison analyzes;
    /// with the union first, it says the raw values have no equality, and
    /// their comparison is refused. A list element enters a case of its own
    /// type, not an alias case over it (`CardCase`).</summary>
    [Theory]
    [InlineData("Card", "c == p", "c.Value == p.Value", AliasAdvice.UnwrapOperands, "")]
    [InlineData("Card", "p == c", "p.Value == c.Value", AliasAdvice.NoEquality, "a value of type `Payment` and a value of type `Card`")]
    [InlineData("Card", "cs == ps", "cs.map(x => x.Value) == ps.map(y => y.Value)", AliasAdvice.UnwrapContained, "")]
    [InlineData("Card", "ps == cs", "ps.map(y => y.Value) == cs.map(x => x.Value)", AliasAdvice.UnwrapContained, "")]
    [InlineData("CardCase", "cs == ps", "cs.map(x => x.Value) == ps.map(y => y.Value)", AliasAdvice.NoEquality, "a value of type `Card` and a value of type `Payment`")]
    [InlineData("CardCase", "ps == cs", "ps.map(y => y.Value) == cs.map(x => x.Value)", AliasAdvice.NoEquality, "a value of type `Payment` and a value of type `Card`")]
    public void ACaseAliasBesideItsUnionAlias_GetsUnwrapAdvice_WhereTheRawValuesCompare(
        string @case, string expression, string unwrapped, AliasAdvice advice, string reason)
    {
        List<Diagnostic> Errors(string body) => [.. SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module App
            shape Card {
              N: Integer
            }
            type CardCase: Card
            union Payment({{@case}}, String)
            type C: Card
            type P: Payment
            pure F(c: C, p: P, cs: List<C>, ps: List<P>): Boolean {
              return {{body}};
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))];
        Assert.Equal(AliasHelpPolicyFunctions.Text(advice, reason),
            Assert.Single(Errors(expression), d => d.Code == DiagnosticCodes.DistinctAliasMixing).Help);
        Assert.Equal(advice == AliasAdvice.NoEquality, Errors(unwrapped).Count > 0);
    }

    /// <summary>A list alias of alias elements beside an alias of a union
    /// with a list case. Where the case holds the raw elements, they enter it
    /// only with the inner aliases unwrapped too, so the help names them;
    /// where the case holds the alias elements, unwrapping the top chains is
    /// enough. The comparison the help writes analyzes, in either order.</summary>
    [Theory]
    [InlineData("Integer", "a == b", "a.map(x => x.Value.map(n => n.Value)) == b.map(y => y.Value)", AliasAdvice.UnwrapContainedAndElements)]
    [InlineData("Integer", "b == a", "b.map(y => y.Value) == a.map(x => x.Value.map(n => n.Value))", AliasAdvice.UnwrapContainedAndElements)]
    [InlineData("Number", "a == b", "a.map(x => x.Value) == b.map(y => y.Value)", AliasAdvice.UnwrapContained)]
    [InlineData("Number", "b == a", "b.map(y => y.Value) == a.map(x => x.Value)", AliasAdvice.UnwrapContained)]
    public void AListCaseReachedThroughInnerAliases_GetsAdviceThatUnwrapsThemToo(
        string element, string expression, string unwrapped, AliasAdvice advice)
    {
        List<Diagnostic> Errors(string body) => [.. SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module App
            type Number: Integer
            type C: List<Number>
            union Choice(List<{{element}}>, String)
            type P: Choice
            pure F(a: List<C>, b: List<P>): Boolean {
              return {{body}};
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))];
        Assert.Equal(AliasHelpPolicyFunctions.Text(advice, ""),
            Assert.Single(Errors(expression), d => d.Code == DiagnosticCodes.DistinctAliasMixing).Help);
        Assert.Empty(Errors(unwrapped));
    }

    /// <summary>Two aliases that each name themselves inside a container have
    /// no unwrap that compares them: the help says so, and the analysis
    /// ends.</summary>
    [Fact]
    public void SelfNamingSiblingAliases_GetNoUnwrapAdvice()
    {
        var module = TrulicParser.Parse("""
            module Piles
            type PileA: List<Option<PileA>>
            type PileB: List<Option<PileB>>
            private pure Eq(a: PileA, b: PileB): Boolean { return a == b; }
            """);
        var refusal = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.DistinctAliasMixing);
        Assert.Equal(AliasHelpPolicyFunctions.Text(AliasAdvice.NoEquality,
            "a value of type `List<Option<PileA>>` and a value of type `List<Option<PileB>>`"), refusal.Help);
    }

    /// <summary>The conversion advice is offered only where the raw value,
    /// as stored, lands at the parameter's alias: a map of raw integers does
    /// not enter a map whose values are a union with a `UserId` case, and a
    /// self-naming alias is named once in the reason.</summary>
    [Theory]
    [InlineData("type UserId: Integer\ntype OrderId: Integer\nunion Choice(UserId, String)\ntype OrderMap: Map<String, OrderId>\n"
        + "type ChoiceMap: Map<String, Choice>\nprivate pure Take(m: ChoiceMap): Boolean { return true; }\n"
        + "private pure F(m: OrderMap): Boolean { return Take(m); }",
        "a value of type `Map<String, Integer>` does not convert to `ChoiceMap`")]
    [InlineData("type PileA: List<PileA>\ntype Label: String\nprivate pure Take(l: Label): Boolean { return true; }\n"
        + "private pure F(a: PileA): Boolean { return Take(a); }",
        "a value of type `List<PileA>` does not convert to `Label`")]
    public void AnArgumentWhoseRawValueDoesNotLand_GetsNoConversionAdvice(string declarations, string reason)
    {
        var refusal = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse("module Takes\n" + declarations)]).Diagnostics,
            d => d.Code == DiagnosticCodes.DistinctAliasMixing);
        Assert.Equal(AliasHelpPolicyFunctions.Text(AliasAdvice.PassExpected, reason), refusal.Help);
    }

    [Theory]
    [InlineData("payload")]
    [InlineData("builder-chain")]
    public void ContainedAndChainedAdvice_UsesWordsAndHasACleanRewrite(string route)
    {
        var source = route == "payload" ? "o == Some(18)" : "xs == [a]";
        var rewritten = route == "payload" ? "o != None && o.Value.Value == 18" : "xs == [a.Value.Value]";
        var diagnostic = Assert.Single(Analyze(source).Diagnostics);
        Assert.Matches("^[a-z][a-z ,']*$", diagnostic.Help!);
        Assert.Empty(Analyze(rewritten).Diagnostics);
    }

    private static AnalysisResult Analyze(string expression)
    {
        var module = TrulicParser.Parse($$"""
            module Help
            type Adult: Integer
              check value >= 18 rejects UnderAge("under age")
            type ResultAliasOk: Result<UserId, String>
            type MoreResultOk: ResultAliasOk
            type ResultAliasError: Result<String, UserId>
            type MoreResultError: ResultAliasError
            type UserId: Integer
            type SubUserId: UserId
            pure Equal(o: Option<Adult>, xs: List<Integer>, a: SubUserId): Boolean
            verify "example" { (Some(18), [1], 1) == true }
            { return {{expression}}; }
            """);
        return SemanticAnalyzer.Analyze([module]);
    }
}
