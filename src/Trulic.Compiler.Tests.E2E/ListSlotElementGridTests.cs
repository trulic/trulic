using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A list built in a slot with a declared element type takes the slot's
/// element type (#1132, #1135). The slot gives the C# type argument and the
/// type of each element, so <c>[None]</c> does not give a null array and
/// <c>List.Repeat(0, 4)</c> does not give a list of <c>int</c>.
/// <para>
/// The grid crosses the spelling, the position of the slot, the element type
/// and the spelling of the slot (<c>List&lt;E&gt;</c> or an alias over it).
/// Each cell is a module that analysis accepts and that compiles. The module
/// has two rows. The row <c>cell</c> builds the spelling and must pass. The
/// row <c>wrong</c> builds the counterpart spelling, which holds other values,
/// against the same oracle, and must fail.
/// </para>
/// <para>
/// The oracle is a digest written in this file: <c>Code</c> maps the value
/// <c>v</c> to 1, <c>w</c> to 2 and any other value to 3, and <c>Digest</c>
/// writes the codes of the list as decimal digits. So the digest of
/// <c>[v, w]</c> is 12, and a list that holds <c>[v, v]</c>,
/// <c>[w, v]</c> or a <c>Some(0)</c> for a <c>None</c> gives another number.
/// The verify expectation and construct expectation positions compare two
/// lists, so their <c>wrong</c> row pins the outcome only.
/// </para>
/// <para>
/// The numeric element types come from <see cref="CommonEmitter.HostMappedScalarNames"/>
/// filtered by <see cref="ScalarSlotFit.IsNumeric"/>. <c>None</c> is crossed
/// with an <c>Option</c> of each numeric type and of each other element type.
/// The other axes are hand-kept: a slot, a spelling or a kind of element type
/// that the language adds is not crossed until an axis here names it.
/// <see cref="TheGrid_CrossesEveryAxis"/> pins the size of each axis.
/// </para>
/// </summary>
public sealed class ListSlotElementGridTests
{
    /// <summary>The spellings: the list over <c>v</c> and <c>w</c>, its
    /// digest, the counterpart list and the counterpart's digest.</summary>
    private static readonly Dictionary<string, (Func<string, string, string> List, string Digest, Func<string, string, string> Wrong, string WrongDigest)> Spellings =
        new(StringComparer.Ordinal)
        {
            ["one"] = ((v, _) => $"[{v}]", "1", (_, w) => $"[{w}]", "2"),
            ["two"] = ((v, _) => $"[{v}, {v}]", "11", (_, w) => $"[{w}, {w}]", "22"),
            ["repeat"] = ((v, _) => $"List.Repeat({v}, 3)", "111", (_, w) => $"List.Repeat({w}, 3)", "222"),
            ["empty"] = ((_, _) => "[]", "0", (_, w) => $"[{w}]", "2"),
            ["mixed"] = ((v, w) => $"[{v}, {w}]", "12", (v, w) => $"[{w}, {v}]", "21"),
        };

