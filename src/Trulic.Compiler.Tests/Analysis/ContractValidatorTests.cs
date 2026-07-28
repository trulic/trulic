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

    /// <summary>A body with TCC &gt;= 5 (nested if/else), requiring 2+ happy paths.</summary>
    private static Block DeeplyBranchingBody()
    {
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
        return BlockWithStatements(outerIf);
    }

    private static FieldDecl MakeField(string name, string typeName) =>
        new(name, TypeRef.Simple(typeName), [], null, null, Loc);

    private static ErrorDecl MakeError(string name, params string[] variantNames) =>
        new(name, variantNames.Select(v =>
            new UnionVariant(v, [MakeField("Reason", "String")], null, Loc)).ToArray(), null, Loc);

    private static FunctionDecl MakeFunction(
        string name,
        TypeRef? rejects,
        Block body,
        IReadOnlyList<VerifyBlock>? verifyBlocks = null) =>
        new(FunctionKind.Pure, name, [], TypeRef.Simple("String"), rejects,
            [], [], verifyBlocks ?? [], body, null, [], Loc);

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

    /// <summary>A single-arm <c>match</c> whose arm body is the given node.</summary>
    private static MatchExpr MatchWithArm(AstNode armBody) =>
        new(new IdentifierExpr("subject", Loc),
            [new MatchArm(new IdentifierExpr("_", Loc), null, armBody, Loc)],
            Loc);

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

    // Cross-union variant-name shadowing. Two unions may each declare `Boom`;
    // comparing the bare variant name lets `rejects E1` accept `reject E2.Boom`,
    // and codegen then emits `Result.Error<..., E1>(E2.Boom)` — CS1503. The
    // closed set is a set of variants OF ONE UNION, so the comparison must be
    // on the resolved owning declaration, not the name.
    [Fact]
    public void Function_RejectsSameNamedVariantOfAnotherUnion_ProducesTRULIC3004()
    {
        var diagnostics = ValidateSource("""
            module Test.M

            error E1 { Boom }

            error E2 { Boom }

            pure Process(n: Integer): Integer
              rejects E1
              verify "rows" {
                (1) is 1
                (0) rejects E2.Boom
              }
            {
              reject E2.Boom;
            }
            """);

        var d = Assert.Single(diagnostics, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        // Names the variant AND both unions, so the mismatch is visible.
        Assert.Equal(
            "Rejection 'Boom' is a variant of 'E2', not of 'E1', in function 'Process'",
            d.Message);
        // Points at the offending `reject`, not the function header.
        Assert.Equal(14, d.Location.Line);
        Assert.Equal(3, d.Location.Column);
    }

    [Fact]
    public void Function_CheckClauseRejectingAnotherUnionsVariant_ProducesTRULIC3004()
    {
        var diagnostics = ValidateSource("""
            module Test.M

            error E1 { Boom }

            error E2 { Boom }

            pure Process(n: Integer): Integer
              rejects E1
              check n > 0 rejects E2.Boom
              verify "rows" {
                (1) is 1
                (0) rejects E2.Boom
              }
            { return n; }
            """);

        var d = Assert.Single(diagnostics, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(
            "Rejection 'Boom' is a variant of 'E2', not of 'E1', in function 'Process'",
            d.Message);
        Assert.Equal(9, d.Location.Line);
        Assert.Equal(15, d.Location.Column);
    }

    [Fact]
    public void Function_RejectsItsOwnUnionsVariant_ProducesNoClosedSetViolation()
    {
        var diagnostics = ValidateSource("""
            module Test.M

            error E1 { Boom }

            error E2 { Boom }

            pure Process(n: Integer): Integer
              rejects E1
              verify "rows" {
                (1) is 1
                (0) rejects E1.Boom
              }
            {
              reject E1.Boom;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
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
    // reject-variant traversal — a `reject` is reached through container
    // nodes (match-arm blocks, returned/let-bound match expressions). If the
    // traversal misses one, the variant drops out of `usedVariants`, which
    // both hides TRULIC3002 and fabricates a TRULIC3003 dead-member warning.
    // =========================================================================

    [Fact]
    public void RejectInsideMatchArmBlock_IsCollectedForRejectionObligations()
    {
        var error = MakeError("ProcessError", "Invalid");
        var body = BlockWithStatements(
            MatchWithArm(BlockWithStatements(MakeRejectStatement("ProcessError", "Invalid"))),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy-only", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(error, func);

        // The variant IS used (inside the match-arm block) — so it must be
        // reported as unverified, and never as a dead contract member.
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
    }

    [Fact]
    public void RejectInsideReturnedMatch_IsCollectedForRejectionObligations()
    {
        var error = MakeError("ProcessError", "Invalid");
        var body = BlockWithStatements(
            new ReturnStatement(MatchWithArm(MakeRejectStatement("ProcessError", "Invalid")), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy-only", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(error, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
    }

    [Fact]
    public void RejectInsideLetBoundMatch_IsCollectedForRejectionObligations()
    {
        var error = MakeError("ProcessError", "Invalid");
        var body = BlockWithStatements(
            new LetStatement("r", null,
                MatchWithArm(MakeRejectStatement("ProcessError", "Invalid")), Loc),
            new ReturnStatement(new IdentifierExpr("r", Loc), Loc));
        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy-only", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(error, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
    }

    // =========================================================================
    // Universal happy-path verification — every function, not only rejecting ones
    // =========================================================================

    [Fact]
    public void Function_WithoutRejects_AndWithoutVerify_ProducesTRULIC3001()
    {
        // Before the verify-everywhere rule a non-rejecting function had no
        // verification obligation and this produced no diagnostic at all.
        var func = MakeFunction("Simple", null, EmptyBlock());

        var diagnostics = ValidateModule(func);

        var diag = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Simple", diag.Message);
    }

    [Fact]
    public void Function_WithoutRejects_WithHappyPath_NoVerificationError()
    {
        var func = MakeFunction("Simple", null, EmptyBlock(),
            [MakeVerifyBlock("happy", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(func);

        Assert.DoesNotContain(diagnostics,
            d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.DoesNotContain(diagnostics,
            d => d.Code == DiagnosticCodes.InsufficientHappyPathDistinctTraces);
    }

    [Fact]
    public void EveryUnverifiedFunction_IsReportedIndependently()
    {
        var alpha = MakeFunction("Alpha", null, EmptyBlock());
        var beta = MakeFunction("Beta", null, EmptyBlock());

        var diagnostics = ValidateModule(alpha, beta);

        var unverified = diagnostics
            .Where(d => d.Code == DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.Equal(2, unverified.Count);
        Assert.Contains(unverified, d => d.Message.Contains("Alpha"));
        Assert.Contains(unverified, d => d.Message.Contains("Beta"));
    }

    [Fact]
    public void Function_WithoutRejects_InsufficientHappyPaths_ProducesTRULIC3005()
    {
        // A complex non-rejecting function: TCC pushes the happy-path
        // requirement above 1, so a single happy-path verify is not enough.
        var func = MakeFunction("Branchy", null, DeeplyBranchingBody(),
            [MakeVerifyBlock("happy", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(func);

        Assert.Contains(diagnostics,
            d => d.Code == DiagnosticCodes.InsufficientHappyPathDistinctTraces);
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

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InsufficientHappyPathDistinctTraces);
    }

    [Fact]
    public void TccScaled_ComplexFunction_InsufficientHappyPaths_ProducesTRULIC3005()
    {
        var error = MakeError("ProcessError", "Invalid");
        // Complex body — TCC >= 5, so 2+ happy paths needed
        var body = DeeplyBranchingBody();

        var func = MakeFunction("Process",
            TypeRef.Simple("ProcessError"),
            body,
            [MakeVerifyBlock("happy", MakeHappyPathAssertion())]); // only 1 happy path

        var diagnostics = ValidateModule(error, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InsufficientHappyPathDistinctTraces);
    }

    // =========================================================================
    // v0.4: Fulfills enforcement
    // =========================================================================

    [Fact]
    public void FulfillsOnFunction_WithoutVerify_Produces_TRULIC2025()
    {
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = new FunctionDecl(
            FunctionKind.Pure, "Process", [], TypeRef.Simple("String"),
            null, [], [], [], body, null,
            ["SPEC-101"], Loc);

        var diagnostics = ValidateModule(func);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    [Fact]
    public void FulfillsOnFunction_WithVerify_Passes()
    {
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = new FunctionDecl(
            FunctionKind.Pure, "Process", [], TypeRef.Simple("String"),
            null, [], [],
            [MakeVerifyBlock("happy", MakeHappyPathAssertion())],
            body, null, ["SPEC-101"], Loc);

        var diagnostics = ValidateModule(func);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    [Fact]
    public void FulfillsOnVerifyBlock_Passes()
    {
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var verify = new VerifyBlock("happy",
            [MakeHappyPathAssertion()],
            ["SPEC-101", "GH-42"], Loc);
        var func = new FunctionDecl(
            FunctionKind.Pure, "Process", [], TypeRef.Simple("String"),
            null, [], [], [verify], body, null, [], Loc);

        var diagnostics = ValidateModule(func);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    // =========================================================================
    // Transition verification obligation (#296)
    // =========================================================================

    /// <summary>An arrow with a check clause and a with-update — non-trivial.</summary>
    private static TransitionArrow NonTrivialArrow() =>
        new(
            ["Draft"],
            new IdentifierExpr("Active", Loc),
            [new CheckClause(
                Label: null,
                new IdentifierExpr("ok", Loc),
                new QualifiedIdentifierExpr(["OrderError", "InvalidPayment"], Loc),
                null, Loc)],
            [new FieldAssignment(new[] { "Audit", "UpdatedAt" }, new IdentifierExpr("Moment", Loc), Loc)],
            [], Loc);

    /// <summary>An arrow with neither check nor with — tautological.</summary>
    private static TransitionArrow PureArrow() =>
        new(["Draft"], new IdentifierExpr("Active", Loc), [], [], [], Loc);

    private static VerifyAssertion TransitionHappyAssertion(string transitionName) =>
        new(
            [new CallExpr(
                new IdentifierExpr(transitionName, Loc),
                [new QualifiedIdentifierExpr(["Order", "Draft"], Loc)],
                Loc)],
            new VerifyExpectation(
                new QualifiedIdentifierExpr(["Order", "Draft"], Loc),
                null, null, null, null, Loc),
            Loc);

    private static VerifyAssertion TransitionRejectionAssertion(string transitionName, string variantName) =>
        new(
            [new CallExpr(
                new IdentifierExpr(transitionName, Loc),
                [new QualifiedIdentifierExpr(["Order", "Draft"], Loc)],
                Loc)],
            new VerifyExpectation(
                null, null,
                new QualifiedIdentifierExpr(["OrderError", variantName], Loc),
                null, null, Loc),
            Loc);

    private static ShapeDecl ShapeWithTransitions(TransitionsBlock transitions) =>
        new("Order", [], [], [], [], transitions, [], [], [], null, Loc);

    [Fact]
    public void Transition_NonTrivialEntry_HappyAndRejectionVerified_NoErrors()
    {
        var transitions = new TransitionsBlock(
            "Status", [],
            [new TransitionEntry("Pay", [], [NonTrivialArrow()], Loc)],
            [],
            [MakeVerifyBlock("ok",
                TransitionHappyAssertion("Pay"),
                TransitionRejectionAssertion("Pay", "InvalidPayment"))],
            Loc);
        var shape = ShapeWithTransitions(transitions);

        var diagnostics = ValidateModule(shape);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void Transition_NonTrivialEntry_NoVerify_ProducesTRULIC3001AndTRULIC3002()
    {
        var transitions = new TransitionsBlock(
            "Status", [],
            [new TransitionEntry("Pay", [], [NonTrivialArrow()], Loc)],
            [], [], Loc);
        var shape = ShapeWithTransitions(transitions);

        var diagnostics = ValidateModule(shape);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.MissingHappyPathVerification &&
            d.Message.Contains("Order.Pay"));
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.MissingRejectionVerification &&
            d.Message.Contains("InvalidPayment"));
    }

    [Fact]
    public void Transition_NonTrivialEntry_HappyOnly_ProducesTRULIC3002()
    {
        var transitions = new TransitionsBlock(
            "Status", [],
            [new TransitionEntry("Pay", [], [NonTrivialArrow()], Loc)],
            [],
            [MakeVerifyBlock("happy-only", TransitionHappyAssertion("Pay"))],
            Loc);
        var shape = ShapeWithTransitions(transitions);

        var diagnostics = ValidateModule(shape);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void Transition_PureArrow_NoVerify_NoObligation()
    {
        var transitions = new TransitionsBlock(
            "Status", [],
            [new TransitionEntry("Confirm", [], [PureArrow()], Loc)],
            [], [], Loc);
        var shape = ShapeWithTransitions(transitions);

        var diagnostics = ValidateModule(shape);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void Transition_RejectionDiagnostic_PointsAtRejectsExprLocation()
    {
        // Each `check ... rejects <Variant>` clause carries its own source
        // location; an unverified rejection should be reported at that
        // location rather than at the entry header. This makes the
        // diagnostic actionable when an entry has multiple checks.
        var rejectsLoc = new SourceLocation(42, 7);
        var arrow = new TransitionArrow(
            ["Draft"],
            new IdentifierExpr("Active", Loc),
            [new CheckClause(
                Label: null,
                new IdentifierExpr("ok", Loc),
                new QualifiedIdentifierExpr(["OrderError", "InvalidPayment"], rejectsLoc),
                null, Loc)],
            [],
            [], Loc);
        var transitions = new TransitionsBlock(
            "Status", [],
            [new TransitionEntry("Pay", [], [arrow], Loc)],
            [],
            [MakeVerifyBlock("happy-only", TransitionHappyAssertion("Pay"))],
            Loc);
        var shape = ShapeWithTransitions(transitions);

        var diagnostics = ValidateModule(shape);

        var rejectionDiag = diagnostics.Single(d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Equal(rejectsLoc, rejectionDiag.Location);
    }

    [Fact]
    public void Transition_QualifiedCallTarget_StillCountsAsVerification()
    {
        // The parser today produces IdentifierExpr for transition-call
        // targets, but ExtractVariantName handles QualifiedIdentifierExpr
        // uniformly. Constructing the assertion AST directly with a
        // qualified target confirms the validator picks it up rather than
        // silently skipping it.
        var qualifiedHappy = new VerifyAssertion(
            [new CallExpr(
                new QualifiedIdentifierExpr(["Order", "Pay"], Loc),
                [new QualifiedIdentifierExpr(["Order", "Draft"], Loc)],
                Loc)],
            new VerifyExpectation(
                new QualifiedIdentifierExpr(["Order", "Draft"], Loc),
                null, null, null, null, Loc),
            Loc);
        var transitions = new TransitionsBlock(
            "Status", [],
            [new TransitionEntry("Pay", [], [NonTrivialArrow()], Loc)],
            [],
            [MakeVerifyBlock("qualified", qualifiedHappy,
                TransitionRejectionAssertion("Pay", "InvalidPayment"))],
            Loc);
        var shape = ShapeWithTransitions(transitions);

        var diagnostics = ValidateModule(shape);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    [Fact]
    public void Transition_WithOnlyArrow_NoVerify_ProducesTRULIC3001()
    {
        // A `with` update without any check is still non-trivial — the update
        // is the behavior under test.
        var withOnlyArrow = new TransitionArrow(
            ["Paid"], new IdentifierExpr("Shipped", Loc), [],
            [new FieldAssignment(new[] { "Audit", "UpdatedAt" }, new IdentifierExpr("Moment", Loc), Loc)],
            [], Loc);
        var transitions = new TransitionsBlock(
            "Status", [],
            [new TransitionEntry("Ship", [], [withOnlyArrow], Loc)],
            [], [], Loc);
        var shape = ShapeWithTransitions(transitions);

        var diagnostics = ValidateModule(shape);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.MissingHappyPathVerification &&
            d.Message.Contains("Order.Ship"));
        // No rejection variants declared — no TRULIC3002 either.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    // =========================================================================
    // Projection verification obligation (#262)
    // =========================================================================

    /// <summary>An accumulating handler body — non-trivial.</summary>
    private static Block NonTrivialHandlerBody()
    {
        var withUpdate = new WithExpr(
            new IdentifierExpr("state", Loc),
            [new FieldAssignment(new[] { "Count" },
                new BinaryExpr(
                    new MemberAccessExpr(new IdentifierExpr("state", Loc), "Count", Loc),
                    "+",
                    new LiteralExpr(LiteralKind.Integer, "1", Loc),
                    Loc),
                Loc)],
            Loc);
        return new Block([new ReturnStatement(withUpdate, Loc)], null, Loc);
    }

    /// <summary>The trivial passthrough body: exactly <c>return state;</c>.</summary>
    private static Block TrivialPassthroughBody() =>
        new([new ReturnStatement(new IdentifierExpr("state", Loc), Loc)], null, Loc);

    private static VerifyAssertion ProjectionVerifyAssertion(params string[] eventVariantNames)
    {
        var elements = eventVariantNames
            .Select<string, AstNode>(name => new ConstructExpr(
                new TypeRef($"OrderEvent.{name}", [], Loc),
                [], Loc))
            .ToArray();
        return new VerifyAssertion(
            [new ListExpr(elements, Loc)],
            new VerifyExpectation(
                null,
                [new VerifyPatternItem(
                    new FieldAssignment(new[] { "Count" },
                        new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc),
                    null, Loc)],
                null, null, null, Loc),
            Loc);
    }

    [Fact]
    public void Projection_NonTrivialHandler_Verified_NoError()
    {
        var projection = new ProjectionDecl(
            "Dashboard",
            new TypeRef("OrderEvent", [], Loc),
            null,
            new Block([], null, Loc),
            [new WhenHandler("Submitted", "evt", NonTrivialHandlerBody(), Loc)],
            [MakeVerifyBlock("ok", ProjectionVerifyAssertion("Submitted"))],
            Loc);

        var diagnostics = ValidateModule(projection);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    [Fact]
    public void Projection_NonTrivialHandler_NoVerify_ProducesTRULIC3001()
    {
        var projection = new ProjectionDecl(
            "Dashboard",
            new TypeRef("OrderEvent", [], Loc),
            null,
            new Block([], null, Loc),
            [new WhenHandler("Submitted", "evt", NonTrivialHandlerBody(), Loc)],
            [], Loc);

        var diagnostics = ValidateModule(projection);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.MissingHappyPathVerification &&
            d.Message.Contains("Dashboard") &&
            d.Message.Contains("Submitted"));
    }

    [Fact]
    public void Projection_TrivialPassthroughHandler_NoVerify_NoError()
    {
        var projection = new ProjectionDecl(
            "Dashboard",
            new TypeRef("OrderEvent", [], Loc),
            null,
            new Block([], null, Loc),
            [new WhenHandler("InventoryReserved", "evt", TrivialPassthroughBody(), Loc)],
            [], Loc);

        var diagnostics = ValidateModule(projection);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    [Fact]
    public void Projection_MultiEventVerify_CoversAllMentionedHandlers()
    {
        // A single verify case with a list of events covers every handler
        // whose variant appears in the list. Adopters don't have to write
        // one verify per handler when one fold already touches all of them.
        var projection = new ProjectionDecl(
            "Dashboard",
            new TypeRef("OrderEvent", [], Loc),
            null,
            new Block([], null, Loc),
            [
                new WhenHandler("Submitted", "evt", NonTrivialHandlerBody(), Loc),
                new WhenHandler("PaymentCaptured", "evt", NonTrivialHandlerBody(), Loc),
            ],
            [MakeVerifyBlock("multi", ProjectionVerifyAssertion("Submitted", "PaymentCaptured"))],
            Loc);

        var diagnostics = ValidateModule(projection);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    [Fact]
    public void Projection_PositionalCallEventForm_CountsAsCoverage()
    {
        // A verify event written as the union's positional factory call
        // (`OrderEvent.Submitted(arg)`) parses as a CallExpr whose target is
        // a qualified identifier. The validator must credit this form so
        // adopters who write fielded events via positional syntax don't get
        // false-positive TRULIC3001s on handlers that are actually exercised.
        var callEvent = new CallExpr(
            new QualifiedIdentifierExpr(new[] { "OrderEvent", "Submitted" }, Loc),
            [new LiteralExpr(LiteralKind.Integer, "1", Loc)],
            Loc);
        var assertion = new VerifyAssertion(
            [new ListExpr(new AstNode[] { callEvent }, Loc)],
            new VerifyExpectation(
                null,
                [new VerifyPatternItem(
                    new FieldAssignment(new[] { "Count" },
                        new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc),
                    null, Loc)],
                null, null, null, Loc),
            Loc);
        var projection = new ProjectionDecl(
            "Dashboard",
            new TypeRef("OrderEvent", [], Loc),
            null,
            new Block([], null, Loc),
            [new WhenHandler("Submitted", "evt", NonTrivialHandlerBody(), Loc)],
            [MakeVerifyBlock("ok", assertion)],
            Loc);

        var diagnostics = ValidateModule(projection);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    [Fact]
    public void Projection_MixOfHandlers_OnlyNonTrivialUnverifiedFires()
    {
        // Two handlers — one non-trivial without verify (should fire), one
        // trivial passthrough (exempt). Exactly one TRULIC3001.
        var projection = new ProjectionDecl(
            "Dashboard",
            new TypeRef("OrderEvent", [], Loc),
            null,
            new Block([], null, Loc),
            [
                new WhenHandler("Submitted", "evt", NonTrivialHandlerBody(), Loc),
                new WhenHandler("InventoryReserved", "evt", TrivialPassthroughBody(), Loc),
            ],
            [], Loc);

        var diagnostics = ValidateModule(projection);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.MissingHappyPathVerification &&
            d.Message.Contains("Submitted"));
    }

    // =========================================================================
    // used-variant detection — check clauses. A `check ... rejects V`
    // produces V through the emitted guard, so V is not a dead contract
    // member (TRULIC3003) but still owes a rejection verify row (TRULIC3002).
    // =========================================================================

    private IReadOnlyList<Diagnostic> ValidateSource(string source)
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var validator = new ContractValidator(symbols);
        return validator.Validate(module);
    }

    [Fact]
    public void CheckClauseVariant_IsUsed_NotDead_ButStillRequiresRejectionVerification()
    {
        var diagnostics = ValidateSource("""
            module Test.Checks

            error GuardError {
              TooSmall(Value: Integer)
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check n >= 10 rejects GuardError.TooSmall(n)
              verify "happy only" {
                (10) == 10
              }
            {
              return n;
            }
            """);

        // The check clause produces the variant, so it is not dead — but it
        // still needs a rejection verify row.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.MissingRejectionVerification && d.Message.Contains("TooSmall"));
    }

    [Fact]
    public void CheckClauseVariant_WithRejectionRow_ReportsNothing()
    {
        var diagnostics = ValidateSource("""
            module Test.Checks

            error GuardError {
              TooSmall(Value: Integer)
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check n >= 10 rejects GuardError.TooSmall(n)
              verify "both paths" {
                (10) == 10
                (3) rejects GuardError.TooSmall(3)
              }
            {
              return n;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void BodyOnlyDeadVariant_StillWarns_WhenSiblingComesFromCheck()
    {
        var diagnostics = ValidateSource("""
            module Test.Checks

            error GuardError {
              TooSmall(Value: Integer)
              Unused(Value: Integer)
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check n >= 10 rejects GuardError.TooSmall(n)
              verify "both paths" {
                (10) == 10
                (3) rejects GuardError.TooSmall(3)
              }
            {
              return n;
            }
            """);

        // Counting check-produced variants must not blanket-suppress the
        // dead-member analysis for the rest of the union.
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.DeadContractMember && d.Message.Contains("Unused"));
    }

    // =========================================================================
    // used-variant detection — construct-form reject (#468(c) / #496).
    // `reject GuardError.TooSmall { ... }` parses as a ConstructExpr whose
    // Type.Name is the *dotted* "GuardError.TooSmall". The variant name is the
    // last segment ("TooSmall") — extracting the dotted string verbatim
    // fabricates a closed-set violation (TRULIC3004) and a dead-member warning
    // (TRULIC3003) on the real variant, and misnames the rejection-verify
    // obligation (TRULIC3002).
    // =========================================================================

    /// <summary>A <c>reject Error.Variant { ... }</c> in construct form.</summary>
    private static RejectStatement ConstructFormReject(string errorType, string variant) =>
        new(new ConstructExpr(new TypeRef($"{errorType}.{variant}", [], Loc), [], Loc), Loc);

    [Fact]
    public void ConstructFormReject_DeclaredVariant_NoFalseDiagnostics()
    {
        var error = MakeError("GuardError", "TooSmall");
        var body = BlockWithStatements(
            ConstructFormReject("GuardError", "TooSmall"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Guarded",
            TypeRef.Simple("GuardError"),
            body,
            [MakeVerifyBlock("both",
                MakeHappyPathAssertion(),
                MakeRejectionAssertion("TooSmall"))]);

        var diagnostics = ValidateModule(error, func);

        // The variant IS declared and verified — no dead member, no closed-set
        // violation, no missing rejection verify.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void ConstructFormReject_UndeclaredVariant_ProducesTRULIC3004_WithBareName()
    {
        var error = MakeError("GuardError", "TooSmall");
        var body = BlockWithStatements(
            ConstructFormReject("GuardError", "Nonexistent"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Guarded",
            TypeRef.Simple("GuardError"),
            body,
            [MakeVerifyBlock("both",
                MakeHappyPathAssertion(),
                MakeRejectionAssertion("Nonexistent"))]);

        var diagnostics = ValidateModule(error, func);

        var closedSet = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, closedSet.Severity);
        // The message names the bare variant, never the dotted "GuardError.Nonexistent".
        Assert.Contains("'Nonexistent'", closedSet.Message);
        Assert.DoesNotContain("GuardError.Nonexistent", closedSet.Message);
    }

    [Fact]
    public void ConstructFormReject_Unverified_ProducesTRULIC3002_WithBareName_AndNoDeadMember()
    {
        var error = MakeError("GuardError", "TooSmall");
        var body = BlockWithStatements(
            ConstructFormReject("GuardError", "TooSmall"),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = MakeFunction("Guarded",
            TypeRef.Simple("GuardError"),
            body,
            [MakeVerifyBlock("happy-only", MakeHappyPathAssertion())]);

        var diagnostics = ValidateModule(error, func);

        var missing = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Contains("'TooSmall'", missing.Message);
        // The construct-form reject uses the variant, so it is neither a dead
        // member nor a closed-set violation.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
    }

    [Fact]
    public void ConstructFormCheckClause_DeclaredVariant_NotDead_ButRequiresRejectionVerify()
    {
        var error = MakeError("GuardError", "TooSmall");
        var check = new CheckClause(
            Label: null,
            new BinaryExpr(new IdentifierExpr("n", Loc), ">=",
                new LiteralExpr(LiteralKind.Integer, "10", Loc), Loc),
            new ConstructExpr(new TypeRef("GuardError.TooSmall", [], Loc), [], Loc),
            null, Loc);
        var body = BlockWithStatements(
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var func = new FunctionDecl(
            FunctionKind.Pure, "Guarded", [], TypeRef.Simple("String"),
            TypeRef.Simple("GuardError"), [], [check],
            [MakeVerifyBlock("happy-only", MakeHappyPathAssertion())],
            body, null, [], Loc);

        var diagnostics = ValidateModule(error, func);

        // A construct-form check clause produces the variant just like the
        // call form: not dead, but still owes a rejection verify row named by
        // the bare variant.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        var missing = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Contains("'TooSmall'", missing.Message);
    }
}
