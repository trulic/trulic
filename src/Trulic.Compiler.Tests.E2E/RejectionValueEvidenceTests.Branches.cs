using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public sealed partial class RejectionValueEvidenceTests
{
    private static readonly string[] MixedHeadForms = ["if", "match", "table"];

    public static IEnumerable<object[]> MixedHeads()
    {
        foreach (var form in MixedHeadForms)
            foreach (var alias in new[] { false, true })
            {
                foreach (var check in new[] { true, false })
                    foreach (var ownedFirst in new[] { true, false })
                        yield return [form, check, ownedFirst, false, false, alias];
                yield return [form, false, true, true, false, alias];
                yield return [form, true, false, false, true, alias];
            }
    }

    [Fact]
    public void MixedHeadPopulation()
    {
        var cells = MixedHeads().ToArray();
        Assert.Equal(36, cells.Length);
        Assert.Equal(["if", "match", "table"], cells.Select(cell => (string)cell[0]).Distinct().Order());
        foreach (var form in new[] { "if", "match", "table" })
            foreach (var alias in new[] { false, true })
                Assert.Equal(6, cells.Count(cell => (string)cell[0] == form && (bool)cell[5] == alias));
    }

    [Theory]
    [MemberData(nameof(MixedHeads))]
    public void MixedHeadsExecute(string form, bool check, bool ownedFirst, bool stored, bool nested, bool alias)
    {
        var error = alias ? "Wrapped(E.Bad)" : "E.Bad";
        var (first, last) = ("Code.Low", stored ? "e" : error);
        if (!ownedFirst) (first, last) = (last, first);
        var head = form == "if" ? $"if (n == 2) {{ {first} }} else {{ {last} }}" : Ordered(form, "2", first, last);
        if (nested) head = $"if (n < 4) {{ {head} }} else {{ {last} }}";
        var declarations = "error E { Bad }\n" + (alias ? "type Wrapped: E\n" : "")
            + "type Code: Integer check value > 0 rejects Low(\"too low\")\n"
            + "verify \"code\" { (1) == 1\n(0) rejects Low }";
        var rows = $"(1) == 1\n(2) rejects {(ownedFirst ? "Code.Low" : "E.Bad")}\n"
            + $"(3) rejects {(ownedFirst ? "E.Bad" : "Code.Low")}"
            + (nested ? "\n(4) rejects Code.Low" : "");
        var source = Producer(declarations, "Code.Low | E", head, rows, check, stored ? $"let e = {error};" : "");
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
        AssertRows(source, nested ? 3 : 2, allowUnusedRejection: true);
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

    [Theory]
    [InlineData("t1-match-binder-condition", 3,
        """
        module P.T1
        pure F(o: Option<Integer>): Integer
          verify "f" { (Some(3)) == 1
            (Some(1)) == 2
            (None) == 2 }
        {
          if (match o { Some(v) => v > 1, None => false }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t10-handling-call-condition", 4,
        """
        module P.T10
        error E { Bad }
        pure G(n: Integer): Integer
          rejects E
          verify "g" { (1) == 1
            (2) rejects E.Bad }
        {
          if (n == 2) { reject E.Bad; }
          return n;
        }
        pure F(n: Integer): Integer
          verify "f" { (1) == 1
            (2) == 2 }
        {
          if (match G(n) { Bad => false, v => true }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t11-handling-match-ifexpr-condition", 4,
        """
        module P.T11
        type Code: Integer
          check value > 0 rejects Low("too low")
          verify "c" { (1) == 1
            (0) rejects Low }
        pure F(n: Integer): Integer
          verify "f" { (1) == 1
            (0) == 2 }
        {
          let x = if (match Code(n) { Low => false, v => true }) { 1 } else { 2 };
          return x;
        }
        """)]
    [InlineData("t12-handling-in-nested-if-condition", 5,
        """
        module P.T12
        error E { Bad }
        pure G(n: Integer): Integer
          rejects E
          verify "g" { (1) == 1
            (2) rejects E.Bad }
        {
          if (n == 2) { reject E.Bad; }
          return n;
        }
        pure F(n: Integer): Integer
          verify "f" { (1) == 1
            (2) == 2
            (3) == 2 }
        {
          if (if (n == 3) { false } else { match G(n) { Bad => false, v => v == 1 } }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t13-option-landing-condition", 5,
        """
        module P.T13
        type Code: Integer
          check value > 0 rejects Low("too low")
          verify "c" { (1) == 1
            (0) rejects Low }
        pure F(n: Integer): Integer
          verify "f" { (5) == 1
            (1) == 2
            (0) == 2 }
        {
          if (match Code(n) { Low => false, v => v > 2 }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t15-option-match-in-nested-condition", 4,
        """
        module P.T15
        pure F(n: Integer, o: Option<Integer>): Integer
          verify "f" { (n: 3, o: Some(4)) == 1
            (n: 3, o: Some(1)) == 2
            (n: 3, o: None) == 2
            (n: 1, o: Some(4)) == 2 }
        {
          if (if (n == 3) { match o { Some(v) => v > 1, None => false } } else { false }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t16-handling-payload-binder-condition", 4,
        """
        module P.T16
        error E { Bad(Why: String) }
        pure G(n: Integer): Integer
          rejects E
          verify "g" { (1) == 1
            (2) rejects E.Bad }
        {
          if (n == 2) { reject E.Bad { Why: "x" }; }
          return n;
        }
        pure F(n: Integer): Integer
          verify "f" { (1) == 2
            (2) == 1 }
        {
          if (match G(n) { Bad(why) => why == "x", v => false }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t17-handling-match-as-check-condition-control", 4,
        """
        module P.T17
        type Code: Integer
          check value > 0 rejects Low("too low")
          verify "c" { (1) == 1
            (0) rejects Low }
        error E { Bad }
        pure F(n: Integer): Integer
          rejects E
          check match Code(n) { Low => false, v => true } rejects E.Bad
          verify "f" { (1) == 1
            (0) rejects E.Bad }
        {
          return n;
        }
        """)]
    [InlineData("t5-table-condition", 2,
        """
        module P.T5
        pure F(n: Integer): Integer
          verify "f" { (1) == 1
            (2) == 2 }
        {
          if (table (n) { (1) => true
            (_) => false }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t6-two-level-condition", 4,
        """
        module P.T6
        type FlagA: Boolean
        type FlagB: Boolean
        pure F(n: Integer, a: FlagA, b: FlagB): Integer
          verify "f" { (n: 1, a: FlagA(true), b: FlagB(false)) == 1
            (n: 2, a: FlagA(true), b: FlagB(false)) == 2
            (n: 3, a: FlagA(true), b: FlagB(false)) == 1
            (n: 3, a: FlagA(false), b: FlagB(false)) == 2 }
        {
          if (if (if (n == 1) { a } else { b }) { true } else if (n == 3) { a } else { b }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t8-handling-match-condition", 4,
        """
        module P.T8
        type Code: Integer
          check value > 0 rejects Low("too low")
          verify "c" { (1) == 1
            (0) rejects Low }
        pure F(n: Integer): Integer
          verify "f" { (1) == 1
            (0) == 2 }
        {
          if (match Code(n) { Low => false, v => true }) { return 1; }
          return 2;
        }
        """)]
    [InlineData("t9-handling-match-let-control", 4,
        """
        module P.T9
        type Code: Integer
          check value > 0 rejects Low("too low")
          verify "c" { (1) == 1
            (0) rejects Low }
        pure F(n: Integer): Integer
          verify "f" { (1) == 1
            (0) == 2 }
        {
          let ok = match Code(n) { Low => false, v => true };
          if (ok) { return 1; }
          return 2;
        }
        """)]
    [InlineData("r2-2a-guarded-opt-bool-if-cond", 4,
        """
        module P.OptB
        pure F(opt: Option<Boolean>, fallback: Boolean): Integer
          verify "f" {
            (Some(true), false) == 1
            (Some(false), true) == 0
            (None, true) == 1
            (None, false) == 0
          }
        {
          if (if (opt != None) { opt } else { fallback }) { return 1; }
          return 0;
        }
        """)]
    [InlineData("r2-2b-two-guarded-opt-bool-if-cond", 6,
        """
        module P.TwoOpt
        pure F(a: Option<Boolean>, b: Option<Boolean>, pick: Boolean): Integer
          verify "f" {
            (a: Some(true), b: Some(false), pick: true) == 1
            (a: Some(false), b: Some(true), pick: true) == 0
            (a: Some(true), b: Some(false), pick: false) == 0
            (a: Some(false), b: Some(true), pick: false) == 1
            (a: None, b: Some(true), pick: true) == 2
            (a: Some(true), b: None, pick: true) == 2
          }
        {
          if (a == None || b == None) { return 2; }
          if (if (pick) { a } else { b }) { return 1; }
          return 0;
        }
        """)]
    [InlineData("r2-2c-guarded-opt-bool-match-cond", 5,
        """
        module P.OptMatch
        pure F(opt: Option<Boolean>, n: Integer, fallback: Boolean): Integer
          verify "f" {
            (Some(true), 1, false) == 1
            (Some(false), 1, true) == 0
            (Some(true), 2, false) == 0
            (Some(false), 2, true) == 1
            (None, 1, true) == 2
          }
        {
          if (opt == None) { return 2; }
          if (match n { 1 => opt, _ => fallback }) { return 1; }
          return 0;
        }
        """)]
    public void BranchingConditionPreservesItsBindings(string probe, int rows, string source)
    {
        _ = probe;
        AssertRows(source, rows);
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
        Assert.Equal(["E.B"], ContractValidator.ObligationsOf(module, [module]).Single().Rejections);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var error = Assert.Single(diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(("TRULIC3003", DiagnosticSeverity.Error, 3, 1, "Rejection 'E.A' is declared in `rejects E` but never used in function 'F'"),
            (error.Code, error.Severity, error.Location.Line, error.Location.Column, error.Message));
        AssertRows(source, 3, allowUnusedRejection: true);
    }

    private static string Ordered(string form, string pattern, string first, string last) =>
        form == "match" ? $"match n {{ {pattern} => {first}, _ => {last} }}"
            : $"table (n) {{ ({pattern}) => {first}\n(_) => {last} }}";

    private static string Producer(string declarations, string clause, string head, string rows, bool check, string setup = "") =>
        $"module P.Review\n{declarations}\npure F(n: Integer): Integer rejects {clause}\n"
        + (check ? $"check n == 1 rejects {head}\n" : "")
        + $"verify \"f\" {{ {rows} }}\n"
        + (check ? "{ return n; }" : $"{{ {setup} if (n != 1) {{ reject {head}; }} return n; }}");
}
