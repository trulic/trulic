using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="SubjectApplicationLowerer"/> (ADR-0012): every
/// occurrence of the subject keyword <c>it</c> — nested in any expression form
/// — must be rewritten to a concrete subject call, and none may survive.
/// </summary>
public class SubjectApplicationLowererTests
{
    private static readonly SourceLocation Loc = new(1, 1);

    private static AstNode Target(SourceLocation loc) => new IdentifierExpr("Subject", loc);

    private static FunctionDecl Function(string header) =>
        TrulicParser.Parse($"module Test.Subject\n\n{header} {{\n  return 1;\n}}\n")
            .Declarations.OfType<FunctionDecl>().Single();

    /// <summary>A function under test that takes no arguments, so a bare <c>it</c> applies it.</summary>
    private static readonly FunctionDecl NoArguments = Function("pure Subject(): Integer");

    private static VerifyAssertion AssertionWithExpected(string expr)
    {
        var value = TrulicParser.ParseExpression(expr);
        var expectation = new VerifyExpectation(value, null, null, null, null, Loc);
        return new VerifyAssertion([new LiteralExpr(LiteralKind.Integer, "1", Loc)], expectation, Loc);
    }

    // Each expression nests `it` inside a different AST node kind, exercising the
    // corresponding arm of SubjectApplicationLowerer.Rewrite.
    [Theory]
    [InlineData("it(1) + it(2)")]              // BinaryExpr
    [InlineData("-it(1)")]                       // UnaryExpr
    [InlineData("it(1).Field")]                  // MemberAccessExpr
    [InlineData("Helper(it(1))")]                // CallExpr (non-it target)
    [InlineData("[it(1), it(2)]")]               // ListExpr
    [InlineData("[it(1)][0]")]                   // IndexExpr
    [InlineData("if (true) { it(1) } else { it(2) }")] // IfExpr
    [InlineData("Some(it(1))")]                  // SomeExpr
    [InlineData("items.map(x => it(x))")]        // LambdaExpr
    [InlineData("base with { Field: it(1) }")]   // WithExpr + FieldAssignment
    [InlineData("Rec { Field: it(1) }")]         // ConstructExpr
    [InlineData("match it(1) { _ => it(2) }")]   // MatchExpr
    [InlineData("it(1) / 2 rounded HalfUp to 0")] // RoundedExpr
    [InlineData("it")]                            // bare ItExpr (zero-arg subject)
    [InlineData("it(it(1))")]                     // nested it application
    [InlineData("table (x) { (_) => it(2) }")] // TableExpr (result position)
    [InlineData("match it(1) { _ => reject it(2) }")]      // RejectStatement arm body
    [InlineData("match it(1) { _ => emit it(2) }")]        // EmitStatement arm body
    [InlineData("match it(1) { _ => { let x = it(2); return x; } }")] // Block + Let + Return arm body
    [InlineData("match it(1) { _ => { if (it(2) > 0) { return it(3); } return it(4); } }")]           // IfStatement (no else)
    [InlineData("match it(1) { _ => { if (it(2) > 0) { return it(3); } else { return it(4); } } }")]  // IfStatement (with else)
    public void Lower_RewritesEveryItOccurrence(string expr)
    {
        var assertion = AssertionWithExpected(expr);
        Assert.True(SubjectApplicationLowerer.ContainsIt(assertion), "fixture should contain `it`");

        var lowered = SubjectApplicationLowerer.Lower(assertion, NoArguments, Target);

        Assert.False(SubjectApplicationLowerer.ContainsIt(lowered), "no `it` may survive lowering");
    }

    [Fact]
    public void Lower_HandlesIndexedFieldAssignment_InWith_WithoutThrowing()
    {
        // A deep-path `with` update carries an IndexedFieldAssignment; `it` in its
        // value (or index) must be lowered, and the node kind must not crash the
        // rewriter.
        var value = TrulicParser.ParseExpression("rec with { Items[0].Qty: it(1) }");
        var expectation = new VerifyExpectation(value, null, null, null, null, Loc);
        var assertion = new VerifyAssertion([new LiteralExpr(LiteralKind.Integer, "1", Loc)], expectation, Loc);

        Assert.True(SubjectApplicationLowerer.ContainsIt(assertion));

        var lowered = SubjectApplicationLowerer.Lower(assertion, NoArguments, Target);

        Assert.False(SubjectApplicationLowerer.ContainsIt(lowered));
        // The indexed assignment's value is now a concrete subject call, not ItExpr.
        var with = Assert.IsType<WithExpr>(lowered.Expected.EqualityValue);
        var ifa = Assert.IsType<IndexedFieldAssignment>(with.Assignments[0]);
        var call = Assert.IsType<CallExpr>(ifa.Value);
        Assert.IsType<IdentifierExpr>(call.Target);
    }

    [Fact]
    public void Lower_RewritesItInInputs()
    {
        var expectation = new VerifyExpectation(
            new LiteralExpr(LiteralKind.Integer, "1", Loc), null, null, null, null, Loc);
        var assertion = new VerifyAssertion(
            [TrulicParser.ParseExpression("it(2)")], expectation, Loc);

        Assert.True(SubjectApplicationLowerer.ContainsIt(assertion));
        Assert.False(SubjectApplicationLowerer.ContainsIt(SubjectApplicationLowerer.Lower(assertion, NoArguments, Target)));
    }

