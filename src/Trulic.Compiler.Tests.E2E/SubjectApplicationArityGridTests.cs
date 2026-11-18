using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The subject keyword applied in a function's row takes the count a row's
/// leading inputs take: one argument for each parameter of the function under
/// test, then up to one for each capability it declares; a bare <c>it</c>
/// applies it only when it takes no argument (language reference §6.1.2). A row
/// that breaks this is <c>TRULIC2128</c> at the <c>it</c>. It reached the host
/// compiler before, as <c>TRULIC0001</c> over the generated manifest, on a
/// module analysis passed. A <c>forall</c> row stopped in the encoder
/// (<c>TRULIC3007</c>), except over a contextual function, whose claim was
/// refused with a <c>TRULIC3008</c> warning while the build passed; the
/// <c>Stamp</c> <c>forall</c> cells are that case, and their refusal now stops
/// the build.
/// <para>
/// The grid crosses the application with the position it sits in. The
/// mistakes are written over <c>Add(a, b)</c> and over the contextual
/// <c>Stamp(label)</c>, which uses <c>Moment</c>; the controls are the right
/// count over <c>Add</c>, the parameter and a typed capability over
/// <c>Stamp</c>, and a bare <c>it</c> and an <c>it()</c> over the zero-argument
/// <c>Seed()</c>. Every mistake is refused in every position, and every control
/// is clean, compiles, and passes its rows. Only <c>Add</c> has an input cell
/// and a nested cell: a zero-argument function's row takes no input
/// (<c>(it) == 7</c> is TRULIC2183), and <c>Stamp</c>'s parameter is no number.
/// What a contextual application does with the capabilities it passes or leaves
/// out is <see cref="SubjectApplicationCapabilityGridTests"/>'s.
/// </para>
/// <para>
/// <b>The two axes are hand-kept.</b> The positions are the row forms that
/// carry an <c>it</c> other than the leading application, which the parser
/// takes as the row's inputs and the row-input rules judge. In the
/// <c>arm-body</c>, <c>nested-arm-body</c>, <c>if-branch</c> and
/// <c>forall-arm-body</c> positions the application is the whole value; a bare
/// <c>it</c> as an arm body was <c>TRULIC2050</c>, which named it a statement.
/// In the live <c>…pattern</c> positions the application is a pattern: at the
/// top of an arm, nested, in a payload, a table cell, a list and a comparison.
/// A pattern compares with a constant and every application is a call, so each
/// application there, control or mistake, is <c>TRULIC2158</c> at the
/// <c>it</c> (§3.15.12). It reached the emitter un-lowered before and stopped
/// <c>trulic compile</c> with an internal error. The <c>dead-…</c> positions put
/// the same patterns after an unguarded <c>_</c>: the emitter drops that arm and
/// <c>TRULIC2158</c> does not check it, so each cell there is clean, compiles and runs,
/// with the one <c>TRULIC2049</c> warning for the dead arm.
/// </para>
/// </summary>
public class SubjectApplicationArityGridTests
{
    private const string HostMarker = "/// The host of the row.";

    /// <param name="Lead">The leading application of the host's row.</param>
    /// <param name="Result">The value that leading application returns.</param>
    /// <param name="Takes">The arguments the host takes, as the refusal counts them.</param>
    /// <param name="Input">A row with the application as an input, or null where the host has none.</param>
    /// <param name="Nested">A row with the application inside another, or null where the host has none.</param>
    /// <param name="Claim">A <c>forall</c> row over <c>k</c>.</param>
    public sealed record Host(
        string Header, string Body, string Lead, string Result, string Takes, string? Input, string? Nested, string Claim);

    private static readonly Host Add = new(
        "pure Add(a: Integer, b: Integer): Integer", "return a + b;", "(1, 2)", "3", "2 arguments",
        Input: "(X, 0) == 3", Nested: "(1, 2) == it(X - 0, 0)", Claim: "(k, 0) == X - 3 + k");

    private static readonly Host Seed = new(
        "pure Seed(): Integer", "return 7;", "()", "7", "0 arguments",
        Input: null, Nested: null, Claim: "() == X + k - k");

    private const string March = "2026-03-01T00:00:00Z";

    private static readonly Host Stamp = new(
        "contextual Stamp(label: String): Integer\n  using [Moment]",
        "return if (Moment > Instant(\"2026-02-01T00:00:00Z\")) { 3 } else { 1 };",
        $"(\"x\", \"{March}\")", "3", "1 argument and up to 1 capability",
        Input: null, Nested: null, Claim: $"(\"x\", \"{March}\") == X + k - k");

    /// <param name="Refusal">The message after the host's name and count, or null for a control.</param>
    public sealed record Application(string Id, Host Host, string Text, string? Refusal);

    private const string Bare = "and a bare `it` passes none; write `it(…)` with one argument for each parameter.";