    private static readonly string[] Numerics =
    [
        .. CommonEmitter.HostMappedScalarNames
            .Where(ScalarSlotFit.IsNumeric)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    /// <summary>The second value of a numeric type. <c>Decimal</c> takes a
    /// decimal literal, so a cell mixes an integer literal and a decimal
    /// literal.</summary>
    private static string NumericW(string numeric) => numeric == "Decimal" ? "1.5" : "8";

    private static string CodeBody(string v, string w) =>
        $"if (e == {v}) {{ 1 }} else {{ if (e == {w}) {{ 2 }} else {{ 3 }} }}";

    /// <summary>The element types: <c>v</c>, <c>w</c> and the body of
    /// <c>Code</c> over <c>e</c>.</summary>
    private static readonly Dictionary<string, (string V, string W, string Code)> Elements = BuildElements();

    private static Dictionary<string, (string V, string W, string Code)> BuildElements()
    {
        var elements = new Dictionary<string, (string V, string W, string Code)>(StringComparer.Ordinal);
        var plain = new List<(string Type, string V, string W)>();
        foreach (var numeric in Numerics)
            plain.Add((numeric, "7", NumericW(numeric)));
        plain.Add(("String", "\"a\"", "\"b\""));
        plain.Add(("P", "P { X: 1 }", "P { X: 2 }"));
        plain.Add(("Status", "Status.Online", "Status.Offline"));
        plain.Add(("Mode", "Mode(Status.Online)", "Mode(Status.Offline)"));
        foreach (var (type, v, w) in plain)
        {
            elements[type] = (v, w, type == "P" ? "e.X" : CodeBody(v, w));
            elements[$"Option<{type}>"] = ("None", $"Some({w})", CodeBody("None", $"Some({w})"));
        }
        return elements;
    }

    /// <summary>The spellings of the slot type.</summary>
    private static readonly string[] Slots = ["List", "alias"];

    /// <summary>
    /// The positions of the slot. Each gives the functions for one row from
    /// the slot type, a name suffix, the row name, the list the position
    /// builds, the list it is compared with, and the digest the row expects.
    /// The flag says whether the row value is a digest.
    /// </summary>
    private static readonly Dictionary<string, (bool Digest, Func<string, string, string, string, string, string, string> Render)> Positions =
        new(StringComparer.Ordinal)
        {
            ["let"] = (true, (s, x, row, list, _, digest) => $$"""
                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  let xs: {{s}} = {{list}};
                  return Digest(xs) + n;
                }
                """),
            ["verify-argument"] = (true, (s, x, row, list, _, digest) => $$"""
                pure F{{x}}(xs: {{s}}): Integer
                  verify "{{row}}" { ({{list}}) == {{digest}} }
                {
                  return Digest(xs);
                }
                """),
            ["return"] = (true, (s, x, row, list, _, digest) => $$"""
                pure Make{{x}}(n: Integer): {{s}}
                {
                  return {{list}};
                }

                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  return Digest(Make{{x}}(n)) + n;
                }
                """),
            ["call-argument"] = (true, (_, x, row, list, _, digest) => $$"""
                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  return Digest({{list}}) + n;
                }
                """),
            ["comparison"] = (true, (s, x, row, list, compared, digest) => $$"""
                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  let xs: {{s}} = {{list}};
                  return if ({{compared}} == xs && xs == {{compared}}) { Digest(xs) + n } else { -1 };
                }
                """),
            ["if-then"] = (true, (s, x, row, list, _, digest) => $$"""
                pure Make{{x}}(c: Boolean): {{s}}
                {
                  return if (c) { {{list}} } else { [] };
                }

                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  return Digest(Make{{x}}(n == 0)) + n;
                }
                """),
            ["if-else"] = (true, (s, x, row, list, _, digest) => $$"""
                pure Make{{x}}(c: Boolean): {{s}}
                {
                  return if (c) { [] } else { {{list}} };
                }

                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  return Digest(Make{{x}}(n != 0)) + n;
                }
                """),
            ["if-declared"] = (true, (s, x, row, list, _, digest) => $$"""
                pure Make{{x}}(c: Boolean, ys: {{s}}): {{s}}
                {
                  return if (c) { {{list}} } else { ys };
                }

                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  return Digest(Make{{x}}(n == 0, [])) + n;
                }
                """),
            ["nested-if"] = (true, (s, x, row, list, _, digest) => $$"""
                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  let xs: {{s}} = if (n > 0) { [] } else { if (n == 0) { {{list}} } else { [] } };
                  return Digest(xs) + n;
                }
                """),
            ["match-arm"] = (true, (s, x, row, list, _, digest) => $$"""
                pure Make{{x}}(n: Integer): {{s}}
                {
                  return match n {
                    0 => {{list}}
                    _ => []
                  };
                }

                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  return Digest(Make{{x}}(n)) + n;
                }
                """),
            ["not-equal"] = (true, (s, x, row, list, compared, digest) => $$"""
                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  let xs: {{s}} = {{list}};
                  return if ({{compared}} != xs || xs != {{compared}}) { -1 } else { Digest(xs) + n };
                }
                """),
            ["walk"] = (true, (s, x, row, list, compared, digest) => $$"""
                pure F{{x}}(n: Integer): Integer
                  verify "{{row}}" { (0) == {{digest}} }
                {
                  let xs: {{s}} = {{list}};
                  let all: List<{{s}}> = [xs];
                  return if (all.count(e => e == {{compared}}) == 1 && all.count(e => {{compared}} != e) == 0) { Digest(xs) + n } else { -1 };
                }
                """),
            ["verify-expectation"] = (false, (s, x, row, list, compared, _) => $$"""
                pure F{{x}}(n: Integer): {{s}}
                  verify "{{row}}" { (0) == {{compared}} }
                {
                  return {{list}};
                }
                """),
            ["construct-expectation"] = (false, (_, x, row, list, compared, _) => $$"""
                pure F{{x}}(n: Integer): H
                  verify "{{row}}" { (0) == H { Xs: {{compared}} } }
                {
                  return H { Xs: {{list}} };
                }
                """),
        };

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var spelling in Spellings.Keys)
            foreach (var position in Positions.Keys)
                foreach (var element in Elements.Keys)
                    foreach (var slot in Slots)
                        data.Add(spelling, position, element, slot);
        return data;
    }

    [Fact]
    public void TheGrid_CrossesEveryAxis()
    {
        Assert.Equal(["Decimal", "Int32", "Int64", "Integer"], Numerics);
        Assert.Equal(5, Spellings.Count);
        Assert.Equal(14, Positions.Count);
        Assert.Equal(2 * (Numerics.Length + 4), Elements.Count);
        Assert.Equal(5 * 14 * 16 * 2, Cells().Count);
        var expected = Cells().Select(CellKey).Order(StringComparer.Ordinal);
        var actual = PartitionMethods()
            .SelectMany(method => CellData(method).GetData(method)
                ?? throw new InvalidOperationException("The cell provider returned no population."))
            .Select(CellKey).Order(StringComparer.Ordinal);
        Assert.Equal(expected, actual);
    }

    private static IEnumerable<MethodInfo> PartitionMethods()
    {
        // The other parent tests retain their own populations outside the partitioned cube.
        var original = typeof(ListSlotElementGridTests).GetMethod(nameof(ACell_PassesAndItsCounterpartFails),
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        if (original is not null)
        {
            CellData(original);
            yield return original;
        }
        foreach (var wrapper in GateProvenanceAudit.TestClasses()
            .Where(type => type.DeclaringType == typeof(ListSlotElementGridTests)))
        {
            var attributed = wrapper.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => method.GetCustomAttributes<FactAttribute>().Any()).ToArray();
            if (attributed.Length == 0) continue;
            Assert.True(wrapper.IsNestedPublic);
            var method = Assert.Single(attributed);
            CellData(method);
            yield return method;
        }
    }

    private static MemberDataAttribute CellData(MethodInfo method)
    {
        Assert.Equal(nameof(ACell_PassesAndItsCounterpartFails), method.Name);
        Assert.True(method.IsPublic && !method.IsStatic);
        var theory = Assert.IsType<TheoryAttribute>(Assert.Single(method.GetCustomAttributes<FactAttribute>()));
        Assert.Null(theory.Skip);
        Assert.Equal([typeof(string), typeof(string), typeof(string), typeof(string)],
            method.GetParameters().Select(parameter => parameter.ParameterType));
        var data = Assert.IsType<MemberDataAttribute>(Assert.Single(method.GetCustomAttributes<Xunit.Sdk.DataAttribute>()));
        Assert.False(data.DisableDiscoveryEnumeration);
        return data;
    }

    private static string CellKey(object[] row) => string.Join('\0', row.Cast<string>());

    private static IEnumerable<object[]> PositionCells(int partition)
    {
        var positions = Positions.Keys.Order(StringComparer.Ordinal).ToArray();
        return Cells().Where(row => Array.IndexOf(positions, (string)row[1]) % 4 == partition);
    }

    private static void ACell_PassesAndItsCounterpartFails(string spelling, string position, string element, string slot)
    {
        var (v, w, code) = Elements[element];
        var spell = Spellings[spelling];
        var (isDigest, render) = Positions[position];
        var s = slot == "alias" ? "Xs" : $"List<{element}>";
        var list = spell.List(v, w);
        var wrong = spell.Wrong(v, w);
        var module = $$"""
            module Probe.ListSlot

            shape P {
              X: Integer
            }

            union Status {
              Online
              Offline
            }

            type Mode: Status

            type Xs: List<{{element}}>

            shape H {
              Xs: {{s}}
            }

            pure Code(e: {{element}}): Integer
            {
              return {{code}};
            }

            pure Digest(xs: {{s}}): Integer
            {
              return xs.map(e => Code(e)).fold(0, acc => d => acc * 10 + d);
            }

            {{render(s, "Cell", "cell", list, list, spell.Digest)}}

            {{render(s, "Wrong", "wrong", wrong, list, spell.Digest)}}
            """;

        var wrongResult = !isDigest
            ? "wrong: Fail"
            : position is "comparison" or "not-equal" or "walk" ? "wrong: Fail -1" : $"wrong: Fail {spell.WrongDigest}";
        Assert.Equal(["cell: Pass", wrongResult], RunRows([module], withActual: isDigest));
    }

    /// <summary>The emitted constructor for each spelling in a
    /// <c>List&lt;Option&lt;Integer&gt;&gt;</c> slot: the type argument and
    /// each <c>None</c> element come from the slot.</summary>
    [Theory]
    [InlineData("[None]", "global::Trulic.Runtime.TrulicList.Of<global::Trulic.Runtime.Option<long>>(default(global::Trulic.Runtime.Option<long>))")]
    [InlineData("[None, None]", "global::Trulic.Runtime.TrulicList.Of<global::Trulic.Runtime.Option<long>>(default(global::Trulic.Runtime.Option<long>), default(global::Trulic.Runtime.Option<long>))")]
    [InlineData("List.Repeat(None, 3)", "global::Trulic.Runtime.TrulicList.Repeat<global::Trulic.Runtime.Option<long>>(default(global::Trulic.Runtime.Option<long>), 3)")]
    public void TheEmittedList_TakesTheSlotElementType(string list, string expected)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.ListSlot

            pure Make(n: Integer): List<Option<Integer>>
            {
              return {{list}};
            }
            """);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
        var returns = code.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("return global::Trulic.Runtime.TrulicList.", StringComparison.Ordinal))
            .ToList();
        Assert.Equal([$"return {expected};"], returns);
    }

    /// <summary>
    /// Two list builders compared with each other take ONE element type. The
    /// builder over a declared value gives it, not the builder over a
    /// constant, whose integer literal the binder types <c>Integer</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuilderPairs))]
    public void TwoBuilders_CompareAtOneElementType(string element, string left, string right)
    {
        var module = $$"""
            module Probe.ListSlot

            pure F(x: {{element}}): Boolean
              verify "equal" { (7) == true }
              verify "unequal" { (8) == false }
            {
              return {{left}} == {{right}};
            }
            """;
        Assert.Equal(["equal: Pass", "unequal: Pass"], RunRows([module], withActual: false));
    }

    public static TheoryData<string, string, string> BuilderPairs()
    {
        string[] constants = ["[7, 7, 7]", "List.Repeat(7, 3)"];
        string[] declared = ["[x, x, x]", "List.Repeat(x, 3)"];
        var data = new TheoryData<string, string, string>();
        foreach (var numeric in Numerics)
            foreach (var constant in constants)
                foreach (var value in declared)
                {
                    data.Add(numeric, constant, value);
                    data.Add(numeric, value, constant);
                }
        return data;
    }

    /// <summary>
    /// Two lists of constants compared with each other (#1145). The element
    /// types of the two sides join, and a hole that no element fills takes
    /// <c>Integer</c>: <c>[None] == [Some(1)]</c> compares as
    /// <c>List&lt;Option&lt;Integer&gt;&gt;</c>, and <c>[] == []</c> as
    /// <c>List&lt;Integer&gt;</c>.
    /// <para>
    /// Each family holds spellings whose types join. <c>Integer</c> and
    /// <c>Decimal</c> are two families: two numbers join only when their types
    /// are the same, as the scalar rule asks (TRULIC2116). The oracle is the
    /// value written beside each spelling, so two spellings are equal when
    /// their values are. A cell crosses two spellings of a family, the
    /// operator (<c>==</c>, <c>!=</c>) and the position. Three positions hold
    /// the comparison (a <c>return</c>, an <c>if</c> branch, a callback); two
    /// put the left operand in a branch, where the other branch is <c>[]</c>
    /// (an <c>if</c>, a <c>match</c>). The row <c>cell</c> expects the oracle
    /// and must pass; the row <c>wrong</c> expects the other Boolean and must
    /// fail. <see cref="TwoListsThatDoNotJoin_AreRefused"/> holds the pairs that
    /// do not join.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, (string List, string Value)[]> ConstantFamilies =
        new(StringComparer.Ordinal)
        {
            ["integer"] =
            [
                ("[]", ""), ("[1]", "1"), ("[1, 2]", "1,2"), ("List.Repeat(1, 2)", "1,1"),
            ],
            ["decimal"] =
            [
                ("[]", ""), ("[1.5]", "1.5"), ("[1.5, 2.5]", "1.5,2.5"), ("List.Repeat(1.5, 2)", "1.5,1.5"),
            ],
            ["option"] =
            [
                ("[]", ""), ("[None]", "N"), ("[None, None]", "N,N"), ("List.Repeat(None, 2)", "N,N"),
                ("[Some(1)]", "S1"), ("[None, Some(1)]", "N,S1"),
            ],
            ["option-decimal"] =
            [
                ("[]", ""), ("[None]", "N"), ("[Some(1.5)]", "S1.5"),
            ],
            ["nested"] =
            [
                ("[]", ""), ("[[]]", "[]"), ("[[], []]", "[],[]"), ("List.Repeat([], 2)", "[],[]"),
                ("[[None]]", "[N]"), ("[[Some(1)]]", "[S1]"), ("[[None, Some(2)]]", "[N,S2]"),
            ],
        };

    /// <summary>The positions of a comparison of <c>l</c> and <c>r</c> with
    /// the operator <c>op</c>. Each row runs with <c>n</c> = 0.</summary>
    private static readonly Dictionary<string, Func<string, string, string, string>> ConstantPositions =
        new(StringComparer.Ordinal)
        {
            ["return"] = (l, op, r) => $"return {l} {op} {r} && n == 0;",
            ["if-branch"] = (l, op, r) => $"return if (n == 0) {{ {l} {op} {r} }} else {{ false }};",
            ["walk"] = (l, op, r) => $"return [n].count(e => {l} {op} {r} && e == 0) == 1;",
            ["if-operand"] = (l, op, r) => $"return (if (n == 0) {{ {l} }} else {{ [] }}) {op} {r};",
            ["match-operand"] = (l, op, r) => $"return (match n {{\n    0 => {l}\n    _ => []\n  }}) {op} {r};",
        };

    public static TheoryData<string, string, string, string> ConstantPairs()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (family, spellings) in ConstantFamilies)
            foreach (var (left, _) in spellings)
                foreach (var (right, _) in spellings)
                    foreach (var position in ConstantPositions.Keys)
                        data.Add(family, left, right, position);
        return data;
    }

    [Fact]
    public void TheConstantGrid_CrossesEveryAxis()
    {
        Assert.Equal([4, 4, 6, 3, 7], ConstantFamilies.Values.Select(family => family.Length));
        Assert.Equal(5, ConstantPositions.Count);
        Assert.Equal((16 + 16 + 36 + 9 + 49) * 5, ConstantPairs().Count);
    }

    [Theory]
    [MemberData(nameof(ConstantPairs))]
    public void TwoConstantLists_CompareAtTheJoinedType(string family, string left, string right, string position)
    {
        var values = ConstantFamilies[family].ToDictionary(entry => entry.List, entry => entry.Value, StringComparer.Ordinal);
        var equal = values[left] == values[right];
        string Row(string name, string op, bool expected) => $$"""
            pure {{name}}(n: Integer): Boolean
              verify "cell" { (0) == {{(expected ? "true" : "false")}} }
              verify "wrong" { (0) == {{(expected ? "false" : "true")}} }
            {
              {{ConstantPositions[position](left, op, right)}}
            }
            """;
        var module = $$"""
            module Probe.ListSlot

            {{Row("Equal", "==", equal)}}

            {{Row("Unequal", "!=", !equal)}}
            """;
        Assert.Equal(
            ["cell: Pass", "wrong: Fail", "cell: Pass", "wrong: Fail"],
            RunRows([module], withActual: false));
    }

    /// <summary>
    /// These pairs of lists whose element types do not join are refused by
    /// <c>TRULIC2116</c> (#1154, #1167). Each pair is checked in both orders.
    /// </summary>
    [Theory]
    [InlineData("[0]", "[None]", "none")]
    [InlineData("[None]", "[0]", "none")]
    [InlineData("[1]", "[Some(1)]", "structure")]
    [InlineData("[Some(1)]", "[1]", "structure")]
    [InlineData("[1]", "[1.5]", "scalar")]
    [InlineData("[1.5]", "[1]", "scalar")]
    [InlineData("[[1]]", "[[], [1.5]]", "nested")]
    [InlineData("[[], [1.5]]", "[[1]]", "nested")]
    [InlineData("[a]", "[b]", "scalar")]
    [InlineData("[b]", "[a]", "scalar")]
    public void TwoListsThatDoNotJoin_AreRefused(string left, string right, string reason)
    {
        var module = $$"""
            module Probe.ListSlot

            pure F(a: Integer, b: Decimal): Boolean
              verify "row" { (1, 1.5) == false }
            {
              return {{left}} == {{right}};
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        var diagnostic = Assert.Single(analysis.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.MismatchedScalarEquality);
        var reversed = left.Contains("1.5", StringComparison.Ordinal) || left == "[b]";
        var (leftLeaf, rightLeaf) = reversed ? ("Decimal", "Integer") : ("Integer", "Decimal");
        var message = reason switch
        {
            "none" => "`None` can compare only with an `Option` value. The other operand has type `Integer`.",
            "structure" when left.Contains("Some", StringComparison.Ordinal) =>
                "`List<Option<Integer>> == List<Integer>` is not an equality this language defines. Its element types `Option<Integer>` and `Integer` do not have one equality. Bring both element values to one type first, then compare.",
            "structure" => "`List<Integer> == List<Option<Integer>>` is not an equality this language defines. Its element types `Integer` and `Option<Integer>` do not have one equality. Bring both element values to one type first, then compare.",
            "nested" => $"`List<List<{leftLeaf}>> == List<List<{rightLeaf}>>` is not an equality this language defines. Its element equality `{leftLeaf} == {rightLeaf}` is not defined. Bring both element values to one type first, then compare.",
            _ => $"`List<{leftLeaf}> == List<{rightLeaf}>` is not an equality this language defines. Its element equality `{leftLeaf} == {rightLeaf}` is not defined. Bring both element values to one type first, then compare.",
        };
        Assert.Equal(message, diagnostic.Message);
    }

    public static TheoryData<string, string, string> NoneBranchCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var branch in new[]
                 {
                     "if (true) { None } else { 0 }",
                     "match a {\n  0 => None\n  _ => 0\n}",
                 })
        foreach (var order in new[] { "left", "right" })
        foreach (var envelope in new[] { "direct", "list", "option-payload", "list-option-payload" })
            data.Add(branch, order, envelope);
        return data;
    }

    [Fact]
    public void TheNoneBranchCube_HasEveryCell()
    {
        var cells = NoneBranchCells();
        Assert.Equal(16, cells.Count);
        Assert.Equal(8, cells.Count(cell => ((string)cell[0]).StartsWith("if", StringComparison.Ordinal)));
        Assert.Equal(8, cells.Count(cell => ((string)cell[0]).StartsWith("match", StringComparison.Ordinal)));
        Assert.Equal(8, cells.Count(cell => (string)cell[1] == "left"));
        Assert.Equal(8, cells.Count(cell => (string)cell[1] == "right"));
        foreach (var envelope in new[] { "direct", "list", "option-payload", "list-option-payload" })
            Assert.Equal(4, cells.Count(cell => (string)cell[2] == envelope));
        Assert.Equal(cells.Count, cells.Select(cell => string.Join("/", cell)).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(NoneBranchCells))]
    public void NoneInABranch_IsRefusedAtEveryComparedContainerDepth(
        string branch, string order, string envelope)
    {
        var (branched, control) = envelope switch
        {
            "direct" => (branch, "0"),
            "list" => ($"[{branch}]", "[0]"),
            "option-payload" => ($"Some({branch})", "option"),
            "list-option-payload" => ($"[Some({branch})]", "options"),
            _ => throw new ArgumentOutOfRangeException(nameof(envelope)),
        };
        var comparison = order == "left"
            ? $"{branched} == {control}"
            : $"{control} == {branched}";
        var source = $$"""
            module Probe.NoneBranch

            pure F(a: Integer, option: Option<Integer>, options: List<Option<Integer>>): Boolean
              verify "zero" { (0, None, [None]) == false }
            {
              return {{comparison}};
            }
            """;

        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var diagnostic = Assert.Single(analysis.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.MismatchedScalarEquality);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "`None` can compare only with an `Option` value. The other operand has type `Integer`.",
            diagnostic.Message);
        Assert.Equal(6, diagnostic.Location.Line);
        Assert.Equal(10, diagnostic.Location.Column);
    }

    [Theory]
    [InlineData("if (true) { None } else { Some(0) }")]
    [InlineData("match a {\n  0 => None\n  _ => Some(0)\n}")]
    public void NoneInABranch_StaysLegalAtAnOptionSlot(string branch)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Probe.NoneBranchControl

            pure F(a: Integer, expected: Option<Integer>): Boolean
              verify "none" { (0, None) == true }
            {
              return {{branch}} == expected;
            }
            """)]).Diagnostics;

        Assert.DoesNotContain(diagnostics,
            diagnostic => diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.MismatchedScalarEquality);
    }

    [Theory]
    [InlineData("List.Repeat(None, 1)", "[0]")]
    [InlineData("[0]", "List.Repeat(None, 1)")]
    public void ListRepeatNone_AgainstANonOptionElement_IsRefused(string left, string right)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Probe.NoneRepeat

            pure F(a: Integer): Boolean
              verify "zero" { (0) == false }
            {
              return {{left}} == {{right}};
            }
            """)]);

        var diagnostic = Assert.Single(analysis.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.MismatchedScalarEquality);
        Assert.Equal(
            "`None` can compare only with an `Option` value. The other operand has type `Integer`.",
            diagnostic.Message);
    }

    [Fact]
    public void ListRepeatNone_StaysLegalAtAnOptionElementSlot()
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", """
            module Probe.NoneRepeatControl

            pure F(xs: List<Option<Integer>>): Boolean
              verify "none" { ([None]) == true }
            {
              return List.Repeat(None, 1) == xs;
            }
            """)]);

        Assert.Equal("clean", outcome.Render());
    }

    /// <summary>The scalar rule the list join follows: an <c>Integer</c>
    /// constant and a <c>Decimal</c> constant do not compare.</summary>
    [Fact]
    public void AnIntegerAndADecimalConstant_DoNotCompare()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe.ListSlot

            pure F(n: Integer): Boolean
              verify "row" { (0) == false }
            {
              return 1 == 1.5 && n == 0;
            }
            """)]);
        Assert.Equal(
            ["TRULIC2116: `Integer == Decimal` is not an equality this language defines. An `Integer` and a `Decimal` are different declared types, and this language compares only identical ones. The numeric widenings apply where a value fills a slot, not at an equality. Bring both sides to one type first — a `let` takes an annotation — then compare."],
            analysis.Diagnostics
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList());
    }

    /// <summary>
    /// A list builder at a list element argument of an intrinsic (<c>add</c>,
    /// <c>contains</c>) takes the receiver's element type.
    /// </summary>
    [Theory]
    [InlineData("List<List<Option<Integer>>>", "xs.add([None]) == [[None]]")]
    [InlineData("List<List<Option<Integer>>>", "xs.add(List.Repeat(None, 1)) == [[None]]")]
    [InlineData("List<List<Integer>>", "xs.add(List.Repeat(0, 1)) == [[0]]")]
    [InlineData("List<List<Integer>>", "xs.add([0]).contains(List.Repeat(0, 1))")]
    [InlineData("List<List<Option<Integer>>>", "xs.add([None]).contains([None])")]
    public void AListAtAnIntrinsicElementArgument_TakesTheReceiversElementType(string type, string body)
    {
        var module = $$"""
            module Probe.ListSlot

            pure F(xs: {{type}}): Boolean
              verify "row" { ([]) == true }
            {
              return {{body}};
            }
            """;
        Assert.Equal(["row: Pass"], RunRows([module], withActual: false));
    }

    /// <summary>
    /// An element of a foreign type keeps its declaration when a module
    /// declares a type of the same name. <c>Holder.Value</c> is a
    /// <c>Probe.Foreign.P</c>, and the local <c>P</c> is another type.
    /// </summary>
    [Theory]
    [InlineData("[h.Value] == [h.Value]", "true")]
    [InlineData("List.Repeat(h.Value, 2) == [h.Value, h.Value]", "true")]
    [InlineData("[h.Value] == List.Repeat(h.Value, 2)", "false")]
    public void AForeignElement_KeepsItsDeclaration(string comparison, string expected)
    {
        const string foreign = """
            module Probe.Foreign

            shape P {
              X: Integer
            }

            shape Holder {
              Value: P

              example E {
                Value: P { X: 1 }
              }
            }
            """;
        var local = $$"""
            module Probe.Local

            import Probe.Foreign { Holder }

            shape P {
              Y: String
            }

            pure F(h: Holder): Boolean
              verify "row" { (Holder.E) == {{expected}} }
            {
              return {{comparison}};
            }
            """;
        Assert.Equal(["row: Pass"], RunRows([foreign, local], withActual: false));
    }

    /// <summary>
    /// An <c>if</c> whose two branches are <c>None</c> is still evaluated in a
    /// list: its condition runs, so an overflow in it stops the row.
    /// </summary>
    [Theory]
    [InlineData("let", "[if (n + 1 > 0) { None } else { None }, None]")]
    [InlineData("let", "List.Repeat(if (n + 1 > 0) { None } else { None }, 2)")]
    [InlineData("return", "[if (n + 1 > 0) { None } else { None }, None]")]
    [InlineData("return", "List.Repeat(if (n + 1 > 0) { None } else { None }, 2)")]
    public void AnIfOfNoneInAList_EvaluatesItsCondition(string position, string list)
    {
        var body = position == "let"
            ? $"let xs: List<Option<Integer>> = {list};\n  return xs.length;"
            : "return Make(n).length;";
        var module = $$"""
            module Probe.ListSlot

            pure Make(n: Integer): List<Option<Integer>>
            {
              return {{list}};
            }

            pure F(n: Integer): Integer
              verify "small" { (0) == 2 }
              verify "overflow" { (9223372036854775807) == 2 }
            {
              {{body}}
            }
            """;
        Assert.Equal(
            ["small: Pass", "overflow: Unverified Arithmetic operation resulted in an overflow."],
            RunRows([module], withActual: false));
    }

    /// <summary>Each host error of a program that analysis accepts, as
    /// <c>code: message</c>, sorted.</summary>
    private static List<string> HostErrors(IReadOnlyList<string> sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the cell:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ListSlotGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        return [.. compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => $"{d.Id}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")
            .OrderBy(line => line, StringComparer.Ordinal)];
    }

    internal static List<string> RunRows(IReadOnlyList<string> sources, bool withActual)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the cell:\n" + string.Join("\n", errors));

        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ListSlotGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The cell did not compile");

        return EmittedManifest.EntriesIn(Assembly.Load(peStream.ToArray()))
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                var row = entry.Name.Split('_')[^1];
                return context.Outcome switch
                {
                    VerifyOutcome.Pass => $"{row}: Pass",
                    VerifyOutcome.Fail when withActual => $"{row}: Fail {context.Actual}",
                    VerifyOutcome.Fail => $"{row}: Fail",
                    _ => $"{row}: {context.Outcome} {context.Message}",
                };
            })
            .ToList();
    }

    public sealed class Position0
    {
        public static IEnumerable<object[]> Cells() => PositionCells(0);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_PassesAndItsCounterpartFails(string spelling, string position, string element, string slot) =>
            ListSlotElementGridTests.ACell_PassesAndItsCounterpartFails(spelling, position, element, slot);
    }

    public sealed class Position1
    {
        public static IEnumerable<object[]> Cells() => PositionCells(1);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_PassesAndItsCounterpartFails(string spelling, string position, string element, string slot) =>
            ListSlotElementGridTests.ACell_PassesAndItsCounterpartFails(spelling, position, element, slot);
    }

    public sealed class Position2
    {
        public static IEnumerable<object[]> Cells() => PositionCells(2);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_PassesAndItsCounterpartFails(string spelling, string position, string element, string slot) =>
            ListSlotElementGridTests.ACell_PassesAndItsCounterpartFails(spelling, position, element, slot);
    }

    public sealed class Position3
    {
        public static IEnumerable<object[]> Cells() => PositionCells(3);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_PassesAndItsCounterpartFails(string spelling, string position, string element, string slot) =>
            ListSlotElementGridTests.ACell_PassesAndItsCounterpartFails(spelling, position, element, slot);
    }
}
