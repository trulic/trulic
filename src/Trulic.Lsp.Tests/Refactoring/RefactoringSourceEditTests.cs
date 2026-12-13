using Trulic.Compiler.Syntax.Tree;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>Move and extract edits on the text an editor holds: each line break the lexer knows, comments
/// next to the edited declarations, and declarations that share a line. The edits are applied the way an
/// editor applies them, with a position past the end clamped to the end.</summary>
public class RefactoringSourceEditTests
{
    private const string Target = "module Mv.Target\n\ntype Unrelated: Integer";

    [Theory]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public void Move_KeepsTheLineBreaksOfEachFile(string lineBreak)
    {
        var source = Lines(lineBreak,
            "module Mv.Source", "", "shape Standalone {", "  Name: String", "}", "", "type Keep: String", "");
        var target = Lines(lineBreak, "module Mv.Target", "", "type Unrelated: Integer", "");

        var (moved, into) = Move(source, target, line: 3, column: 8);

        Assert.Equal(Lines(lineBreak, "module Mv.Source", "", "type Keep: String", ""), moved);
        Assert.Equal(
            Lines(lineBreak, "module Mv.Target", "", "type Unrelated: Integer", "",
                "shape Standalone {", "  Name: String", "}", ""),
            into);
    }

    [Fact]
    public void Move_IntoTargetWithoutFinalLineBreak_KeepsABlankLineBeforeTheDeclaration()
    {
        var source = "module Mv.Source\n\ntype Moved: String\n\ntype Keep: String\n";

        var (_, into) = Move(source, Target, line: 3, column: 6);

        Assert.Equal("module Mv.Target\n\ntype Unrelated: Integer\n\ntype Moved: String\n", into);
    }

    [Fact]
    public void Move_CommentDirectlyAboveTheDeclaration_TravelsWithIt()
    {
        var source = "module Mv.Source\n\ntype Keep: String\n\n// Counts things.\nshape Counter {\n  Count: Integer\n}\n";

        var (moved, into) = Move(source, Target, line: 6, column: 7);

        Assert.Equal("module Mv.Source\n\ntype Keep: String\n\n", moved);
        Assert.Equal(
            "module Mv.Target\n\ntype Unrelated: Integer\n\n// Counts things.\nshape Counter {\n  Count: Integer\n}\n",
            into);
    }

    [Fact]
    public void Move_CommentAboveTheNextDeclaration_StaysWithIt()
    {
        var source = "module Mv.Source\n\nshape Counter {\n  Count: Integer\n}\n// Keeps things.\ntype Keep: String\n";

        var (moved, into) = Move(source, Target, line: 3, column: 7);

        Assert.Equal("module Mv.Source\n\n// Keeps things.\ntype Keep: String\n", moved);
        Assert.Equal("module Mv.Target\n\ntype Unrelated: Integer\n\nshape Counter {\n  Count: Integer\n}\n", into);
    }

    [Fact]
    public void Move_DeclarationThatSharesItsLine_MovesOnlyThatDeclaration()
    {
        var source = "module Mv.Source\n\ntype Keep: String type Stay: Integer\n\ntype Other: String\n";

        var (moved, into) = Move(source, Target, line: 3, column: 6);

        Assert.Equal("module Mv.Source\n\ntype Stay: Integer\n\ntype Other: String\n", moved);
        Assert.Equal("module Mv.Target\n\ntype Unrelated: Integer\n\ntype Keep: String\n", into);
    }

