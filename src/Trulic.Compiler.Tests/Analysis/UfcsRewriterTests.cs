using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class UfcsRewriterTests
{
    private static SourceLocation Loc => new(0, 0);

    [Fact]
    public void AliasComparedToLiteral_IsUnwrappedToValue()
    {
        // A comparison between an alias-typed operand and a base literal is
        // lowered to `.Value <op> literal` so the literal isn't forced through
        // the validating base→alias conversion (#371) — which would throw for a
        // value outside the alias's domain (here 0 for a positive-only Quantity).
        var module = TrulicParser.Parse("""
            module T
            type Quantity: Integer
              check value > 0 rejects E("x")
            pure F(q: Quantity): Integer
              check q != 0 rejects E2("x")
            { return q; }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module, csharpEmission: true);
        var f = rewritten.Declarations.OfType<FunctionDecl>().Single(d => d.Name == "F");
        var cond = Assert.IsType<BinaryExpr>(f.Checks.Single().Condition);
        var lhs = Assert.IsType<MemberAccessExpr>(cond.Left);
        Assert.Equal("Value", lhs.MemberName);
        Assert.Equal("q", Assert.IsType<IdentifierExpr>(lhs.Object).Name);
        // The literal operand stays a bare literal — not wrapped into the alias.
        Assert.IsType<LiteralExpr>(cond.Right);
    }

    [Fact]
    public void AliasComparedToLiteral_NotUnwrappedOffCSharpEmissionPath()
    {
        // The `.Value` lowering dodges a C# overload-resolution footgun and must
        // stay out of the SMT VC / logic-hash rewrite (which share the symbol-less
        // path). Without csharpEmission the comparison is left exactly as written.
        var module = TrulicParser.Parse("""
            module T
            type Quantity: Integer
              check value > 0 rejects E("x")
            pure F(q: Quantity): Integer
              check q != 0 rejects E2("x")
            { return q; }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module);
        var f = rewritten.Declarations.OfType<FunctionDecl>().Single(d => d.Name == "F");
        var cond = Assert.IsType<BinaryExpr>(f.Checks.Single().Condition);
        Assert.Equal("q", Assert.IsType<IdentifierExpr>(cond.Left).Name);
    }

    [Fact]
    public void AliasComparedToSameAlias_IsNotUnwrapped()
    {
        // Two operands of the same alias compare directly (the struct's own
        // equality / ordering), so neither is unwrapped.
        var module = TrulicParser.Parse("""
            module T
            type Quantity: Integer
              check value > 0 rejects E("x")
            pure F(a: Quantity, b: Quantity): Boolean
              check a == b rejects E2("x")
            { return true; }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module, csharpEmission: true);
        var f = rewritten.Declarations.OfType<FunctionDecl>().Single(d => d.Name == "F");
        var cond = Assert.IsType<BinaryExpr>(f.Checks.Single().Condition);
        Assert.IsType<IdentifierExpr>(cond.Left);
        Assert.IsType<IdentifierExpr>(cond.Right);
    }

    [Fact]
    public void AliasReturnedFromUfcsCall_ComparedToLiteral_IsUnwrappedToValue()
    {
        // A UFCS call returning an alias (`q.Identity()`) parses as a CallExpr
        // with a MemberAccessExpr target, which only becomes type-resolvable once
        // it's rewritten to `Identity(q)`. Operand types must be resolved from the
        // rewritten nodes — otherwise the alias is missed and the comparison is
        // left un-lowered, reintroducing the #371 out-of-domain-literal throw.
        var module = TrulicParser.Parse("""
            module T
            type Quantity: Integer
              check value > 0 rejects E("x")
            pure Identity(q: Quantity): Quantity { return q; }
            pure F(q: Quantity): Integer
              check q.Identity() != 0 rejects E2("x")
            { return q; }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module, csharpEmission: true);
        var f = rewritten.Declarations.OfType<FunctionDecl>().Single(d => d.Name == "F");
        var cond = Assert.IsType<BinaryExpr>(f.Checks.Single().Condition);
        // The UFCS call lowered to `Identity(q)`, then unwrapped to `.Value`.
        var lhs = Assert.IsType<MemberAccessExpr>(cond.Left);
        Assert.Equal("Value", lhs.MemberName);
        var call = Assert.IsType<CallExpr>(lhs.Object);
        Assert.Equal("Identity", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.IsType<LiteralExpr>(cond.Right);
    }

    [Fact]
    public void TransitionFieldRewrite_RespectsLexicalShadowing()
    {
        // The codegen-path rewrite turns a bare reference to a shape field
        // inside a transition into `self.<field>`. A lambda parameter (or
        // any other local binding) that happens to share a field's name
        // must shadow the field — without that, the lambda body's
        // reference is silently retargeted to the surrounding shape.
        var lambda = new LambdaExpr(
            "Total",
            new BinaryExpr(
                new IdentifierExpr("Total", Loc),
                ">",
                new LiteralExpr(LiteralKind.Integer, "0", Loc),
                Loc),
            Loc);

        var arrow = new TransitionArrow(
            ["Confirmed"],
            new IdentifierExpr("Paid", Loc),
            [
                new CheckClause(
                    Label: null,
                    lambda,
                    new IdentifierExpr("RateError", Loc),
                    null,
                    Loc),
            ],
            [],
            [],
            Loc);

        var transitions = new TransitionsBlock(
            "Status",
            [],
            [new TransitionEntry("Pay", [], [arrow], Loc)],
            [],
            [],
            Loc);

        var shape = new ShapeDecl(
            "Order",
            [],
            [],
            [
                new FieldDecl("Total", TypeRef.Simple("Decimal"), [], null, null, Loc),
                new FieldDecl("Status", TypeRef.Simple("Status"), [], null, null, Loc),
            ],
            [],
            transitions,
            [],
            [],
            [],
            null,
            Loc);

        var statusUnion = new UnionDecl(
            "Status",
            [],
            [
                new UnionVariant("Confirmed", [], null, Loc),
                new UnionVariant("Paid", [], null, Loc),
            ],
            null,
            Loc);

        var module = new ModuleDecl(
            "Test.Shadow",
            [],
            [shape, statusUnion],
            null,
            Loc);

        var rewritten = UfcsRewriter.RewriteModule(module);
        var rewrittenLambda = (LambdaExpr)rewritten
            .Declarations.OfType<ShapeDecl>().Single()
            .Transitions!.Entries[0].Arrows[0].Checks[0].Condition;
        var body = (BinaryExpr)rewrittenLambda.Body;

        // The shadowed `Total` inside the lambda body must stay as a plain
        // identifier. Without the scope check it would have been rewritten
        // to `MemberAccessExpr(self, Total)`.
        var leftId = Assert.IsType<IdentifierExpr>(body.Left);
        Assert.Equal("Total", leftId.Name);
    }

    [Fact]
    public void TransitionFieldRewrite_QualifiesUnshadowedFieldReference()
    {
        // Sanity check that the rewrite still fires when no shadowing is
        // in play — a bare `Total` outside any local binding becomes
        // `self.Total` as before.
        var arrow = new TransitionArrow(
            ["Confirmed"],
            new IdentifierExpr("Paid", Loc),
            [
                new CheckClause(
                    Label: null,
                    new BinaryExpr(
                        new IdentifierExpr("Total", Loc),
                        ">",
                        new LiteralExpr(LiteralKind.Integer, "0", Loc),
                        Loc),
                    new IdentifierExpr("RateError", Loc),
                    null,
                    Loc),
            ],
            [],
            [],
            Loc);

        var transitions = new TransitionsBlock(
            "Status",
            [],
            [new TransitionEntry("Pay", [], [arrow], Loc)],
            [],
            [],
            Loc);

        var shape = new ShapeDecl(
            "Order",
            [],
            [],
            [
                new FieldDecl("Total", TypeRef.Simple("Decimal"), [], null, null, Loc),
                new FieldDecl("Status", TypeRef.Simple("Status"), [], null, null, Loc),
            ],
            [],
            transitions,
            [],
            [],
            [],
            null,
            Loc);

        var statusUnion = new UnionDecl(
            "Status",
            [],
            [
                new UnionVariant("Confirmed", [], null, Loc),
                new UnionVariant("Paid", [], null, Loc),
            ],
            null,
            Loc);

        var module = new ModuleDecl(
            "Test.Unshadowed",
            [],
            [shape, statusUnion],
            null,
            Loc);

        var rewritten = UfcsRewriter.RewriteModule(module);
        var condition = (BinaryExpr)rewritten
            .Declarations.OfType<ShapeDecl>().Single()
            .Transitions!.Entries[0].Arrows[0].Checks[0].Condition;

        var leftAccess = Assert.IsType<MemberAccessExpr>(condition.Left);
        Assert.Equal("Total", leftAccess.MemberName);
        Assert.Equal("self", Assert.IsType<IdentifierExpr>(leftAccess.Object).Name);
    }

    [Fact]
    public void VerifyPredicate_LowersUfcsCallOnSubjectField()
    {
        // A UFCS call on a bare subject field inside an `is { … }` predicate
        // must lower to `IsPositive(Amount)`. The verify subject's fields are
        // seeded into the rewrite scope so the receiver type resolves;
        // otherwise the call stays a member access and the emitted manifest
        // (rooted to `__value.Amount.IsPositive()`) fails to compile.
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            module Test.Ufcs

            shape Account {
              Amount: Decimal
            }

            pure IsPositive(amount: Decimal): Boolean
            {
              return amount > 0.00;
            }

            pure Build(): Account
              verify "positive" {
                () is {
                  Amount.IsPositive(),
                }
              }
            {
              return Account { Amount: 10.00 };
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module);

        var build = rewritten.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Build");
        var predicate = build.VerifyBlocks[0].Assertions[0].Expected.PatternItems![0].Predicate!;

        // Lowered: a plain call to IsPositive with the field as its first arg.
        var call = Assert.IsType<CallExpr>(predicate);
        Assert.Equal("IsPositive", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.Equal("Amount", Assert.IsType<IdentifierExpr>(call.Arguments[0]).Name);
    }

    [Fact]
    public void VerifyPredicate_LowersUfcsCallOnSubjectField_InTransitionVerify()
    {
        // A transition's verify subject is its host shape, so a UFCS call on a
        // bare host field inside an `is { … }` predicate must lower the same way
        // a function verify does. Without seeding the transition verify scope it
        // stays a member access and the manifest fails to compile.
        var module = TrulicParser.Parse("""
            module Test.Trans

            union St {
              A
              B
            }

            shape Order {
              Status: St
              Amount: Decimal

              transitions on Status {
                Go() {
                  A => B
                }

                verify "u" {
                  Go() is { Amount.IsPositive() }
                }
              }
            }

            pure IsPositive(amount: Decimal): Boolean { return amount > 0.00; }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module);

        var shape = rewritten.Declarations.OfType<ShapeDecl>().Single();
        var predicate = shape.Transitions!.VerifyBlocks[0].Assertions[0].Expected.PatternItems![0].Predicate!;
        var call = Assert.IsType<CallExpr>(predicate);
        Assert.Equal("IsPositive", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.Equal("Amount", Assert.IsType<IdentifierExpr>(call.Arguments[0]).Name);
    }

    [Fact]
    public void VerifyPredicate_LowersUfcsCallOnSubjectField_InProjectionVerify()
    {
        // A projection's verify subject is its state, held in a shape that shares
        // the projection's name. A UFCS call on a bare state field must lower so
        // the manifest does not root to `__state.Count.IsPositive()` (a member
        // call on a primitive, which would not compile).
        var module = TrulicParser.Parse("""
            module Test.Proj

            union Ev { Inc(By: Integer) }

            shape Counter { Count: Integer }

            pure IsPositive(n: Integer): Boolean { return n > 0; }

            projection Counter handles Ev {
              init { Count: 0, }
              when Inc(evt) { return state with { Count: state.Count + evt.By }; }
              verify "u" {
                [ Ev.Inc { By: 5 } ] is { Count.IsPositive() }
              }
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module);

        var proj = rewritten.Declarations.OfType<ProjectionDecl>().Single();
        var predicate = proj.VerifyBlocks[0].Assertions[0].Expected.PatternItems![0].Predicate!;
        var call = Assert.IsType<CallExpr>(predicate);
        Assert.Equal("IsPositive", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.Equal("Count", Assert.IsType<IdentifierExpr>(call.Arguments[0]).Name);
    }

    [Fact]
    public void AliasUnwrap_CyclicAliasChain_BoundsUnwrapDepthToDistinctAliases()
    {
        // A cyclic alias (A: B, B: A) is a semantic error, but the codegen-path
        // alias unwrap must still terminate gracefully: a `visited` set bounds
        // the `.Value` chain to the number of distinct aliases (2 here) instead
        // of inflating toward an arbitrary guard limit.
        var module = TrulicParser.Parse("""
            module Test.Cycle
            type A: B
            type B: A
            pure Classify(x: A): String {
              return match x {
                >= 1 => "hi"
                _    => "lo"
              };
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module);

        var match = (MatchExpr)((ReturnStatement)rewritten
            .Declarations.OfType<FunctionDecl>().Single()
            .Body!.Statements.Single()).Value;

        Assert.Equal(2, ValueAccessDepth(match.Subject));
    }

    /// <summary>
    /// A variant pattern qualified by a module the current one does NOT import
    /// must be left untouched, so the foreign-variant analyzer (TRULIC2098)
    /// reports it. Only the segment immediately before the variant names its
    /// owner, so a check that read that segment alone would accept
    /// `Gamma.Other.Ev.Started` over an `Alpha.Lib.Ev` subject, silently
    /// re-root it onto the subject's own union, and produce code that compiles
    /// and matches the wrong thing.
    /// </summary>
    [Theory]
    // Visible qualifiers: the imported module path and its alias both qualify.
    [InlineData("import Alpha.Lib as L", "L.Ev.Started", "Ev.Variants.Started")]
    [InlineData("import Alpha.Lib", "Alpha.Lib.Ev.Started", "Ev.Variants.Started")]
    [InlineData("import Alpha.Lib", "Ev.Started", "Ev.Variants.Started")]
    // Not visible: a module that was never imported is left verbatim.
    [InlineData("import Alpha.Lib", "Gamma.Other.Ev.Started", "Gamma.Other.Ev.Started")]
    [InlineData("import Alpha.Lib", "Nope.Ev.Started", "Nope.Ev.Started")]
    // The module's own name is a legitimate qualifier.
    [InlineData("import Alpha.Lib", "Beta.App.Ev.Started", "Ev.Variants.Started")]
    public void VariantPattern_IsQualified_OnlyThroughAVisibleModule(
        string importLine, string pattern, string expected)
    {
        var library = TrulicParser.Parse("""
            module Alpha.Lib

            union Ev {
                Started
                Stopped
            }
            """);
        var consumer = TrulicParser.Parse($$"""
            module Beta.App

            {{importLine}}

            pure Read(e: Ev): String {
                return match e {
                    {{pattern}} => "s"
                    _ => "x"
                };
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(consumer, allModules: [library, consumer]);

        var match = (MatchExpr)((ReturnStatement)rewritten
            .Declarations.OfType<FunctionDecl>().Single()
            .Body!.Statements.Single()).Value;

        Assert.Equal(expected, RenderPattern(match.Arms[0].Pattern));
    }

    /// <summary>
    /// The named-record spelling (ADR-0013) carries its qualifier inside
    /// <c>ConstructExpr.Type.Name</c> and must obey the same visibility rule as
    /// the identifier form — otherwise the two branches of
    /// <c>QualifyVariantPattern</c> disagree about what counts as an owner.
    /// </summary>
    [Theory]
    [InlineData("import Alpha.Lib as L", "L.Ev.Payload { N: n }", "Ev.Variants.Payload")]
    [InlineData("import Alpha.Lib", "Ev.Payload { N: n }", "Ev.Variants.Payload")]
    [InlineData("import Alpha.Lib", "Payload { N: n }", "Ev.Variants.Payload")]
    [InlineData("import Alpha.Lib", "Gamma.Other.Ev.Payload { N: n }", "Gamma.Other.Ev.Payload")]
    public void NamedRecordPattern_IsQualified_OnlyThroughAVisibleModule(
        string importLine, string pattern, string expected)
    {
        var library = TrulicParser.Parse("""
            module Alpha.Lib

            union Ev {
                Payload(N: Integer)
                Stopped
            }
            """);
        var consumer = TrulicParser.Parse($$"""
            module Beta.App

            {{importLine}}

            pure Read(e: Ev): Integer {
                return match e {
                    {{pattern}} => n
                    _ => 0
                };
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(consumer, allModules: [library, consumer]);

        var match = (MatchExpr)((ReturnStatement)rewritten
            .Declarations.OfType<FunctionDecl>().Single()
            .Body!.Statements.Single()).Value;

        Assert.Equal(expected, ((ConstructExpr)match.Arms[0].Pattern).Type.Name);
    }

    private static string RenderPattern(AstNode pattern) => pattern switch
    {
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        IdentifierExpr i => i.Name,
        _ => pattern.GetType().Name,
    };

    // Counts the nested `.Value` member accesses an alias-unwrap chain produced.
    private static int ValueAccessDepth(AstNode node)
    {
        var depth = 0;
        while (node is MemberAccessExpr { MemberName: "Value" } access)
        {
            depth++;
            node = access.Object;
        }
        return depth;
    }
}