    private static readonly Application[] Applications =
    [
        new("too-many", Add, "it(1, 2, 3)", "and this call passes 3."),
        new("too-few", Add, "it(1)", "and this call passes 1."),
        new("none", Add, "it()", "and this call passes 0."),
        new("bare", Add, "it", Bare),
        new("right-count", Add, "it(1, 2)", null),
        new("bare-over-none", Seed, "it", null),
        new("empty-over-none", Seed, "it()", null),
        new("with-capability", Stamp, $"it(\"y\", Instant(\"{March}\"))", null),
        new("past-capability", Stamp, $"it(\"y\", Instant(\"{March}\"), 1)", "and this call passes 3."),
        new("none-over-contextual", Stamp, "it()", "and this call passes 0."),
        new("bare-over-contextual", Stamp, "it", Bare),
    ];

    /// <summary>A row position: the row with <c>X</c> for the application, or
    /// null where the host has no such row. Each control row passes, except in
    /// a <paramref name="Pattern"/> position, which refuses every application,
    /// and a <paramref name="Dead"/> one, an arm the emitter drops, which
    /// accepts every application.</summary>
    public sealed record Position(string Id, Func<Host, string?> Row, bool Forall = false, bool Pattern = false, bool Dead = false);

    private static readonly Position[] Positions =
    [
        new("expected", h => $"{h.Lead} == X - 0"),
        new("input", h => h.Input),
        new("nested-application", h => h.Nested),
        new("match-subject", h => $"{h.Lead} == match X {{ v => v }}"),
        new("match-arm", h => $"{h.Lead} == match true {{\n      true => X + 0\n      false => 0\n    }}"),
        new("arm-body", h => $"{h.Lead} == match true {{\n      true => X\n      false => 0\n    }}"),
        new("nested-arm-body", h => $"{h.Lead} == match true {{ true => match false {{ true => 0, false => X }}, false => 0 }}"),
        new("if-branch", h => $"{h.Lead} == if (true) {{ X }} else {{ 0 }}"),
        new("lambda", h => $"{h.Lead} == [3].map(x => X).Length + {h.Result} - 1"),
        new("is-predicate", h => $"{h.Lead} is {{ X - 0 == {h.Result} }}"),
        new("with-field", h => $"{h.Lead} == (R {{ N: 0 }} with {{ N: X }}).N"),
        new("forall", h => h.Claim, Forall: true),
        new("forall-arm-body", h => h.Claim.Replace("X", "(match true { true => X, false => 0 })", StringComparison.Ordinal), Forall: true),
        new("pattern", h => $"{h.Lead} == match {h.Result} {{ X => {h.Result}, _ => {h.Result} }}", Pattern: true),
        new("nested-pattern", h => $"{h.Lead} == match true {{ true => match {h.Result} {{ X => {h.Result}, _ => {h.Result} }}, false => 0 }}", Pattern: true),
        new("forall-pattern", h => h.Claim.Replace("X", $"(match {h.Result} {{ X => {h.Result}, _ => {h.Result} }})", StringComparison.Ordinal), Forall: true, Pattern: true),
        new("is-pattern", h => $"{h.Lead} is {{ match {h.Result} {{ X => true, _ => true }} }}", Pattern: true),
        new("payload-pattern", h => $"{h.Lead} == match Some({h.Result}) {{ Some(X) => {h.Result}, _ => {h.Result} }}", Pattern: true),
        new("table-pattern", h => $"{h.Lead} == match {h.Result} {{ x => table (x) {{ (X) => {h.Result}, (_) => {h.Result} }} }}", Pattern: true),
        new("list-pattern", h => $"{h.Lead} == match [{h.Result}] {{ [X] => {h.Result}, _ => {h.Result} }}", Pattern: true),
        new("comparison-pattern", h => $"{h.Lead} == match {h.Result} {{ > X => {h.Result}, _ => {h.Result} }}", Pattern: true),
        new("list-with-match-pattern", h => $"{h.Lead} == match [{h.Result}] {{ [X, (match 1 {{ _ => 1 }})] => {h.Result}, _ => {h.Result} }}", Pattern: true),
        new("dead-list-with-match-pattern", h => $"{h.Lead} == match [{h.Result}] {{ _ => {h.Result}, [X, (match 1 {{ _ => 1 }})] => {h.Result} }}", Pattern: true, Dead: true),
        new("dead-pattern", h => $"{h.Lead} == match {h.Result} {{ _ => {h.Result}, X => {h.Result} }}", Pattern: true, Dead: true),
        new("dead-payload-pattern", h => $"{h.Lead} == match Some({h.Result}) {{ _ => {h.Result}, Some(X) => {h.Result} }}", Pattern: true, Dead: true),
        new("dead-list-pattern", h => $"{h.Lead} == match [{h.Result}] {{ _ => {h.Result}, [X] => {h.Result} }}", Pattern: true, Dead: true),
        new("dead-comparison-pattern", h => $"{h.Lead} == match {h.Result} {{ _ => {h.Result}, > X => {h.Result} }}", Pattern: true, Dead: true),
    ];

