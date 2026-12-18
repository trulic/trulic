using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>The plan for one suggested row (the editor's quick fix) formats only the verify block when the
/// block cannot take the row as written. It keeps the text outside the block.</summary>
public class RowSuggestionPlanTests
{
    private const string Row = "(2) == ___";

    [Fact]
    public void ADocCommentAboveTheBlock_StaysAndTheRowIsPlanned()
    {
        const string source = "module M\npure F(n: Integer): Integer\n{\n    return n\n\n    /// A test\n    verify \"f\" { (1) == 1 }\n}\n";

        var updated = Planned(source);

        Assert.Equal(1, CountOf(updated, "/// A test"));
        Assert.Contains(Row, updated, StringComparison.Ordinal);
    }

    [Fact]
    public void ACarriageReturnOnlySource_GetsTheRow_WithItsOwnLineBreaks()
    {
        const string source = "module M\rpure F(n: Integer): Integer\r{\r    return n\r\r    verify \"f\" { (1) == 1 }\r}\r";

        var updated = Planned(source);

        Assert.Contains(Row, updated, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void ACommentInAnInlineBlock_KeepsItsLineBreak()
    {
        const string source = "module M\r\npure F(n: Integer): Integer\r\n{\r\n    return n\r\n\r\n    verify \"f\" { (1) == 1 /* C\r\nD */ }\r\n}\r\n";

        var updated = Planned(source);

        Assert.Contains("/* C\r\nD */", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\r", updated, StringComparison.Ordinal);
        Assert.Contains(Row, updated, StringComparison.Ordinal);
    }

    [Fact]
    public void EachFunctionOfAModule_IsPlannedOnOneTree()
    {
        // The planner takes the parsed source, so a batch parses the module once, not once for each function.
        var source = "module M\n" + string.Concat(Enumerable.Range(0, 50).Select(i =>
            $"pure F{i}(n: Integer): Integer\n{{\n  return n\n\n  verify \"f{i}\" {{\n    (1) == 1\n  }}\n}}\n"));
        var tree = Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source);
        var module = Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree)!;

        var insertions = module.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>()
            .Select(function => RowSuggestion.Plan(tree, function, [Row])!.Value)
            .ToList();

        var updated = Trulic.Compiler.Syntax.Tree.TextChange.Apply(source, insertions);
        Assert.Empty(TrulicParser.TryParse(updated).Diagnostics);
        Assert.Equal(50, CountOf(updated, "    " + Row + "\n  }"));
    }

    private static string Planned(string source)
    {
        var module = TrulicParser.TryParse(source).Module!;
        var plan = RowSuggestion.PlanOne(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source), module, "F", [Row]);
        Assert.NotNull(plan);
        var updated = RowSuggestion.Apply(plan.Value.Source, plan.Value.Insertion);
        Assert.Empty(TrulicParser.TryParse(updated).Diagnostics);
        return updated;
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
            count++;
        return count;
    }
}
