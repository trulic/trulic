using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Analysis;

public class ContractValidatorTests
{
    private static SourceLocation Loc => new(0, 0);

    private static Block EmptyBlock() =>
        new([], null, Loc);

    private static Block BlockWithStatements(params AstNode[] stmts) =>
        new(stmts, null, Loc);

    private static FieldDecl MakeField(string name, string typeName) =>
        new(name, TypeRef.Simple(typeName), [], null, null, Loc);

    private static ErrorDecl MakeError(string name, params string[] variantNames) =>
        new(name, variantNames.Select(v =>
            new UnionVariant(v, [MakeField("Reason", "String")], Loc)).ToArray(), null, Loc);

    private static FunctionDecl MakeFunction(
        string name,
        TypeRef? rejects,
        Block body,
        IReadOnlyList<VerifyBlock>? verifyBlocks = null) =>
        new(FunctionKind.Pure, name, [], TypeRef.Simple("String"), rejects, null,
            [], verifyBlocks ?? [], body, null, [], Loc);

    private static VerifyBlock MakeVerifyBlock(string name, params VerifyAssertion[] assertions) =>
        new(name, assertions, [], Loc);

    private static VerifyAssertion MakeHappyPathAssertion() =>
        new([new LiteralExpr(LiteralKind.String, "input", Loc)],
            new VerifyExpectation(
                new LiteralExpr(LiteralKind.String, "output", Loc),
                null, null, null, null, Loc),
            Loc);

    private static VerifyAssertion MakeRejectionAssertion(string variantName) =>
        new([new LiteralExpr(LiteralKind.String, "bad", Loc)],
            new VerifyExpectation(
                null, null,
                new QualifiedIdentifierExpr(["Error", variantName], Loc),
                null, null, Loc),
            Loc);

    private static RejectStatement MakeRejectStatement(string errorType, string variant) =>
        new(new QualifiedIdentifierExpr([errorType, variant], Loc), Loc);

    private static ModuleDecl MakeModule(params AstNode[] decls) =>
        new("Test.Module", Array.Empty<ImportDecl>(), decls, null, Loc);

    private IReadOnlyList<Diagnostic> ValidateModule(params AstNode[] decls)
    {
        var module = MakeModule(decls);
        var symbols = new SymbolTable("Test.Module");
        symbols.Register(module);
        var validator = new ContractValidator(symbols);
        return validator.Validate(module);
    }

    // =========================================================================
    // Happy-path verification
    // =========================================================================

    [Fact]
    public void Function_WithRejectsAndHappyPath_NoErrors()
    {
        var error = MakeError("ProcessError", "Invalid");
        var body = BlockWithStatements(
            MakeRejectStatement("ProcessError", "Invalid"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy",
                MakeHappyPathAssertion(),
                MakeRejectionAssertion("Invalid"))]);

