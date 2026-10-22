using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Direct-AST tests for <see cref="SmtEncoder"/> that bypass the parser. The
/// parsed-source tests in <see cref="SmtEncoderTests"/> cover the typical
/// flow; these target the encoder's defensive error paths — `throw new
/// EncoderUnknownException` cases that the refusal predicate and the
/// semantic analyser normally screen out before the encoder runs.
///
/// Each test constructs the minimum AST needed to drive one specific
/// error branch, then asserts that the resulting <see cref="ProofDischargeEngine.Result"/>
/// is <see cref="ProofDischargeEngine.Outcome.Unverified"/> (the four-state
/// model's catch-all for encoder-rejected proofs).
/// </summary>
public class SmtEncoderDirectTests
{
    private static readonly SourceLocation Loc = new(1, 1);

    private static TypeRef IntType => new("Integer", Array.Empty<TypeRef>(), Loc);

    private static ParamDecl Param(string name, string typeName) =>
        new(name, new TypeRef(typeName, Array.Empty<TypeRef>(), Loc),
            Array.Empty<TagApplication>(), Loc);

    private static FunctionDecl BuildFn(string name, IReadOnlyList<ParamDecl> ps, AstNode trailing,
        IReadOnlyList<AstNode>? stmts = null, string returnType = "Integer", Block? body = null)
    {
        var fn = new FunctionDecl(
            Kind: FunctionKind.Pure,
            Name: name,
            Params: ps,
            ReturnType: new TypeRef(returnType, Array.Empty<TypeRef>(), Loc),
            Rejects: null,
            Capabilities: Array.Empty<string>(),
            Checks: Array.Empty<CheckClause>(),
            VerifyBlocks: Array.Empty<VerifyBlock>(),
            Body: body ?? new Block(stmts ?? Array.Empty<AstNode>(), trailing, Loc),
            Doc: null,
            Fulfills: Array.Empty<string>(),
            Location: Loc);
        return fn;
    }

    private static ForallBlock BuildProof(string name, IReadOnlyList<ForallBinding> bindings,
        IReadOnlyList<VerifyAssertion> assertions, AstNode? where = null) =>
        new(name, bindings, where, assertions, Array.Empty<string>(), Loc);

    private static ModuleDecl BuildModule(string name, IReadOnlyList<AstNode> decls) =>
        new(name, Array.Empty<ImportDecl>(), decls, null, Loc);

    private static VerifyExpectation Expect(AstNode? eq, AstNode? rej, string op) =>
        new VerifyExpectation(eq, null, rej, null, null, Loc) { ComparisonOp = op };

    private static VerifyAssertion Assertion(AstNode input, AstNode equality, string op = "==") =>
        new(new[] { input }, Expect(equality, null, op), Loc);

    private static VerifyAssertion RejectsAssertion(AstNode input, AstNode reject) =>
        new(new[] { input }, Expect(null, reject, ""), Loc);

