using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value whose arithmetic holds a <c>rounded</c> term or a <c>/</c> (#749),
/// alone and inside a list, an option, a callback result and the step of a
/// <c>fold</c> or a <c>reduce</c>, at every governed scalar slot
/// (<see cref="ScalarSlotFit.GovernedNames"/>): at a return, a call argument,
/// a <c>let</c> that is returned, a <c>let</c> that is rounded again, and a
/// call argument in a function that returns another type. The binder types
/// both terms as the host does, in the typed table (<c>TypedModule.TypeOf</c>).
/// <para>
/// The oracle is the host, read independently of the rules: each program is
/// emitted and compiled whatever analysis says. Analysis refuses exactly
/// where the host refuses, with TRULIC2115 or, for a direct division at an
/// integer slot, TRULIC2076, and is silent where the host compiles.
/// </para>
/// </summary>
public class RoundedResultSlotGridTests
{
    /// <summary>The value axis: each kind of result the rounding and
    /// division rules tell apart, alone, inside a sum and among the results
    /// of a branch, a <c>match</c> arm's own binder among them. It is
    /// hand-kept, read off <c>Rounding.ResultIsWhole</c> and
    /// the typed table (<c>TypedModule.TypeOf</c>), and nothing enumerates it: a
    /// value form those rules type differently and that is missing here is
    /// never compiled against the host. <c>Plain</c> is a value of the same
    /// shape with no rounding and no <c>/</c>, of the type the host gives the
    /// value. The position axis is hand-kept too.</summary>
    private static readonly (string Id, string Value, string Plain)[] Values =
    [
        ("whole-of-decimal", "d rounded HalfUp to 0", "n"),
        ("whole-grid-of-integer", "n rounded HalfUp by 10", "n"),
        ("whole-grid-of-int32", "k rounded HalfUp by 10", "n"),
        ("whole-grid-of-decimal", "d rounded HalfUp by 10", "d"),
        ("places", "d rounded HalfUp to 2", "d"),
        ("fractional-grid-of-integer", "n rounded HalfUp by 0.3", "d"),
        ("quotient", "n / 4", "d"),
        ("rounded-quotient", "n / 4 rounded Floor to 0", "n"),
        ("whole-term-in-sum", "n + (d rounded HalfUp to 0)", "n + n"),
        ("places-term-in-sum", "n + (d rounded HalfUp to 2)", "n + d"),
        ("quotient-in-sum", "n + d / 2", "n + d"),
        ("whole-grid-of-mixed-branch", "(if (n > 0) { n } else { k }) rounded HalfUp by 10", "n"),
        ("mixed-branch-of-whole-term", "if (n > 0) { k } else { d rounded HalfUp to 0 }", "if (n > 0) { k } else { n }"),
        ("mixed-branch-of-places-term", "if (n > 0) { k } else { d rounded HalfUp to 2 }", "if (n > 0) { k } else { d }"),
        ("arm-binder-branch-of-whole-term", "match o { Some(j) => j, None => d rounded HalfUp to 0 }", "match o { Some(j) => j, None => n }"),
        ("whole-grid-of-arm-binder-branch", "(match o { Some(j) => j, None => n }) rounded HalfUp by 10", "n"),
    ];

    /// <summary>The position axis. A banded <c>let</c> rounds the name again,
    /// so the type the <c>let</c> infers decides the outer result. An
    /// argument in a function that returns an <c>Int32</c> or a
    /// <c>Boolean</c> takes the width of its own slot, not of that
    /// return.</summary>
    private static readonly string[] Positions =
        ["return", "argument", "let", "banded-let", "argument-in-int32-function", "argument-in-boolean-function"];

    /// <summary>The body of <c>F</c> with the value at a position, and the
    /// type <c>F</c> returns.</summary>
    private static (string Body, string Returns) At(string position, string expression, string slotType) => position switch
    {
        "return" => ($"return {expression};", slotType),
        "argument" => ($"return Echo({expression});", slotType),
        "let" => ($"let m = {expression};\n  return m;", slotType),
        "banded-let" => ($"let m = {expression};\n  return m rounded HalfUp by 10;", slotType),
        "argument-in-int32-function" => ($"let m = Echo({expression});\n  return k;", "Int32"),
        "argument-in-boolean-function" => ($"let m = Echo({expression});\n  return true;", "Boolean"),
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    private static readonly HashSet<string> SlotCodes =
        new(StringComparer.Ordinal) { DiagnosticCodes.ScalarSlotTypeMismatch, DiagnosticCodes.DivisionResultRequiresExplicitRounding };

    [Theory]
    [MemberData(nameof(Cells))]
    public void ARoundedOrDividedValue_FitsASlotExactlyWhereTheHostAccepts(string value, string position, string slot)
    {
        var expression = Values.Single(entry => entry.Id == value).Value;
        var (body, returns) = At(position, expression, slot);
        var module = TrulicParser.Parse($$"""
            module Test.RoundedSlot

            pure Echo(v: {{slot}}): {{slot}} {
              return v;
            }

            pure F(n: Integer, k: Int32, d: Decimal, o: Option<Int32>): {{returns}} {
              {{body}}
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .ToList();
        var hostRefuses = HostRefuses(module);

        Assert.True(
            errors.All(SlotCodes.Contains) && (errors.Count > 0) == hostRefuses,
            $"`{expression}` at a `{slot}` slot ({position}): analysis gives [{string.Join(", ", errors)}], "
            + $"and the host {(hostRefuses ? "refuses" : "compiles")} it.");
    }

    /// <summary>The container axis: a value built from the rounded or
    /// divided value, which takes its type from it. The step of a
    /// <c>fold</c> or a <c>reduce</c> adds the value to the accumulator,
    /// whose type is the slot's for a literal seed and an <c>Int32</c> for
    /// a list of <c>k</c>.</summary>
    private static readonly (string Id, string Shape, string Slot)[] Containers =
    [
        ("list", "[{0}]", "List<{0}>"),
        ("option", "Some({0})", "Option<{0}>"),
        ("map-result", "[1].map(z => {0})", "List<{0}>"),
        ("fold-step", "[1].fold(0, acc => z => acc + ({0}))", "{0}"),
        ("reduce-step", "[k].reduce(acc => z => acc + ({0}))", "{0}"),
    ];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Analysis, bool Host)> Outcomes =
        new(StringComparer.Ordinal);

    /// <summary>
    /// A list, an option, a callback result or an accumulator built from a
    /// rounded value or a quotient has a type, since the binder types the
    /// rounded term and the quotient where they stand (#749). Analysis refuses it exactly where the
    /// host refuses it. Where the two disagree, they disagree the same way
    /// over a plain value of the type the host gives the rounded one: a
    /// container slot has gaps of its own that no rounding causes, such as two
    /// branch results of different widths inside a <c>Some</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(ContainerCells))]
    public void AValueBuiltFromARoundedOrDividedValue_IsTypedAsOneBuiltFromAPlainValue(
        string value, string container, string position, string slot)
    {
        var (_, rounded, plain) = Values.Single(entry => entry.Id == value);
        var (_, shape, slotShape) = Containers.Single(entry => entry.Id == container);
        var slotType = Format(slotShape, slot);
        var outcome = Outcome(Format(shape, rounded), position, slotType);
        var expected = Outcome(Format(shape, plain), position, slotType);

        Assert.True(
            outcome.Analysis == outcome.Host || outcome == expected,
            $"`{Format(shape, rounded)}` at a `{slotType}` slot ({position}): analysis "
            + $"{(outcome.Analysis ? "refuses" : "accepts")} it and the host {(outcome.Host ? "refuses" : "compiles")} it, "
            + $"where analysis {(expected.Analysis ? "refuses" : "accepts")} `{Format(shape, plain)}` "
            + $"and the host {(expected.Host ? "refuses" : "compiles")} it.");
    }

    private static string Format(string shape, string part) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, part);

    private static (bool Analysis, bool Host) Outcome(string expression, string position, string slotType)
    {
        var (body, returns) = At(position, expression, slotType);
        var source = $$"""
            module Test.RoundedSlot

            pure Echo(v: {{slotType}}): {{slotType}} {
              return v;
            }

            pure F(n: Integer, k: Int32, d: Decimal, o: Option<Int32>): {{returns}} {
              {{body}}
            }
            """;
        return Outcomes.GetOrAdd(source, text =>
        {
            var module = TrulicParser.Parse(text);
            var refused = SemanticAnalyzer.Analyze([module]).Diagnostics.Any(d =>
                d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
            return (refused, HostRefuses(module));
        });
    }

    /// <summary>Each family is the whole cross of its axes, every cell once:
    /// 16 values at 6 positions, and 16 values in 5 containers at the 5
    /// positions other than the banded <c>let</c>, each at the 16 governed
    /// scalar slots. A shorter axis or a wider filter fails here rather than
    /// running fewer cells.</summary>
    [Fact]
    public void EachFamily_IsTheWholeCrossOfItsAxes()
    {
        Assert.Equal(1_536, Distinct(Cells()));
        Assert.Equal(6_400, Distinct(ContainerCells()));

        static int Distinct(IEnumerable<object[]> cells) =>
            cells.Select(cell => string.Join("|", cell)).Distinct(StringComparer.Ordinal).Count();
    }

    public static TheoryData<string, string, string, string> ContainerCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (id, _, _) in Values)
            foreach (var (container, _, _) in Containers)
                foreach (var position in Positions.Where(position => position != "banded-let"))
                    foreach (var slot in ScalarSlotFit.GovernedNames.Order(StringComparer.Ordinal))
                        data.Add(id, container, position, slot);
        return data;
    }

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (id, _, _) in Values)
            foreach (var position in Positions)
                foreach (var slot in ScalarSlotFit.GovernedNames.Order(StringComparer.Ordinal))
                    data.Add(id, position, slot);
        return data;
    }

    private static bool HostRefuses(Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "RoundedSlot_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new System.IO.MemoryStream();
        return !compilation.Emit(stream).Success;
    }
}
