using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class IntentInferrerTests
{
    private static ModuleDecl ParseModule(string source) =>
        TrulicParser.Parse(source);

    [Fact]
    public void Function_WithEmitStatement_InfersEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Created(Id: String) }
            pure Process(id: String): String {
              emit OrderEvent.Created(id);
              return id;
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    /// <summary>
    /// A function emits whatever its <c>emit</c> spells: a bare case, a
    /// fieldless bare case and a value of a union, as well as a case written
    /// through its union (#1374). None of the three marked it before, so its
    /// body wrote to an intent list it never declared (CS0103).
    /// </summary>
    [Theory]
    [InlineData("emit Created(id);")]
    [InlineData("emit Closed;")]
    [InlineData("let e = OrderEvent.Created(id);\n  emit e;")]
    public void Function_WithAnEmitThatSpellsNoUnion_Emits(string emit)
    {
        var module = ParseModule($$"""
            module Test.Infer
            union OrderEvent {
              Created(Id: String)
              Closed
            }
            pure Process(id: String): String {
              {{emit}}
              return id;
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.Equal("", Assert.Single(result, entry => entry.Key == "Process").Value);
    }

    [Fact]
    public void Function_WithoutEmitStatement_NoInferredEmits()
    {
        var module = ParseModule("""
            module Test.Infer
            pure Identity(x: String): String {
              return x;
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.False(result.ContainsKey("Identity"));
    }

    [Fact]
    public void TransitiveCaller_InheritsEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Created(Id: String) }

            pure EmitEvent(id: String): String {
              emit OrderEvent.Created(id);
              return id;
            }

            pure Process(id: String): String {
              return EmitEvent(id);
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("EmitEvent"));
        Assert.Equal("OrderEvent", result["EmitEvent"]);
        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    [Fact]
    public void EmitInIfBranch_InfersEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Created(Id: String) }
            pure Process(id: String): String {
              if (id == "ok") {
                emit OrderEvent.Created(id);
                return id;
              } else {
                return id;
              }
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    [Fact]
    public void EmitInMatchArm_InfersEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Submitted(Id: String) }
            pure Process(status: String): String {
              match status {
                "draft" => {
                  emit OrderEvent.Submitted("123");
                  return "submitted";
                }
                _ => return status
              };
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    [Fact]
    public void NestedCallInArgument_TransitiveInference()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Created(Id: String) }

            pure EmitEvent(id: String): String {
              emit OrderEvent.Created(id);
              return id;
            }

            pure Format(x: String): String {
              return x;
            }

            pure Process(id: String): String {
              return Format(EmitEvent(id));
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    [Fact]
    public void CrossModule_TransitiveInference()
    {
        var libModule = ParseModule("""
            module Lib.Events
            union AuditEvent { Logged(Msg: String) }

            pure LogAudit(msg: String): String {
              emit AuditEvent.Logged(msg);
              return msg;
            }
            """);

        // The `import` is load-bearing, not decoration. Without it this fixture
        // is a program the pipeline REJECTS — analysis reports TRULIC2002
        // "Function 'LogAudit' is not defined" — so omitting it would assert
        // cross-module inference on something that can never be emitted.
        var appModule = ParseModule("""
            module App.Core

            import Lib.Events

            pure ProcessOrder(id: String): String {
              return LogAudit(id);
            }
            """);

        var result = IntentInferrer.InferEmits(appModule, [libModule]);

        Assert.True(result.ContainsKey("ProcessOrder"));
        Assert.Equal("AuditEvent", result["ProcessOrder"]);
    }

    /// <summary>
    /// The negative twin: a module the caller does NOT import cannot contribute
    /// an emit edge, however its functions are named. A callee index keyed by
    /// simple name would let an unrelated `LogAudit` anywhere in the project
    /// claim every same-named call, changing an emitted signature from
    /// `String` to `DomainOutcome&lt;String&gt;`.
    /// </summary>
    [Fact]
    public void UnimportedModule_ContributesNoEmitEdge()
    {
        var farModule = ParseModule("""
            module Unrelated.Lib
            union AuditEvent { Logged(Msg: String) }

            pure LogAudit(msg: String): String {
              emit AuditEvent.Logged(msg);
              return msg;
            }
            """);

        // `App.Core` declares its OWN non-emitting `LogAudit` and imports
        // nothing, so this program is legal and its call is unambiguous.
        var appModule = ParseModule("""
            module App.Core

            pure LogAudit(msg: String): String {
              return msg;
            }

            pure ProcessOrder(id: String): String {
              return LogAudit(id);
            }
            """);

        var result = IntentInferrer.InferEmits(appModule, [farModule]);

        Assert.Empty(result);
    }

    /// <summary>
    /// A payload variant construction shares its syntax with a qualified call
    /// (<c>Status.Ready(1)</c> vs <c>Shared.Ready(1)</c>) and calls nothing, so
    /// it must yield no edge even when a visible function shares the final
    /// segment.
    /// </summary>
    [Fact]
    public void VariantConstruction_IsNotACallEdge()
    {
        var module = ParseModule("""
            module App

            union Ev { Happened }

            union Status {
              Idle
              Ready(N: Integer)
            }

            pure Ready(n: Integer): Boolean {
              emit Ev.Happened;
              return n > 0;
            }

            pure Make(n: Integer): Status {
              return Status.Ready(n);
            }
            """);

        var result = IntentInferrer.InferEmits(module, [module]);

        // `Ready` emits directly and must still be reported; `Make` only
        // CONSTRUCTS `Status.Ready`, so it must not inherit the intent.
        Assert.Equal("Ev", result["Ready"]);
        Assert.False(result.ContainsKey("Make"),
            "`Status.Ready(n)` constructs a variant. Classifying the dotted target from its "
            + "final segment made the constructor's containing function inherit an unrelated "
            + "function's emit intent, changing its emitted return type to DomainOutcome<Status>.");
    }

    /// <summary>
    /// The same rule at qualifier DEPTH 2. `App.Status.Ready(n)` qualifies the
    /// domain with the module's own name — legal, and the domain is then named
    /// by the segment BEFORE the variant, not the first one. Reading
    /// `Parts[0]` finds the qualifier and reports a call edge.
    /// <para>
    /// The collider is VISIBLE here on purpose: with an out-of-scope collider
    /// the visibility rule alone makes the cell pass, and a mutation run would
    /// show this rule as inert, measuring the suite rather than the code.
    /// </para>
    /// </summary>
    [Fact]
    public void AModuleQualifiedConstruction_IsNotACallEdge()
    {
        var module = ParseModule("""
            module App

            union Ev { Happened }

            union Status {
              Idle
              Ready(N: Integer)
            }

            pure Ready(n: Integer): Boolean {
              emit Ev.Happened;
              return n > 0;
            }

            pure Make(n: Integer): Status {
              return App.Status.Ready(n);
            }
            """);

        var result = IntentInferrer.InferEmits(module, [module]);

        Assert.Equal("Ev", result["Ready"]);
        Assert.False(result.ContainsKey("Make"),
            "`App.Status.Ready(n)` is a variant construction carrying a module qualifier. Reading "
            + "the FIRST segment finds the qualifier, misses the domain, and reports an edge to the "
            + "visible emitting `Ready`.");
    }

    /// <summary>
    /// A binding in ANOTHER declaration must not decide whether a dotted target
    /// here is a construction. `BoundNames.OfModule` is
    /// the module-wide over-approximation, so a shape field named `App`, in
    /// module `App`, makes `App.Status.Ready(n)` inside an unrelated function
    /// look like a member path — and the decline branch REPORTS A CALL EDGE,
    /// which is a claim rather than an absence.
    /// </summary>
    [Fact]
    public void ABindingInAnotherDeclaration_DoesNotMakeAConstructionACall()
    {
        var module = ParseModule("""
            module App

            union Ev { Happened }

            union Status {
              Idle
              Ready(N: Integer)
            }

            shape Holder {
              App: Integer

              example One {
                App: 1
              }
            }

            pure Ready(n: Integer): Boolean {
              emit Ev.Happened;
              return n > 0;
            }

            pure Make(n: Integer): Status {
              return App.Status.Ready(n);
            }
            """);

        var result = IntentInferrer.InferEmits(module, [module]);

        Assert.Equal("Ev", result["Ready"]);
        Assert.False(result.ContainsKey("Make"),
            "`App` is a field of `Holder`, not a binding in `Make`. Asking the module-wide bound "
            + "set made the constructor look like a member path, and the decline branch reports a "
            + "call edge — a positive claim, so an over-approximate input is a wrong answer.");
    }

    /// <summary>
    /// Function-scoped is EXACT for this question, not a narrowing — and the
    /// reason is a grammar fact worth pinning rather than a claim worth
    /// trusting. A dotted head that can collide with a variant domain is
    /// capitalized, and the only capitalized binder expressible inside a
    /// function is a PARAMETER, which scopes over the whole body. `let`,
    /// match-arm payload and lambda binders all reject a capitalized name at
    /// parse time, so there is no branch a binding can hide in.
    /// <para>
    /// A parameter named `App` therefore declines correctly: it really is a
    /// value in scope at the site, and the path really is a member path.
    /// </para>
    /// </summary>
    [Fact]
    public void AParameterNamedLikeTheModule_CorrectlyDeclinesToCall()
    {
        // The grammar fact the exactness rests on, asserted rather than assumed.
        Assert.Throws<Trulic.Compiler.Syntax.ParseException>(() => ParseModule("""
            module App
            union Status { Idle Ready(N: Integer) }
            pure Pick(s: Status): Integer {
              return match s {
                Ready(App) => App
                Idle => 0
              };
            }
            """));

        // And the correct decline: a PARAMETER named `App` is a real binding at
        // the site, so the dotted path is a member path and not a construction.
        var module = ParseModule("""
            module App

            union Ev { Happened }

            union Status {
              Idle
              Ready(N: Integer)
            }

            shape Wrap {
              Status: Integer

              example One {
                Status: 1
              }
            }

            pure Ready(n: Integer): Boolean {
              emit Ev.Happened;
              return n > 0;
            }

            pure Make(App: Wrap): Integer {
              return App.Status;
            }
            """);

        var result = IntentInferrer.InferEmits(module, [module]);
        Assert.Equal("Ev", result["Ready"]);
        Assert.False(result.ContainsKey("Make"));
    }

    /// <summary>
    /// The anti-vacuity twin for the rule above: when the head is a genuine
    /// qualified CALL rather than a variant domain, the edge must survive.
    /// Without this, dropping every dotted edge would pass the test above.
    /// </summary>
    [Fact]
    public void QualifiedCall_KeepsItsEdge()
    {
        var libModule = ParseModule("""
            module Lib.Events
            union AuditEvent { Logged(Msg: String) }

            pure LogAudit(msg: String): String {
              emit AuditEvent.Logged(msg);
              return msg;
            }
            """);

        var appModule = ParseModule("""
            module App.Core

            import Lib.Events

            pure ProcessOrder(id: String): String {
              return Events.LogAudit(id);
            }
            """);

        var result = IntentInferrer.InferEmits(appModule, [libModule]);

        Assert.Equal("AuditEvent", result["ProcessOrder"]);
    }

    // =========================================================================
    // FindCallTargets branch coverage — AST-constructed tests
    // =========================================================================

    private static SourceLocation Loc => new(0, 0);

    private static Block MakeBlock(params AstNode[] stmts) =>
        new(stmts, null, Loc);

    private static FunctionDecl MakeEmitter() =>
        new(FunctionKind.Pure, "Emitter", [], TypeRef.Simple("String"),
            null, [], [], [],
            MakeBlock(
                new EmitStatement(
                    new CallExpr(
                        new QualifiedIdentifierExpr(["OrderEvent", "Created"], Loc),
                        [new LiteralExpr(LiteralKind.String, "x", Loc)], Loc),
                    Loc),
                new ReturnStatement(new LiteralExpr(LiteralKind.String, "x", Loc), Loc)),
            null, [], Loc);

    private static UnionDecl MakeOrderEventUnion() =>
        new("OrderEvent",
            [],
            [new UnionVariant("Created",
                [new FieldDecl("Id", TypeRef.Simple("String"), [], null, null, Loc)], null, Loc)],
            null, Loc);

    private static ModuleDecl MakeModuleWith(Block callerBody)
    {
        var emitter = MakeEmitter();
        var caller = new FunctionDecl(
            FunctionKind.Pure, "Caller", [], TypeRef.Simple("String"),
            null, [], [], [], callerBody, null, [], Loc);
        return new ModuleDecl("Test.Infer", [],
            [MakeOrderEventUnion(), emitter, caller], null, Loc);
    }

    private static CallExpr EmitterCall() =>
        new(new IdentifierExpr("Emitter", Loc),
            [new LiteralExpr(LiteralKind.String, "x", Loc)], Loc);

    [Fact]
    public void TransitiveViaLetStatement_InfersEmitType()
    {
        var body = MakeBlock(
            new LetStatement("r", null, EmitterCall(), Loc),
            new ReturnStatement(new IdentifierExpr("r", Loc), Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaBinaryExpr_InfersEmitType()
    {
        var body = MakeBlock(
            new ReturnStatement(
                new BinaryExpr(
                    EmitterCall(), "+",
                    new LiteralExpr(LiteralKind.String, "s", Loc), Loc),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaExprStatement_InfersEmitType()
    {
        var body = MakeBlock(
            new ExprStatement(EmitterCall(), Loc),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaIfCondition_InfersEmitType()
    {
        var body = MakeBlock(
            new IfStatement(
                EmitterCall(),
                MakeBlock(new ReturnStatement(new LiteralExpr(LiteralKind.String, "a", Loc), Loc)),
                MakeBlock(new ReturnStatement(new LiteralExpr(LiteralKind.String, "b", Loc), Loc)),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaWithExpr_InfersEmitType()
    {
        var body = MakeBlock(
            new ReturnStatement(
                new WithExpr(
                    new IdentifierExpr("obj", Loc),
                    [new FieldAssignment(["F"], EmitterCall(), Loc)],
                    Loc),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaConstructExpr_InfersEmitType()
    {
        var body = MakeBlock(
            new ReturnStatement(
                new ConstructExpr(
                    TypeRef.Simple("Thing"),
                    [new FieldAssignment(["F"], EmitterCall(), Loc)],
                    Loc),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void AnEmitOfACall_MakesItsFunctionEmit_NamingNoUnion()
    {
        // An `emit` makes its function emit whatever its event is spelled as
        // (#1374). This one spells no union, so the map names none for it.
        var body = MakeBlock(
            new EmitStatement(EmitterCall(), Loc),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaRejectStatement_InfersEmitType()
    {
        var body = MakeBlock(
            new RejectStatement(EmitterCall(), Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaMatchSubject_InfersEmitType()
    {
        var body = MakeBlock(
            new MatchExpr(
                EmitterCall(),
                [new MatchArm(
                    new LiteralExpr(LiteralKind.String, "ok", Loc),
                    null,
                    new ReturnStatement(new LiteralExpr(LiteralKind.String, "done", Loc), Loc),
                    Loc)],
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaMatchGuard_InfersEmitType()
    {
        var body = MakeBlock(
            new MatchExpr(
                new LiteralExpr(LiteralKind.String, "x", Loc),
                [new MatchArm(
                    new LiteralExpr(LiteralKind.String, "ok", Loc),
                    EmitterCall(),
                    new ReturnStatement(new LiteralExpr(LiteralKind.String, "done", Loc), Loc),
                    Loc)],
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaIndexedFieldAssignment_InfersEmitType()
    {
        var body = MakeBlock(
            new ReturnStatement(
                new WithExpr(
                    new IdentifierExpr("obj", Loc),
                    [new IndexedFieldAssignment(
                        [new PathSegment("Items", new LiteralExpr(LiteralKind.Integer, "0", Loc), Loc)],
                        EmitterCall(), Loc)],
                    Loc),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaBlockTrailingExpr_InfersEmitType()
    {
        // Block with trailing expression (no explicit return)
        var body = new Block(
            [],
            EmitterCall(),
            Loc);
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaIfWithoutElse_InfersEmitType()
    {
        // If statement without else branch — covers the null else path
        var body = MakeBlock(
            new IfStatement(
                new LiteralExpr(LiteralKind.Boolean, "true", Loc),
                MakeBlock(
                    new ExprStatement(EmitterCall(), Loc),
                    new ReturnStatement(new LiteralExpr(LiteralKind.String, "a", Loc), Loc)),
                null,
                Loc),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "b", Loc), Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaWithBaseExpr_InfersEmitType()
    {
        // With expression where the base contains the call
        var body = MakeBlock(
            new ReturnStatement(
                new WithExpr(
                    EmitterCall(),
                    [],
                    Loc),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaBinaryExprRight_InfersEmitType()
    {
        // Binary expression where the right side contains the call
        var body = MakeBlock(
            new ReturnStatement(
                new BinaryExpr(
                    new LiteralExpr(LiteralKind.String, "prefix", Loc),
                    "+",
                    EmitterCall(), Loc),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaIndexedFieldNullIndex_InfersEmitType()
    {
        // IndexedFieldAssignment with null Index on segment — covers null branch
        var body = MakeBlock(
            new ReturnStatement(
                new WithExpr(
                    new IdentifierExpr("obj", Loc),
                    [new IndexedFieldAssignment(
                        [new PathSegment("Items", null, Loc)],
                        EmitterCall(), Loc)],
                    Loc),
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void TransitiveViaMatchArmBody_InfersEmitType()
    {
        // Match where the call is in the arm body (not subject/guard)
        var body = MakeBlock(
            new MatchExpr(
                new LiteralExpr(LiteralKind.String, "x", Loc),
                [new MatchArm(
                    new LiteralExpr(LiteralKind.String, "ok", Loc),
                    null,
                    MakeBlock(
                        new ExprStatement(EmitterCall(), Loc),
                        new ReturnStatement(new LiteralExpr(LiteralKind.String, "done", Loc), Loc)),
                    Loc)],
                Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
    }

    [Fact]
    public void NoEmit_ReturnsEmpty()
    {
        // Function with various statement types but no emit — covers empty iterator branches
        var body = MakeBlock(
            new LetStatement("x", null, new LiteralExpr(LiteralKind.String, "a", Loc), Loc),
            new IfStatement(
                new BinaryExpr(
                    new IdentifierExpr("x", Loc), "==",
                    new LiteralExpr(LiteralKind.String, "a", Loc), Loc),
                MakeBlock(new ReturnStatement(new LiteralExpr(LiteralKind.String, "yes", Loc), Loc)),
                MakeBlock(new ReturnStatement(new LiteralExpr(LiteralKind.String, "no", Loc), Loc)),
                Loc));
        var noEmitFunc = new FunctionDecl(
            FunctionKind.Pure, "NoEmit", [], TypeRef.Simple("String"),
            null, [], [], [], body, null, [], Loc);
        var module = new ModuleDecl("Test.Infer", [],
            [MakeOrderEventUnion(), noEmitFunc], null, Loc);
        var result = IntentInferrer.InferEmits(module);
        Assert.False(result.ContainsKey("NoEmit"));
    }
}
