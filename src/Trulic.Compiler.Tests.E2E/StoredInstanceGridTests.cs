using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A stored instance of a generic declaration lands at another instance of
/// it when each type argument is the same or an alias at its base, and
/// nothing narrows (§3.9). The grid crosses the declaration (a shape, an
/// entity and a union with an inline case), the relation of the value's type
/// argument to the slot's, what holds the instance (nothing, a <c>List</c>,
/// an <c>Option</c>, or a list a <c>let</c> builds and a later use reads),
/// and the position of the slot. A legal cell analyses clean, compiles and
/// passes every row; a refused cell is one <c>TRULIC2146</c> at the value.
/// The axes are hand-kept, and <see cref="TheGrid_CrossesEveryAxis"/> pins
/// each one's size. <c>StoredInstanceLandingE2ETests</c> holds the wider
/// steps (a case, a widening) and the named forms of #1480.
/// </summary>
public sealed class StoredInstanceGridTests
{
    /// <summary>The declarations: the type over <c>{0}</c> and a value over
    /// the argument's literal <c>{0}</c>.</summary>
    private static readonly Dictionary<string, (string Type, string Value)> Declarations = new(StringComparer.Ordinal)
    {
        ["shape"] = ("Gen<{0}>", "Gen {{ A: {0}, B: {0} }}"),
        ["entity"] = ("Ent<{0}>", "Ent {{ Id: {0}, B: {0} }}"),
        ["union"] = ("Var<{0}>", "Var.Both {{ A: {0}, B: {0} }}"),
    };

    /// <summary>The relations: the value's type argument and the slot's, and
    /// whether the pair lands.</summary>
    private static readonly Dictionary<string, (string Value, string Slot, bool Lands)> Relations = new(StringComparer.Ordinal)
    {
        ["same"] = ("Integer", "Integer", true),
        ["alias-to-base"] = ("UserId", "Integer", true),
        ["base-to-alias"] = ("Integer", "UserId", false),
        ["unrelated"] = ("Integer", "String", false),
    };

    /// <summary>A literal of each type argument.</summary>
    private static readonly Dictionary<string, string> Literals = new(StringComparer.Ordinal)
    {
        ["Integer"] = "1",
        ["UserId"] = "1",
        ["String"] = "\"1\"",
    };

    /// <summary>What holds the instance: the stored type and its value over
    /// the instance <c>{0}</c>, and whether a <c>let</c> builds the list
    /// from a stored instance before the position reads it.</summary>
    private static readonly Dictionary<string, (string Type, string Value, bool Let)> Holders = new(StringComparer.Ordinal)
    {
        ["bare"] = ("{0}", "{0}", false),
        ["list"] = ("List<{0}>", "[{0}]", false),
        ["option"] = ("Option<{0}>", "Some({0})", false),
        ["let-built-list"] = ("List<{0}>", "[{0}]", true),
    };

    /// <summary>
    /// The positions. Each writes the function <c>F</c> from the parameter
    /// type <c>P</c>, the slot type <c>S</c>, the row's input <c>v</c>, the
    /// slot's spelling of it <c>s</c>, a statement before the read and the
    /// read itself, and gives the source the message names. <c>@</c> marks
    /// where a refusal points.
    /// </summary>
    private static readonly Dictionary<string, (Func<string, string, string, string, string, string, string> Function, string Source)> Positions =
        new(StringComparer.Ordinal)
        {
            ["return"] = ((p, s, v, e, before, read) => $$"""
                pure F(src: {{p}}): {{s}}
                  verify "cell" { ({{v}}) == {{e}} }
                {
                  {{before}}return @{{read}};
                }
                """, ""),
            ["argument"] = ((p, s, v, e, before, read) => $$"""
                pure F(src: {{p}}): {{s}}
                  verify "cell" { ({{v}}) == {{e}} }
                {
                  {{before}}return Take(@{{read}});
                }
                """, " by parameter 'v' of function 'Take'"),
            ["field"] = ((p, s, v, e, before, read) => $$"""
                pure F(src: {{p}}): Box
                  verify "cell" { ({{v}}) == Box { V: {{e}} } }
                {
                  {{before}}return Box { V: @{{read}} };
                }
                """, " by field 'V' of 'Box'"),
            ["row-expectation"] = ((p, s, v, e, before, read) => $$"""
                pure F(): {{s}}
                  verify "cell" { () == @Src() }
                {
                  return {{e}};
                }
                """, ""),
        };

