using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The subject keyword applied in a function's row passes one argument for each
/// parameter of the function under test, and a bare <c>it</c> applies it only
/// when it takes none (language reference §6.1.2). A row that breaks this is
/// <c>TRULIC2128</c> at the <c>it</c>. It reached the host compiler before, as
/// <c>TRULIC0001</c> over the generated manifest, on a module analysis passed,
/// and a <c>forall</c> row stopped in the encoder (<c>TRULIC3007</c>).
/// <para>
/// The grid crosses the application with the position it sits in. The
/// mistakes are written over <c>Add(a, b)</c>; the controls are the right count
/// over <c>Add</c> and a bare <c>it</c> and an <c>it()</c> over the
/// zero-argument <c>Seed()</c>. Every mistake is refused in every position, and
/// every control is clean, compiles, and passes its rows. A zero-argument
/// function's row takes no input, so <c>Seed</c> has no input cell and no
/// nested cell (<c>(it) == 7</c> is TRULIC2183).
/// </para>
/// <para>
/// <b>The two axes are hand-kept.</b> The positions are the row forms that
/// carry an <c>it</c> other than the leading application, which the parser
/// takes as the row's inputs and the row-input rules judge.
/// </para>
/// </summary>
public class SubjectApplicationArityGridTests
{
    private const string HostMarker = "/// The host of the row.";

    /// <param name="Lead">The leading application of the host's row.</param>
    /// <param name="Result">The value that leading application returns.</param>
    /// <param name="Takes">The arguments the host takes, as the refusal counts them.</param>
    public sealed record Host(string Header, string Body, string Lead, string Result, string Takes, bool HasParams);

    private static readonly Host Add = new(
        "pure Add(a: Integer, b: Integer): Integer", "return a + b;", "(1, 2)", "3", "2 arguments", HasParams: true);

    private static readonly Host Seed = new(
        "pure Seed(): Integer", "return 7;", "()", "7", "0 arguments", HasParams: false);

    /// <param name="Refusal">The message after the host's name and count, or null for a control.</param>
    public sealed record Application(string Id, Host Host, string Text, string? Refusal);

    private static readonly Application[] Applications =
    [
        new("too-many", Add, "it(1, 2, 3)", "and this call passes 3."),
        new("too-few", Add, "it(1)", "and this call passes 1."),
        new("none", Add, "it()", "and this call passes 0."),
        new("bare", Add, "it", "and a bare `it` passes none; write `it(…)` with one argument for each parameter."),
        new("right-count", Add, "it(1, 2)", null),
        new("bare-over-none", Seed, "it", null),
        new("empty-over-none", Seed, "it()", null),
    ];

    /// <summary>A row position: the row with <c>X</c> for the application, or
    /// null where the host has no such row. Each control row passes.</summary>
    public sealed record Position(string Id, Func<Host, string?> Row, bool Forall = false);

    private static readonly Position[] Positions =
    [
        new("expected", h => $"{h.Lead} == X - 0"),
        new("input", h => h.HasParams ? "(X, 0) == 3" : null),
        new("nested-application", h => h.HasParams ? $"{h.Lead} == it(X - 0, 0)" : null),
        new("match-subject", h => $"{h.Lead} == match X {{ v => v }}"),
        new("match-arm", h => $"{h.Lead} == match true {{\n      true => X + 0\n      false => 0\n    }}"),
        new("lambda", h => $"{h.Lead} == [3].map(x => X).Length + {h.Result} - 1"),
        new("is-predicate", h => $"{h.Lead} is {{ X - 0 == {h.Result} }}"),
        new("forall", h => h.HasParams ? "(k, 0) == X - 3 + k" : "() == X + k - k", Forall: true),
    ];

    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var application in Applications)
            foreach (var position in Positions)
                if (position.Row(application.Host) is not null)
                    cells.Add(application.Id, position.Id);
        return cells;
    }

    /// <summary>Every cell has its exact outcome: one TRULIC2128 at the <c>it</c>, or clean, compiled and run.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsExactOutcome(string applicationId, string positionId)
    {
        var application = Applications.Single(a => a.Id == applicationId);
        var position = Positions.Single(p => p.Id == positionId);
        var template = position.Row(application.Host)!;
        var source = Program(application.Host, template.Replace("X", application.Text, StringComparison.Ordinal), position.Forall);

        if (application.Refusal is null)
        {
            AssertCleanAndEveryRowPasses(source);
            return;
        }
        var refusal = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.FunctionCallArity, refusal.Code);
        var name = application.Host.Header.Split(' ', '(')[1];
        Assert.Equal($"'{name}' takes {application.Host.Takes}, {application.Refusal}", refusal.Message);
        var row = source.IndexOf(
            template.Replace("X", application.Text, StringComparison.Ordinal),
            source.IndexOf(HostMarker, StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.True(row >= 0, "the row is not in the host");
        Assert.Equal(LocationAt(source, row + template.IndexOf('X', StringComparison.Ordinal)), refusal.Location);
    }

    /// <summary>The cell counts, by outcome, so a cell that moves bucket fails here as well as in its own row.</summary>
    [Fact]
    public void TheGrid_HasThisManyCellsInEachOutcome()
    {
        var outcomes = Applications
            .SelectMany(application => Positions
                .Where(position => position.Row(application.Host) is not null)
                .Select(_ => application.Refusal is null ? "clean" : "refused"))
            .GroupBy(outcome => outcome)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(7, Applications.Length);
        Assert.Equal(8, Positions.Length);
        Assert.Equal(new Dictionary<string, int> { ["clean"] = 20, ["refused"] = 32 }, outcomes);
    }

    /// <summary>
    /// The leading application stays with the row-input rules: an extra input
    /// is TRULIC2183 and a missing one is TRULIC2180, and the subject rule adds
    /// nothing beside them.
    /// </summary>
    [Theory]
    [InlineData("it(1, 2, 3) == 3", DiagnosticCodes.ExtraPositionalRowInput)]
    [InlineData("it(1) == 3", DiagnosticCodes.MissingRowParameter)]
    [InlineData("(1, 2, 3) == 3", DiagnosticCodes.ExtraPositionalRowInput)]
    public void TheLeadingApplication_IsJudgedAsTheRowInputs(string row, string code)
    {
        var refusal = Assert.Single(Errors(Program(Add, row, forall: false)));
        Assert.Equal(code, refusal.Code);
    }

    private static string Program(Host host, string row, bool forall)
    {
        var rows = forall
            ? $"  verify \"rows\" {{\n    {host.Lead} == {host.Result}\n  }}\n"
              + $"  verify \"claim\" forall (k: Integer) where k >= 0 && k <= 1000 {{\n    {row}\n  }}"
            : $"  verify \"rows\" {{\n    {host.Lead} == {host.Result}\n    {row}\n  }}";
        return $"module Rows.Arity\n\n{HostMarker}\n{host.Header}\n{rows}\n{{\n  {host.Body}\n}}\n";
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    private static SourceLocation LocationAt(string source, int index) =>
        new(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index - 1));

    private static void AssertCleanAndEveryRowPasses(string source)
    {
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);
        var wrong = rows.Where(row => row.Outcome != VerifyOutcome.Pass).ToList();
        Assert.True(wrong.Count == 0,
            "A row of a clean cell did not pass:\n"
            + string.Join(Environment.NewLine, wrong.Select(row => $"  {row.Name}: {row.Outcome}")));
    }
}