    [Fact]
    public void Lower_RewritesItInRejectsAndEmitsAndPatternItems()
    {
        var rejects = new VerifyExpectation(null, null, TrulicParser.ParseExpression("Err(it(1))"), null, null, Loc);
        var emits = new VerifyExpectation(null, null, null, [TrulicParser.ParseExpression("Evt(it(1))")], null, Loc);
        var fieldItem = new VerifyPatternItem(
            new FieldAssignment(["F"], TrulicParser.ParseExpression("it(1)"), Loc), null, Loc);
        var predItem = new VerifyPatternItem(null, TrulicParser.ParseExpression("it(1) > 0"), Loc);
        var pattern = new VerifyExpectation(null, [fieldItem, predItem], null, null, null, Loc);

        foreach (var e in new[] { rejects, emits, pattern })
        {
            var a = new VerifyAssertion([new LiteralExpr(LiteralKind.Integer, "1", Loc)], e, Loc);
            Assert.True(SubjectApplicationLowerer.ContainsIt(a));
            Assert.False(SubjectApplicationLowerer.ContainsIt(SubjectApplicationLowerer.Lower(a, NoArguments, Target)));
        }
    }

    [Fact]
    public void ContainsIt_IsFalse_WhenNoItPresent()
    {
        var a = AssertionWithExpected("1 + 2");
        Assert.False(SubjectApplicationLowerer.ContainsIt(a));
        // Lowering a row with no `it` is a structural no-op.
        Assert.False(SubjectApplicationLowerer.ContainsIt(SubjectApplicationLowerer.Lower(a, NoArguments, Target)));
    }

    [Fact]
    public void LowerModuleForProperties_LowersFunctionRows_AndLeavesBlocklessFunctionsUntouched()
    {
        var module = TrulicParser.Parse("""
            module Test.Lower

            pure NoBlocks(n: Integer): Integer {
              return n;
            }

            pure Sum(a: Integer, b: Integer): Integer
              verify "commutes" forall (a, b) {
                it(a, b) == it(b, a)
              }
            {
              return a + b;
            }
            """);

        var lowered = SubjectApplicationLowerer.LowerModuleForProperties(module);

        var sum = lowered.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Sum");
        Assert.All(sum.ForallBlocks.SelectMany(p => p.Assertions),
            a => Assert.False(SubjectApplicationLowerer.ContainsIt(a)));

        // The block-less function is returned unchanged (early-out branch).
        var noBlocks = lowered.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "NoBlocks");
        Assert.Empty(noBlocks.ForallBlocks);
    }

    /// <summary>
    /// The lowerer reads <see cref="SubjectApplicationLowerer.AppliedFunction"/>:
    /// a bare <c>it</c> over a function that takes arguments is no application,
    /// so it is not lowered as a call (<c>CallArityAnalyzer</c> refuses it),
    /// while <c>it(1)</c> over the same function is.
    /// </summary>
    [Fact]
    public void Lower_LeavesABareItOverAFunctionWithArguments()
    {
        var withArgument = Function("pure Subject(n: Integer): Integer");

        var bare = SubjectApplicationLowerer.Lower(AssertionWithExpected("it"), withArgument, Target);
        Assert.IsType<ItExpr>(bare.Expected.EqualityValue);

        var applied = SubjectApplicationLowerer.Lower(AssertionWithExpected("it(1)"), withArgument, Target);
        var call = Assert.IsType<CallExpr>(applied.Expected.EqualityValue);
        Assert.IsType<IdentifierExpr>(call.Target);
    }

    /// <summary>
    /// For the manifest, a subject application of a <c>contextual</c>
    /// function passes every capability by its name: a written value past
    /// the parameters is the capability in <c>using</c> order, and one left
    /// out is <c>None</c>, the run's value. The property tier keeps the
    /// arguments as written.
    /// </summary>
    [Theory]
    [InlineData("it(1)", "1 | Moment: None | CauseId: None")]
    [InlineData("it(1, At)", "1 | Moment: At | CauseId: None")]
    [InlineData("it(1, At, Cause)", "1 | Moment: At | CauseId: Cause")]
    public void LowerForEmission_PassesEveryCapabilityByName(string application, string arguments)
    {
        var module = TrulicParser.Parse(
            "module Test.Stamp\n\ncontextual Stamp(n: Integer): Integer\n  using [Moment, CauseId]\n"
            + $"  verify \"rows\" {{\n    (1) == {application}\n  }}\n{{\n  return n;\n}}\n");

        Assert.Equal(arguments, Arguments(SubjectApplicationLowerer.LowerModuleForEmission(module, "Functions")));
        Assert.Equal(
            string.Join(" | ", ((CallExpr)Expected(module)).Arguments.Select(Spelled)),
            Arguments(SubjectApplicationLowerer.LowerModuleForProperties(module)));

        static AstNode Expected(ModuleDecl lowered) =>
            lowered.Declarations.OfType<FunctionDecl>().Single().VerifyBlocks.Single().Assertions.Single()
                .Expected.EqualityValue!;
        static string Arguments(ModuleDecl lowered) =>
            string.Join(" | ", Assert.IsType<CallExpr>(Expected(lowered)).Arguments.Select(Spelled));
        static string Spelled(AstNode argument) => argument switch
        {
            FieldAssignment { Path: [var label], Value: var value } => $"{label}: {Spelled(value)}",
            NoneExpr => "None",
            IdentifierExpr { Name: var name } => name,
            LiteralExpr { RawValue: var raw } => raw,
            _ => argument.GetType().Name,
        };
    }
}
