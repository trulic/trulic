using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>table</c> agrees with its check and with the <c>match</c> that has
/// the same arms. Each cell crosses a column domain, a row set and a width,
/// and goes through analysis, emission, Roslyn and execution. A row that
/// TRULIC2013 calls dead is the row a match twin's TRULIC2049 calls dead,
/// the emitted C# has no warning, a total table never throws, and a partial
/// table throws on the value no row covers.
/// </summary>
public class TableRowEmissionGridTests
{
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.MatchArmSubsumption.CoverageKind",
        nameof(TheColumnFamilies_AreEveryCoverageKind))]
    public enum TableColumnFamily { Boolean, Option, Union, IntegerInterval, DecimalInterval, RationalInterval, Product, StringTotalMember }

    [AxisWithNoOwner("a row set closes the column, closes it then repeats, leaves a value open, or closes it with a fallback")]
    public enum TableRowSet { Total, TotalDeadTail, Partial, PartialFallback }

    [AxisWithNoOwner("one column, or two where a Boolean column splits the first row")]
    public enum TableWidth { One, Two }

    private sealed record Input(string Literal, long Total, long? Partial);

    private sealed record Fixture(
        string Type,
        IReadOnlyList<(string Pattern, string Result)> TotalRows,
        IReadOnlyList<(string Pattern, string Result)> PartialRows,
        IReadOnlyList<Input> Inputs);

    private sealed record Cell(
        string Method, TableColumnFamily Family, TableRowSet Rows, TableWidth Width,
        int TableStart, int TableEnd, int TwinStart, int TwinEnd, int Written);

    /// <summary>
    /// The column families are the coverage owner's domain kinds: every
    /// <see cref="MatchArmSubsumption.CoverageKind"/> once, and a union both
    /// as a union of cases and as a product. Each family's kind is read from
    /// the domain the rewrite records on its column, so a kind the owner adds
    /// fails here until a family spells it.
    /// </summary>
    [Fact]
    public void TheColumnFamilies_AreEveryCoverageKind()
    {
        var source = new StringBuilder("""
            module Test.TableFamilies

            union Choice {
              A
              B
            }

            shape Pair {
              Left: Boolean
              Right: Boolean
            }

            """.ReplaceLineEndings("\n"));
        foreach (var family in Enum.GetValues<TableColumnFamily>())
            source.Append($"pure Pick{family}(s: {FixtureOf(family).Type}): Integer {{\n  return table (s) {{\n    (_) => 1\n  }};\n}}\n");
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source.ToString())]);
        var functions = analysis.Analyses!.Modules.Single().Declarations.OfType<FunctionDecl>()
            .ToDictionary(function => function.Name, StringComparer.Ordinal);

        var measured = Enum.GetValues<TableColumnFamily>().ToDictionary(family => family, family =>
        {
            var table = Descendants(functions[$"Pick{family}"].Body!).OfType<TableExpr>().Single();
            var domain = Assert.IsType<MatchArmSubsumption.CoverageDomain>(Assert.Single(table.ColumnCoverageDomains!));
            return (domain.Kind, domain.IsProduct);
        });
        var expected = Enum.GetValues<MatchArmSubsumption.CoverageKind>()
            .SelectMany(kind => kind == MatchArmSubsumption.CoverageKind.Union
                ? new[] { (kind, false), (kind, true) }
                : new[] { (kind, false) })
            .ToHashSet();

        Assert.Equal(expected.Count, measured.Count);
        Assert.True(expected.SetEquals(measured.Values),
            "families and domain kinds disagree:\n" + string.Join("\n",
                measured.Select(entry => $"  {entry.Key} -> {entry.Value}")));
    }

    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
        foreach (var descendant in Descendants(child))
            yield return descendant;
    }

    private static Fixture FixtureOf(TableColumnFamily family) => family switch
    {
        TableColumnFamily.Boolean => new("Boolean",
            [("true", "7"), ("false", "8")], [("true", "7")],
            [new("true", 7, 7), new("false", 8, null)]),
        TableColumnFamily.Option => new("Option<Boolean>",
            [("Some(true)", "7"), ("Some(false)", "8"), ("None", "9")],
            [("Some(true)", "7"), ("Some(false)", "8")],
            [new("Some(true)", 7, 7), new("Some(false)", 8, 8), new("None", 9, null)]),
        TableColumnFamily.Union => new("Choice",
            [("Choice.A", "7"), ("Choice.B", "8")], [("Choice.A", "7")],
            [new("Choice.A", 7, 7), new("Choice.B", 8, null)]),
        TableColumnFamily.IntegerInterval => new("Integer",
            [("> 0", "7"), ("<= 0", "8")], [("> 0", "7")],
            [new("1", 7, 7), new("0", 8, null)]),
        TableColumnFamily.DecimalInterval => new("Decimal",
            [("> 0.0", "7"), ("<= 0.0", "8")], [("> 0.0", "7")],
            [new("1.0", 7, 7), new("0.0", 8, null)]),
        TableColumnFamily.RationalInterval => new("Rational",
            [("> 0", "7"), ("<= 0", "8")], [("> 0", "7")],
            [new("1", 7, 7), new("0", 8, null)]),
        TableColumnFamily.Product => new("Pair",
            [("Pair { Left: true, Right: true }", "7"), ("Pair { Left: true, Right: false }", "8"),
             ("Pair { Left: false, Right: true }", "9"), ("Pair { Left: false, Right: false }", "10")],
            [("Pair { Left: true, Right: true }", "7"), ("Pair { Left: true, Right: false }", "8"),
             ("Pair { Left: false, Right: true }", "9")],
            [new("Pair { Left: true, Right: true }", 7, 7), new("Pair { Left: true, Right: false }", 8, 8),
             new("Pair { Left: false, Right: true }", 9, 9), new("Pair { Left: false, Right: false }", 10, null)]),
        _ => new("String",
            [("String { Length: n }", "n")], [("String { Length: 3 }", "3")],
            [new("\"abc\"", 3, 3), new("\"x\"", 1, null)]),
    };

    [Fact]
    public void EveryTableCell_AgreesWithItsCheckAndItsMatchTwin()
    {
        var source = new StringBuilder("""
            module Test.TableGrid

            union Choice {
              A
              B
            }

            shape Pair {
              Left: Boolean
              Right: Boolean
            }

            """.ReplaceLineEndings("\n"));
        int Line() => source.ToString().Count(ch => ch == '\n') + 1;
        var cells = new List<Cell>();
        foreach (var family in Enum.GetValues<TableColumnFamily>())
        foreach (var rowSet in Enum.GetValues<TableRowSet>())
        foreach (var width in Enum.GetValues<TableWidth>())
        {
            var fixture = FixtureOf(family);
            var method = $"{family}{rowSet}{width}";
            var rows = rowSet is TableRowSet.Total or TableRowSet.TotalDeadTail ? fixture.TotalRows : fixture.PartialRows;
            var two = width == TableWidth.Two;
            var lines = new List<string>();
            var arms = new List<string>();
            for (var i = 0; i < rows.Count; i++)
            {
                var (pattern, answer) = rows[i];
                arms.Add($"    {pattern} => {answer}");
                if (!two)
                    lines.Add($"    ({pattern}) => {answer}");
                else if (i == 0)
                {
                    lines.Add($"    ({pattern}, true) => {answer}");
                    lines.Add($"    ({pattern}, false) => {answer}");
                }
                else
                    lines.Add($"    ({pattern}, _) => {answer}");
            }
            if (rowSet is TableRowSet.TotalDeadTail or TableRowSet.PartialFallback)
            {
                lines.Add(two ? "    (_, _) => 99" : "    (_) => 99");
                arms.Add("    _ => 99");
            }

            var tableStart = Line();
            source.Append($"pure Pick{method}(s: {fixture.Type}, flag: Boolean): Integer {{\n")
                .Append($"  return table ({(two ? "s, flag" : "s")}) {{\n")
                .Append(string.Join("\n", lines)).Append("\n  };\n}\n");
            var tableEnd = Line();
            int twinStart = 0, twinEnd = 0;
            if (!two)
            {
                twinStart = Line();
                source.Append($"pure Twin{method}(s: {fixture.Type}): Integer {{\n")
                    .Append("  return match s {\n")
                    .Append(string.Join("\n", arms)).Append("\n  };\n}\n");
                twinEnd = Line();
            }
            for (var k = 0; k < fixture.Inputs.Count; k++)
                foreach (var flag in new[] { "true", "false" })
                    source.Append($"pure Run{method}{k}{flag}(): Integer {{ return Pick{method}({fixture.Inputs[k].Literal}, {flag}); }}\n");
            source.Append('\n');
            cells.Add(new Cell(method, family, rowSet, width, tableStart, tableEnd, twinStart, twinEnd, lines.Count));
        }

        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source.ToString())]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification
                        && d.Code != DiagnosticCodes.NonExhaustiveVariantMatch)
            .ToList();
        Assert.True(errors.Count == 0, "Semantic analysis reported errors:\n" + string.Join(
            Environment.NewLine, errors.Select(d => $"{d.Location.Line}: {d.Code}: {d.Message}")));
        var gap = Assert.Single(analysis.Diagnostics,
            d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, gap.Severity);
        var partialUnion = Assert.Single(cells,
            c => c.Family == TableColumnFamily.Union && c.Rows == TableRowSet.Partial && c.Width == TableWidth.One);
        Assert.InRange(gap.Location.Line, partialUnion.TwinStart, partialUnion.TwinEnd - 1);
        int Count(string code, int start, int end) => analysis.Diagnostics.Count(d =>
            d.Code == code && d.Location.Line >= start && d.Location.Line < end);
        foreach (var cell in cells)
        {
            // A union or a product column keeps the fallback after every
            // case, as a match does, for the value the host passes as null.
            var dead = cell.Rows == TableRowSet.TotalDeadTail
                       && cell.Family is not (TableColumnFamily.Union or TableColumnFamily.Product) ? 1 : 0;
            Assert.True(dead == Count(DiagnosticCodes.UnreachableTableRow, cell.TableStart, cell.TableEnd),
                $"{cell.Method}: expected {dead} TRULIC2013");
            if (cell.Width == TableWidth.One)
                Assert.True(dead == Count(DiagnosticCodes.UnreachableMatchArm, cell.TwinStart, cell.TwinEnd),
                    $"{cell.Method}: the match twin disagrees with the table about the dead row");
        }

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["TableGrid.trulic"], null, out var branchTables).ToList();

        // The rows that count toward complexity are the rows the emitted code
        // records, and both are the rows written minus the rows TRULIC2013
        // calls dead (which the loop above holds against the cell's own count).
        var module = analysis.Analyses!.Modules.Single();
        var moduleAnalysis = analysis.Analyses!.For(module);
        var picks = module.Declarations.OfType<FunctionDecl>().ToDictionary(function => function.Name, StringComparer.Ordinal);
        foreach (var cell in cells)
        {
            var live = cell.Written - Count(DiagnosticCodes.UnreachableTableRow, cell.TableStart, cell.TableEnd);
            var sites = BranchSites.Enumerate(picks[$"Pick{cell.Method}"], moduleAnalysis)
                .Count(site => site.Kind == BranchKind.TableRow);
            var outcomes = Assert.Single(branchTables[$"Test.TableGrid.Pick{cell.Method}"]).Outcomes.Count;
            Assert.True(live == sites && live == outcomes,
                $"{cell.Method}: {live} live rows, {sites} branch sites, {outcomes} emitted outcomes");
        }
        var compilation = CSharpCompilation.Create(
            "TableRowEmissionGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var diagnostics = result.Diagnostics
            .Where(d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Warning
                or Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0, "Generated C# diagnostics:\n" + string.Join(
            Environment.NewLine, diagnostics.Select(d => d.ToString())));

        var functions = Assembly.Load(pe.ToArray()).GetType("Test.TableGrid.TableGridFunctions", throwOnError: true)!;
        foreach (var cell in cells)
        {
            var fixture = FixtureOf(cell.Family);
            var partial = cell.Rows is TableRowSet.Partial or TableRowSet.PartialFallback;
            for (var k = 0; k < fixture.Inputs.Count; k++)
            foreach (var flag in new[] { "true", "false" })
            {
                var input = fixture.Inputs[k];
                long? expected = !partial ? input.Total
                    : input.Partial ?? (cell.Rows == TableRowSet.PartialFallback ? 99 : null);
                var run = functions.GetMethod($"Run{cell.Method}{k}{flag}")!;
                if (expected is { } value)
                    Assert.True(value == (long)run.Invoke(null, [])!, $"{cell.Method} input {k} flag {flag}");
                else
                {
                    var thrown = Assert.Throws<TargetInvocationException>(() => run.Invoke(null, []));
                    var inner = Assert.IsType<InvalidOperationException>(thrown.InnerException);
                    Assert.Equal("Non-exhaustive match", inner.Message);
                }
            }
        }
        Assert.Equal(
            Enum.GetValues<TableColumnFamily>().Length * Enum.GetValues<TableRowSet>().Length
            * Enum.GetValues<TableWidth>().Length,
            cells.Count);
    }
}
