using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class RejectionFollowupsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnedResultCannotCarryBraces(bool check)
    {
        const string head = "if (n == 2) { Code.Low {} } else { Code.High }";
        var source = $$"""
            module P.Cons
            type Code: Integer
              check value > 0 rejects Low("too low")
              check value < 100 rejects High("too high")
              verify "c" { (1) == 1
                (0) rejects Low
                (100) rejects High }
            pure F(n: Integer): Integer rejects Code.Low | Code.High
            {{(check ? $"check n == 1 rejects {head}" : "")}}
              verify "f" { (1) == 1
                (2) rejects Code.Low
                (3) rejects Code.High }
            { {{(check ? "" : $"if (n != 1) {{ reject {head}; }}")}} return n; }
            """;
        var (line, column) = At(source, "Code.Low {}");
        Assert.Equal([("TRULIC2172", line, column,
            "Rejection 'Code.Low' carries no fields: the rejection of an alias or a record is named, never built.")], Errors(source));
    }

    public static IEnumerable<object[]> AppliedLeaves()
    {
        foreach (var position in new[] { "check", "body" })
            foreach (var form in new[] { "if", "match", "nested" })
                foreach (var clause in new[] { "", "Code.Low | Code.High", "E | Code.Low | Code.High" })
                {
                    // #1520 owns computed body rejection with no clause.
                    if (clause.Length == 0 && position == "body")
                        continue;
                    foreach (var applied in new[] { "Low", "High", "both" })
                        yield return [position, form, clause, applied];
                }
    }

    [Fact]
    public void AppliedLeafPopulation() => Assert.Equal(45, AppliedLeaves().Count());

    [Fact]
    public void AppliedOnlyMemberIsRefusedAtItsResult()
    {
        const string source = """
            module P.C1a
            type Code: Integer check value > 0 rejects Worse
              verify "c" { (1) == 1
                (0) rejects Worse }
            pure F(n: Integer): Integer rejects Code.Worse
              check n == 1 rejects if (n == 2) { Code.Worse("x") } else { Code.Worse }
              verify "f" { (1) == 1
                (2) rejects Code.Worse }
            { return n; }
            """;
        var (line, column) = At(source, """Code.Worse("x")""");
        Assert.Equal([("TRULIC2172", line, column,
            "'Code.Worse' is named, not built: the text after it in the type's check is the check's message, not a payload.")],
            Errors(source));
    }

    [Theory]
    [MemberData(nameof(AppliedLeaves))]
    public void OnlyAppliedOwnedResultsAreRefused(string position, string form, string clause, string applied)
    {
        var low = applied != "High" ? """Code.Low("x")""" : "Code.Low";
        var high = applied != "Low" ? """Code.High("y")""" : "Code.High";
        var head = form switch
        {
            "match" => $"match n {{ 2 => {low}, _ => {high} }}",
            "nested" => $"if (n == 2) {{ if (n > 0) {{ {low} }} else {{ Code.Low }} }} else {{ {high} }}",
            _ => $"if (n == 2) {{ {low} }} else {{ {high} }}",
        };
        var contract = clause.Length == 0 ? "" : $" rejects {clause}";
        var check = position == "check" ? $"  check n == 1 rejects {head}" : "";
        var body = position == "body" ? $"  if (n != 1) {{ reject {head}; }}" : "";
        var rows = clause.Length == 0 ? "" : "\n    (2) rejects Code.Low\n    (3) rejects Code.High";
        var source = $$"""
            module P.C1a
            error E { Bad }
            type Code: Integer
              check value > 0 rejects Low("too low")
              check value < 100 rejects High("too high")
              verify "c" { (1) == 1
                (0) rejects Low
                (100) rejects High }
            pure F(n: Integer): Integer{{contract}}
            {{check}}
              verify "f" { (1) == 1{{rows}} }
            {
            {{body}}
              return n;
            }
            """;
        var expected = new List<(string, int, int, string)>();
        if (clause.StartsWith("E |", StringComparison.Ordinal))
            expected.Add(("TRULIC3003", 9, 1, $"Rejection 'E.Bad' is declared in `rejects {clause}` but never used in function 'F'"));
        if (applied != "High") expected.Add(Applied("Low", low));
        if (applied != "Low") expected.Add(Applied("High", high));
        Assert.Equal(expected, Errors(source));

        (string, int, int, string) Applied(string member, string written)
        {
            var (line, column) = At(source, written);
            return ("TRULIC2172", line, column, position == "check"
                ? $"'Code.{member}' is named, not built: the text after it in the type's check is the check's message, not a payload."
                : $"'Code.{member}' gets its message from the check that declares it. Write the member alone, without arguments.");
        }
    }

    [Theory]
    [InlineData("[]", "List", "E")]
    [InlineData("[]", "List", "E | Other")]
    [InlineData("None", "Option", "E")]
    [InlineData("None", "Option", "E | Other")]
    [InlineData("[1]", "List<Integer>", "E")]
    public void ContainerHeadCannotFillAnErrorChannel(string head, string family, string clause)
    {
        var source = $$"""
            module P.S41
            error E { Bad }
            error Other { X }
            pure F(n: Integer): Integer
              rejects {{clause}}
              check n != 3 rejects {{head}}
              verify "f" { (1) == 1
                (3) rejects E.Bad }
            {
              return n;
            }
            """;
        var expected = new List<(string, int, int, string)>();
        if (clause == "E")
            expected.Add(("TRULIC3003", 4, 1, "Rejection variant 'Bad' is declared in 'E' but never used in function 'F'"));
        else
            foreach (var member in new[] { "E.Bad", "Other.X" })
                expected.Add(("TRULIC3003", 4, 1, $"Rejection '{member}' is declared in `rejects {clause}` but never used in function 'F'"));
        expected.Add(("TRULIC3004", 6, 24,
            $"Rejection value of '{family}' is not carried by 'rejects {clause}' in function 'F'"));
        Assert.Equal(expected, Errors(source));
    }

    [Theory]
    [InlineData("value.contains(\"a\")", "Boolean")]
    [InlineData("true", "Boolean")]
    [InlineData("5", "Integer")]
    public void TypeCheckMessageTakesString(string head, string type)
    {
        var source = $$"""
            module P.T
            type Code: String
              check value != "" rejects {{head}}
              verify "c" { ("b") == "b" }
            """;
        Assert.Equal([("TRULIC2115", 3, 29,
            $"`{head}` is `{type}`, and this slot is `String`, which it does not convert to")], Errors(source));
    }

    [Theory]
    [InlineData("let")]
    [InlineData("check")]
    [InlineData("reject")]
    public void PredicateReportsItsOwnBranchDisagreement(string position)
    {
        const string predicate = "if (n == 3) { E.B } else { Other.X }";
        var head = $"if (n == 2) {{ E.A }} else if ({predicate}) {{ E.B }} else {{ E.A }}";
        var contract = position == "let" ? "" : " rejects E";
        var check = position == "check" ? $"  check n == 1 rejects {head}" : "";
        var body = position switch
        {
            "check" => "",
            "let" => $"let x = if ({predicate}) {{ 1 }} else {{ 2 }};",
            _ => $"if (n != 1) {{ reject {head}; }}",
        };
        var rows = position == "let" ? "" : "\n(2) rejects E.A\n(3) rejects E.B";
        var source = $$"""
            module P.MX
            error E { A, B }
            error Other { X }
            pure F(n: Integer): Integer{{contract}}
            {{check}}
              verify "f" { (1) == 1{{rows}} }
            { {{body}} return n; }
            """;
        var (line, column) = At(source, "Other.X");
        var errors = Errors(source);
        Assert.Equal([("TRULIC2147", line, column,
            "The branches of this `if` give `E` and `Other`, which have no common type: "
            + "`E` and `Other` are different declarations, and a declared type converts to no other. "
            + "Every result of an `if` condition must convert to `Boolean`.")], errors);

        const string sameType = "if (n == 3) { E.B } else { E.A }";
        var (predicateLine, predicateColumn) = At(source, predicate);
        Assert.Equal([("TRULIC2004", predicateLine, predicateColumn,
            "An `if` condition must be a `Boolean`, but this expression has the type `E`")],
            Errors(source.Replace(predicate, sameType, StringComparison.Ordinal)));
        Assert.Empty(Errors(source.Replace(predicate, "if (n == 3) { true } else { false }", StringComparison.Ordinal)));
    }

    private static (int Line, int Column) At(string source, string fragment)
    {
        var index = source.IndexOf(fragment, StringComparison.Ordinal);
        return (source[..index].Count(c => c == '\n') + 1, index - source.LastIndexOf('\n', index));
    }

    private static (string Code, int Line, int Column, string Message)[] Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message)).ToArray();
}
