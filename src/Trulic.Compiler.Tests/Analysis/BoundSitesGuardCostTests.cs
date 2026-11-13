using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An arm or row runs only where no earlier one matched, so its guards hold one
/// exclusion for each earlier arm or row. The guards a walk records grow with
/// the square of the arm count; a walk that copies the list once per exclusion
/// grows with the cube, and every consumer of the binder walk pays for it.
/// </summary>
public class BoundSitesGuardCostTests
{
    [Theory]
    [InlineData("match")]
    [InlineData("table")]
    public void FirstMatchExclusions_GrowWithTheSquareOfTheArmCount(string shape)
    {
        var small = WalkAllocation(shape, 150);
        var large = WalkAllocation(shape, 300);

        // Twice the arms: four times the bytes for square growth, eight for cube.
        Assert.True(large < small * 6,
            $"{shape}: one walk allocated {small} bytes over 150 arms and {large} bytes over 300 arms");
    }

    private static long WalkAllocation(string shape, int arms)
    {
        var module = TrulicParser.Parse(Source(shape, arms));
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var analysis = ModuleAnalysis.Build(module);
        var last = LastArmBody(module);
        BoundSites.Collect(root, analysis, node => ReferenceEquals(node, last));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var sites = BoundSites.Collect(root, analysis, node => ReferenceEquals(node, last));
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        // The fallback arm carries one exclusion per earlier arm; a match arm
        // also carries its own pattern, and a table's `_` column adds nothing.
        var guards = Assert.Single(sites).Guards;
        Assert.Equal(shape == "match" ? arms + 1 : arms, guards.Count);
        Assert.All(guards.Take(arms), guard => Assert.True(guard.Negated));
        return bytes;
    }

    private static string Source(string shape, int arms)
    {
        var lines = string.Join("\n", Enumerable.Range(0, arms).Select(i =>
            shape == "match" ? $"    {i} => {i}" : $"    ({i}) => {i}"));
        var body = shape == "match"
            ? $"  return match n {{\n{lines}\n    _ => 0\n  }};"
            : $"  return table (n) {{\n{lines}\n    (_) => 0\n  }};";
        return $"module Test.GuardCost\npure Pick(n: Integer): Integer {{\n{body}\n}}\n";
    }

    private static AstNode LastArmBody(ModuleDecl module)
    {
        var function = Assert.IsType<FunctionDecl>(Assert.Single(module.Declarations));
        var value = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements)).Value;
        return value switch
        {
            MatchExpr match => match.Arms[^1].Body,
            TableExpr table => table.Rows[^1].Result,
            _ => throw new InvalidOperationException(value.GetType().Name),
        };
    }
}