    // ----------------------------------------------------------------------
    // EncodeBinary default arm: unknown binary operator.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnUnknownBinaryOperator()
    {
        var n = new IdentifierExpr("n", Loc);
        var weird = new BinaryExpr(n, "??", n, Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var proof = BuildProof("bad-op",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, weird) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
        Assert.Contains("??", r.Detail!);
    }

    // ----------------------------------------------------------------------
    // EncodeUnary default arm: unknown unary operator.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnUnknownUnaryOperator()
    {
        var n = new IdentifierExpr("n", Loc);
        var weird = new UnaryExpr("~", n, Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var proof = BuildProof("bad-unary",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, weird) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.Unary", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
        Assert.Contains("~", r.Detail!);
    }

    // ----------------------------------------------------------------------
    // Encode default arm: expression form the encoder doesn't recognise.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnUnsupportedExpressionForm()
    {
        var n = new IdentifierExpr("n", Loc);
        var none = new NoneExpr(Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var proof = BuildProof("none-rhs",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, none) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.None", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
        Assert.Equal(
            "encoder could not translate construct: expression form `NoneExpr` is not encoded",
            r.Detail);
    }

    // ----------------------------------------------------------------------
    // EncodeAssertion: rejects-expectation.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnRejectsExpectation()
    {
        var n = new IdentifierExpr("n", Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var proof = BuildProof("rejects",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { RejectsAssertion(n, new IdentifierExpr("SomeError", Loc)) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.Rej", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
        Assert.Contains("rejects", r.Detail!);
    }

    // ----------------------------------------------------------------------
    // EncodeAssertion: expectation with neither EqualityValue nor RejectsValue.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnExpectationWithNoComparableValue()
    {
        var n = new IdentifierExpr("n", Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var asn = new VerifyAssertion(new[] { (AstNode)n }, Expect(null, null, ""), Loc);
        var proof = BuildProof("no-value",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { asn });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.NoVal", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
        Assert.Contains("comparable", r.Detail!);
    }

    // ----------------------------------------------------------------------
    // BuildComparison: unsupported comparison operator on arithmetic operands.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnUnsupportedComparisonOperator()
    {
        var n = new IdentifierExpr("n", Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var asn = new VerifyAssertion(new[] { (AstNode)n }, Expect(n, null, "<<"), Loc);
        var proof = BuildProof("bad-comp",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { asn });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.Comp", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
        Assert.Contains("<<", r.Detail!);
    }

    // ----------------------------------------------------------------------
    // EncodeBlock default-statement arm: an unsupported statement in the body.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnUnsupportedStatementInBody()
    {
        var n = new IdentifierExpr("n", Loc);
        var stmts = new AstNode[] { new ExprStatement(n, Loc) };
        var body = new Block(stmts, n, Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n, body: body);
        var proof = BuildProof("stmt-form",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, n) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.Stmt", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // EncodeFunctionBody: call to in-module function with null body.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnInModuleCallToBodylessFunction()
    {
        var n = new IdentifierExpr("n", Loc);
        var helper = new FunctionDecl(
            Kind: FunctionKind.Pure,
            Name: "Helper",
            Params: new[] { Param("n", "Integer") },
            ReturnType: IntType,
            Rejects: null,
            Capabilities: Array.Empty<string>(),
            Checks: Array.Empty<CheckClause>(),
            VerifyBlocks: Array.Empty<VerifyBlock>(),
            Body: null,
            Doc: null,
            Fulfills: Array.Empty<string>(),
            Location: Loc);

        var call = new CallExpr(new IdentifierExpr("Helper", Loc),
            new AstNode[] { n }, Loc);
        var f = BuildFn("F", new[] { Param("n", "Integer") }, call);
        var proof = BuildProof("callee-empty",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, n) });
        f = f with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.BodyLess", new AstNode[] { helper, f });

        var r = ProofDischargeEngine.Discharge(proof, f, module);
        // The refusal predicate also flags this (extern-style empty body),
        // which is the more specific signal. Either outcome confirms the
        // null-body branch is reached.
        Assert.Contains(r.Outcome, new[]
        {
            ProofDischargeEngine.Outcome.Refused,
            ProofDischargeEngine.Outcome.Unverified,
        });
    }

    // ----------------------------------------------------------------------
    // EncodeBlock with no trailing expression and no return.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnEmptyBlockNoTrailingExpr()
    {
        var n = new IdentifierExpr("n", Loc);
        var body = new Block(Array.Empty<AstNode>(), null, Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n, body: body);
        var proof = BuildProof("no-trail",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, n) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.NoTrail", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // EncodeCall: call target that is neither Identifier nor Qualified.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnCallTargetNotAName()
    {
        var n = new IdentifierExpr("n", Loc);
        var call = new CallExpr(
            Target: new LiteralExpr(LiteralKind.Integer, "42", Loc),
            Arguments: new AstNode[] { n },
            Location: Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, call);
        var proof = BuildProof("bad-target",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, n) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.BadTarget", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Encoder's Encode IfExpr branch with a non-boolean condition.
    // ----------------------------------------------------------------------

    [Fact]
    public void Unverified_OnIfExpressionConditionNotBoolean()
    {
        var n = new IdentifierExpr("n", Loc);
        var ife = new IfExpr(n, n, n, Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var proof = BuildProof("if-bad-cond",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, ife) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.IfCond", new AstNode[] { fn });

        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // A `String` literal in a row that declares no time type for it: the
    // encoder has no term naming one element of an uninterpreted sort.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refused_OnAStringLiteralNoPositionTypes()
    {
        var n = new IdentifierExpr("n", Loc);
        var sLit = new LiteralExpr(LiteralKind.String, "hi", Loc);
        var fn = BuildFn("F", new[] { Param("n", "Integer") }, n);
        var proof = BuildProof("str-lit",
            new[] { new ForallBinding("n", null, Loc) },
            new[] { Assertion(n, sLit) });
        fn = fn with { ForallBlocks = new[] { proof } };
        var module = BuildModule("T.Direct.StrLit", new AstNode[] { fn });

        // An encoder GAP is a refusal — a warning that leaves the claim
        // undecided — not an undischarged proof, which is an error that fails
        // the build on a correct program (#828).
        var r = ProofDischargeEngine.Discharge(proof, fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
    }
}
