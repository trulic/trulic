namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An equality between a value of an alias and a value the alias constructs,
/// <c>x == A(v)</c> (#1141). The constructed value has the alias type, so the
/// host gives one type to both operands, at the top level and inside a
/// callback.
/// <para>
/// The grid crosses the base of the alias, the position, the operator and the
/// side of the constructed value. Each cell is a module with two rows. The row
/// <c>cell</c> must pass. The row <c>wrong</c> gives the other value as input
/// against the same expectation, and must fail. The axes are hand-kept;
/// <see cref="TheGrid_CrossesEveryAxis"/> pins the size of each axis.
/// </para>
/// </summary>
public sealed class AliasEqualityGridTests
{
    /// <summary>The bases: the type, a value <c>v</c> and another value
    /// <c>w</c>. The base <c>rejecting</c> is an alias with a check, whose
    /// call can reject.</summary>
    private static readonly Dictionary<string, (string Base, string V, string W)> Bases =
        new(StringComparer.Ordinal)
        {
            ["union"] = ("Status", "Status.Draft", "Status.Live"),
            ["Integer"] = ("Integer", "7", "8"),
            ["String"] = ("String", "\"a\"", "\"b\""),
            ["shape"] = ("P", "P { X: 1 }", "P { X: 2 }"),
            ["rejecting"] = ("Integer\n  check value > 0 rejects InvalidPositive(\"must be positive\")", "7", "8"),
        };

    private static readonly string[] Positions = ["top", "walk"];

    private static readonly string[] Operators = ["==", "!="];

    private static readonly string[] Sides = ["right", "left"];

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var kind in Bases.Keys)
            foreach (var position in Positions)
                foreach (var op in Operators)
                    foreach (var side in Sides)
                        data.Add(kind, position, op, side);
        return data;
    }

    [Fact]
    public void TheGrid_CrossesEveryAxis() =>
        Assert.Equal(5 * 2 * 2 * 2, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_PassesAndItsCounterpartFails(string kind, string position, string op, string side)
    {
        var (baseType, v, w) = Bases[kind];
        string Compare(string operand) =>
            side == "right" ? $"{operand} {op} A({v})" : $"A({v}) {op} {operand}";
        var function = position == "top"
            ? $$"""
                pure F(a: A): Boolean
                  verify "cell" { (A({{v}})) == {{(op == "==" ? "true" : "false")}} }
                  verify "wrong" { (A({{w}})) == {{(op == "==" ? "true" : "false")}} }
                {
                  return {{Compare("a")}};
                }
                """
            : $$"""
                pure F(o: List<A>): Integer
                  verify "cell" { ([A({{v}}), A({{w}}), A({{v}})]) == {{(op == "==" ? 2 : 1)}} }
                  verify "wrong" { ([A({{w}}), A({{w}}), A({{v}})]) == {{(op == "==" ? 2 : 1)}} }
                {
                  return o.count(x => {{Compare("x")}});
                }
                """;
        var module = $$"""
            module Probe.AliasEquality

            union Status {
              Draft
              Live
            }

            shape P {
              X: Integer
            }

            type A: {{baseType}}

            {{function}}
            """;
        Assert.Equal(["cell: Pass", "wrong: Fail"], ListSlotElementGridTests.RunRows([module], withActual: false));
    }
}
