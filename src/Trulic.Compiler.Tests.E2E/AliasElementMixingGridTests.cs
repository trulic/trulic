using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Alias mixing (<c>TRULIC2093</c>, <c>TRULIC2094</c>) judges the element type
/// of a <c>List</c> and the payload type of an <c>Option</c>, at any depth
/// (#1151), through <c>AliasMixingAnalyzer.CheckComparison</c>.
/// <para>
/// The form axis is the operand readings of <c>CheckComparison</c>: a declared
/// container, and the three forms that take the type of the other operand
/// (<c>List.Repeat(…)</c>, a list literal and <c>Some(…)</c>). Each ordered
/// pair of one container kind is a cell, at depth one and at depth two
/// (<c>Option&lt;List&lt;E&gt;&gt;</c>). The relation axis is the §3.3
/// lattice: one alias, two distinct aliases, an alias and its base in each
/// order, and two aliases on one chain in each order.
/// </para>
/// <para>
/// The bare comparison <c>x == y</c> of the two element types is the oracle.
/// Two declared operands, or two forms, compare their elements as the bare
/// operands compare, and the message says "inside its operands". One form
/// against a declared operand converts each element of the form to the
/// declared element type. That conversion is refused only between two
/// distinct aliases, as a call argument is. A clean cell compiles and runs to
/// <c>true</c>.
/// </para>
/// <para>
/// Both axes are hand-kept, and nothing derives them. A new operand reading in
/// <c>CheckComparison</c> is not crossed here until a form names it, and a new
/// relation of the lattice is not crossed until a row names it.
/// </para>
/// </summary>
public sealed class AliasElementMixingGridTests
{
    /// <summary>The element type of each side, by relation.</summary>
    private static readonly Dictionary<string, (string Left, string Right)> Relations =
        new(StringComparer.Ordinal)
        {
            ["same"] = ("Price", "Price"),
            ["distinct"] = ("Price", "Money"),
            ["alias-base"] = ("Price", "Decimal"),
            ["base-alias"] = ("Decimal", "Price"),
            ["chain-down"] = ("Cheap", "Price"),
            ["chain-up"] = ("Price", "Cheap"),
        };

    /// <summary>
    /// The operand forms: the container kind they make, and the spelling over
    /// a side's names. <c>e</c> is the element value, <c>l</c> a declared
    /// <c>List</c>, <c>o</c> a declared <c>Option</c> and <c>n</c> a declared
    /// <c>Option&lt;List&lt;E&gt;&gt;</c>. A spelling that is not a bare name
    /// is a form that takes the other operand's type (<see cref="IsForm"/>).
    /// </summary>
    private static readonly Dictionary<string, (string Kind, string Spelling)> Forms =
        new(StringComparer.Ordinal)
        {
            ["declared-list"] = ("List", "{0}l"),
            ["repeat"] = ("List", "List.Repeat({0}e, 1)"),
            ["literal"] = ("List", "[{0}e]"),
            ["declared-option"] = ("Option", "{0}o"),
            ["some"] = ("Option", "Some({0}e)"),
            ["declared-nested"] = ("Nested", "{0}n"),
            ["some-literal"] = ("Nested", "Some([{0}e])"),
        };

