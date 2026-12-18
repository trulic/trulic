using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The fall-off rule and its cost (#1355), and a statement after one that leaves on every path.
/// </summary>
public class FallOffAnalyzerTests
{
    /// <summary>A body of open <c>if</c> branches nested deep, closed by a
    /// final <c>return</c>, is read once per statement. A rule that read a
    /// block's last statement twice doubled its work at each level, so this
    /// depth would not finish.</summary>
    [Fact]
    public async Task DeeplyNestedOpenBranches_AreReadInLinearTime()
    {
        const int depth = 40;
        var nested = "let x = 1;";
        for (var i = 0; i < depth; i++)
            nested = $"if (n > {i}) {{ {nested} }} else {{ return 0; }}";
        var source = $$"""
            module Test.Deep

            pure F(n: Integer): Integer
            {
              {{nested}}
              return n

              verify "v" { (0) == 0 }
            }
            """;

        var analysis = Task.Run(() => SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]));

        var result = await analysis.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.BodyEndsWithoutValue);
    }

    /// <summary>A statement after one on which every path returns or rejects is unreachable, also in a nested block.</summary>
    [Fact]
    public void AStatementAfterOneThatAlwaysLeaves_IsUnreachable()
    {
        const string source = """
            module Test.After

            error Fault { Neg }

            pure Branches(n: Integer): Integer
            {
              if (n > 0) {
                return 1
              } else {
                return 2
              }
              return 3

              verify "v" {
                (1) == 1
              }
            }

            pure Arms(b: Boolean): Integer rejects Fault
            {
              match b {
                true => return 1
                false => reject Fault.Neg
              }
              return 3

              verify "v" {
                (true) == 1
                (false) rejects Fault.Neg
              }
            }

            pure Nested(n: Integer): Integer
            {
              if (n > 0) {
                return 1
                let y = 2
              }
              return n

              verify "v" {
                (1) == 1
              }
            }
            """;

        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UnreachableStatement)
            .Select(d => $"{d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Help}");

        Assert.Equal(
            [
                "Error 12:3 Function 'Branches': the statement at line 12 is unreachable: both branches of the `if` at line 7 return or reject. | remove it and the statements after it",
                "Error 25:3 Function 'Arms': the statement at line 25 is unreachable: every arm of the `match` at line 21 returns or rejects. | remove it and the statements after it",
                "Error 37:5 Function 'Nested': the statement at line 37 is unreachable: the `return` at line 36 leaves the function. | remove it and the statements after it",
            ],
            diagnostics);
    }

    /// <summary>A guard clause leaves only on one path, so the statements after it run.</summary>
    [Fact]
    public void AStatementAfterAGuardClause_IsReachable()
    {
        const string source = """
            module Test.Guard

            pure F(n: Integer): Integer
            {
              if (n > 0) {
                return 1
              }
              match n {
                0 => return 0
                _ => {
                  let m = n
                }
              }
              return n

              verify "v" {
                (1) == 1
                (0) == 0
              }
            }
            """;

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.UnreachableStatement);
    }
}
