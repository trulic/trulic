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
            "module Mv.Consumer\n\nimport Mv.Source { Keep, Standalone } // both shapes\n\npure Use(s: Standalone, k: Keep): Keep\n{\n  return k\n}\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic",
            "module Mv.Source\n\nshape Standalone {\n  Name: String\n}\n\ntype Keep: String\n");
        workspace.OpenDocument("file:///target.trulic", Target);
        workspace.OpenDocument("file:///consumer.trulic", consumer);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            "module Mv.Consumer\n\nimport Mv.Source { Keep } // both shapes\nimport Mv.Target { Standalone }\n\npure Use(s: Standalone, k: Keep): Keep\n{\n  return k\n}\n",
            ApplyAsEditor(consumer, outcome.Edits!.Where(e => e.Uri == "file:///consumer.trulic")));
    }

    [Fact]
    public void ExtractType_SubjectNameInsideAString_StaysInTheString()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"amount is negative\")");

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"amount is negative\")\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_CommentAboveTheFunction_StaysAboveIt()
    {
        var source = "module Ex.Checks\n\n// Takes money out.\npure Withdraw(amount: Decimal, balance: Decimal): Decimal\n"
            + "  check amount >= 0.0 rejects InvalidAmount(\"negative\")\n{\n  return balance - amount\n}\n";

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\")\n\n"
            + "// Takes money out.\npure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount\n}\n",
            ExtractType(source, line: 5));
    }

    [Fact]
    public void ExtractType_CommentOnTheClause_GoesToTheAlias()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"negative\") // never below zero");

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\") // never below zero\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_IdenticalClauseWithAComment_StaysAsWritten()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"negative\")")
            + "\npure Deposit(sum: Decimal, balance: Decimal): Decimal\n  check sum >= 0.0 rejects InvalidAmount(\"negative\") // see policy\n{\n  return balance + sum\n}\n";

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\")\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount\n}\n"
            + "\npure Deposit(sum: Decimal, balance: Decimal): Decimal\n  check sum >= 0.0 rejects InvalidAmount(\"negative\") // see policy\n{\n  return balance + sum\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_ClauseThatSharesItsLineAndHoldsAComment_CarriesTheComment()
    {
        var source = "module Ex.Checks\n\npure Withdraw(amount: Decimal): Decimal check amount >= 0.0 rejects InvalidAmount(\"negative\") // why\n{\n  return amount\n}\n";

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\") // why\n\n"
            + "pure Withdraw(amount: NonNegativeAmount): Decimal \n{\n  return amount\n}\n",
            ExtractType(source, line: 3, column: 45));
    }

    [Fact]
    public void ExtractType_CommentOnTheHeaderBeforeTheClause_StaysOnTheHeader()
    {
        var source = "module Ex.Checks\n\npure F(x: Integer): Integer /* why\n*/ check x >= 0 rejects Bad.Invalid\n{\n  return x\n}\n";

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Integer\n  check value >= 0 rejects Bad.Invalid\n\n"
            + "pure F(x: NonNegativeAmount): Integer /* why\n*/ \n{\n  return x\n}\n",
            ExtractType(source, line: 4, column: 4));
    }

    [Fact]
    public void ExtractType_CrlfModule_WritesCrlf()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"negative\")").Replace("\n", "\r\n");

        Assert.Equal(
            ("module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\")\n\n"
                + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount\n}\n")
            .Replace("\n", "\r\n"),
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractFunction_CommentAboveTheNextDeclaration_StaysWithIt()
    {
        var source = "module Ex.Body\n\npure Price(quantity: Integer, unitPrice: Decimal): Decimal\n{\n  return quantity * unitPrice\n}\n"
            + "// Always zero.\npure Zero(): Decimal\n{\n  return 0.0\n}\n";

        Assert.Equal(
            "module Ex.Body\n\npure Price(quantity: Integer, unitPrice: Decimal): Decimal\n{\n  return Subtotal(quantity, unitPrice)\n}\n"
            + "\npure Subtotal(quantity: Integer, unitPrice: Decimal): Rational\n{\n  return quantity * unitPrice\n}\n"
            + "// Always zero.\npure Zero(): Decimal\n{\n  return 0.0\n}\n",
            ExtractFunction(source, 5, 10, 5, 30, "Subtotal"));
    }

    [Fact]
    public void ExtractFunction_CrOnlyModule_Extracts()
    {
        var source = Lines("\r", "module Ex.Body", "", "pure Price(quantity: Integer, unitPrice: Decimal): Decimal", "{",
            "  return quantity * unitPrice", "}", "");

        Assert.Equal(
            Lines("\r", "module Ex.Body", "", "pure Price(quantity: Integer, unitPrice: Decimal): Decimal", "{",
                "  return Subtotal(quantity, unitPrice)", "}", "",
                "pure Subtotal(quantity: Integer, unitPrice: Decimal): Rational", "{", "  return quantity * unitPrice", "}", ""),
            ExtractFunction(source, 5, 10, 5, 30, "Subtotal"));
    }

    [Fact]
    public void Move_IntoTargetEndingInACommentRun_InsertsAfterTheWholeRun()
    {
        const string target = "module Mv.Target\n\nshape Unrelated {\n  Id: String\n} /* one\n*/ /* two\n*/\n";

        var (_, into) = Move("module Mv.Source\n\ntype Moved: String\n\ntype Keep: String\n", target, line: 3, column: 6);

        Assert.Equal(target + "\ntype Moved: String\n", into);
    }

    [Fact]
    public void Move_DeclarationFollowedByACommentRun_CarriesTheWholeRun()
    {
        var source = "module Mv.Source\n\nshape Counter {\n  Count: Integer\n} /* one\n*/ /* two\n*/\n\ntype Keep: String\n";

        var (moved, into) = Move(source, Target, line: 3, column: 7);

        Assert.Equal("module Mv.Source\n\ntype Keep: String\n", moved);
        Assert.Equal(
            "module Mv.Target\n\ntype Unrelated: Integer\n\nshape Counter {\n  Count: Integer\n} /* one\n*/ /* two\n*/\n",
            into);
    }

    [Fact]
    public void Move_MergeIntoAnImportThatHoldsAComment_Refuses()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///dep.trulic",
            "module Mv.Dep\n\nshape Common {\n  Id: String\n}\n\nshape Other {\n  Id: String\n}\n");
        workspace.OpenDocument("file:///source.trulic",
            "module Mv.Source\n\nimport Mv.Dep { Common }\n\nshape Holder {\n  Item: Common\n}\n");
        workspace.OpenDocument("file:///target.trulic",
            "module Mv.Target\n\nimport Mv.Dep {\n  /* keep this */ Other\n}\n\nshape Unrelated {\n  Item: Other\n}\n");

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 5, 7, "Mv.Target");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RefactorWouldDropComment, outcome.Refusal?.Code);
        Assert.Contains("the comment on line 4.", outcome.Refusal!.Message);
    }

    [Fact]
    public void Move_SourceImportSharesItsLineWithCode_AddsTheImportOnItsOwnLine()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///dep.trulic", "module Mv.Dep\n\nshape Common {\n  Id: String\n}\n");
        const string source = "module Mv.Source\n\nimport Mv.Dep { Common } type Keep: String\n\nshape Counter {\n  Count: Integer\n}\n\n"
            + "pure Use(c: Counter): Counter\n{\n  return c\n}\n";
        workspace.OpenDocument("file:///source.trulic", source);
        workspace.OpenDocument("file:///target.trulic", Target);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 5, 7, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            "module Mv.Source\n\nimport Mv.Dep { Common }\nimport Mv.Target { Counter }\ntype Keep: String\n\n"
            + "pure Use(c: Counter): Counter\n{\n  return c\n}\n",
            ApplyAsEditor(source, outcome.Edits!.Where(e => e.Uri == "file:///source.trulic")));
    }

    [Fact]
    public void ExtractType_ClauseFollowedByACommentRun_CarriesTheWholeRun()
    {
        var source = Withdraw("check amount >= 0.0 rejects InvalidAmount(\"negative\") /* one\n*/ /* two */");

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  check value >= 0.0 rejects InvalidAmount(\"negative\") /* one\n*/ /* two */\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_LeadingCommentOnTheClauseLine_GoesToTheAlias()
    {
        var source = Withdraw("/* never below zero */ check amount >= 0.0 rejects InvalidAmount(\"negative\")");

        Assert.Equal(
            "module Ex.Checks\n\ntype NonNegativeAmount: Decimal\n  /* never below zero */ check value >= 0.0 rejects InvalidAmount(\"negative\")\n\n"
            + "pure Withdraw(amount: NonNegativeAmount, balance: Decimal): Decimal\n{\n  return balance - amount\n}\n",
            ExtractType(source, line: 4));
    }

    [Fact]
    public void ExtractType_CursorOnACheckThatStartsOnTheContinuationLineOfAnother_ExtractsThatCheck()
    {
        var source = "module Ex.Checks\n\npure Register(age: Integer): Integer\n  check age >= 18 rejects AgeError.TooYoung\n"
            + "    because \"too young\" check age < 50 rejects AgeError.TooOld\n{\n  return age;\n}\n";

        var result = ExtractType(source, line: 5, column: 32);

        Assert.StartsWith(
            "module Ex.Checks\n\ntype NonNegativeAmount: Integer\n  check value < 50 rejects AgeError.TooOld\n\n", result);
        Assert.Contains("  check age >= 18 rejects AgeError.TooYoung\n", result);
    }

    [Fact]
    public void ExtractFunction_EnclosingFunctionFollowedByACommentRun_InsertsAfterTheWholeRun()
    {
        var source = "module Ex.Body\n\npure Price(quantity: Integer, unitPrice: Decimal): Decimal\n{\n  return quantity * unitPrice\n} /* one\n*/ /* two\n*/\n";

        Assert.Equal(
            "module Ex.Body\n\npure Price(quantity: Integer, unitPrice: Decimal): Decimal\n{\n  return Subtotal(quantity, unitPrice)\n} /* one\n*/ /* two\n*/\n"
            + "\npure Subtotal(quantity: Integer, unitPrice: Decimal): Rational\n{\n  return quantity * unitPrice\n}\n",
            ExtractFunction(source, 5, 10, 5, 30, "Subtotal"));
    }

    [Fact]
    public void Move_TwoNewImportsBeforeCodeOnTheImportLine_GoOnTheirOwnLines()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///dep.trulic", "module Mv.Dep\n\nshape Common {\n  Id: String\n}\n");
        workspace.OpenDocument("file:///dep2.trulic", "module Mv.Dep2\n\nshape Other {\n  Id: String\n}\n");
        workspace.OpenDocument("file:///extra.trulic", "module Mv.Extra\n\nshape Local {\n  Id: String\n}\n");
        workspace.OpenDocument("file:///source.trulic",
            "module Mv.Source\n\nimport Mv.Dep { Common }\nimport Mv.Dep2 { Other }\n\nshape Holder {\n  A: Common\n  B: Other\n}\n");
        const string target = "module Mv.Target\n\nimport Mv.Extra { Local } type Keep: Local\n";
        workspace.OpenDocument("file:///target.trulic", target);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 6, 7, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            "module Mv.Target\n\nimport Mv.Extra { Local }\nimport Mv.Dep { Common }\nimport Mv.Dep2 { Other }\ntype Keep: Local\n\n"
            + "shape Holder {\n  A: Common\n  B: Other\n}\n",
            ApplyAsEditor(target, outcome.Edits!.Where(e => e.Uri == "file:///target.trulic")));
    }

    [Fact]
    public void Move_CursorAtTheStartOfADeclarationRightAfterAnother_MovesThatDeclaration()
    {
        var (moved, into) = Move("module Mv.Source\n\nshape First {}shape Second {}\n", Target, line: 3, column: 15);

        Assert.Equal("module Mv.Source\n\nshape First {}\n", moved);
        Assert.Equal("module Mv.Target\n\ntype Unrelated: Integer\n\nshape Second {}\n", into);
    }

    [Fact]
    public void ExtractType_CursorAtTheStartOfACheckRightAfterAnother_ExtractsThatCheck()
    {
        var source = "module Ex.Checks\n\npure F(x: Integer): Integer\n  check x >= 0 rejects Bad.Invalid()check x < 50 rejects Bad.Invalid()\n{\n  return x\n}\n";

        var result = ExtractType(source, line: 4, column: 37);

        Assert.StartsWith("module Ex.Checks\n\ntype NonNegativeAmount: Integer\n  check value < 50 rejects Bad.Invalid()\n\n", result);
        Assert.Contains("  check x >= 0 rejects Bad.Invalid()\n", result);
    }

    [Fact]
    public void Move_DeclarationAfterTrailingCommentsOnItsLine_LeavesThemWithThePreviousDeclaration()
    {
        var source = "module Mv.Source\n\ntype Keep: Integer /* keep one\n*/ /* keep two */ type Moved: String\n";

        var (moved, into) = Move(source, Target, line: 4, column: 24);

        Assert.Equal("module Mv.Source\n\ntype Keep: Integer /* keep one\n*/ /* keep two */ \n", moved);
        Assert.Equal("module Mv.Target\n\ntype Unrelated: Integer\n\ntype Moved: String\n", into);
    }

    [Fact]
    public void Workspace_KeepsOneSyntaxTreePerDocumentVersion()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", "module A\n", version: 1);

        var first = workspace.GetSyntaxTree("file:///a.trulic");
        Assert.Same(first, workspace.GetSyntaxTree("file:///a.trulic"));

        workspace.UpdateDocument("file:///a.trulic", "module A\n\ntype B: String\n", version: 2);

        Assert.Equal("module A\n\ntype B: String\n", workspace.GetSyntaxTree("file:///a.trulic")!.Text);
    }

    [Fact]
    public void Workspace_TheTreeOfAVersion_IsItsModulesTree_OrItsOwnWhenTheParseFails()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", "module A\n", version: 1);

        Assert.Same(workspace.GetDocumentSource("file:///a.trulic")!.Tree, workspace.GetSyntaxTree("file:///a.trulic"));

        const string broken = "module A\n\nshape {\n";
        workspace.UpdateDocument("file:///a.trulic", broken, version: 2);
        Assert.Null(workspace.GetDocumentSource("file:///a.trulic"));
        Assert.False(workspace.HasSyntaxTree("file:///a.trulic"));

        var tree = workspace.GetSyntaxTree("file:///a.trulic");
        workspace.OpenDocument("file:///b.trulic", "module B\n", version: 1);

        Assert.Equal(broken, tree!.Root.ToFullString());
        Assert.True(workspace.HasSyntaxTree("file:///a.trulic"));
        Assert.Same(tree, workspace.GetSyntaxTree("file:///a.trulic"));
    }

    [Fact]
    public void Workspace_OpeningLoadingAndUpdatingADocument_ReusesOneTreePerVersion()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", "module A\n", version: 1);
        workspace.LoadDiskDocument("file:///b.trulic", "module B\n");

        Assert.True(workspace.HasSyntaxTree("file:///a.trulic"));
        Assert.True(workspace.HasSyntaxTree("file:///b.trulic"));

        var first = workspace.GetSyntaxTree("file:///a.trulic");
        Assert.Same(first, workspace.GetSyntaxTree("file:///a.trulic"));

        workspace.UpdateDocument("file:///a.trulic", "module A\n\ntype B: String\n", version: 2);
        Assert.True(workspace.HasSyntaxTree("file:///a.trulic"));
        Assert.NotSame(first, workspace.GetSyntaxTree("file:///a.trulic"));
    }

    [Fact]
    public void Workspace_ConcurrentFirstCalls_GetOneTree()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///a.trulic", "module A\n\ntype B: String\n", version: 1);
        const int callers = 16;
        using var barrier = new Barrier(callers);

        var trees = new SyntaxTree?[callers];
        var next = -1;
        var threads = Enumerable.Range(0, callers).Select(_ => new Thread(Call)).ToList();
        void Call()
        {
            barrier.SignalAndWait();
            trees[Interlocked.Increment(ref next)] = workspace.GetSyntaxTree("file:///a.trulic");
        }
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.NotNull(trees[0]);
        Assert.All(trees, tree => Assert.Same(trees[0], tree));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("extract function")]
    [InlineData("extract type")]
    [InlineData("move")]
    public void ARefactoringThatWouldAddAnError_IsRefused(string kind)
    {
        const string source = "module Ex.Source\n\nerror Fault {\n  Negative\n}\n\nshape Fee {\n  Amount: Integer\n}\n\n"
            + "pure Total(fee: Fee, extra: Integer): Integer\n  rejects Fault\n  check extra >= 0 rejects Fault.Negative\n{\n  return fee.Amount + extra\n}\n\n"
            + "pure TargetFunctions(): Integer {\n  return 1\n}\n";
        const string uri = "file:///source.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        workspace.OpenDocument("file:///target.trulic", "module Mv.Target\n\ntype Unrelated: Integer\n");

        // Each new name is one that the C# of its host already holds (TRULIC2169).
        var (refusal, edits, line) = kind switch
        {
            "rename" when RenameEngine.Rename(workspace, uri, 8, 3, "GetHashCode") is var renamed => (renamed.Refusal, renamed.Edits?.Count, "line 8 of 'source.trulic'"),
            "extract function" when ExtractEngine.ExtractFunction(workspace, uri, 15, 10, 15, 28, "SourceFunctions") is var function =>
                (function.Refusal, function.Edits?.Count, "of 'source.trulic'"),
            "extract type" when ExtractEngine.ExtractType(workspace, uri, 13, 3, "SourceFunctions") is var type =>
                (type.Refusal, type.Edits?.Count, "of 'source.trulic'"),
            _ when MoveEngine.Move(workspace, uri, 18, 6, "Mv.Target") is var moved => (moved.Refusal, moved.Edits?.Count, "of 'target.trulic'"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        Assert.Null(edits);
        Assert.Equal(DiagnosticCodes.RefactorAddsError, refusal?.Code);
        Assert.Contains($"{line} would have an error. TRULIC", refusal!.Message);
    }

    [Fact]
    public void ARefactoringOfAModuleThatAlreadyHasAnError_IsAllowed()
    {
        const string uri = "file:///source.trulic";
        const string source = "module Ex.Source\n\npure Total(extra: Integer): Integer {\n  return extra + missing\n}\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 3, 12, "added");

        Assert.Null(outcome.Refusal);
        Assert.Equal(2, outcome.Edits!.Count);
    }

    [Fact]
    public void Move_ADeclarationThatWritesABareCase_ImportsItsUnionAndLeavesTheRest()
    {
        const string moved = "pure IsLarge(n: Integer): Boolean {\n  return Sized(n) == Large\n}\n";
        const string rest = "const Least: Integer = 2\n\nunion Size {\n  Small\n  Large\n}\n\n"
            + "pure Sized(n: Integer): Size {\n  return n > Least ? Large : Small\n}\n";

        var (left, into) = Move($"module Mv.Source\n\n{moved}\n{rest}", Target, line: 3, column: 6);

        Assert.Equal($"module Mv.Source\n\n{rest}", left);
        Assert.Equal($"module Mv.Target\nimport Mv.Source {{ Size, Sized }}\n\ntype Unrelated: Integer\n\n{moved}", into);
    }

    [Fact]
    public void Move_AConstant_ImportsItWhereItIsRead()
    {
        const string source = "module Mv.Source\n\nconst Least: Integer = 2\n\npure Above(n: Integer): Boolean {\n  return n > Least\n}\n";

        var (left, into) = Move(source, Target, line: 3, column: 7);

        Assert.Equal("module Mv.Source\nimport Mv.Target { Least }\n\npure Above(n: Integer): Boolean {\n  return n > Least\n}\n", left);
        Assert.Equal("module Mv.Target\n\ntype Unrelated: Integer\n\nconst Least: Integer = 2\n", into);
    }

    private static string Withdraw(string check) =>
        $"module Ex.Checks\n\npure Withdraw(amount: Decimal, balance: Decimal): Decimal\n  {check}\n{{\n  return balance - amount\n}}\n";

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

    private static string ExtractType(string source, int line, int column = 3)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", source);

        var outcome = ExtractEngine.ExtractType(workspace, "file:///checks.trulic", line, column, "NonNegativeAmount");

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
