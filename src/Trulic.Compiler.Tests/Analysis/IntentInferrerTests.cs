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

        var appModule = ParseModule("""
            module App.Core

            pure ProcessOrder(id: String): String {
              return LogAudit(id);
            }
            """);

        var result = IntentInferrer.InferEmits(appModule, [libModule]);

        Assert.True(result.ContainsKey("ProcessOrder"));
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
            null, [], [],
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
                [new FieldDecl("Id", TypeRef.Simple("String"), [], null, null, Loc)], Loc)],
            null, Loc);

    private static ModuleDecl MakeModuleWith(Block callerBody)
    {
        var emitter = MakeEmitter();
        var caller = new FunctionDecl(
            FunctionKind.Pure, "Caller", [], TypeRef.Simple("String"),
            null, [], [], callerBody, null, [], Loc);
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
    public void TransitiveViaEmitStatementArg_InfersEmitType()
    {
        // emit statement wrapping a call — FindCallTargets should traverse into it
        var body = MakeBlock(
            new EmitStatement(EmitterCall(), Loc),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
        var result = IntentInferrer.InferEmits(MakeModuleWith(body));
        Assert.Equal("OrderEvent", result["Caller"]);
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
    public void TransitiveViaCheckStatement_InfersEmitType()
    {
        var body = MakeBlock(
            new CheckStatement(
                EmitterCall(),
                new QualifiedIdentifierExpr(["Err", "Bad"], Loc),
                null, Loc),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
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
    public void TransitiveViaCheckRejectsExpr_InfersEmitType()
    {
        // Check statement where the rejects expression contains a call
        var body = MakeBlock(
            new CheckStatement(
                new LiteralExpr(LiteralKind.Boolean, "true", Loc),
                EmitterCall(),
                null, Loc),
            new ReturnStatement(new LiteralExpr(LiteralKind.String, "ok", Loc), Loc));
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
            null, [], [], body, null, [], Loc);
        var module = new ModuleDecl("Test.Infer", [],
            [MakeOrderEventUnion(), noEmitFunc], null, Loc);
        var result = IntentInferrer.InferEmits(module);
        Assert.False(result.ContainsKey("NoEmit"));
    }
}