    private static bool IsClean(Application application, Position position) =>
        position.Dead || (application.Refusal is null && !position.Pattern);

    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var application in Applications)
            foreach (var position in Positions)
                if (position.Row(application.Host) is not null)
                    cells.Add(application.Id, position.Id);
        return cells;
    }

    /// <summary>Every cell has its exact outcome: one TRULIC2128 or TRULIC2158 at
    /// the <c>it</c>, or clean, lowered with no <c>it</c> left, compiled and run.</summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsExactOutcome(string applicationId, string positionId)
    {
        var application = Applications.Single(a => a.Id == applicationId);
        var position = Positions.Single(p => p.Id == positionId);
        var template = position.Row(application.Host)!;
        var source = Program(application.Host, template.Replace("X", application.Text, StringComparison.Ordinal), position.Forall);

        if (IsClean(application, position))
        {
            if (position.Dead)
                Assert.Equal(
                    [DiagnosticCodes.UnreachableMatchArm],
                    Diagnostics(source).Where(d => d.Severity == DiagnosticSeverity.Warning && d.Code == DiagnosticCodes.UnreachableMatchArm).Select(d => d.Code));
            else
                AssertLoweringLeavesNoIt(source);
            VerifyPredicateEmitGridTests.AssertCleanAndEveryRowPasses(source);
            return;
        }
        var refusal = Assert.Single(Errors(source));
        if (position.Pattern)
        {
            Assert.Equal(DiagnosticCodes.PatternOperandNotConstant, refusal.Code);
            Assert.Equal($"a pattern compares with a constant, and `{application.Text}` is not one", refusal.Message);
        }
        else
        {
            Assert.Equal(DiagnosticCodes.FunctionCallArity, refusal.Code);
            var name = application.Host.Header.Split(' ', '(')[1];
            Assert.Equal($"'{name}' takes {application.Host.Takes}, {application.Refusal}", refusal.Message);
        }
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
                .Select(position => IsClean(application, position) ? "clean" : "refused"))
            .GroupBy(outcome => outcome)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(11, Applications.Length);
        Assert.Equal(27, Positions.Length);
        Assert.Equal(new Dictionary<string, int> { ["clean"] = 101, ["refused"] = 184 }, outcomes);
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

    /// <summary>
    /// The typed capability a nested application passes reaches the call: the
    /// same row with January instead of March gives <c>Stamp</c> another
    /// <c>Moment</c>, and the row fails.
    /// </summary>
    [Fact]
    public void ACapabilityPassedToANestedApplication_ReachesTheCall()
    {
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(Program(
            Stamp, $"{Stamp.Lead} == it(\"y\", Instant(\"2026-01-01T00:00:00Z\")) - 0", forall: false));
        Assert.Equal(
            new Dictionary<VerifyOutcome, int> { [VerifyOutcome.Pass] = 1, [VerifyOutcome.Fail] = 1 },
            rows.GroupBy(row => row.Outcome).ToDictionary(group => group.Key, group => group.Count()));
    }

    private static string Program(Host host, string row, bool forall)
    {
        var rows = forall
            ? $"  verify \"rows\" {{\n    {host.Lead} == {host.Result}\n  }}\n"
              + $"  verify \"claim\" forall (k: Integer) where k >= 0 && k <= 1000 {{\n    {row}\n  }}"
            : $"  verify \"rows\" {{\n    {host.Lead} == {host.Result}\n    {row}\n  }}";
        return $"module Rows.Arity\n\n/// A record of a number.\nshape R {{\n  N: Integer\n}}\n\n"
            + $"{HostMarker}\n{host.Header}\n{rows}\n{{\n  {host.Body}\n}}\n";
    }

    /// <summary>
    /// No <c>it</c> survives either lowering of an analysis-clean module: the
    /// one codegen reads (the <c>verify</c> rows) and the one the proof tier
    /// reads (those rows and the <c>forall</c> claims). The emitter throws on a
    /// raw <c>it</c>, so a position the lowering skips must be refused first.
    /// </summary>
    private static void AssertLoweringLeavesNoIt(string source)
    {
        var module = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules);
        var emitted = SubjectApplicationLowerer.LowerModuleForEmission(module, "Functions")
            .Declarations.OfType<FunctionDecl>().SelectMany(fn => fn.VerifyBlocks.SelectMany(b => b.Assertions));
        var proved = SubjectApplicationLowerer.LowerModuleForProperties(module).Declarations.OfType<FunctionDecl>()
            .SelectMany(fn => fn.VerifyBlocks.SelectMany(b => b.Assertions).Concat(fn.ForallBlocks.SelectMany(b => b.Assertions)));
        Assert.All(emitted.Concat(proved), row => Assert.False(SubjectApplicationLowerer.ContainsIt(row), "an `it` survived lowering"));
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static List<Diagnostic> Errors(string source) =>
        Diagnostics(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    private static SourceLocation LocationAt(string source, int index) =>
        new(1 + source.Take(index).Count(c => c == '\n'), index - source.LastIndexOf('\n', index - 1));
}
