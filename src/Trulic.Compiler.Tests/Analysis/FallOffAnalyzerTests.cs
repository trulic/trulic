using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The cost of the fall-off rule (#1355) that the body-end grid
/// (<c>BodyEndGridTests</c>) does not measure.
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
              verify "v" { (0) == 0 }
            {
              {{nested}}
              return n;
            }
            """;

        var analysis = Task.Run(() => SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]));

        var result = await analysis.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.BodyEndsWithoutValue);
    }
}