    private static bool IsForm(string form) => !Forms[form].Spelling.StartsWith("{0}", StringComparison.Ordinal);

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var relation in Relations.Keys.Order(StringComparer.Ordinal))
            foreach (var left in Forms.Keys.Order(StringComparer.Ordinal))
                foreach (var right in Forms.Keys.Order(StringComparer.Ordinal))
                    if (Forms[left].Kind == Forms[right].Kind)
                        data.Add(relation, left, right);
        return data;
    }

    /// <summary>Six relations over 3 × 3 + 2 × 2 + 2 × 2 form pairs.</summary>
    [Fact]
    public void TheGrid_HasEveryCell() => Assert.Equal(6 * 17, Cells().Count);

    private static string Source(string module, string relation, string body)
    {
        var (left, right) = Relations[relation];
        return $$"""
            module Probe.{{module}}

            type Price: Decimal

            type Money: Decimal

            type Cheap: Price

            pure F(xe: {{left}}, ye: {{right}}, xl: List<{{left}}>, yl: List<{{right}}>, xo: Option<{{left}}>, yo: Option<{{right}}>, xn: Option<List<{{left}}>>, yn: Option<List<{{right}}>>): Boolean {
              return {{body}};
            }

            pure Run(): Boolean {
              let x: {{left}} = 1.5;
              let y: {{right}} = 1.5;
              return F(x, y, List.Repeat(x, 1), List.Repeat(y, 1), Some(x), Some(y), Some(List.Repeat(x, 1)), Some(List.Repeat(y, 1)));
            }
            """;
    }

    /// <summary>Each error as its code and its whole message.</summary>
    private static List<string> Errors(Trulic.Compiler.Ast.ModuleDecl module) =>
        SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();

    /// <summary>
    /// The cells on one chain that two declared operands or two forms compare:
    /// analysis passes them, as it passes <c>Cheap == Price</c>, and the
    /// generated C# fails, because a host container of one alias is no
    /// container of the other. <c>probes/1151-a-container-of-aliases-on-one-chain</c>
    /// records it; this change does not move it.
    /// </summary>
    private static string? KnownHostFailure(string relation, string left, string right) =>
        relation.StartsWith("chain", StringComparison.Ordinal) && IsForm(left) == IsForm(right)
            ? "CS0411"
            : null;

    /// <summary>Two chain relations over the 9 form pairs that do not
    /// convert: one declared pair and four form pairs of a <c>List</c>, and
    /// two pairs each of an <c>Option</c> and of the nested kind.</summary>
    [Fact]
    public void TheKnownHostFailures_AreEighteen() =>
        Assert.Equal(18, Cells().Count(row =>
            KnownHostFailure((string)row[0], (string)row[1], (string)row[2]) is not null));

    [Theory]
    [MemberData(nameof(Cells))]
    public void AnElementAlias_IsJudgedAsABareOperand(string relation, string left, string right)
    {
        var body = string.Format(Forms[left].Spelling, "x") + " == " + string.Format(Forms[right].Spelling, "y");
        var oracle = Errors(TrulicParser.Parse(Source("Oracle", relation, "xe == ye")))
            .Select(error => error.Replace(" — ", " inside its operands — ", StringComparison.Ordinal)
                .Replace("the base operand", "the base value", StringComparison.Ordinal))
            .ToList();
        var converted = IsForm(left) != IsForm(right);
        var (leftType, rightType) = Relations[relation];
        var (source, target, form) = IsForm(left) ? (leftType, rightType, left) : (rightType, leftType, right);
        List<string> expected = !converted ? oracle
            : relation == "distinct"
                ? [$"{DiagnosticCodes.DistinctAliasMixing}: operator `==` converts `{source}` to `{target}` inside "
                   + $"its operands, because the {Spelled(form)} takes the type of the other operand — distinct "
                   + "constrained aliases never coerce to each other"]
                : [];

        var text = Source("AliasElement", relation, body);
        var module = TrulicParser.Parse(text);
        var actual = Errors(module);
        Assert.True(expected.SequenceEqual(actual),
            $"`{body}` over {relation}: analysis gives\n  {string.Join("\n  ", actual)}\nand expected is\n  "
            + $"{string.Join("\n  ", expected)}\n{text}");
        if (expected.Count > 0) return;

        var (failures, run) = Compile(module);
        if (KnownHostFailure(relation, left, right) is { } known)
        {
            Assert.Equal([known], failures);
            return;
        }
        Assert.True(failures.Count == 0, $"`{body}` over {relation} fails in the host: {string.Join(", ", failures)}\n{text}");
        Assert.True(run!(), $"`{body}` over {relation} runs to false.\n{text}");
    }

    private static string Spelled(string form) => form switch
    {
        "repeat" => "`List.Repeat(…)`",
        "literal" => "list literal",
        _ => "`Some(…)`",
    };

    /// <summary>The three refusal shapes, pinned whole on one cell each.</summary>
    [Fact]
    public void TheMessages_ArePinned()
    {
        string Body(string relation, string body) =>
            string.Join(" | ", Errors(TrulicParser.Parse(Source("Pinned", relation, body))));
        Assert.Equal(
            "TRULIC2093: operator `==` mixes distinct constrained aliases `Price` and `Money` inside its operands "
            + "— sibling aliases are nominally distinct even when they share a base type, so comparing them "
            + "defeats the distinction the aliases exist to create",
            Body("distinct", "List.Repeat(xe, 1) == List.Repeat(ye, 1)"));
        Assert.Equal(
            "TRULIC2094: operator `==` compares `Price` with its base type `Decimal` inside its operands — the "
            + "base value has not passed `Price`'s validation, so the comparison crosses the alias's nominal "
            + "boundary",
            Body("alias-base", "xn == yn"));
        Assert.Equal(
            "TRULIC2093: operator `==` converts `Money` to `Price` inside its operands, because the `Some(…)` "
            + "takes the type of the other operand — distinct constrained aliases never coerce to each other",
            Body("distinct", "xo == Some(ye)"));
    }

    private static (List<string> Failures, Func<bool>? Run) Compile(Trulic.Compiler.Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module, [module]).ToList();
        var compilation = CSharpCompilation.Create(
            "AliasElement_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        if (!result.Success)
            return (result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id).Distinct().Order(StringComparer.Ordinal).ToList(), null);
        var assembly = Assembly.Load(pe.ToArray());
        return ([], () => (bool)assembly.GetType("Probe.AliasElement.AliasElementFunctions")!
            .GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [])!);
    }
}
