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
/// The grid crosses the spelling, the position of the slot and the element
/// type. Each cell is a module that analysis accepts, that compiles, and whose
/// one verify row passes with the length the spelling builds. A row that does
/// not pass shows its outcome and message.
/// </para>
/// <para>
/// The spelling <c>v</c> is the first value of the element type and <c>w</c>
/// the second. For <c>Option&lt;Integer&gt;</c>, <c>v</c> is <c>None</c>, so
/// the spellings one, two and repeat are <c>[None]</c>, <c>[None, None]</c>
/// and <c>List.Repeat(None, 3)</c>. A <c>None</c> element is legal only in a
/// list of an <c>Option</c>, so the other element types use a value.
/// </para>
/// <para>
/// The three axes are hand-kept, and no owner derives them. A slot, a
/// spelling or an element type that the language adds is not crossed until
/// an axis here names it. <see cref="TheGrid_CrossesEveryAxis"/> pins the size
/// of the cross, so an axis member that goes away fails.
/// </para>
/// </summary>
public sealed class ListSlotElementGridTests
{
    /// <summary>The spellings: the source over <c>v</c> and <c>w</c>, and the
    /// length the list has.</summary>
    private static readonly Dictionary<string, (Func<string, string, string> Source, int Length)> Spellings =
        new(StringComparer.Ordinal)
        {
            ["one"] = ((v, _) => $"[{v}]", 1),
            ["two"] = ((v, _) => $"[{v}, {v}]", 2),
            ["repeat"] = ((v, _) => $"List.Repeat({v}, 3)", 3),
            ["empty"] = ((_, _) => "[]", 0),
            ["mixed"] = ((v, w) => $"[{v}, {w}]", 2),
        };

    /// <summary>The element types, and the two values <c>v</c> and <c>w</c>.
    /// For <c>Decimal</c>, <c>v</c> is an integer literal, so the slot must
    /// widen it.</summary>
    private static readonly Dictionary<string, (string V, string W)> Elements =
        new(StringComparer.Ordinal)
        {
            ["Integer"] = ("7", "8"),
            ["Int32"] = ("7", "8"),
            ["Decimal"] = ("7", "1.5"),
            ["Option<Integer>"] = ("None", "Some(1)"),
            ["String"] = ("\"a\"", "\"b\""),
            ["P"] = ("P { X: 1 }", "P { X: 2 }"),
            ["Status"] = ("Status.Online", "Status.Offline"),
        };

    /// <summary>The positions of the slot. Each gives the functions of the
    /// module from the element type, the list and the length; the row is on
    /// <c>F</c>.</summary>
    private static readonly Dictionary<string, Func<string, string, int, string>> Positions =
        new(StringComparer.Ordinal)
        {
            ["let"] = (element, list, length) => $$"""
                pure F(n: Integer): Integer
                  verify "cell" { (0) == {{length}} }
                {
                  let xs: List<{{element}}> = {{list}};
                  return xs.length + n;
                }
                """,
            ["verify-argument"] = (element, list, length) => $$"""
                pure F(xs: List<{{element}}>): Integer
                  verify "cell" { ({{list}}) == {{length}} }
                {
                  return xs.length;
                }
                """,
            ["return"] = (element, list, length) => $$"""
                pure Make(n: Integer): List<{{element}}>
                {
                  return {{list}};
                }

                pure F(n: Integer): Integer
                  verify "cell" { (0) == {{length}} }
                {
                  return Make(n).length;
                }
                """,
            ["call-argument"] = (element, list, length) => $$"""
                pure Length(xs: List<{{element}}>): Integer
                {
                  return xs.length;
                }

                pure F(n: Integer): Integer
                  verify "cell" { (0) == {{length}} }
                {
                  return Length({{list}}) + n;
                }
                """,
            ["verify-expectation"] = (element, list, _) => $$"""
                pure F(n: Integer): List<{{element}}>
                  verify "cell" { (0) == {{list}} }
                {
                  return {{list}};
                }
                """,
            ["comparison"] = (element, list, length) => $$"""
                pure F(n: Integer): Boolean
                  verify "cell" { (0) == true }
                {
                  let xs: List<{{element}}> = {{list}};
                  return {{list}} == xs && xs == {{list}} && xs.length == {{length}} + n;
                }
                """,
        };

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var spelling in Spellings.Keys)
            foreach (var position in Positions.Keys)
                foreach (var element in Elements.Keys)
                    data.Add(spelling, position, element);
        return data;
    }

    [Fact]
    public void TheGrid_CrossesEveryAxis() =>
        Assert.Equal(5 * 6 * 7, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_EmitsAndItsRowPasses(string spelling, string position, string element)
    {
        var (v, w) = Elements[element];
        var (source, length) = Spellings[spelling];
        var functions = Positions[position](element, source(v, w), length);
        var module = $$"""
            module Probe.ListSlot

            shape P {
              X: Integer
            }

            union Status {
              Online
              Offline
            }

            {{functions}}
            """;

        Assert.Equal(["cell: Pass"], RunRows(module));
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

    private static List<string> RunRows(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the cell:\n" + string.Join("\n", errors));

        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, ["Probe.trulic"], config: null)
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
                return context.Outcome == VerifyOutcome.Pass
                    ? $"{entry.Name.Split('_')[^1]}: Pass"
                    : $"{entry.Name.Split('_')[^1]}: {context.Outcome} {context.Message} {context.Actual} {context.Expected}";
            })
            .ToList();
    }
}