    [Fact]
    public void Move_ImportItWouldRemoveHoldsAComment_Refuses()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///shared.trulic", "module Mv.Shared\n\nshape Common {\n  Id: String\n}\n");
        workspace.OpenDocument("file:///source.trulic",
            "module Mv.Source\n\nimport Mv.Shared { Common } // only for Holder\n\nshape Holder {\n  Item: Common\n}\n\ntype Keep: String\n");
        workspace.OpenDocument("file:///target.trulic", Target);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 5, 7, "Mv.Target");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RefactorWouldDropComment, outcome.Refusal?.Code);
    }

    [Fact]
    public void Move_ReferencingImportWithAComment_KeepsTheComment()
    {
        const string consumer =
            "module Mv.Consumer\n\nimport Mv.Source { Keep, Standalone } // both shapes\n\npure Use(s: Standalone, k: Keep): Keep\n{\n  return k;\n}\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic",
            "module Mv.Source\n\nshape Standalone {\n  Name: String\n}\n\ntype Keep: String\n");
        workspace.OpenDocument("file:///target.trulic", Target);
        workspace.OpenDocument("file:///consumer.trulic", consumer);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            "module Mv.Consumer\n\nimport Mv.Source { Keep } // both shapes\nimport Mv.Target { Standalone }\n\npure Use(s: Standalone, k: Keep): Keep\n{\n  return k;\n}\n",
            ApplyAsEditor(consumer, outcome.Edits!.Where(e => e.Uri == "file:///consumer.trulic")));
    }

    [Fact]
    public void ExtractType_SubjectNameInsideAString_StaysInTheString()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"amount is negative\")");

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"amount is negative\")\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount;\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_CommentAboveTheFunction_StaysAboveIt()
    {
        var source = "module Ex.Checks\n\n// Takes money out.\npure Withdraw(amount: Decimal, balance: Decimal): Decimal\n"
            + "  check amount >= 0.0 rejects InvalidAmount(\"negative\")\n{\n  return balance - amount;\n}\n";

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\")\n\n"
            + "// Takes money out.\npure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount;\n}\n",
            ExtractType(source, line: 5));
    }

    [Fact]
    public void ExtractType_CommentOnTheClause_GoesToTheAlias()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"negative\") // never below zero");

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\") // never below zero\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount;\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_IdenticalClauseWithAComment_StaysAsWritten()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"negative\")")
            + "\npure Deposit(sum: Decimal, balance: Decimal): Decimal\n  check sum >= 0.0 rejects InvalidAmount(\"negative\") // see policy\n{\n  return balance + sum;\n}\n";

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\")\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount;\n}\n"
            + "\npure Deposit(sum: Decimal, balance: Decimal): Decimal\n  check sum >= 0.0 rejects InvalidAmount(\"negative\") // see policy\n{\n  return balance + sum;\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_ClauseThatSharesItsLineAndHoldsAComment_Refuses()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic",
            "module Ex.Checks\n\npure Withdraw(amount: Decimal): Decimal check amount >= 0.0 rejects InvalidAmount(\"negative\") // why\n{\n  return amount;\n}\n");

        var outcome = ExtractEngine.ExtractType(workspace, "file:///checks.trulic", 3, 45, "NonNegativeAmount");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RefactorWouldDropComment, outcome.Refusal?.Code);
    }

    [Fact]
    public void ExtractType_CrlfModule_WritesCrlf()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"negative\")").Replace("\n", "\r\n");

        Assert.Equal(
            ("module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\")\n\n"
                + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount;\n}\n")
            .Replace("\n", "\r\n"),
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractFunction_CommentAboveTheNextDeclaration_StaysWithIt()
    {
        var source = "module Ex.Body\n\npure Price(quantity: Integer, unitPrice: Decimal): Decimal\n{\n  return quantity * unitPrice;\n}\n"
            + "// Always zero.\npure Zero(): Decimal\n{\n  return 0.0;\n}\n";

        Assert.Equal(
            "module Ex.Body\n\npure Price(quantity: Integer, unitPrice: Decimal): Decimal\n{\n  return Subtotal(quantity, unitPrice);\n}\n"
            + "\npure Subtotal(quantity: Integer, unitPrice: Decimal): Rational\n{\n  return quantity * unitPrice;\n}\n"
            + "// Always zero.\npure Zero(): Decimal\n{\n  return 0.0;\n}\n",
            ExtractFunction(source, 5, 10, 5, 30, "Subtotal"));
    }

    [Fact]
    public void ExtractFunction_CrOnlyModule_Extracts()
    {
        var source = Lines("\r", "module Ex.Body", "", "pure Price(quantity: Integer, unitPrice: Decimal): Decimal", "{",
            "  return quantity * unitPrice;", "}", "");

        Assert.Equal(
            Lines("\r", "module Ex.Body", "", "pure Price(quantity: Integer, unitPrice: Decimal): Decimal", "{",
                "  return Subtotal(quantity, unitPrice);", "}", "",
                "pure Subtotal(quantity: Integer, unitPrice: Decimal): Rational", "{", "  return quantity * unitPrice;", "}", ""),
            ExtractFunction(source, 5, 10, 5, 30, "Subtotal"));
    }

    private static string Withdraw(string check) =>
        $"module Ex.Checks\n\npure Withdraw(amount: Decimal, balance: Decimal): Decimal\n  {check}\n{{\n  return balance - amount;\n}}\n";

    private static string Lines(string lineBreak, params string[] lines) => string.Join(lineBreak, lines);

    private static (string Source, string Target) Move(string source, string target, int line, int column)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", source);
        workspace.OpenDocument("file:///target.trulic", target);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", line, column, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        return (
            ApplyAsEditor(source, outcome.Edits.Where(e => e.Uri == "file:///source.trulic")),
            ApplyAsEditor(target, outcome.Edits.Where(e => e.Uri == "file:///target.trulic")));
    }

    private static string ExtractType(string source, int line)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", source);

        var outcome = ExtractEngine.ExtractType(workspace, "file:///checks.trulic", line, 3, "NonNegativeAmount");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        return ApplyAsEditor(source, outcome.Edits);
    }

    private static string ExtractFunction(
        string source, int startLine, int startColumn, int endLine, int endColumn, string name)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", source);

        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", startLine, startColumn, endLine, endColumn, name);

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        return ApplyAsEditor(source, outcome.Edits);
    }

    /// <summary>Applies <paramref name="edits"/> as an editor does: a line past the last one, or a column
    /// past the end of its line, is clamped to that end.</summary>
    internal static string ApplyAsEditor(string text, IEnumerable<RangeEdit> edits)
    {
        var lines = new LineMap(text);
        int Offset(int line, int column) => line > lines.LineCount
            ? text.Length
            : Math.Min(lines.LineStart(line) + column - 1, lines.LineEnd(line));
        return TextChange.Apply(text, edits.Select(e =>
        {
            var start = Offset(e.StartLine, e.StartColumn);
            return new TextChange(new SourceSpan(start, Offset(e.EndLine, e.EndColumn) - start), e.NewText);
        }));
    }
}