        var diagnostics = ValidateModule(error, func);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void Function_WithRejectsButNoHappyPath_ProducesTRULIC3001()
    {
        var error = MakeError("ProcessError", "Invalid");
        var body = BlockWithStatements(
            MakeRejectStatement("ProcessError", "Invalid"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("rejects-only",
                MakeRejectionAssertion("Invalid"))]);

        var diagnostics = ValidateModule(error, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    [Fact]
    public void Function_WithRejectsAndHappyPathButMissingRejectionVerification_ProducesTRULIC3002()
    {
        var error = MakeError("ProcessError", "Invalid");
        var body = BlockWithStatements(
            MakeRejectStatement("ProcessError", "Invalid"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy-only", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(error, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    // =========================================================================
    // Closed rejection set
    // =========================================================================

    [Fact]
    public void Function_RejectUndeclaredVariant_ProducesTRULIC3004()
    {
        var error = MakeError("ProcessError", "Invalid");
        var body = BlockWithStatements(
            MakeRejectStatement("ProcessError", "NotAVariant"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("tests",
                MakeHappyPathAssertion(),
                MakeRejectionAssertion("NotAVariant"))]);

        var diagnostics = ValidateModule(error, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
    }

    // =========================================================================
    // Dead contract members
    // =========================================================================

    [Fact]
    public void Function_DeclaredVariantNeverUsed_ProducesTRULIC3003Warning()
    {
        var error = MakeError("ProcessError", "Invalid", "Expired");
        var body = BlockWithStatements(
            MakeRejectStatement("ProcessError", "Invalid"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("tests",
                MakeHappyPathAssertion(),
                MakeRejectionAssertion("Invalid"))]);

        var diagnostics = ValidateModule(error, func);

        var deadMember = diagnostics.FirstOrDefault(d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.NotNull(deadMember);
        Assert.Equal(DiagnosticSeverity.Warning, deadMember.Severity);
        Assert.Contains("Expired", deadMember.Message);
    }

    // =========================================================================
    // No rejects clause
    // =========================================================================

    [Fact]
    public void Function_WithoutRejects_NoContractValidation()
    {
        var func = MakeFunction("Simple", null, EmptyBlock());

        var diagnostics = ValidateModule(func);

        Assert.Empty(diagnostics);
    }

    // =========================================================================
    // v0.2: TCC-scaled happy-path verification (TRULIC3005)
    // =========================================================================

    [Fact]
    public void TccScaled_SimpleFunction_OneHappyPathSuffices()
    {
        var error = MakeError("ProcessError", "Invalid");
        // Simple body — TCC=1, only 1 happy path required
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(error, func);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InsufficientHappyPathVerification);
    }

    [Fact]
    public void TccScaled_ComplexFunction_InsufficientHappyPaths_ProducesTRULIC3005()
    {
        var error = MakeError("ProcessError", "Invalid");
        // Complex body with many if-else branches
        var loc = Loc;
        var innerIf = new IfStatement(
            new BinaryExpr(new IdentifierExpr("c", loc), ">", new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
            BlockWithStatements(new ReturnStatement(new LiteralExpr(LiteralKind.String, "c", loc), loc)),
            BlockWithStatements(new ReturnStatement(new LiteralExpr(LiteralKind.String, "d", loc), loc)),
            loc);
        var middleIf = new IfStatement(
            new BinaryExpr(new IdentifierExpr("b", loc), ">", new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
            BlockWithStatements(innerIf),
            BlockWithStatements(new ReturnStatement(new LiteralExpr(LiteralKind.String, "e", loc), loc)),
            loc);
        var outerIf = new IfStatement(
            new BinaryExpr(new IdentifierExpr("a", loc), ">", new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
            BlockWithStatements(middleIf),
            BlockWithStatements(
                new IfStatement(
                    new BinaryExpr(new IdentifierExpr("d", loc), ">", new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
                    BlockWithStatements(new ReturnStatement(new LiteralExpr(LiteralKind.String, "f", loc), loc)),
                    BlockWithStatements(new ReturnStatement(new LiteralExpr(LiteralKind.String, "g", loc), loc)),
                    loc)),
            loc);
        var body = BlockWithStatements(outerIf);

        // TCC should be >= 5, so 2+ happy paths needed
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy", MakeHappyPathAssertion())]); // only 1 happy path

        var diagnostics = ValidateModule(error, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InsufficientHappyPathVerification);
    }

    // =========================================================================
    // v0.4: Fulfills enforcement
    // =========================================================================

    [Fact(Skip = "Requires v0.4: fulfills enforcement")]
    public void FulfillsOnFunction_WithoutVerify_Produces_TRULIC2025()
    {
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = new FunctionDecl(
            FunctionKind.Pure, "Process", [], TypeRef.Simple("String"),
            null, null, [], [], body, null,
            ["SPEC-101"], Loc);

        var diagnostics = ValidateModule(func);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    [Fact(Skip = "Requires v0.4: fulfills enforcement")]
    public void FulfillsOnFunction_WithVerify_Passes()
    {
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = new FunctionDecl(
            FunctionKind.Pure, "Process", [], TypeRef.Simple("String"),
            null, null, [],
            [MakeVerifyBlock("happy", MakeHappyPathAssertion())],
            body, null, ["SPEC-101"], Loc);

        var diagnostics = ValidateModule(func);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    [Fact(Skip = "Requires v0.4: fulfills enforcement")]
    public void FulfillsOnVerifyBlock_Passes()
    {
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var verify = new VerifyBlock("happy",
            [MakeHappyPathAssertion()],
            ["SPEC-101", "GH-42"], Loc);
        var func = new FunctionDecl(
            FunctionKind.Pure, "Process", [], TypeRef.Simple("String"),
            null, null, [], [verify], body, null, [], Loc);

        var diagnostics = ValidateModule(func);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }
}
