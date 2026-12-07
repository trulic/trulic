using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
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
                Go {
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
    public void VerifyPredicate_LowersUfcsCallOnSubjectField_InARowOfFacts()
    {
        // A row of facts' subject is the shape the block folds. A UFCS call on
        // a bare field must lower so the manifest does not root to
        // `__state.Count.IsPositive()` (a member call on a primitive, which
        // would not compile). Re-expressed from a projection's row (#744, D5).
        var module = TrulicParser.Parse("""
            module Test.Proj

            union Ev { Inc(By: Integer) }

            shape Counter {
              Count: Integer

              transitions {
                init { Count: 0 }

                Ev {
                  Inc evt: _ => with { Count: Count + evt.By }
                }

                verify "u" {
                  [ Ev.Inc { By: 5 } ] is { Count.IsPositive() }
                }
              }
            }

            pure IsPositive(n: Integer): Boolean { return n > 0; }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module);

        var block = rewritten.Declarations.OfType<ShapeDecl>().Single().Transitions!;
        var predicate = block.VerifyBlocks[0].Assertions[0].Expected.PatternItems![0].Predicate!;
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
    /// A variant pattern may be re-rooted only when its module PREFIX BINDS the
    /// module that DECLARED the subject's union. Only the segment immediately
    /// before the variant names the owner, so a check that read that segment
    /// alone would accept `Gamma.Other.Ev.Started` over an `Alpha.Lib.Ev`
    /// subject, silently re-root it onto the subject's own union, and produce
    /// code that compiles and matches the wrong thing.
    /// <para>
    /// Matching the prefix against the set of visible module NAMES is not
    /// enough either. `Beta.App.Ev.Started` below names
    /// the consuming module — a perfectly visible name — but `Ev` is declared
    /// in `Alpha.Lib`, so the prefix and the owner disagree and the claim is
    /// false. It is left verbatim, and the implicit import alias `Lib`
    /// qualifies.
    /// </para>
    /// </summary>
    [Theory]
    // The prefix binds the module that declares `Ev`. All three spellings of the
    // import qualify — the `as` alias, the module path's last segment, and the
    // full path — whether or not an alias is written.
    [InlineData("import Alpha.Lib as L", "L.Ev.Started", "Ev.Variants.Started")]
    [InlineData("import Alpha.Lib", "Alpha.Lib.Ev.Started", "Ev.Variants.Started")]
    [InlineData("import Alpha.Lib", "Lib.Ev.Started", "Ev.Variants.Started")]
    [InlineData("import Alpha.Lib", "Ev.Started", "Ev.Variants.Started")]
    // Not visible at all: left verbatim for the host compiler to refuse.
    [InlineData("import Alpha.Lib", "Gamma.Other.Ev.Started", "Gamma.Other.Ev.Started")]
    [InlineData("import Alpha.Lib", "Nope.Ev.Started", "Nope.Ev.Started")]
    // Visible, but NOT the declaring module: the consuming module's own name
    // over a union it does not declare is a false claim, so it is left verbatim.
    [InlineData("import Alpha.Lib", "Beta.App.Ev.Started", "Beta.App.Ev.Started")]
    // An `as` alias ADDS a spelling; it does not replace the module path's last
    // segment, which still names the same import (§"Qualified names"). Left
    // verbatim, this pattern passes analysis and emits C# that does
    // not compile — CS9135.
    [InlineData("import Alpha.Lib as L", "Lib.Ev.Started", "Ev.Variants.Started")]
    [InlineData("import Alpha.Lib as L", "Alpha.Lib.Ev.Started", "Ev.Variants.Started")]
    public void VariantPattern_IsQualified_OnlyThroughAPrefixBindingTheOwner(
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

    [Fact]
    public void OwnModuleNamePrefix_QualifiesItsOwnUnion()
    {
        // The positive half of the `Beta.App.Ev.Started` case above: when the
        // consuming module really does DECLARE the union, its own name is a
        // legitimate prefix and the pattern is re-rooted. Without this, "never
        // accept the own-module prefix" would pass the theory.
        var module = TrulicParser.Parse("""
            module Beta.App

            union Ev {
                Started
                Stopped
            }

            pure Read(e: Ev): String {
                return match e {
                    Beta.App.Ev.Started => "s"
                    _ => "x"
                };
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module, allModules: [module]);

        var match = (MatchExpr)((ReturnStatement)rewritten
            .Declarations.OfType<FunctionDecl>().Single()
            .Body!.Statements.Single()).Value;

        Assert.Equal("Ev.Variants.Started", RenderPattern(match.Arms[0].Pattern));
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

    [Theory]
    [InlineData("Holds { Value: Box { V: true } }")]
    [InlineData("Holds(Box { V: true })")]
    [InlineData("Holds { Value: BoolBox { V: true } }")]
    public void AggregatePattern_InAnAliasTypedVariantPayload_WrapsTheAliasValue(string pattern)
    {
        var module = TrulicParser.Parse($$"""
            module T
            shape Box<T> { V: T }
            type BoolBox: Box<Boolean>
            union Holder { Holds(Value: BoolBox), Empty }
            pure Read(value: Holder): Integer {
              return match value {
                {{pattern}} => 1
                _ => 0
              };
            }
            """);

        var qualified = UfcsRewriter.RewriteModule(module, allModules: [module]);
        var rewritten = UfcsRewriter.RewriteModule(qualified, allModules: [qualified], csharpEmission: true);
        var match = (MatchExpr)((ReturnStatement)rewritten
            .Declarations.OfType<FunctionDecl>().Single()
            .Body!.Statements.Single()).Value;
        var payload = match.Arms[0].Pattern switch
        {
            ConstructExpr holds => Assert.Single(holds.Assignments).Value,
            CallExpr holds => Assert.Single(holds.Arguments),
            var other => throw new Xunit.Sdk.XunitException($"Unexpected outer pattern {other.GetType().Name}"),
        };
        var wrapper = Assert.IsType<ConstructExpr>(payload);
        Assert.Equal("BoolBox", wrapper.Type.Name);
        var aggregate = Assert.IsType<ConstructExpr>(Assert.Single(wrapper.Assignments).Value);
        Assert.Equal("Box", aggregate.Type.Name);
        Assert.Equal(["V"], aggregate.Assignments.Select(assignment => Assert.Single(assignment.Path)));
    }

    // -------------------------------------------------------------------------
    // Where a lowered call is EMITTED. UFCS lowering produces a BARE call, which
    // resolves only inside the module's own `…Functions` class.
    // -------------------------------------------------------------------------

    [Theory]
    // Every declaration kind whose code lands outside the functions class.
    [InlineData("""
        module T
        pure Positive(n: Integer): Boolean { return n > 0; }
        shape S {
            V: Integer
            check V.Positive() rejects E("x")
        }
        """, "S")]
    [InlineData("""
        module T
        pure Positive(n: Integer): Boolean { return n > 0; }
        entity En {
            Id: Integer
            V: Integer
            check V.Positive() rejects E("x")
        }
        """, "En")]
    [InlineData("""
        module T
        pure Positive(n: Integer): Boolean { return n > 0; }
        type Pos: Integer
            check value.Positive() rejects E("x")
        """, "Pos")]
    public void LoweredCall_OutsideTheFunctionsClass_IsQualified(string source, string declName)
    {
        var rewritten = UfcsRewriter.RewriteModule(TrulicParser.Parse(source), csharpEmission: true);
        var call = Assert.IsType<CallExpr>(ChecksOf(rewritten, declName).Single().Condition);
        Assert.Equal("TFunctions.Positive", RenderPattern(call.Target));
    }

    [Fact]
    public void LoweredCall_InsideTheFunctionsClass_StaysBare()
    {
        // A function's own body and checks emit INTO the functions class, where
        // a bare call already binds to its sibling.
        var rewritten = UfcsRewriter.RewriteModule(TrulicParser.Parse("""
            module T
            pure Positive(n: Integer): Boolean { return n > 0; }
            pure F(n: Integer): Integer
                check n.Positive() rejects E("x")
            { return n; }
            """), csharpEmission: true);

        var f = rewritten.Declarations.OfType<FunctionDecl>().Single(d => d.Name == "F");
        var call = Assert.IsType<CallExpr>(f.Checks.Single().Condition);
        Assert.Equal("Positive", RenderPattern(call.Target));
    }

    [Fact]
    public void LoweredCall_OffTheCSharpEmissionPath_StaysBare()
    {
        // The qualifier is an emission detail: the SMT VC encoding, the proof
        // and conjecture claim keys, and the logic hash all share the
        // symbol-less path and must not see it.
        var rewritten = UfcsRewriter.RewriteModule(TrulicParser.Parse("""
            module T
            pure Positive(n: Integer): Boolean { return n > 0; }
            shape S {
                V: Integer
                check V.Positive() rejects E("x")
            }
            """));

        var call = Assert.IsType<CallExpr>(ChecksOf(rewritten, "S").Single().Condition);
        Assert.Equal("Positive", RenderPattern(call.Target));
    }

    [Fact]
    public void LoweredCall_InATransition_RootsItsReceiverOnSelf()
    {
        // The receiver is typed from the raw identifier but emitted through the
        // expression walk, so an unqualified shape field still becomes
        // `self.<field>` — `BigEnough(V)` names nothing in the transitions class.
        var rewritten = UfcsRewriter.RewriteModule(TrulicParser.Parse("""
            module T
            union Phase {
                Open
                Closed
            }
            pure BigEnough(n: Integer): Boolean { return n > 100; }
            shape S {
                Stage: Phase
                V: Integer
                transitions on Stage {
                    Seal {
                        Open => Closed
                            check V.BigEnough() rejects E("x")
                    }
                }
            }
            """), csharpEmission: true);

        var shape = rewritten.Declarations.OfType<ShapeDecl>().Single();
        var arrow = shape.Transitions!.Entries.Single().Arrows.Single(a => a.Checks.Count > 0);
        var call = Assert.IsType<CallExpr>(arrow.Checks.Single().Condition);
        Assert.Equal("TFunctions.BigEnough", RenderPattern(call.Target));
        var receiver = Assert.IsType<MemberAccessExpr>(Assert.Single(call.Arguments));
        Assert.Equal("V", receiver.MemberName);
        Assert.Equal("self", Assert.IsType<IdentifierExpr>(receiver.Object).Name);
    }

    // -------------------------------------------------------------------------
    // Pattern bindings shadow same-named shape fields at EVERY nesting depth.
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("Wrap(V)")]              // one level — already covered
    [InlineData("Wrap(Box(V))")]         // nested positional
    [InlineData("Wrap(Box { V: V })")]   // nested named-record
    public void NestedPatternBinding_ShadowsTheSameNamedTransitionField(string pattern)
    {
        var rewritten = UfcsRewriter.RewriteModule(TrulicParser.Parse($$"""
            module T
            union Phase {
                Open
                Closed
            }
            union Inner {
                Box(V: Integer)
            }
            union Payload {
                Wrap(V: Inner)
                Empty
            }
            shape S {
                Stage: Phase
                V: Integer
                Body: Payload
                transitions on Stage {
                    Seal {
                        Open => Closed
                            check match Body {
                                {{pattern}} => V > 100
                                _ => false
                            } rejects E("x")
                    }
                }
            }
            """), csharpEmission: true);

        var shape = rewritten.Declarations.OfType<ShapeDecl>().Single();
        var arrow = shape.Transitions!.Entries.Single().Arrows.Single(a => a.Checks.Count > 0);
        var match = Assert.IsType<MatchExpr>(arrow.Checks.Single().Condition);
        var body = Assert.IsType<BinaryExpr>(BareExpression(match.Arms[0].Body));
        // The binder wins: `self.V` here would silently read the shape's field.
        Assert.Equal("V", Assert.IsType<IdentifierExpr>(body.Left).Name);
        // The match SUBJECT is a field, so it is still rooted on `self` — the
        // shadowing is scoped to the arm, not switched off wholesale.
        var subject = Assert.IsType<MemberAccessExpr>(match.Subject);
        Assert.Equal("Body", subject.MemberName);
    }

    [Fact]
    public void IntrinsicResults_KeepBuiltInIdentityWhenSelectingUfcsTargets()
    {
        var local = TrulicParser.Parse("""
            module Local

            union Boolean { Yes, No }

            pure Inspect(value: Boolean): Integer { return 1; }
            pure StringResult(): Integer {
              return "alpha".startsWith("a").Inspect();
            }
            pure CollectionResult(values: List<Integer>): Integer {
              return values.any(value => value > 0).Inspect();
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(local, allModules: [local]);

        Assert.Equal(
            "\"alpha\".startsWith(\"a\").Inspect()",
            ReturnValue("StringResult"));
        Assert.Equal(
            "values.any(value => value > 0).Inspect()",
            ReturnValue("CollectionResult"));

        string ReturnValue(string name)
        {
            var function = rewritten.Declarations.OfType<FunctionDecl>().Single(candidate => candidate.Name == name);
            Assert.NotNull(function.Body);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body.Statements));
            return TrulicExpressionFormatter.Format(returned.Value);
        }
    }

    [Theory]
    [InlineData("Token", "", "", "<IfExpr>")]
    [InlineData("Option<Token>", "Some(", ")", "Some(<IfExpr>)")]
    [InlineData("Option<Token>", "if (flag) { Some(", ") } else { Some(local) }", "<IfExpr>")]
    [InlineData("List<Token>", "[", "]", "[<IfExpr>]")]
    [InlineData("List<Token>", "if (flag) { [", "] } else { [local] }", "<IfExpr>")]
    public void ConditionalResult_DeclinesSameSpelledForeignAndUnknownBranches(
        string slot, string before, string after, string receiver)
    {
        var shared = TrulicParser.Parse("""
            module Shared
            shape Token { RemoteOnly: String }
            shape Box { Value: Token }
            """);
        var consumer = TrulicParser.Parse($$"""
            module Consumer
            import Shared { Box }

            shape Token { LocalOnly: String }

            pure Inspect(value: {{slot}}): Integer { return 1; }
            pure Foreign(box: Box, local: Token, flag: Boolean): Integer {
              return ({{before}}if (flag) { box.Value } else { local }{{after}}).Inspect();
            }
            pure Unknown(local: Token, flag: Boolean): Integer {
              return ({{before}}if (flag) { missing } else { local }{{after}}).Inspect();
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(consumer, allModules: [shared, consumer]);

        Assert.Equal(
            $"{receiver}.Inspect()",
            ReturnValue("Foreign"));
        Assert.Equal(
            $"{receiver}.Inspect()",
            ReturnValue("Unknown"));

        string ReturnValue(string name)
        {
            var function = rewritten.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == name);
            Assert.NotNull(function.Body);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body.Statements));
            return TrulicExpressionFormatter.Format(returned.Value);
        }
    }

    [Fact]
    public void ImportedUfcsTarget_MatchesTheOwnedBuiltInIntrinsicResult()
    {
        var shared = TrulicParser.Parse("""
            module Shared
            pure Inspect(value: Boolean): Integer { return if (value) { 1 } else { 0 }; }
            """);
        var consumer = TrulicParser.Parse("""
            module Consumer
            import Shared { Inspect }

            union Boolean { Yes, No }

            pure Use(): Integer {
              return "alpha".startsWith("a").Inspect();
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(consumer, allModules: [shared, consumer]);
        var use = rewritten.Declarations.OfType<FunctionDecl>().Single(candidate => candidate.Name == "Use");
        Assert.NotNull(use.Body);
        var returned = Assert.IsType<ReturnStatement>(Assert.Single(use.Body.Statements));
        var call = Assert.IsType<CallExpr>(returned.Value);

        Assert.Equal("Inspect", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.Single(call.Arguments);
    }

    [Fact]
    public void LiteralReceiverUfcs_DeclinesAnIncompatibleBuiltInType()
    {
        var module = TrulicParser.Parse("""
            module T

            pure Double(value: Integer): Integer { return value * 2; }
            pure Wrong(): Integer { return "3".Double(); }
            """);

        var rewritten = UfcsRewriter.RewriteModule(module, allModules: [module]);
        var wrong = rewritten.Declarations.OfType<FunctionDecl>()
            .Single(candidate => candidate.Name == "Wrong");
        var returned = Assert.IsType<ReturnStatement>(Assert.Single(wrong.Body!.Statements));

        Assert.Equal("\"3\".Double()", TrulicExpressionFormatter.Format(returned.Value));
    }

    private static IReadOnlyList<CheckClause> ChecksOf(ModuleDecl module, string declName) =>
        module.Declarations.Select(d => d switch
        {
            ShapeDecl s when s.Name == declName => s.Checks,
            EntityDecl e when e.Name == declName => e.Checks,
            TypeAliasDecl a when a.Name == declName => a.Checks,
            _ => null,
        }).OfType<IReadOnlyList<CheckClause>>().Single();

    /// <summary>A match arm body arrives wrapped as a statement or a block.</summary>
    private static AstNode BareExpression(AstNode armBody) => armBody switch
    {
        ExprStatement s => s.Expression,
        Block { Statements.Count: 0, TrailingExpr: not null } b => b.TrailingExpr,
        _ => armBody,
    };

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
