using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A verify row's expectation is lifted into the alias its function returns,
/// and the lift VALIDATES: the alias carries a checking conversion from its
/// base. An expectation the alias check refuses therefore throws where a plain
/// mismatch compares.
/// <para>
/// A claim the function cannot satisfy is one the VALUES decide, not one the
/// row failed to run, so an <c>==</c> row reports <c>Failed</c> with the raw
/// expected and actual — the rendering a plain mismatch uses. TWO positions
/// take that rule, and each words the mismatch the way its own position does:
/// a row's own expectation, and a field inside an <c>is { … }</c> pattern.
/// </para>
/// <para>
/// A PAYLOAD field — an <c>emits</c> event's or a <c>rejects</c> member's —
/// does not. Its expectation local is declared at the field's declared type, so
/// a refusal leaves no expectation to compare and the row DECLINES naming the
/// field. A construct on either side of the row comparison instead stays a
/// value expression, so its guarded field conversion falls back to the raw
/// construct value.
/// </para>
/// <para>
/// A refusal is not a verdict of its own. The row compares the RAW value the
/// author wrote, which is what the comparison did before the lift existed, so
/// the OPERATOR keeps deciding: <c>==</c> reports the mismatch, <c>!=</c> and
/// an ordering answer over the values. Every cell below reads the verdict its
/// merge-base counterpart reads.
/// </para>
/// <para>
/// The scope is a STATEMENT, not a set of exception types. Only the assignment
/// the manifest guards is caught, and a non-operational failure in that assignment says
/// one thing: the row wrote a value the alias does not admit. A refusal and an
/// index inside a <c>check</c> both fall back the same way. A row that throws
/// ANYWHERE ELSE reports
/// <c>Unverified</c>: its own call raises the same exception one statement
/// earlier and the row keeps that verdict, which is the line between a claim
/// the values decide and a row that could not run.
/// </para>
/// <para>
/// The guard reaches every conversion the MANIFEST writes for the expectation.
/// A longer alias chain and a construct expectation's alias-typed field both
/// report <c>Failed</c> with raw values. The cells below pin those two routes.
/// </para>
/// <para>
/// The differential is the point of the file: a true claim, a false claim the
/// alias ACCEPTS and a false claim the alias REFUSES, in each position that
/// moved.
/// <c>BytesValueSemanticsE2ETests.AVerifyRowWhoseVectorIsNotADigest_ReportsFailedWithTheRawVector</c>
/// is the same cell over a <c>Bytes</c> digest alias.
/// </para>
/// </summary>
public class AliasExpectationRefusalE2ETests
{
    [Theory]
    [InlineData("bou")]
    [InlineData("buo")]
    [InlineData("obu")]
    [InlineData("oub")]
    [InlineData("ubo")]
    [InlineData("uob")]
    public void GenericEvidence_KeepsBaseAndSameChainLandingsInEveryOrder(string order)
    {
        var values = order.Select(item => item switch { 'b' => "1", 'o' => "Wide()", _ => "Narrow()" }).ToArray();
        var source = "module GenericLanding\ntype Id: Integer check value > 0 rejects Bad(\"positive\")\n"
            + "type UserId: Id check value < 100 rejects Bad(\"small\")\nshape Triple<T> { A: T, B: T, C: T }\n"
            + "private pure Wide(): Id { return 1; }\nprivate pure Narrow(): UserId { return 1; }\n"
            + $"pure Same(): Integer verify \"landing\" {{ () == 1 }} "
            + $"{{ let x = Triple {{ A: {values[0]}, B: {values[1]}, C: {values[2]} }}; return 1; }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("landing", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    public static IEnumerable<object[]> ConstructorLandingCases()
    {
        foreach (var shape in new[] { "{0}", "List<{0}>", "Option<{0}>", "Map<{0}, String>",
                     "Map<String, {0}>", "List<Option<{0}>>", "Option<Map<String, List<{0}>>>" })
        foreach (var source in new[] { "raw", "Integer", "Id", "UserId", "SubId" })
            yield return [shape, source];
    }

    [Theory]
    [MemberData(nameof(ConstructorLandingCases))]
    public void AliasConstructors_KeepValidatingRawBaseAndChainLandings(string shape, string sourceType)
    {
        string Type(string element) => string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, element);
        var literal = shape switch
        {
            "{0}" => "1",
            "Option<{0}>" => "Some(1)",
            "Map<{0}, String>" => "Map { 1: \"one\" }",
            "Map<String, {0}>" => "Map { \"one\": 1 }",
            "List<Option<{0}>>" => "[Some(1)]",
            "Option<Map<String, List<{0}>>>" => "Some(Map { \"one\": [1] })",
            _ => "[1]",
        };
        var constructor = shape == "{0}" ? "UserId" : "Landing";
        var source = "module ConstructorLanding\ntype Id: Integer check value > 0 rejects Bad(\"positive\")\n"
            + "type UserId: Id check value < 100 rejects Bad(\"small\")\ntype SubId: UserId check value < 10 rejects Bad(\"smaller\")\n"
            + (shape == "{0}" ? "" : $"type Landing: {Type("UserId")}\n")
            + $"private pure Base(): {Type(sourceType == "raw" ? "Integer" : sourceType)} {{ return {literal}; }}\n"
            + $"pure Same(): {constructor} verify \"landing\" {{ () == {literal} }} "
            + $"{{ return {constructor}({(sourceType == "raw" ? literal : "Base()")}); }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("landing", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    [Theory]
    [InlineData("20")]
    [InlineData("Base()")]
    [InlineData("Wide()")]
    public void AnAuthoredAliasConstructor_StillRunsItsNarrowingCheck(string argument)
    {
        var source = "module ConstructorCheck\ntype Id: Integer check value > 0 rejects Bad(\"positive\")\n"
            + "type UserId: Id check value < 10 rejects Bad(\"small\")\n"
            + "private pure Base(): Integer { return 20; }\nprivate pure Wide(): Id { return 20; }\n"
            + $"pure Same(): UserId verify \"check\" {{ () == UserId({argument}) }} {{ return 1; }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("check", VerifyOutcome.Unverified) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    /// <summary>
    /// `[[1]]` infers its element from its own items, so it is no target for an appended
    /// callback's results (§3.3.1): the sibling branch is TRULIC2093 at its second result.
    /// </summary>
    [Fact]
    public void AReceiverItsItemsInfer_IsNoTargetForSiblingCallbackResults()
    {
        const string source = """
            module Probe
            type UserId: Integer
            type OrderId: Integer
            private pure Order(): OrderId { return 1; }
            private pure User(): UserId { return 1; }
            pure Same(): List<List<UserId>>
            verify "mixed" { () == [[1]].add([1].map(i => if (i > 0) { Order() } else { User() })) }
            { return [[1], [1]]; }
            """;
        var at = source.LastIndexOf("User() })", StringComparison.Ordinal);
        Assert.Equal([new Compiler.Diagnostics.Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            "sibling aliases `OrderId` and `UserId` have no common type; widen each source with a base-annotated `let` before joining them",
            Compiler.Diagnostics.DiagnosticSeverity.Error,
            new(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    /// <summary>A receiver whose type is declared is a target: each callback result widens to its
    /// base element and the appended list runs.</summary>
    [Fact]
    public void ADeclaredBaseReceiver_WidensSiblingCallbackResultsAndRuns()
    {
        const string source = """
            module Probe
            type UserId: Integer
            type OrderId: Integer
            private pure Order(): OrderId { return 1; }
            private pure User(): UserId { return 2; }
            pure Same(): List<List<Integer>>
            verify "declared" { () == [[1], [1]] }
            { let base: List<List<Integer>> = [[1]]; return base.add([1].map(i => if (i > 0) { Order() } else { User() })); }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("declared", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    /// <summary>A function's return is declared in either call spelling: behind <c>dl.Ident()</c>
    /// each leaf of the added pair lands at the declared element, read or unread, and the program
    /// builds and runs (the UFCS rewrite spells the call <c>Ident(dl)</c>).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFunctionsReturnCalledOnItsArgument_IsADeclaredReceiverAndRuns(bool read)
    {
        var (returns, expected, body) = read
            ? ("List<Pair<Integer>>", "[Pair { A: 1, B: 1 }, Pair { A: 2, B: 1 }]", "return x;")
            : ("Integer", "1", "return 1;");
        var source = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\nshape Pair<T> { A: T, B: T }\n"
            + "private pure Ident(xs: List<Pair<Integer>>): List<Pair<Integer>> { return xs; }\n"
            + "private pure Order(): OrderId { return 1; }\nprivate pure User(): UserId { return 2; }\n"
            + $"pure Same(dl: List<Pair<Integer>>): {returns}\nverify \"declared\" {{ ([Pair {{ A: 1, B: 1 }}]) == {expected} }}\n"
            + $"{{ let x = dl.Ident().add(Pair {{ A: User(), B: Order() }}); {body} }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("declared", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    /// <summary>A function's first parameter is a written slot in either spelling: `x.F()` types
    /// its receiver there as `F(x)` types its argument, so a sibling join or an `add` item at the
    /// receiver lands, builds and runs (§3.3.1).</summary>
    [Theory]
    [InlineData("(if (c) { u } else { o }).Int1()", "Integer", "(true, 3, 4) == 3", "(false, 3, 4) == 4")]
    [InlineData("Int1(if (c) { u } else { o })", "Integer", "(true, 3, 4) == 3", "(false, 3, 4) == 4")]
    [InlineData("[u, o].Ints()", "List<Integer>", "(true, 3, 4) == [3, 4]", "(false, 3, 4) == [3, 4]")]
    [InlineData("Ints([u, o])", "List<Integer>", "(true, 3, 4) == [3, 4]", "(false, 3, 4) == [3, 4]")]
    [InlineData("[Pair { A: 1, B: 1 }].add(Pair { A: u, B: o }).Ident()", "List<Pair<Integer>>",
        "(true, 3, 4) == [Pair { A: 1, B: 1 }, Pair { A: 3, B: 4 }]", "(false, 3, 4) == [Pair { A: 1, B: 1 }, Pair { A: 3, B: 4 }]")]
    [InlineData("Ident([Pair { A: 1, B: 1 }].add(Pair { A: u, B: o }))", "List<Pair<Integer>>",
        "(true, 3, 4) == [Pair { A: 1, B: 1 }, Pair { A: 3, B: 4 }]", "(false, 3, 4) == [Pair { A: 1, B: 1 }, Pair { A: 3, B: 4 }]")]
    public void AReceiverAtAFunctionsFirstParameter_LandsAndRunsInEitherSpelling(string value, string returns, string first, string second)
    {
        var source = "module Probe\ntype UserId: Integer\ntype OrderId: Integer\nshape Pair<T> { A: T, B: T }\n"
            + "private pure Ident(xs: List<Pair<Integer>>): List<Pair<Integer>> { return xs; }\n"
            + "private pure Ints(xs: List<Integer>): List<Integer> { return xs; }\n"
            + "private pure Int1(x: Integer): Integer { return x; }\n"
            + $"pure Same(c: Boolean, u: UserId, o: OrderId): {returns}\nverify \"slot\" {{\n {first}\n {second}\n}}\n"
            + $"{{ let x = {value}; return x; }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("slot", VerifyOutcome.Pass), ("slot", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    /// <summary>`[[Valid()]]` infers its element from its own items, and the outer union target
    /// does not retype it, so the appended callback's branch is a context-free join.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOuterUnionTarget_DoesNotTypeAnAppendReceiverItsItemsInfer(bool reverse)
    {
        var receiver = reverse ? "Other" : "Valid";
        var value = reverse ? "Valid" : "Other";
        var first = reverse ? "UserId" : "OtherId";
        var second = reverse ? "OtherId" : "UserId";
        var source = "module ReceiverSlot\ntype UserId: Integer\ntype OtherId: Integer\nunion Choice(UserId, OtherId)\n"
            + "private pure Valid(): List<UserId> { return [1]; }\nprivate pure Other(): List<OtherId> { return [2]; }\n"
            + "pure Same(): List<List<List<Choice>>> verify \"slot\" { () == [] }\n"
            + $"{{ return [[{receiver}()]].add([1].map(i => if (i > 0) {{ {value}() }} else {{ {receiver}() }})); }}";
        var at = source.LastIndexOf(receiver + "()", StringComparison.Ordinal);
        Assert.Equal([new Compiler.Diagnostics.Diagnostic(DiagnosticCodes.DistinctAliasMixing,
            $"sibling aliases `{first}` and `{second}` have no common type; widen each source with a base-annotated `let` before joining them",
            Compiler.Diagnostics.DiagnosticSeverity.Error,
            new(source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at)))],
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    // Omitted route: a stored `List<UserId>` element of a `List<List<Id>>` literal. It fails the
    // same way on main and here (scalar aliases stop in the host with CS1503, shape aliases are
    // TRULIC2147), so it is a pre-existing gap of stored-list landings, not a sibling join.
    public static IEnumerable<object[]> ContextualUnionJoinCells() =>
        from route in new[] { "let-if", "let-match", "list", "annotated-add-map", "map", "map-explicit", "argument-if", "argument-match", "some" }
        from reverse in new[] { false, true }
        from shapeAliases in new[] { false, true }
        from includeBaseCase in new[] { false, true }
        from aliasChain in new[] { false, true }
        select new object[] { route, reverse, shapeAliases, includeBaseCase, aliasChain };

    [Theory]
    [MemberData(nameof(ContextualUnionJoinCells))]
    public void AContextualUnionJoin_KeepsBothAliasCases(string route, bool reverse, bool shapeAliases, bool includeBaseCase, bool aliasChain)
    {
        var first = reverse ? "o" : "u";
        var second = reverse ? "u" : "o";
        var branch = $"if (c) {{ {first} }} else {{ {second} }}";
        var match = $"match c {{ true => {first}\n false => {second} }}";
        var body = route switch
        {
            "let-if" => $"let x: Id = {branch}; return Take(x);",
            "let-match" => $"let x: Id = {match}; return Take(x);",
            "list" => $"let xs: List<Id> = [{first}, {second}]; return match xs.get(if (c) {{ 0 }} else {{ 1 }}) {{ Some(x) => Take(x)\n None => 0 }};",
            "annotated-add-map" => $"let xs: List<List<Id>> = [[{first}]]; let ys = xs.add([1].map(i => {branch})); return match ys.get(1) {{ Some(zs) => match zs.get(0) {{ Some(x) => Take(x)\n None => 0 }}\n None => 0 }};",
            "map" => $"let m: Map<String, Id> = Map {{ \"a\": {first}, \"b\": {second} }}; return match m.get(if (c) {{ \"a\" }} else {{ \"b\" }}) {{ Some(x) => Take(x)\n None => 0 }};",
            "map-explicit" => $"let m = Map<String, Id> {{ \"a\": {first}, \"b\": {second} }}; return match m.get(if (c) {{ \"a\" }} else {{ \"b\" }}) {{ Some(x) => Take(x)\n None => 0 }};",
            "argument-if" => $"return Take({branch});",
            "argument-match" => $"return Take({match});",
            "some" => $"let x: Option<Id> = Some({branch}); return Take(x.Value);",
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        var underlying = shapeAliases ? "B" : "Integer";
        var aliases = (shapeAliases ? "shape B { Total: Integer }\n" : "")
            + (aliasChain ? $"type Root: {underlying}\ntype UserId: Root\n" : $"type UserId: {underlying}\n")
            + $"type OrderId: {underlying}\n";
        var user = shapeAliases ? "B { Total: 1 }" : "1";
        var order = shapeAliases ? "B { Total: 2 }" : "2";
        var baseType = shapeAliases ? "B" : "Integer";
        var cases = "union Id(UserId, OrderId" + (includeBaseCase ? ", " + baseType : "") + ")\n";
        var baseArm = includeBaseCase ? "\n " + baseType + " raw => 3" : "";
        var source = "module ContextualJoin\n" + aliases + cases
            + "private pure Take(x: Id): Integer { return match x { UserId a => 1\n OrderId b => 2" + baseArm + " }; }\n"
            + "pure F(c: Boolean, u: UserId, o: OrderId): Integer\n"
            + $"verify \"each\" {{ (true, {user}, {order}) == {(reverse ? 2 : 1)}\n(false, {user}, {order}) == {(reverse ? 1 : 2)} }}\n"
            + $"{{ {body} }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { VerifyOutcome.Pass, VerifyOutcome.Pass },
            CompileManifest(source).Select(entry => Run(entry).Outcome));
    }

    /// <summary>
    /// The union lists both aliases AND their shared shape. A callback result that lands in it
    /// keeps its alias case; before, the alias was unwrapped first and every result took the
    /// <c>B</c> case. <c>Take</c> numbers each case, so a row's value names the case it reached,
    /// and the raw-<c>B</c> control shows that the same route still reaches the base case.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AnAnnotatedAppendReceiver_LandsEachCallbackAliasAtItsOwnCase(bool reverse, bool aliasChain)
    {
        var branch = reverse ? "if (c) { o } else { u }" : "if (c) { u } else { o }";
        var source = "module CaseTag\nshape B { Total: Integer }\n"
            + (aliasChain ? "type Root: B\ntype UserId: Root\n" : "type UserId: B\n")
            + "type OrderId: B\nunion Id(UserId, OrderId, B)\n"
            + "private pure Take(x: Id): Integer { return match x { UserId a => 1\n OrderId b => 2\n B raw => 3 }; }\n"
            + "private pure Second(ys: List<List<Id>>): Integer { return match ys.get(1) { Some(zs) => match zs.get(0) { Some(x) => Take(x)\n None => 0 }\n None => 0 }; }\n"
            + "pure F(c: Boolean, u: UserId, o: OrderId): Integer\n"
            + $"verify \"alias case\" {{ (true, B {{ Total: 1 }}, B {{ Total: 2 }}) == {(reverse ? 2 : 1)}\n(false, B {{ Total: 1 }}, B {{ Total: 2 }}) == {(reverse ? 1 : 2)} }}\n"
            + $"{{ let xs: List<List<Id>> = [[u]]; let ys = xs.add([1].map(i => {branch})); return Second(ys); }}\n"
            + "pure Raw(b: B): Integer\nverify \"base case\" { (B { Total: 3 }) == 3 }\n"
            + "{ let xs: List<List<Id>> = [[b]]; let ys = xs.add([1].map(i => b)); return Second(ys); }";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("alias case", VerifyOutcome.Pass), ("alias case", VerifyOutcome.Pass), ("base case", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    /// <summary>
    /// A generic construction's field declared at a fixed type is a slot written at the merge,
    /// also when the construction takes its instance from a reader (<c>V: []</c> decides
    /// nothing). Each branch result lands in its own case of <c>Id</c>; <c>K</c> numbers them.
    /// </summary>
    [Theory]
    [InlineData("shape")]
    [InlineData("positional-variant")]
    public void AFixedFieldOfAReaderTypedConstruction_KeepsEachCase(string form)
    {
        var (declaration, value, slot, read) = form switch
        {
            "shape" => ("shape Tagged<T> { V: T, Tag: Id }\n", "Tagged { V: [], Tag: if (c) { u } else { o } }",
                "Tagged<List<Integer>>", "return K(n.Tag);"),
            _ => ("union R<T> {\n Val(V: T)\n Code(Tag: Id)\n}\n", "R.Code(if (c) { u } else { o })",
                "R<Integer>", "return match n { Code(g) => K(g)\n Val(v) => 0 };"),
        };
        var source = "module FixedField\ntype UserId: Integer\ntype OrderId: Integer\nunion Id(UserId, OrderId)\n" + declaration
            + "private pure K(x: Id): Integer { return match x { UserId a => 1\n OrderId b => 2 }; }\n"
            + "pure F(c: Boolean, u: UserId, o: OrderId): Integer\nverify \"cases\" { (true, 1, 2) == 1\n(false, 1, 2) == 2 }\n"
            + $"{{ let t = {value}; let n: {slot} = t; {read} }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { VerifyOutcome.Pass, VerifyOutcome.Pass }, CompileManifest(source).Select(entry => Run(entry).Outcome));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMapExpectation_LandsEachAliasAtItsOwnUnionCase(bool reverse)
    {
        var first = reverse ? "OrderId(1)" : "UserId(1)";
        var second = reverse ? "UserId(1)" : "OrderId(1)";
        var map = $"Map {{ \"a\": {first}, \"b\": {second} }}";
        var source = "module UnionMap\ntype UserId: Integer\ntype OrderId: Integer\nunion Id(UserId, OrderId)\n"
            + $"pure F(): Map<String, Id> verify \"cases\" {{ () == {map} }} {{ return {map}; }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal([VerifyOutcome.Pass], CompileManifest(source).Select(entry => Run(entry).Outcome));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DifferentNumericAliasBases_KeepTheirDecimalLanding(bool reverse)
    {
        var branch = reverse ? "if (c) { m } else { n }" : "if (c) { n } else { m }";
        var source = "module NumericBases\ntype Count: Integer\ntype Money: Decimal\n"
            + "pure F(c: Boolean, n: Count, m: Money): Decimal\n"
            + $"verify \"each\" {{ (true, 2, 3.0) == {(reverse ? "3.0" : "2.0")}\n(false, 2, 3.0) == {(reverse ? "2.0" : "3.0")} }}\n"
            + $"{{ return {branch}; }}";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { VerifyOutcome.Pass, VerifyOutcome.Pass }, CompileManifest(source).Select(entry => Run(entry).Outcome));
    }

    [Fact]
    public void ABaseJoin_WidensAndRunsTheLaterAliasCheck()
    {
        const string source = "module BaseJoin\ntype UserId: Integer check value > 0 rejects Bad(\"positive\")\ntype OrderId: Integer\n"
            + "pure F(c: Boolean, o: OrderId): UserId\nverify \"valid\" { (true, 2) == 2\n(false, 0) == 2 }\n"
            + "verify \"checked\" { (true, 0) == 0 }\n{ return UserId(if (c) { o } else { 2 }); }";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("valid", VerifyOutcome.Pass), ("valid", VerifyOutcome.Pass), ("checked", VerifyOutcome.Unverified) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    [Fact]
    public void AnExplicitlyUnwrappedSibling_CanEnterAnAliasConstructor()
    {
        const string source = "module ExplicitConstructor\ntype UserId: Integer\ntype OrderId: Integer\n"
            + "pure Same(o: OrderId): UserId verify \"explicit\" { (1) == 1 } { return UserId(o.Value); }";
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("explicit", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    public static IEnumerable<object[]> FlowLandingCases()
    {
        foreach (var route in Trulic.Compiler.Tests.Testing.AliasResultFlowCases.Routes)
        foreach (var sourceType in new[] { "Integer", "Id", "UserId", "SubId" })
        foreach (var op in new[] { "==", "!=" })
        {
            // A block cannot be written at a row equality; the semantic grid covers its AST route.
            if (route == "block") continue;
            yield return [route, sourceType, op];
        }
    }

    [Theory]
    [MemberData(nameof(FlowLandingCases))]
    public void ResultFlowRoutes_LandValidValues(string route, string sourceType, string op)
    {
        var (target, expected, literal) = Trulic.Compiler.Tests.Testing.AliasResultFlowCases.Wrap(
            route, "List<UserId>", "Other()", "Valid()", "Flag()", "[1]");
        var source = $$"""
            module FlowLanding
            type Id: Integer check value > 0 rejects Bad("positive")
            type UserId: Id check value < 100 rejects Bad("small")
            type SubId: UserId check value < 10 rejects Bad("smaller")
            enum Pick { A, B, C }
            private pure Flag(): Boolean { return true; }
            private pure Base(): List<{{sourceType}}> { return [1]; }
            private pure Other(): List<{{sourceType}}> { return [1]; }
            private pure Valid(): List<{{sourceType}}> { return [1]; }
            pure Same(): {{target}}
            verify "landing" { () {{op}} {{expected}} }
            { return {{(op == "==" ? literal : literal.Replace("1", "2", StringComparison.Ordinal))}}; }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(new[] { ("landing", VerifyOutcome.Pass) },
            CompileManifest(source).Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    public static IEnumerable<object[]> ConditionalExpectationCases()
    {
        foreach (var flag in new[] { false, true })
        foreach (var op in new[] { "==", "!=" })
        foreach (var pick in new[] { "A", "B", "C" })
            yield return [flag, op, pick];
    }

    [Theory]
    [MemberData(nameof(ConditionalExpectationCases))]
    public void ConditionalExpectations_LandRawBaseAndChainValues(bool flag, string op, string pick)
    {
        var source = $$"""
            module BranchLanding
            type Id: Integer check value > 0 rejects Bad("positive")
            type UserId: Id check value < 100 rejects Bad("small")
            type SubId: UserId check value < 10 rejects Bad("smaller")
            enum Pick { A, B, C }
            private pure Flag(): Boolean { return {{(flag ? "true" : "false")}}; }
            private pure Chosen(): Pick { return Pick.{{pick}}; }
            private pure Base(): List<Integer> { return [1]; }
            private pure Wide(): List<Id> { return [1]; }
            private pure Narrow(): List<SubId> { return [1]; }
            pure Same(): List<UserId>
            verify "base" { () {{op}} if (Flag()) { Base() } else { Wide() } }
            verify "narrow" { () {{op}} if (Flag()) { Narrow() } else { [1] } }
            verify "nested" { () {{op}} if (Flag()) { if (Flag()) { Wide() } else { Narrow() } } else { [1] } }
            verify "match" { () {{op}} match Chosen() { A => Base(), B => Wide(), C => Narrow() } }
            { return [{{(op == "==" ? "1" : "2")}}]; }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        var entries = CompileManifest(source);
        Assert.Equal(new[] { ("base", VerifyOutcome.Pass), ("narrow", VerifyOutcome.Pass),
            ("nested", VerifyOutcome.Pass), ("match", VerifyOutcome.Pass) },
            entries.Select(entry => (entry.Block, Run(entry).Outcome)));
    }

    [Theory]
    [InlineData("List<UserId>", "List<Integer>", "[1]")]
    [InlineData("Option<UserId>", "Option<Integer>", "Some(1)")]
    [InlineData("Map<UserId, String>", "Map<Integer, String>", "Map { 1: \"one\" }")]
    [InlineData("Map<String, UserId>", "Map<String, Integer>", "Map { \"one\": 1 }")]
    [InlineData("List<Option<UserId>>", "List<Option<Integer>>", "[Some(1)]")]
    [InlineData("List<Result<UserId, String>>", "List<Result<UserId, String>>", "[]")]
    [InlineData("List<Result<String, UserId>>", "List<Result<String, UserId>>", "[]")]
    public void ConcreteContainerExpectations_LandRawAndBaseValues(string result, string baseType, string literal)
    {
        var entries = CompileManifest($$"""
            module Landing
            type UserId: Integer
            type Answer: {{result}}
            private pure Base(): {{baseType}} { return {{literal}}; }
            pure Same(): Answer
            verify "raw" { () == {{literal}} }
            verify "base" { () == Base() }
            { return {{literal}}; }
            """);
        Assert.Equal(2, entries.Count);
        Assert.Equal(new[] { VerifyOutcome.Pass, VerifyOutcome.Pass }, entries.Select(entry => Run(entry).Outcome));
    }

    private const string AliasRows = """
        module Probe.AliasRows

        type Positive: Integer
          check value > 0 rejects InvalidPositive("must be positive")

        type Name: String
          check value.Length > 0 rejects InvalidName("must not be empty")

        shape Ticket {
          Price: Positive
        }

        union OrderEvent {
          Submitted(Total: Positive)
        }

        pure Raw(): Integer
          verify "raw value" { () == 1 }
        {
          return 1;
        }

        pure One(): Positive
          verify "a true claim" {
            () == 1
          }
          verify "a false claim the alias accepts" {
            () == 2
          }
          verify "a computed expectation lands in the alias" {
            () == Raw()
          }
          verify "an inequality the alias refuses" {
            () != -1
          }
          verify "an ordering the alias refuses" {
            () > -1
          }
          verify "a greater-or-equal the alias refuses" {
            () >= -1
          }
          verify "a less-than the alias refuses" {
            () < -1
          }
          verify "a less-or-equal the alias refuses" {
            () <= -1
          }
        {
          return 1;
        }

        pure Label(): Name
          verify "a false claim the alias refuses" {
            () == ""
          }
        {
          return "x";
        }

        pure Cheapest(): Ticket
          verify "a field the alias refuses" {
            () is { Price: 0 }
          }
          verify "a construct expectation the alias refuses" {
            () == Ticket { Price: 0 }
          }
        {
          return Ticket { Price: 1 };
        }

        pure Submit(total: Positive): Positive
          verify "an emitted field the alias accepts" {
            (1) == 1 emits [ OrderEvent.Submitted { Total: 1 } ]
          }
          verify "an emitted field the alias refuses" {
            (1) == 1 emits [ OrderEvent.Submitted { Total: 0 } ]
          }
        {
          emit OrderEvent.Submitted { Total: total };
          return total;
        }
        """;

    /// <summary>A row whose expectation the alias accepts and the function
    /// satisfies still passes: the lift is unchanged where it never
    /// throws.</summary>
    [Fact]
    public void ATrueClaimOverAConstrainedAlias_Passes()
    {
        var row = Run(RowOf("a true claim"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    [Fact]
    public void AComputedConcreteExpectation_LandsInTheResultAlias()
    {
        var row = Run(RowOf("a computed expectation lands in the alias"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>The control cell: an expectation the alias ACCEPTS compares,
    /// so a false claim reports Failed with both values. This row reads the
    /// same at the merge-base.</summary>
    [Fact]
    public void AFalseClaimTheAliasAccepts_ReportsFailedWithTheValues()
    {
        var row = Run(RowOf("a false claim the alias accepts"));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("1", row.Actual);
        Assert.Equal("2", row.Expected);
    }

    /// <summary>The moved cell: an expectation the alias REFUSES reports
    /// Failed with the raw values, where the throwing lift made it
    /// Unverified.</summary>
    [Fact]
    public void AFalseClaimTheAliasRefuses_ReportsFailedWithTheRawValues()
    {
        var row = Run(RowOf("a false claim the alias refuses"));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("x", row.Actual);
        Assert.Equal("", row.Expected);
    }

    /// <summary>A refusal is the same false claim in a PATTERN field, and that
    /// position words a failure as the field that missed. The rendering is
    /// stated whole, because the position has one.</summary>
    [Fact]
    public void AFieldExpectationTheAliasRefuses_ReportsFailed()
    {
        var row = Run(RowOf("a field the alias refuses"));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("mismatch at Price", row.Actual);
        Assert.Equal("<pattern>", row.Expected);
    }

    /// <summary>The operator decides, not the refusal. Every valid
    /// <c>Positive</c> differs from <c>-1</c>, so the inequality is TRUE and
    /// the row passes, as it does at the merge-base.</summary>
    [Fact]
    public void AnInequalityTheAliasRefuses_Passes()
    {
        var row = Run(RowOf("an inequality the alias refuses"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>The same for an ordering the values satisfy: <c>1</c> is above
    /// <c>-1</c> either way, so both rows pass.</summary>
    [Theory]
    [InlineData("an ordering the alias refuses")]
    [InlineData("a greater-or-equal the alias refuses")]
    public void AnOrderingTheAliasRefuses_AnswersOverTheValues(string block)
    {
        var row = Run(RowOf(block));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>
    /// The two operators whose FAILING rendering carries the operator itself,
    /// so the raw value reaches an interpolation hole rather than a bare
    /// argument. Both read what the merge-base reads: <c>1</c> is not below
    /// <c>-1</c>, and the expected side names the operator with the raw value.
    /// </summary>
    [Theory]
    [InlineData("a less-than the alias refuses", "< -1")]
    [InlineData("a less-or-equal the alias refuses", "<= -1")]
    public void AnOrderingTheAliasRefuses_RendersTheOperatorWithTheRawValue(
        string block, string expected)
    {
        var row = Run(RowOf(block));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("1", row.Actual);
        Assert.Equal(expected, row.Expected);
    }

    /// <summary>
    /// The third position: an <c>emits</c> event's field. It DECLINES, naming
    /// the field and the alias's own refusal.
    /// <para>
    /// A payload field is a target-typed position — the expectation local is
    /// declared at the field's type — so when the alias refuses the value there
    /// is no expectation to compare against, and reporting a mismatch would
    /// state that the actual differs from a value the language will not
    /// represent. Event expectations therefore keep their slot-specific
    /// refusal report.
    /// </para>
    /// </summary>
    [Fact]
    public void AnEmittedFieldTheAliasRefuses_DeclinesNamingTheField()
    {
        var row = Run(RowOf("an emitted field the alias refuses"));

        Assert.Equal(VerifyOutcome.Unverified, row.Outcome);
        Assert.StartsWith("events[0].Total states a value the slot refused: ", row.Message);
    }

    /// <summary>The control for the position above: an emitted field the alias
    /// accepts still compares, and a true claim over it passes.</summary>
    [Fact]
    public void AnEmittedFieldTheAliasAccepts_Passes()
    {
        var row = Run(RowOf("an emitted field the alias accepts"));

        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>
    /// A construct field conversion runs inside the same expectation guard as
    /// a top-level alias conversion. A refusal reports the raw written value.
    /// </summary>
    [Fact]
    public void AConstructExpectationWhoseFieldTheAliasRefuses_ReportsFailed()
    {
        var pattern = Run(RowOf("a field the alias refuses"));
        var construct = Run(RowOf("a construct expectation the alias refuses"));

        Assert.Equal(VerifyOutcome.Fail, pattern.Outcome);
        Assert.Equal(VerifyOutcome.Fail, construct.Outcome);
        Assert.Equal("Ticket { Price = 1 }", construct.Actual);
        Assert.Equal("Ticket { Price: 0 }", construct.Expected);
    }

    [Fact]
    public void ANestedConstructExpectationWhoseFieldTheAliasRefuses_ReportsFailed()
    {
        var entries = CompileManifest("""
            module Probe.NestedConstruct

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            shape Inner { Price: Positive }
            shape Outer { Value: Inner }

            pure Actual(): Outer
              verify "nested alias field refuses" {
                () == Outer { Value: Inner { Price: 0 } }
              }
            { return Outer { Value: Inner { Price: 1 } }; }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("Outer { Value = Inner { Price = 1 } }", row.Actual);
        Assert.Equal("Outer { Value: Inner { Price: 0 } }", row.Expected);
    }

    [Fact]
    public void AConstructExpectationWhoseOrdinaryFieldThrows_StaysUnverified()
    {
        var entries = CompileManifest("""
            module Probe.ConstructSibling

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            shape Ticket {
              Label: String
              Price: Positive
            }

            pure Actual(): Ticket
              verify "ordinary sibling throws" {
                () == Ticket { Label: ["x"][5], Price: 0 }
              }
            { return Ticket { Label: "ok", Price: 1 }; }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Unverified, row.Outcome);
    }

    [Fact]
    public void AConstructExpectationWhoseAuthoredAliasCallRefuses_StaysUnverified()
    {
        var entries = CompileManifest("""
            module Probe.ConstructAliasCall

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            shape Ticket { Price: Positive }

            pure Actual(): Ticket
              verify "authored alias call refuses" {
                () == Ticket { Price: Positive(0) }
              }
            { return Ticket { Price: 1 }; }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Unverified, row.Outcome);
    }

    [Fact]
    public void NestedListLandings_KeepTheExpectationBoundary()
    {
        var rows = CompileManifest("""
            module Probe.StagedLists

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            type Positives: List<Positive>
            type MorePositives: Positives

            shape DirectList { Values: List<Positive> }
            shape AliasedList { Values: Positives }
            shape ChainedList { Values: MorePositives }
            shape NestedList { Values: List<List<Positive>> }

            type Integers: List<Integer>
            shape IntegerList { Values: Integers }

            pure Direct(): DirectList
              verify "direct list refuses" { () == DirectList { Values: [0] } }
              verify "direct list accepts" { () == DirectList { Values: [1] } }
              verify "authored list index throws" { () == DirectList { Values: [[1][5]] } }
              verify "authored list alias call refuses" { () == DirectList { Values: [Positive(0)] } }
              verify "branch list refuses" { () == DirectList { Values: if (true) { [0] } else { [] } } }
              verify "branch list accepts" { () == DirectList { Values: if (true) { [1] } else { [0] } } }
              verify "unselected branch is not evaluated" { () == DirectList { Values: if (true) { [1] } else { [[1][5]] } } }
              verify "selected branch index throws" { () == DirectList { Values: if (true) { [[1][5]] } else { [1] } } }
              verify "arm list refuses" {
                () == DirectList { Values: match 0 {
                  0 => [0]
                  _ => []
                } }
              }
              verify "arm list accepts" {
                () == DirectList { Values: match 0 {
                  0 => [1]
                  _ => [0]
                } }
              }
            { return DirectList { Values: [1] }; }

            pure Integers(): IntegerList
              verify "aliased branch list" { () == IntegerList { Values: if (true) { [] } else { [] } } }
              verify "aliased arm list" {
                () == IntegerList { Values: match 0 {
                  0 => []
                  _ => [1]
                } }
              }
            { return IntegerList { Values: [] }; }

            pure Aliased(): AliasedList
              verify "aliased list refuses" { () == AliasedList { Values: [0] } }
            { return AliasedList { Values: [1] }; }

            pure Chained(): ChainedList
              verify "chained list refuses" { () == ChainedList { Values: [0] } }
            { return ChainedList { Values: [1] }; }

            pure Nested(): NestedList
              verify "nested list refuses" { () == NestedList { Values: [[0]] } }
            { return NestedList { Values: [[1]] }; }
            """).ToDictionary(row => row.Block, StringComparer.Ordinal);

        AssertFailed(rows, "direct list refuses",
            "DirectList { Values = [1] }", "DirectList { Values: [0] }");
        AssertFailed(rows, "aliased list refuses",
            "AliasedList { Values = [1] }", "AliasedList { Values: [0] }");
        AssertFailed(rows, "chained list refuses",
            "ChainedList { Values = [1] }", "ChainedList { Values: [0] }");
        AssertFailed(rows, "nested list refuses",
            "NestedList { Values = [[1]] }", "NestedList { Values: [[0]] }");
        Assert.Equal(VerifyOutcome.Unverified, Run(rows["authored list index throws"]).Outcome);
        Assert.Equal(VerifyOutcome.Unverified, Run(rows["authored list alias call refuses"]).Outcome);
        Assert.Equal(VerifyOutcome.Pass, Run(rows["direct list accepts"]).Outcome);
        AssertFailed(rows, "branch list refuses",
            "DirectList { Values = [1] }", "DirectList { Values: <IfExpr> }");
        AssertFailed(rows, "arm list refuses",
            "DirectList { Values = [1] }", "DirectList { Values: <MatchExpr> }");
        Assert.Equal(VerifyOutcome.Pass, Run(rows["branch list accepts"]).Outcome);
        Assert.Equal(VerifyOutcome.Pass, Run(rows["arm list accepts"]).Outcome);
        Assert.Equal(VerifyOutcome.Pass, Run(rows["unselected branch is not evaluated"]).Outcome);
        Assert.Equal(VerifyOutcome.Unverified, Run(rows["selected branch index throws"]).Outcome);
        Assert.Equal(VerifyOutcome.Pass, Run(rows["aliased branch list"]).Outcome);
        Assert.Equal(VerifyOutcome.Pass, Run(rows["aliased arm list"]).Outcome);
    }

    [Fact]
    public void OptionPayloadLandings_KeepTheExpectationBoundary()
    {
        var rows = CompileManifest("""
            module Probe.StagedOption

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            shape Optional { Value: Option<Positive> }

            pure Maybe(): Optional
              verify "option refuses" { () == Optional { Value: Some(0) } }
              verify "option accepts" { () == Optional { Value: Some(1) } }
              verify "authored option index throws" { () == Optional { Value: Some([1][5]) } }
              verify "authored option alias call refuses" { () == Optional { Value: Some(Positive(0)) } }
            { return Optional { Value: Some(Positive(1)) }; }
            """).ToDictionary(row => row.Block, StringComparer.Ordinal);

        AssertFailed(rows, "option refuses",
            "Optional { Value = Some(1) }", "Optional { Value: Some(0) }");
        Assert.Equal(VerifyOutcome.Pass, Run(rows["option accepts"]).Outcome);
        Assert.Equal(VerifyOutcome.Unverified, Run(rows["authored option index throws"]).Outcome);
        Assert.Equal(VerifyOutcome.Unverified, Run(rows["authored option alias call refuses"]).Outcome);
    }

    [Fact]
    public void VariantAndMapPayloadLandings_KeepTheExpectationBoundary()
    {
        var rows = CompileManifest("""
            module Probe.StagedPayloads

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            union Amount { Value(N: Positive) }
            shape VariantBox { Value: Amount }
            shape MapBox { Values: Map<Positive, Positive> }

            pure Variant(): VariantBox
              verify "positional variant refuses" { () == VariantBox { Value: Amount.Value(0) } }
              verify "named variant refuses" { () == VariantBox { Value: Amount.Value { N: 0 } } }
              verify "variant accepts" { () == VariantBox { Value: Amount.Value(1) } }
              verify "authored variant index throws" { () == VariantBox { Value: Amount.Value([1][5]) } }
              verify "authored variant alias call refuses" { () == VariantBox { Value: Amount.Value(Positive(0)) } }
            { return VariantBox { Value: Amount.Value(1) }; }

            pure Mapped(): MapBox
              verify "map refuses" { () == MapBox { Values: Map<Positive, Positive> { 0: 0 } } }
            { return MapBox { Values: Map<Positive, Positive> { 1: 1 } }; }
            """).ToDictionary(row => row.Block, StringComparer.Ordinal);

        AssertFailed(rows, "positional variant refuses",
            "VariantBox { Value = Value(1) }",
            "VariantBox { Value: Amount.Value(0) }");
        AssertFailed(rows, "named variant refuses",
            "VariantBox { Value = Value(1) }",
            "VariantBox { Value: Amount.Value { N: 0 } }");
        AssertFailed(rows, "map refuses",
            "MapBox { Values = {1: 1} }",
            "MapBox { Values: Map<Positive, Positive> { 0: 0 } }");
        Assert.Equal(VerifyOutcome.Pass, Run(rows["variant accepts"]).Outcome);
        Assert.Equal(VerifyOutcome.Unverified, Run(rows["authored variant index throws"]).Outcome);
        Assert.Equal(VerifyOutcome.Unverified, Run(rows["authored variant alias call refuses"]).Outcome);
    }

    /// <summary>
    /// A three-hop chain uses the same guarded expectation lift as one hop. If
    /// either alias refuses the expected value, the row compares raw values.
    /// </summary>
    [Fact]
    public void AnExpectationAThreeHopChainRefuses_ReportsFailedWithRawValues()
    {
        var entries = CompileManifest("""
            module Probe.Chain

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            type Big: Positive
              check value > 10 rejects InvalidBig("must be big")

            type Huge: Big
              check value > 100 rejects InvalidHuge("must be huge")

            pure Ten(): Huge
              verify "an outer hop refuses the expectation" {
                () == 5
              }
            {
              return 200;
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("200", row.Actual);
        Assert.Equal("5", row.Expected);
    }

    /// <summary>
    /// A throw the lift raises from INSIDE the check, rather than the alias's
    /// own refusal: an index past the end. The row reports the mismatch, and
    /// the merge-base reports the same row the same way, through a comparison
    /// rather than a catch.
    /// </summary>
    [Fact]
    public void AnExpectationWhoseCheckThrows_ReportsFailedWithTheRawValues()
    {
        var entries = CompileManifest("""
            module Probe.Throwing

            type Sixth: List<Integer>
              check value[5] > 0 rejects InvalidSixth("the sixth entry must be positive")

            pure Six(): Sixth
              verify "an expectation whose check throws" {
                () == [1]
              }
            {
              return [0, 0, 0, 0, 0, 9];
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("[0, 0, 0, 0, 0, 9]", row.Actual);
        Assert.Equal("[1]", row.Expected);
    }

    /// <summary>
    /// An overflow inside the <c>check</c>, which is a third way for the lift
    /// to throw and the same fallback. The merge-base reports this row as the
    /// mismatch it is.
    /// </summary>
    [Fact]
    public void AnExpectationWhoseCheckOverflows_ReportsFailedWithTheRawValues()
    {
        var entries = CompileManifest("""
            module Probe.Overflow

            type Small: Integer
              check value * 9223372036854775807 > 0 rejects InvalidSmall("must stay small")

            pure One(): Small
              verify "an expectation the check overflows on" {
                () == 2
              }
            {
              return 1;
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Fail, row.Outcome);
        Assert.Equal("1", row.Actual);
        Assert.Equal("2", row.Expected);
    }

    [Fact]
    public void AnAliasCheckThatCanDivideByZero_IsRejectedBeforeManifestEmission()
    {
        var module = TrulicParser.Parse("""
            module Probe.NonZero

            type NonZero: Integer
              check 100 / value > 0 rejects InvalidNonZero("must not be zero")

            pure Five(): NonZero
              verify "an expectation the check divides by" { () == 0 }
            { return 5; }
            """);

        var diagnostic = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.DivisionByZeroNotGuarded);
        Assert.Contains("`value`", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The guard is scoped to the EXPECTATION's own lift, not to the row. Here
    /// the alias refuses the value the function returns, with an expectation
    /// the alias accepts: the row never reached a comparison, so it stays
    /// Unverified. A row that cannot run is still not a false claim, and this
    /// cell is the line the widened catch must not cross.
    /// </summary>
    [Fact]
    public void ARowWhoseCallRefusesTheValue_StaysUnverified()
    {
        var entries = CompileManifest("""
            module Probe.Refusing

            type Positive: Integer
              check value > 0 rejects InvalidPositive("must be positive")

            pure Echo(n: Integer): Positive
              verify "the function itself refuses the value" {
                (-1) == 1
              }
            {
              return n;
            }
            """);

        var row = Run(Assert.Single(entries));

        Assert.Equal(VerifyOutcome.Unverified, row.Outcome);
    }

    // -------------------------------------------------------------------------

    public static TheoryData<string, string, string> OperationalExpectationCells()
    {
        var cells = new TheoryData<string, string, string>();
        foreach (var numeric in SymbolTable.BuiltInTypeNames.Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric).Order(StringComparer.Ordinal))
        foreach (var route in new[] { "row", "field", "emits", "rejects" })
        foreach (var failure in new[] { "OutOfMemoryException", "TimeoutException", "OperationCanceledException" })
            cells.Add(numeric, route, failure);
        return cells;
    }

    [Fact]
    public void TheOperationalExpectationGrid_CrossesAllRoutesAndFailureKinds()
    {
        var cells = OperationalExpectationCells();
        Assert.Equal(36, cells.Count);
        Assert.Equal(["Decimal", "Integer", "Rational"], cells.Select(cell => (string)cell[0]).Distinct().ToArray());
        Assert.Equal(4, cells.Select(cell => cell[1]).Distinct().Count());
        Assert.Equal(3, cells.Select(cell => cell[2]).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(OperationalExpectationCells))]
    public void AnOperationalFailureInAnExpectation_IsLossNotARefusal(string numeric, string route, string failure)
    {
        var subject = route switch
        {
            "row" => "pure Subject(): Positive verify \"resources\" { () != -1 } { return 1; }",
            "field" => "shape Ticket { Price: Positive } pure Subject(): Ticket verify \"resources\" { () is { Price: -1 } } { return Ticket { Price: 1 }; }",
            "emits" => "union Event { Submitted(Amount: Positive) } pure Subject(): Integer verify \"resources\" { () == 1 emits [Event.Submitted { Amount: -1 }] } { emit Event.Submitted { Amount: 1 }; return 1; }",
            "rejects" => "error E { Bad(Amount: Positive) } pure Subject(n: Integer): Integer rejects E check n > 0 rejects E.Bad(1) verify \"resources\" { (0) rejects E.Bad { Amount: -1 } } verify \"happy\" { (1) == 1 } { return n; }",
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        var entries = CompileManifest("module Probe.OperationalExpectation\n"
            + $"type Positive: {numeric}\n  check value > 0 rejects InvalidPositive(\"must be positive\")\n"
            + subject, failure);
        var entry = Assert.Single(entries, row => row.Block == "resources");
        var result = Assert.Single(Trulic.Verification.VerificationExecutor.Run([entry]));
        Assert.Equal(Trulic.Verification.VerificationState.Unverified, result.State);
        Assert.Equal(Trulic.Verification.VerificationFailureReason.OperationalResourceFailure, result.Reason);
    }

    private static VerifyEntry RowOf(string block) =>
        CompileManifest(AliasRows).Single(entry => entry.Block == block);

    private static RecordingRunContext Run(VerifyEntry entry)
    {
        var ctx = new RecordingRunContext();
        entry.Run(ctx);
        return ctx;
    }

    private static void AssertFailed(
        Dictionary<string, VerifyEntry> rows,
        string block,
        string actual,
        string expected)
    {
        var result = Run(rows[block]);
        Assert.Equal(VerifyOutcome.Fail, result.Outcome);
        Assert.Equal(actual, result.Actual);
        Assert.Equal(expected, result.Expected);
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(string source, string? injectedOperationalFailure = null)
    {
        var module = TrulicParser.Parse(source);

        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();

        if (injectedOperationalFailure is not null)
        {
            var index = emitted.FindIndex(file => file.HintName == "Positive.g.cs");
            Assert.True(index >= 0);
            var file = emitted[index];
            var guard = Assert.Single(CSharpSyntaxTree.ParseText(file.SourceText).GetRoot()
                .DescendantNodes().OfType<MethodDeclarationSyntax>(),
                method => method.Identifier.ValueText == "__Check");
            Assert.NotNull(guard.Body);
            emitted[index] = (file.HintName, file.SourceText.Insert(guard.Body.OpenBraceToken.Span.End,
                "\n        if (value < 0) throw new global::System." + injectedOperationalFailure + "(\"injected operational failure\");"));
        }

        var compilation = CSharpCompilation.Create(
            "AliasExpectation_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "An alias-expectation row emitted C# that does not compile");
        return EmittedManifest.EntriesIn(Assembly.Load(peStream.ToArray()));
    }
}
