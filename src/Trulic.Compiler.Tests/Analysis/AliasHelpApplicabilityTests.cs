using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class AliasHelpApplicabilityTests
{
    private const string Siblings = "unwrap every alias layer on both operands before comparing the underlying values";
    private const string ContainedSiblings = "unwrap the contained alias chains to their raw bases before comparing the containers";
    private const string Base = "unwrap every alias layer before comparing the underlying values";
    private const string ContainedBase = "unwrap the contained alias values through every alias layer before comparing the containers";
    private const string ContainerBase = "unwrap every layer of the container alias before comparing the containers";
    private const string BuilderUnwrap = "unwrap every alias layer on the source value before building the operand";
    private const string BuilderValidate = "use a value of the expected alias, or validate the source value for that alias";
    private const string BuilderRevalidate = "use a value of the expected alias, or unwrap every source alias layer and revalidate the source value for that alias";
    private const string Argument = "pass a value of the parameter's alias, or unwrap every argument alias layer and revalidate it for that alias";

    private static IEnumerable<string> Scenarios()
    {
        foreach (var carrier in new[] { "scalar", "list", "option", "nested", "map-key", "map-value" })
        foreach (var relation in new[] { "sibling", "base" })
            yield return carrier + "/" + relation;
        yield return "scalar/numeric";
        yield return "result-ok/base";
        yield return "result-error/base";
        yield return "outer/base";
        yield return "outer-nested/base";
        yield return "payload/base";
        yield return "argument/sibling";
        foreach (var builder in new[] { "literal", "some", "repeat" })
        foreach (var relation in new[] { "sibling", "narrow-base", "narrow-alias", "widen", "numeric" })
            yield return builder + "/" + relation;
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

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryAdviceRoute_HasACleanRewrite(string scenario, string route, bool chain, string op, bool reverse)
    {
        var (expression, rewrite, help) = Expressions(scenario, chain, op, reverse);
        var (result, location) = AnalyzeCase(expression, route, chain, op);
        var message = Message(scenario, route == "selective" ? "Base.Ids." : "", chain, op, reverse);
        Assert.Equal([new Diagnostic(scenario.EndsWith("/sibling", StringComparison.Ordinal)
                ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.AliasBaseComparison,
            message, DiagnosticSeverity.Error, location) { Help = help }], result.Diagnostics);
        Assert.Matches("^[a-z][a-z ,']*$", help);
        Assert.Empty(AnalyzeCase(rewrite, route, chain, op).Result.Diagnostics);
    }

    [Fact]
    public void EveryHelpAlternative_IsCoveredByAnAdviceRoute()
    {
        var path = Path.Combine(TestRepo.RepoRoot(), "src/Trulic.Compiler/Analysis/AliasMixingAnalyzer.cs");
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetCompilationUnitRoot();
        Assert.Empty(root.GetDiagnostics());
        var assignments = root.DescendantNodes().OfType<AssignmentExpressionSyntax>()
            .Where(assignment => assignment.Left.GetLastToken().ValueText == "Help").ToArray();
        Assert.Equal(6, assignments.Length);
        Assert.Equal(798, Cases().Count());
        var inventory = assignments.SelectMany(assignment => HelpAlternatives(assignment.Right, root))
            .ToHashSet(StringComparer.Ordinal);
        var observations = Scenarios().Select(scenario =>
        {
            var (expression, _, _) = Expressions(scenario, chain: true, "==", reverse: false);
            return Assert.Single(AnalyzeCase(expression, "selective", chain: true, "==").Result.Diagnostics).Help!;
        }).ToArray();
        Assert.Equal(inventory.Order(StringComparer.Ordinal), observations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var expectedCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [Siblings] = 1, [ContainedSiblings] = 5, [Base] = 2, [ContainedBase] = 9, [ContainerBase] = 1,
            [BuilderUnwrap] = 6, [BuilderValidate] = 3, [BuilderRevalidate] = 6, [Argument] = 1,
        };
        Assert.Equal(expectedCounts.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            observations.GroupBy(help => help, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.All(inventory, help => Assert.Matches("^[a-z][a-z ,']*$", help));
        Assert.All(inventory, help => Assert.DoesNotMatch(@"\b(let|return|true|false|match|if|else)\b", help));
    }

    private static IEnumerable<string> HelpAlternatives(ExpressionSyntax expression, CompilationUnitSyntax root) => expression switch
    {
        LiteralExpressionSyntax literal when literal.RawKind == (int)SyntaxKind.StringLiteralExpression => [literal.Token.ValueText],
        ConditionalExpressionSyntax conditional => HelpAlternatives(conditional.WhenTrue, root)
            .Concat(HelpAlternatives(conditional.WhenFalse, root)),
        InvocationExpressionSyntax { Expression: IdentifierNameSyntax name } => HelpAlternatives(
            Assert.Single(root.DescendantNodes().OfType<MethodDeclarationSyntax>(), method => method.Identifier.ValueText == name.Identifier.ValueText)
                .ExpressionBody?.Expression ?? throw new InvalidOperationException("Help helper must have an expression body"), root),
        _ => throw new InvalidOperationException("Uninventoried help expression: " + expression),
    };

    private static (string Expression, string Rewrite, string Help) Expressions(string scenario, bool chain, string op, bool reverse)
    {
        var parts = scenario.Split('/');
        var carrier = parts[0];
        var relation = parts[1];
        var suffix = chain ? ".Value.Value" : ".Value";
        string Compare(string left, string right) => reverse ? $"{right} {op} {left}" : $"{left} {op} {right}";
        if (carrier.StartsWith("result-", StringComparison.Ordinal))
        {
            var field = carrier == "result-ok" ? "ResultOk" : "ResultError";
            return (Compare("d." + field, "d.Raw" + field), Compare($"d.{field}.map(item => item{suffix})", "d.Raw" + field), ContainedBase);
        }
        if (carrier == "argument") return ("Takes(d.B)", "Takes(d.One)", Argument);
        if (carrier == "payload")
        {
            var raw = Compare("d.Adult.Value" + suffix, "18");
            var rewritten = op == "==" ? $"d.Adult != None && {raw}" : $"d.Adult == None || {raw}";
            return (Compare("d.Adult", "Some(18)"), rewritten, ContainedBase);
        }
        if (carrier is "literal" or "some" or "repeat")
        {
            string Build(string value) => carrier switch { "literal" => $"[{value}]", "some" => $"Some({value})", _ => $"List.Repeat({value}, 1)" };
            var target = carrier == "some" ? relation switch { "narrow-alias" => "d.NarrowMaybe", "widen" => "d.RawMaybe", "numeric" => "d.DecimalMaybe", _ => "d.Maybe" }
                : relation switch { "narrow-alias" => "d.NarrowIds", "widen" => "d.Raw", "numeric" => "d.Decimals", _ => "d.Ids" };
            var source = relation switch { "sibling" => "d.B", "narrow-base" => "d.N", _ => "d.A" };
            var fixedSource = relation switch { "narrow-alias" => "d.Narrow", "widen" or "numeric" => "d.A" + suffix, _ => "d.A" };
            var help = relation switch { "narrow-base" => BuilderValidate, "widen" or "numeric" => BuilderUnwrap, _ => BuilderRevalidate };
            return (Compare(target, Build(source)), Compare(target, Build(fixedSource)), help);
        }
        if (carrier is "outer" or "outer-nested")
            return carrier == "outer"
                ? (Compare("d.Users", "d.UserBase"), Compare("d.Users" + suffix, "d.UserBase"), ContainerBase)
                : (Compare("d.ManyUsers", "d.ManyBase"), Compare($"d.ManyUsers.map(item => item{suffix})", "d.ManyBase"), ContainedBase);
        if (carrier == "scalar")
        {
            var other = relation switch { "sibling" => "d.B", "numeric" => "d.D", _ => "d.N" };
            return (Compare("d.A", other), Compare("d.A" + suffix, relation == "sibling" ? other + suffix : other), relation == "sibling" ? Siblings : Base);
        }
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
        return (Compare(left, right), rewrite, relation == "sibling" ? ContainedSiblings : ContainedBase);
    }

    private static string Message(string scenario, string prefix, bool chain, string op, bool reverse)
    {
        var parts = scenario.Split('/');
        var carrier = parts[0];
        var relation = parts[1];
        var alias = prefix + (chain ? "SubUserId" : "UserId");
        var sibling = prefix + (chain ? "SubOrderId" : "OrderId");
        if (carrier == "argument") return $"argument 1 of `Takes` has type `{sibling}`, but parameter `user` is declared `{prefix}UserId` — distinct constrained aliases never coerce to each other";
        if (carrier is "literal" or "some" or "repeat")
        {
            var source = relation switch { "sibling" => sibling, "narrow-base" => "Integer", _ => alias };
            var target = relation switch { "narrow-alias" => prefix + "Narrow", "widen" => "Integer", "numeric" => "Decimal", _ => alias };
            var spelled = carrier switch { "literal" => "list literal", "some" => "`Some(…)`", _ => "`List.Repeat(…)`" };
            var because = $"because the {spelled} takes the type of the other operand";
            return relation switch
            {
                "sibling" => $"operator `{op}` converts `{source}` to `{target}` inside its operands, {because} — distinct constrained aliases never coerce to each other",
                "widen" or "numeric" => $"operator `{op}` converts `{source}` to {(relation == "widen" ? "its base type" : "raw numeric type")} `{target}` inside its operands, {because} — the `{target}` values have not passed `{source}`'s validation, so the comparison crosses the alias's nominal boundary",
                _ => $"operator `{op}` converts `{source}` to `{target}` inside its operands, {because} — the `{source}` value has not passed `{target}`'s validation, so the conversion can fail at run time",
            };
        }
        var inside = carrier != "scalar" && carrier != "outer";
        var where = inside ? " inside its operands" : "";
        if (relation == "sibling")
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
        (string Name, string Type, string Value)[] fields =
        [
            ("ResultOk", "List<" + (chain ? "MoreResultOk" : "ResultAliasOk") + ">", "[]"), ("RawResultOk", "List<Result<UserId, String>>", "[]"),
            ("ResultError", "List<" + (chain ? "MoreResultError" : "ResultAliasError") + ">", "[]"), ("RawResultError", "List<Result<String, UserId>>", "[]"),
            ("A", alias, "1"), ("B", sibling, "1"), ("N", "Integer", "1"), ("D", "Decimal", "1"), ("One", "UserId", "1"), ("Narrow", "Narrow", "1"),
            ("Ids", $"List<{alias}>", "[1]"), ("OtherIds", $"List<{sibling}>", "[1]"), ("Raw", "List<Integer>", "[1]"), ("Decimals", "List<Decimal>", "[1]"), ("NarrowIds", "List<Narrow>", "[1]"),
            ("Maybe", $"Option<{alias}>", "Some(1)"), ("OtherMaybe", $"Option<{sibling}>", "Some(1)"), ("RawMaybe", "Option<Integer>", "Some(1)"), ("DecimalMaybe", "Option<Decimal>", "Some(1)"), ("NarrowMaybe", "Option<Narrow>", "Some(1)"),
            ("Nested", $"List<List<{alias}>>", "[[1]]"), ("OtherNested", $"List<List<{sibling}>>", "[[1]]"), ("RawNested", "List<List<Integer>>", "[[1]]"),
            ("Keys", $"Map<{alias}, String>", "Map { 1: \"k\" }"), ("OtherKeys", $"Map<{sibling}, String>", "Map { 1: \"k\" }"), ("RawKeys", "Map<Integer, String>", "Map { 1: \"k\" }"),
            ("Values", $"Map<String, {alias}>", "Map { \"k\": 1 }"), ("OtherValues", $"Map<String, {sibling}>", "Map { \"k\": 1 }"), ("RawValues", "Map<String, Integer>", "Map { \"k\": 1 }"),
            ("Users", outer, "[1]"), ("UserBase", "List<UserId>", "[1]"), ("ManyUsers", $"List<{outer}>", "[[1]]"), ("ManyBase", "List<List<UserId>>", "[[1]]"),
            ("Adult", chain ? "Option<AdultLayer>" : "Option<Adult>", "Some(18)"),
        ];
        var function = $$"""
            pure Equal(d: Data): Boolean
            verify "example" { (Data { {{string.Join(", ", fields.Select(field => field.Name + ": " + field.Value))}} }) == {{(op == "==" ? "true" : "false")}} }
            { return {{expression}}; }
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
            type Narrow: {{alias}}
            type Users: List<UserId>
            type AllUsers: Users
            type Adult: Integer
              check value >= 18 rejects UnderAge("under age")
            type AdultLayer: Adult
            shape Data {
                {{string.Join("\n", fields.Select(field => field.Name + ": " + field.Type))}}
            }
            pure Takes(user: UserId): Boolean
            verify "takes" { (1) == true }
            { return true; }
            {{(route == "local" ? function : "")}}
            """);
        var consumer = route == "local" ? core : TrulicParser.Parse("module Consumer\nimport Base.Ids " + (route == "selective" ? "{ Data, Takes }" : "") + "\n" + function);
        var node = Assert.IsType<ReturnStatement>(Assert.Single(consumer.Declarations.OfType<FunctionDecl>().Single(declaration => declaration.Name == "Equal").Body!.Statements)).Value;
        var location = node is CallExpr call ? call.Arguments[0].Location : node.Location;
        return (SemanticAnalyzer.Analyze(route == "local" ? [core] : new[] { core, consumer }), location);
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
