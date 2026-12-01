using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

public sealed class RejectionReviewExecutionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-rejection-results-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    public static IEnumerable<object[]> MixedHeads()
    {
        foreach (var form in new[] { "match", "table" })
            foreach (var check in new[] { true, false })
                foreach (var ownedFirst in new[] { true, false })
                    yield return [form, check, ownedFirst, false, false];
        foreach (var form in new[] { "match", "table" })
        {
            yield return [form, false, true, true, false];
            yield return [form, true, false, false, true];
        }
    }

    [Fact]
    public void MixedHeadPopulation() => Assert.Equal(12, MixedHeads().Count());

    [Theory]
    [MemberData(nameof(MixedHeads))]
    public void MixedOrderedHeadsExecute(string form, bool check, bool ownedFirst, bool stored, bool nested)
    {
        var (first, last) = ("Code.Low", stored ? "e" : "E.Bad");
        if (!ownedFirst) (first, last) = (last, first);
        var head = Ordered(form, "2", first, last);
        if (nested) head = $"if (n < 4) {{ {head} }} else {{ {last} }}";
        var declarations = "error E { Bad }\ntype Code: Integer check value > 0 rejects Low(\"too low\")\n"
            + "verify \"code\" { (1) == 1\n(0) rejects Low }";
        var rows = $"(1) == 1\n(2) rejects {(ownedFirst ? "Code.Low" : "E.Bad")}\n"
            + $"(3) rejects {(ownedFirst ? "E.Bad" : "Code.Low")}"
            + (nested ? $"\n(4) rejects {last}" : "");
        var source = Producer(declarations, "Code.Low | E", head, rows, check, stored ? "let e = E.Bad;" : "");
        AssertRows(source, nested ? 6 : 5);
    }

    public static IEnumerable<object[]> DeadResults()
    {
        foreach (var form in new[] { "match", "table" })
            foreach (var check in new[] { true, false })
                foreach (var nested in new[] { true, false })
                    yield return [form, check, nested];
    }

    [Fact]
    public void DeadResultPopulation() => Assert.Equal(8, DeadResults().Count());

    [Theory]
    [MemberData(nameof(DeadResults))]
    public void UnreachableResultsOweNoRow(string form, bool check, bool nested)
    {
        var head = form == "match" ? "match n { _ => E.Bad, 2 => E.Worse }"
            : "table (n) { (_) => E.Bad\n(2) => E.Worse }";
        if (nested) head = $"if (n == 2) {{ {head} }} else {{ E.Bad }}";
        var source = Producer("error E { Bad, Worse }", "E.Bad | E.Worse", head,
            "(1) == 1\n(2) rejects E.Bad" + (nested ? "\n(3) rejects E.Bad" : ""), check);
        var module = TrulicParser.Parse(source);
        Assert.Equal(["E.Bad"], ContractValidator.ObligationsOf(module, [module]).Single().Rejections);
        var (pattern, code, message) = form == "match"
            ? ("2 => E.Worse", "TRULIC2049", "Match arm 2 is unreachable because arm 1 is a wildcard (_) that matches all values")
            : ("(2) => E.Worse", "TRULIC2013", "Table row 2 is unreachable because row 1 matches all cases");
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, text => text.Contains(pattern, StringComparison.Ordinal));
        var column = lines[line].IndexOf(pattern, StringComparison.Ordinal);
        Assert.Equal(new[]
        {
            ("TRULIC3003", 3, 1, "Rejection 'E.Worse' is declared in `rejects E.Bad | E.Worse` but never used in function 'F'"),
            (code, line + 1, column + 1, message),
        }, SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info)
            .OrderBy(d => d.Location.Line).Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message)));
        AssertRows(source, nested ? 3 : 2);
    }

    [Theory]
    [InlineData("if", false)]
    [InlineData("if", true)]
    [InlineData("match", false)]
    [InlineData("match", true)]
    [InlineData("table", false)]
    [InlineData("table", true)]
    public void BranchingConditionUsesItsBooleanSlot(string form, bool statement)
    {
        var predicate = form == "if" ? "if (n == 1) { a } else { b }" : Ordered(form, "1", "a", "b");
        var body = statement ? $"if ({predicate}) {{ return 1; }} return 0;"
            : $"return if ({predicate}) {{ 1 }} else {{ 0 }};";
        var source = $$"""
            module P.Bool
            type FlagA: Boolean
            type FlagB: Boolean
            pure F(n: Integer, a: FlagA, b: FlagB): Integer
              verify "f" { (1, true, false) == 1
                (2, true, false) == 0
                (1, false, true) == 0
                (2, false, true) == 1 }
            { {{body}} }
            """;
        AssertRows(source, 4);
    }

    [Fact]
    public void AKindNamedOnlyInAPredicateOwesNoRow()
    {
        const string source = """
            module P.H6
            error E { A, B }
            pure F(n: Integer, e: E): Integer rejects E
              verify "f" { (1, E.A) == 1
                (2, E.A) rejects E.B
                (2, E.B) rejects E.B }
            {
              if (n != 1) { reject if (e == E.A) { E.B } else { E.B }; }
              return n;
            }
            """;
        var module = TrulicParser.Parse(source);
        Assert.Equal(["B"], ContractValidator.ObligationsOf(module, [module]).Single().Rejections);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var warning = Assert.Single(diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(("TRULIC3003", 3, 1, "Rejection variant 'A' is declared in 'E' but never used in function 'F'"),
            (warning.Code, warning.Location.Line, warning.Location.Column, warning.Message));
        AssertRows(source, 3);
    }

    private static string Ordered(string form, string pattern, string first, string last) =>
        form == "match" ? $"match n {{ {pattern} => {first}, _ => {last} }}"
            : $"table (n) {{ ({pattern}) => {first}\n(_) => {last} }}";

    private static string Producer(string declarations, string clause, string head, string rows, bool check, string setup = "") =>
        $"module P.Review\n{declarations}\npure F(n: Integer): Integer rejects {clause}\n"
        + (check ? $"check n == 1 rejects {head}\n" : "")
        + $"verify \"f\" {{ {rows} }}\n"
        + (check ? "{ return n; }" : $"{{ {setup} if (n != 1) {{ reject {head}; }} return n; }}");

    private void AssertRows(string source, int count)
    {
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToArray();
        Assert.Equal(count, rows.Length);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
    }
}
