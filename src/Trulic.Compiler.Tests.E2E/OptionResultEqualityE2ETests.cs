using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An <c>Option</c> result compared with <c>Some(…)</c> or <c>None</c> compiles
/// and runs (#1104). <c>Some(4)</c> lowered to an <c>Option&lt;int&gt;</c>, so
/// <c>TrulicEquality.AreEqual&lt;T&gt;</c> had no single <c>T</c> against an
/// <c>Option&lt;long&gt;</c> (CS0411). The cells are each intrinsic with an
/// <c>Option</c> result × each receiver kind that carries it × <c>==</c> and
/// <c>!=</c> × both operand orders × <c>Some(x)</c> and <c>None</c>, over the
/// element types. Each function has a row where the value is present and a row
/// where it is absent, so an equality that always gives one answer fails.
/// </summary>
public sealed class OptionResultEqualityE2ETests
{
    /// <summary>
    /// The members with an <c>Option</c> result: the policy's
    /// <c>OptionOfElement</c> and <c>ElementOption</c> rows, the rows keyed by
    /// kind and member (<c>get</c> on a <c>List</c> and a <c>Map</c>), and the
    /// <c>Bytes</c> rows whose result is an <c>Option</c>.
    /// </summary>
    internal static IReadOnlyList<string> OptionMembers() =>
    [
        .. IntrinsicMemberCalls.All
            .Where(member =>
                IntrinsicCallSignatures.Named(member).Any(signature =>
                    signature.ResultKind == IntrinsicResultKind.OptionOfElement)
                || IntrinsicCallSignatures.CollectionOperation(member)?.ResultKind
                    == CollectionResultKind.ElementOption
                || IntrinsicReceivers.CarriersOf(member).Any(kind =>
                    Trulic.Compiler.Analysis.IntrinsicCallPolicy.IntrinsicCallPolicyFunctions.ResultOf(kind, member)
                        is Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultLookup.Variants.Found
                        {
                            Value: Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultContract.Variants.OptionOfElement
                                or Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultContract.Variants.OptionOfMapValue,
                        })
                || BytesMembers.Of(member)?.Result.StartsWith("Option<", StringComparison.Ordinal) == true)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>
    /// Each (receiver kind, member) the receiver table admits, except the
    /// cells whose <c>Option</c> holds a map ENTRY: <c>min</c> and <c>max</c>
    /// over a <c>Map</c>. No expression builds an entry and no literal spells
    /// one, so the grid has no payload for them;
    /// <see cref="AMapEntryOption_ComparedWithSomeOfAWalkedEntry_CompilesAndRuns"/>
    /// compares them with <c>Some(kv)</c> inside a walk.
    /// </summary>
    internal static IReadOnlyList<(string Kind, string Member)> Cells() =>
    [
        .. from member in OptionMembers()
           from kind in IntrinsicReceivers.CarriersOf(member)
           where !OfAnEntry(kind, member)
           select (kind, member),
    ];

    private static bool OfAnEntry(string kind, string member) => kind == "Map" && member != "get";

    /// <summary>The omitted cells are exactly the two entry cells.</summary>
    [Fact]
    public void TheOmittedCells_AreTheMapEntryCells() =>
        Assert.Equal(
            ["Map.max", "Map.min"],
            (from member in OptionMembers()
             from kind in IntrinsicReceivers.CarriersOf(member)
             where OfAnEntry(kind, member)
             select $"{kind}.{member}").Order(StringComparer.Ordinal));

    /// <summary>
    /// The element kinds crossed: the scalars (<c>Date</c> takes its payload as
    /// a string literal, so the payload is target-typed too), an alias over a
    /// scalar, an <c>Option</c> of a scalar, a shape, a union and a
    /// <c>List</c>. A payload whose emitted type differs from the element type
    /// fails here; each kind is one more way for that to occur.
    /// </summary>
    internal static readonly string[] Elements =
        ["Integer", "Int32", "Decimal", "String", "Date", "Qty", "Option<Integer>", "P", "Color", "List<Int32>"];

    /// <summary>The declarations the element kinds name.</summary>
    private const string Declarations = """
        type Qty: Integer

        shape P {
          X: Integer
        }

        union Color {
          Red
          Blue
        }
        """;

    /// <summary>The literal of each element type, and the expression that
    /// names the same value in a verify row.</summary>
    private static (string Payload, string Value) Literal(string element) => element switch
    {
        "Integer" or "Int32" or "Decimal" or "Qty" or "Byte" => ("4", "4"),
        "String" => ("\"a\"", "\"a\""),
        "Date" => ("\"2026-01-20\"", "Date(\"2026-01-20\")"),
        "Option<Integer>" => ("Some(4)", "Some(4)"),
        "P" => ("P { X: 4 }", "P { X: 4 }"),
        "Color" => ("Color.Red", "Color.Red"),
        "List<Int32>" => ("[4]", "[4]"),
        _ => throw new ArgumentOutOfRangeException(nameof(element), element),
    };

    /// <summary>The declared receiver, a present and an absent receiver
    /// value, and the call.</summary>
    private static (string Declared, string Present, string Absent, string Call) Receiver(
        string kind, string member, string element)
    {
        var value = Literal(element).Value;
        return kind switch
        {
            "List" => ($"List<{element}>", $"[{value}, {value}]", "[]", member switch
            {
                "get" => "r.get(0)",
                "min" or "max" => $"r.{member}(e => 1)",
                _ => $"r.{member}",
            }),
            "Map" => ($"Map<String, {element}>", $"Map<String, {element}> {{ \"a\": {value} }}",
                $"Map<String, {element}> {{ }}", "r.get(\"a\")"),
            IntrinsicReceivers.Bytes => ("Bytes", "Bytes.FromHex(\"04\")", "Bytes.FromHex(\"\")", "r.get(0)"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind),
        };
    }

    private static string[] ElementsOf(string kind) =>
        kind == IntrinsicReceivers.Bytes ? ["Byte"] : Elements;

    public static TheoryData<string, string, string> Instantiations()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (kind, member) in Cells())
            foreach (var element in ElementsOf(kind))
                data.Add(kind, member, element);
        return data;
    }

    /// <summary>The policy names five members by name and <c>get</c> by
    /// kind. <c>get</c> is the one member three kinds carry.</summary>
    [Fact]
    public void TheCells_AreEachOptionMemberOnEachKindThatCarriesIt()
    {
        Assert.Equal(
            ["Bytes.get", "List.firstOrNone", "List.get", "List.head", "List.last", "List.max", "List.min", "Map.get"],
            Cells().Select(cell => $"{cell.Kind}.{cell.Member}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Instantiations))]
    public void AComparisonWithSomeOrNone_CompilesAndRuns(string kind, string member, string element)
    {
        var (declared, present, absent, call) = Receiver(kind, member, element);
        var payload = Literal(element).Payload;
        var functions = new List<string>();
        var index = 0;
        foreach (var op in new[] { "==", "!=" })
        foreach (var someFirst in new[] { false, true })
        foreach (var operand in new[] { $"Some({payload})", "None" })
        {
            var expression = someFirst ? $"{operand} {op} {call}" : $"{call} {op} {operand}";
            var whenPresent = (operand != "None") == (op == "==");
            functions.Add($$"""
                pure F{{index++}}(r: {{declared}}): Boolean
                  verify "present" { ({{present}}) == {{(whenPresent ? "true" : "false")}} }
                  verify "absent" { ({{absent}}) == {{(whenPresent ? "false" : "true")}} }
                {
                  return {{expression}};
                }
                """);
        }

        BuiltInHeadE2ETests.AssertEveryRowPasses(
            2 * functions.Count,
            "module Probe.OptionEquality\n\n" + Declarations + "\n\n" + string.Join("\n\n", functions));
    }

    /// <summary>A function that returns an <c>Option</c> has the same
    /// defect and the same lowering, and so does an alias element. The row
    /// of <c>Last</c> is <c>None</c>, because a <c>Some</c> expectation over
    /// an alias element is #970's (PR #1112).</summary>
    [Theory]
    [InlineData("Integer", "4")]
    [InlineData("Decimal", "4")]
    [InlineData("Qty", "4")]
    [InlineData("Date", "\"2026-01-20\"")]
    public void AUserFunctionResult_ComparedWithSome_CompilesAndRuns(string element, string payload)
    {
        var value = element == "Date" ? "Date(\"2026-01-20\")" : payload;
        BuiltInHeadE2ETests.AssertEveryRowPasses(4, $$"""
            module Probe.OptionFunction

            type Qty: Integer

            pure Last(xs: List<{{element}}>): Option<{{element}}>
              verify "empty" { ([]) == None }
            {
              return xs.last;
            }

            pure Same(xs: List<{{element}}>): Boolean
              verify "present" { ([{{value}}]) == true }
              verify "absent" { ([]) == false }
            {
              return Last(xs) == Some({{payload}});
            }

            pure Other(xs: List<{{element}}>): Boolean
              verify "present" { ([{{value}}]) == false }
            {
              return Some({{payload}}) != Last(xs);
            }
            """);
    }

    /// <summary><c>Some(x) == Some(4)</c>: the constant takes the type of
    /// the other payload.</summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Decimal")]
    public void SomeOfAValue_ComparedWithSomeOfAConstant_CompilesAndRuns(string type) =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(2, $$"""
            module Probe.SomeAndSome

            pure Same(x: {{type}}): Boolean
              verify "equal" { (4) == true }
              verify "different" { (5) == false }
            {
              return Some(x) == Some(4);
            }
            """);

    /// <summary>
    /// An alias over an <c>Option</c>: <c>Some(…)</c> takes the element of the
    /// alias's base and then the alias. The element is a scalar, an alias, an
    /// <c>Option</c> and a <c>List</c>.
    /// </summary>
    [Theory]
    [InlineData("Integer", "4")]
    [InlineData("Qty", "4")]
    [InlineData("Option<Integer>", "Some(4)")]
    [InlineData("List<Int32>", "[4]")]
    public void AnAliasOverAnOption_ComparedWithSome_CompilesAndRuns(string element, string payload) =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(3, $$"""
            module Probe.AliasOverOption

            type Qty: Integer

            type Maybe: Option<{{element}}>

            pure Wrap(xs: List<{{element}}>): Maybe
              verify "empty" { ([]) == None }
            {
              return xs.last;
            }

            pure Same(xs: List<{{element}}>): Boolean
              verify "present" { ([{{payload}}]) == true }
              verify "absent" { ([]) == false }
            {
              let m = Wrap(xs);
              return m == Some({{payload}}) && Some({{payload}}) == m;
            }
            """);

    /// <summary>
    /// A value of type <c>Option&lt;Option&lt;Integer&gt;&gt;</c> compared
    /// with <c>Some(Some(4))</c> and <c>Some(None)</c>: the inner
    /// <c>Some</c> and <c>None</c> take the inner element too. The function
    /// builds the value, so no verify row holds a nested <c>Option</c> (#970,
    /// #1135). The <c>let</c> states the type here;
    /// <see cref="SomeOfAValue_BoundByALetWithoutAType_ComparesAndRuns"/>
    /// leaves it out.
    /// </summary>
    [Fact]
    public void ANestedOption_ComparedWithANestedSome_CompilesAndRuns() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(4, """
            module Probe.NestedOption

            pure Four(xs: List<Integer>): Boolean
              verify "present" { ([1, 4]) == true }
              verify "absent" { ([]) == false }
            {
              let o: Option<Option<Integer>> = Some(xs.last);
              return o == Some(Some(4)) && Some(Some(4)) == o;
            }

            pure Empty(xs: List<Integer>): Boolean
              verify "present" { ([4]) == false }
              verify "absent" { ([]) == true }
            {
              let o: Option<Option<Integer>> = Some(xs.last);
              return o == Some(None) && Some(None) == o;
            }
            """);

    public static TheoryData<string> ElementKinds() => new(Elements);

    /// <summary>
    /// <c>Some(e)</c> of a value has the type <c>Option&lt;T&gt;</c>, where
    /// <c>T</c> is the type of <c>e</c> (#1131). A <c>let</c> without a type
    /// takes it, and the <c>let</c> then compares with <c>Some(…)</c> by
    /// <c>==</c> and <c>!=</c>, in both operand orders. The cells are each
    /// element kind, a <c>Some</c> of a parameter and a <c>Some</c> of an
    /// intrinsic result, which is an <c>Option</c> itself.
    /// </summary>
    [Theory]
    [MemberData(nameof(ElementKinds))]
    public void SomeOfAValue_BoundByALetWithoutAType_ComparesAndRuns(string element)
    {
        var (payload, value) = Literal(element);
        BuiltInHeadE2ETests.AssertEveryRowPasses(7, $$"""
            module Probe.SomeOfAValue

            {{Declarations}}

            pure Same(x: {{element}}): Boolean
              verify "equal" { ({{value}}) == true }
            {
              let o = Some(x);
              return o == Some({{payload}}) && Some({{payload}}) == o;
            }

            pure Other(x: {{element}}): Boolean
              verify "equal" { ({{value}}) == false }
            {
              let o = Some(x);
              return o != Some({{payload}}) || Some({{payload}}) != o;
            }

            pure Nested(xs: List<{{element}}>): Boolean
              verify "present" { ([{{value}}]) == true }
              verify "absent" { ([]) == false }
            {
              let o = Some(xs.last);
              return o == Some(Some({{payload}})) && Some(Some({{payload}})) == o;
            }

            pure NestedOther(xs: List<{{element}}>): Boolean
              verify "present" { ([{{value}}]) == false }
              verify "absent" { ([]) == true }
            {
              let o = Some(xs.last);
              return o != Some(Some({{payload}})) || Some(Some({{payload}})) != o;
            }

            pure NestedNone(xs: List<{{element}}>): Boolean
              verify "absent" { ([]) == true }
            {
              let o = Some(xs.last);
              return o == Some(None) && None != o;
            }
            """);
    }

    /// <summary>
    /// <c>Some(e)</c> of an arithmetic payload lowers at the element type the
    /// binder gives it, so a <c>let</c> of it compares with <c>Some(4)</c>
    /// (#1144 review). Over an <c>Int32</c> the host would infer
    /// <c>Option&lt;int&gt;</c> from the payload.
    /// </summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Int64")]
    [InlineData("Decimal")]
    public void SomeOfAnArithmeticPayload_BoundByALet_ComparesAndRuns(string type) =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(2, $$"""
            module Probe.SomeArithmetic

            pure Same(x: {{type}}): Boolean
              verify "equal" { (3) == true }
              verify "different" { (4) == false }
            {
              let o = Some(1 + x);
              return o == Some(4) && Some(4) == o;
            }
            """);

    /// <summary>
    /// <c>min</c> and <c>max</c> over a <c>Map</c> give an <c>Option</c> of
    /// an entry, and only a walk names an entry, so the one <c>Some(…)</c> of
    /// an entry is <c>Some(kv)</c> inside a callback. It takes the entry's
    /// host pair (#1125). The grid omits these cells for that reason.
    /// </summary>
    [Fact]
    public void AMapEntryOption_ComparedWithSomeOfAWalkedEntry_CompilesAndRuns() =>
        BuiltInHeadE2ETests.AssertEveryRowPasses(4, """
            module Probe.EntryOption

            pure Smallest(m: Map<String, Integer>): Boolean
              verify "present" { (Map<String, Integer> { "a": 1, "b": 2 }) == true }
              verify "absent" { (Map<String, Integer> { }) == false }
            {
              return m.any(kv => m.min(e => e.Value) == Some(kv) && Some(kv) == m.min(e => e.Value));
            }

            pure Empty(m: Map<String, Integer>): Boolean
              verify "present" { (Map<String, Integer> { "a": 1 }) == false }
              verify "absent" { (Map<String, Integer> { }) == true }
            {
              return m.max(e => e.Value) == None && None == m.min(e => e.Key.length);
            }
            """);
}