    /// <summary>The cells the grid leaves out, with the reason: a row's
    /// expected value holds no <c>let</c>, so a list a <c>let</c> builds has
    /// no row expectation.</summary>
    private static bool IsOmitted(string holder, string position) =>
        holder == "let-built-list" && position == "row-expectation";

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var declaration in Declarations.Keys)
            foreach (var relation in Relations.Keys)
                foreach (var holder in Holders.Keys)
                    foreach (var position in Positions.Keys.Where(position => !IsOmitted(holder, position)))
                        data.Add(declaration, relation, holder, position);
        return data;
    }

    /// <summary>The grid's sample on a pull request (<see cref="GridSample"/>).
    /// The core is the declaration and the relation, crossed in full; the
    /// holder and the position are contexts.</summary>
    internal static readonly GridSample.Axes Axes = new([0, 1], 2, 3);

    [Fact]
    public void TheGrid_CrossesEveryAxis()
    {
        Assert.Equal(3, Declarations.Count);
        Assert.Equal(4, Relations.Count);
        Assert.Equal(4, Holders.Count);
        Assert.Equal(4, Positions.Count);
        // The let-built list at a row expectation, for every declaration and
        // relation, is omitted (IsOmitted).
        Assert.Equal(3 * 4 * (4 * 4 - 1), Cells().Count);
        // Two of the four relations land, in every other cell.
        Assert.Equal(3 * 2 * (4 * 4 - 1), Cells().Count(cell => Relations[(string)cell[1]].Lands));
    }

    /// <summary>The module of a cell, with <c>@</c> still in it.</summary>
    private static string Marked(string declaration, string relation, string holder, string position, bool lands)
    {
        var (instanceType, instanceValue) = Declarations[declaration];
        var (valueArgument, slotArgument, _) = Relations[relation];
        var (holderType, holderValue, let) = Holders[holder];
        // A legal cell writes `1` on both sides, so its rows pass; a refused
        // one writes each side's own literal, so only the slot rule refuses it.
        var valueLiteral = lands ? "1" : Literals[valueArgument];
        var slotLiteral = lands ? "1" : Literals[slotArgument];
        string Instance(string argument) => string.Format(CultureInfo.InvariantCulture, instanceType, argument);
        string InstanceValue(string literal) => string.Format(CultureInfo.InvariantCulture, instanceValue, literal);
        string Held(string format, string inner) => string.Format(CultureInfo.InvariantCulture, format, inner);
        var stored = Held(holderType, Instance(valueArgument));
        var slot = Held(holderType, Instance(slotArgument));
        var storedValue = Held(holderValue, InstanceValue(valueLiteral));
        var slotValue = Held(holderValue, InstanceValue(slotLiteral));
        // A let-built list holds the stored instance the function takes.
        var parameter = let ? Instance(valueArgument) : stored;
        var input = let ? InstanceValue(valueLiteral) : storedValue;
        var (before, read) = let ? ("let held = [src];\n  ", "held") : ("", "src");
        return $$"""
            module Grid.Instance
            type UserId: Integer
            shape Gen<T> { A: T, B: T }
            entity Ent<T> { Id: T, B: T }
            union Var<T> {
              Both(A: T, B: T)
              Nope
            }
            shape Box { V: {{slot}} }
            pure Take(v: {{slot}}): {{slot}}
              verify "take" { ({{slotValue}}) == {{slotValue}} }
            {
              return v;
            }
            pure Src(): {{stored}}
              verify "src" { () == {{storedValue}} }
            {
              return {{storedValue}};
            }
            {{Positions[position].Function(parameter, slot, input, slotValue, before, read)}}
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    internal static void ACell_IsRefusedAtTheValueOrRuns(string declaration, string relation, string holder, string position)
    {
        var (valueArgument, slotArgument, lands) = Relations[relation];
        var (at, _, module) = StoredContainerScalarGridTests.Unmark(Marked(declaration, relation, holder, position, lands));
        if (lands)
        {
            Assert.Equal(["take: Pass", "src: Pass", "cell: Pass"], ListSlotElementGridTests.RunRows([module], withActual: true));
            return;
        }
        var refusal = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var instanceType = Declarations[declaration].Type;
        var holderType = Holders[holder].Type;
        var instance = string.Format(CultureInfo.InvariantCulture, instanceType, valueArgument);
        var value = string.Format(CultureInfo.InvariantCulture, holderType, instance);
        var slot = string.Format(CultureInfo.InvariantCulture, holderType,
            string.Format(CultureInfo.InvariantCulture, instanceType, slotArgument));
        Assert.Equal(DiagnosticCodes.GenericTypeArgumentMismatch, refusal.Code);
        Assert.Equal(at, (refusal.Location.Line, refusal.Location.Column));
        Assert.Equal(
            $"A value of type `{value}` cannot fill the `{slot}` slot required here{Positions[position].Source}: the type "
            + $"argument `{valueArgument}` of `{instance}` does not convert to `{slotArgument}`, and a type argument converts "
            + $"only to its base, to a union it is a case of, or to a wider number. Build the value as a `{slot}`, or declare "
            + $"the slot as `{value}`.",
            refusal.Message);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part0
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredInstanceGridTests.Cells(), StoredInstanceGridTests.Axes), 0);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string declaration, string relation, string holder, string position) =>
            StoredInstanceGridTests.ACell_IsRefusedAtTheValueOrRuns(declaration, relation, holder, position);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part1
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredInstanceGridTests.Cells(), StoredInstanceGridTests.Axes), 1);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string declaration, string relation, string holder, string position) =>
            StoredInstanceGridTests.ACell_IsRefusedAtTheValueOrRuns(declaration, relation, holder, position);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part2
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredInstanceGridTests.Cells(), StoredInstanceGridTests.Axes), 2);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string declaration, string relation, string holder, string position) =>
            StoredInstanceGridTests.ACell_IsRefusedAtTheValueOrRuns(declaration, relation, holder, position);
    }

    [GridPart]
    public sealed class ACell_IsRefusedAtTheValueOrRuns_Part3
    {
        public static IEnumerable<object[]> Cells() =>
            GridPartition.Of(GridSample.Of(StoredInstanceGridTests.Cells(), StoredInstanceGridTests.Axes), 3);

        [Theory]
        [MemberData(nameof(Cells))]
        public void ACell_IsRefusedAtTheValueOrRuns(string declaration, string relation, string holder, string position) =>
            StoredInstanceGridTests.ACell_IsRefusedAtTheValueOrRuns(declaration, relation, holder, position);
    }
}
