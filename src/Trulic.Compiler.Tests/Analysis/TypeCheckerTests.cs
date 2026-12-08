using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TypeCheckerTests
{
    private static SourceLocation Loc => new(0, 0);

    private static ModuleDecl MakeModule(params AstNode[] decls) =>
        new("Test.Module", Array.Empty<ImportDecl>(), decls, null, Loc);

    private static ShapeDecl MakeShape(string name, params FieldDecl[] fields) =>
        new(name, [], [], fields, [], null, [], [], [], null, Loc);

    private static ShapeDecl MakeShapeWithTraits(string name, IReadOnlyList<TypeRef> traits, params FieldDecl[] fields) =>
        new(name, [], traits, fields, [], null, [], [], [], null, Loc);

    private static FieldDecl MakeField(string name, string typeName) =>
        new(name, TypeRef.Simple(typeName), [], null, null, Loc);

    private static FunctionDecl MakeFunction(
        string name,
        TypeRef returnType,
        IReadOnlyList<ParamDecl>? parameters = null,
        TypeRef? rejects = null,
        IReadOnlyList<string>? capabilities = null,
        FunctionKind kind = FunctionKind.Pure) =>
        new(kind, name, parameters ?? [], returnType, rejects,
            capabilities ?? [], [], [], EmptyBlock(), null, [], Loc);

    private static Block EmptyBlock() =>
        new([], null, Loc);

    private static TraitDecl MakeTrait(string name, params FieldDecl[] fields) =>
        new(name, fields, null, Loc);

    private static ErrorDecl MakeError(string name, params UnionVariant[] variants) =>
        new(name, variants, null, Loc);

    private static UnionDecl MakeUnion(string name, params UnionVariant[] variants) =>
        new(name, [], variants, null, Loc);

    private static ParamDecl MakeParam(string name, string typeName) =>
        new(name, TypeRef.Simple(typeName), [], Loc);

    private IReadOnlyList<Diagnostic> CheckModule(params AstNode[] decls)
    {
        var module = MakeModule(decls);
        var symbols = new SymbolTable("Test.Module");
        symbols.Register(module);
        var checker = new TypeChecker(symbols);
        return checker.Check(module);
    }

    // =========================================================================
    // Type reference validation
    // =========================================================================

    [Fact]
    public void Shape_WithDefinedFieldType_NoErrors()
    {
        var diagnostics = CheckModule(
            MakeShape("Address", MakeField("City", "String")));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Shape_WithUndefinedFieldType_ProducesTRULIC2001()
    {
        var diagnostics = CheckModule(
            MakeShape("Order", MakeField("Data", "UnknownType")));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Function_WithUndefinedReturnType_ProducesTRULIC2001()
    {
        var diagnostics = CheckModule(
            MakeFunction("Compute", TypeRef.Simple("NonExistent")));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Function_WithUndefinedParamType_ProducesTRULIC2001()
    {
        var diagnostics = CheckModule(
            MakeFunction("Process", TypeRef.Simple("String"),
                parameters: [MakeParam("input", "MissingType")]));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Shape_ReferencingAnotherDeclaredShape_NoErrors()
    {
        var diagnostics = CheckModule(
            MakeShape("Address", MakeField("Street", "String")),
            MakeShape("Customer", MakeField("Home", "Address")));

        Assert.Empty(diagnostics);
    }

    // =========================================================================
    // Trait conformance
    // =========================================================================

    [Fact]
    public void Shape_ImplementsTrait_HasAllFields_NoErrors()
    {
        var trait = MakeTrait("Identifiable", MakeField("Id", "Uuid"));
        var shape = MakeShapeWithTraits("Order",
            [TypeRef.Simple("Identifiable")],
            MakeField("Id", "Uuid"),
            MakeField("Total", "Decimal"));

        var diagnostics = CheckModule(trait, shape);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    [Fact]
    public void Shape_ImplementsTrait_MissingField_ProducesTRULIC2005()
    {
        var trait = MakeTrait("Identifiable", MakeField("Id", "Uuid"));
        var shape = MakeShapeWithTraits("Order",
            [TypeRef.Simple("Identifiable")],
            MakeField("Total", "Decimal"));

        var diagnostics = CheckModule(trait, shape);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    [Fact]
    public void Shape_ImplementsTrait_FieldTypeMismatch_ProducesTRULIC2005()
    {
        var trait = MakeTrait("Identifiable", MakeField("Id", "Uuid"));
        var shape = MakeShapeWithTraits("Order",
            [TypeRef.Simple("Identifiable")],
            MakeField("Id", "String"));

        var diagnostics = CheckModule(trait, shape);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    // =========================================================================
    // Capability validation
    // =========================================================================

    [Fact]
    public void ContextualFunction_WithValidCapabilities_NoErrors()
    {
        var func = MakeFunction("DoWork", TypeRef.Simple("String"),
            capabilities: ["Moment", "CauseId"],
            kind: FunctionKind.Contextual);

        var diagnostics = CheckModule(func);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InvalidCapability);
    }

    [Fact]
    public void ContextualFunction_WithInvalidCapability_ProducesTRULIC2008()
    {
        var func = MakeFunction("DoWork", TypeRef.Simple("String"),
            capabilities: ["BadCap"],
            kind: FunctionKind.Contextual);

        var diagnostics = CheckModule(func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidCapability);
    }

    // =========================================================================
    // Function signature validation
    // =========================================================================

    [Fact]
    public void Function_RejectsNonErrorDecl_ProducesTRULIC2004()
    {
        var shape = MakeShape("NotAnError", MakeField("X", "String"));
        var func = MakeFunction("Process", TypeRef.Simple("String"),
            rejects: TypeRef.Simple("NotAnError"));

        var diagnostics = CheckModule(shape, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }

    [Fact]
    public void Function_RejectsErrorDecl_NoTypeMismatch()
    {
        var error = MakeError("ProcessError",
            new UnionVariant("Invalid", [MakeField("Reason", "String")], null, Loc));
        var func = MakeFunction("Process", TypeRef.Simple("String"),
            rejects: TypeRef.Simple("ProcessError"));

        var diagnostics = CheckModule(error, func);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }

    // =========================================================================
    // Shape example field validation
    // =========================================================================

    [Fact]
    public void ShapeExample_WithValidFieldNames_NoErrors()
    {
        var shape = new ShapeDecl(
            "Order", [], [], [MakeField("Id", "Uuid"), MakeField("Total", "Decimal")],
            [], null,
            [new ExampleBlock("sample", [
                new FieldAssignment(["Id"], new LiteralExpr(LiteralKind.String, "abc", Loc), Loc),
                new FieldAssignment(["Total"], new LiteralExpr(LiteralKind.Decimal, "10.0", Loc), Loc)
            ], Loc)],
            [], [], null, Loc);

        var diagnostics = CheckModule(shape);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    [Fact]
    public void ShapeExample_WithInvalidFieldName_ProducesError()
    {
        var shape = new ShapeDecl(
            "Order", [], [], [MakeField("Id", "Uuid")],
            [], null,
            [new ExampleBlock("sample", [
                new FieldAssignment(["NonExistent"], new LiteralExpr(LiteralKind.String, "x", Loc), Loc)
            ], Loc)],
            [], [], null, Loc);

        var diagnostics = CheckModule(shape);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    // =========================================================================
    // With-expression field validation
    // =========================================================================

    [Fact]
    public void WithExpression_OnShapeWithValidField_NoErrors()
    {
        var shape = MakeShape("Point", MakeField("X", "Integer"), MakeField("Y", "Integer"));
        var constructBase = new ConstructExpr(
            TypeRef.Simple("Point"),
            [new FieldAssignment(["X"], new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc)],
            Loc);
        var withExpr = new WithExpr(
            constructBase,
            [new FieldAssignment(["Y"], new LiteralExpr(LiteralKind.Integer, "2", Loc), Loc)],
            Loc);
        var body = new Block(
            [new ReturnStatement(withExpr, Loc)],
            null, Loc);
        var func = new FunctionDecl(
            FunctionKind.Pure, "UpdatePoint",
            [MakeParam("p", "Point")],
            TypeRef.Simple("Point"), null, [], [], [], body, null, [], Loc);

        var diagnostics = CheckModule(shape, func);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    [Fact]
    public void WithExpression_OnShapeWithInvalidField_ProducesTRULIC2010()
    {
        var diagnostics = AnalyzeParsed("""
            module Test.With
            shape Point {
              X: Integer
              Y: Integer
            }
            pure UpdatePoint(p: Point): Point {
              return Point { X: 1, Y: 2 } with { Z: 3 };
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    [Fact]
    public void Projection_ReferencingValidUnion_NoErrors()
    {
        var union = MakeUnion("OrderEvent",
            new UnionVariant("Created", [MakeField("Id", "Uuid")], null, Loc));
        var projection = new ProjectionDecl(
            "OrderView", TypeRef.Simple("OrderEvent"), null,
            EmptyBlock(),
            [new WhenHandler("Created", "e", EmptyBlock(), Loc)],
            [],
            Loc);

        var diagnostics = CheckModule(union, projection);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void HandlesGroup_ReferencingUndefinedType_ProducesTRULIC2001()
    {
        // Re-expressed from a projection over an undefined event union (#744, D5).
        var diagnostics = CheckParsed("""
            module Test.Handles

            shape OrderView {
              Count: Integer

              transitions {
                GhostEvent {
                  Created e: _ => unchanged
                }
              }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // Built-in error scoping — the built-in error ExternFault is valid in a
    // rejects clause; DivisionError is not a built-in (ADR-0009 / #355)
    // =========================================================================

    [Fact]
    public void BuiltInError_InRejectsClause_NoErrors()
    {
        var diagnostics = CheckModule(
            MakeFunction("Divide", TypeRef.Simple("Decimal"),
                rejects: TypeRef.Simple("ExternFault")));

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }

    /// <summary>
    /// ADR-0009 / #355: division by zero is a defect (it throws; the divisor is
    /// guarded, TRULIC2053) — never a domain rejection — so <c>DivisionError</c>
    /// is removed from the built-in surface. An undeclared <c>rejects
    /// DivisionError</c> now resolves like any other typo: an undefined type.
    /// </summary>
    [Fact]
    public void DivisionError_IsNoLongerBuiltIn_InRejectsClause_ProducesTRULIC2001()
    {
        var diagnostics = CheckModule(
            MakeFunction("Divide", TypeRef.Simple("Decimal"),
                rejects: TypeRef.Simple("DivisionError")));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // Domain unit types
    // =========================================================================

    [Fact]
    public void Shape_WithUndeclaredWeightField_IsUndefined()
    {
        var diagnostics = CheckModule(
            MakeShape("Package", MakeField("Mass", "Weight")));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Shape_WithUndeclaredLengthField_IsUndefined()
    {
        var diagnostics = CheckModule(
            MakeShape("Route", MakeField("Distance", "Length")));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Shape_WithUndeclaredVolumeField_IsUndefined()
    {
        var diagnostics = CheckModule(
            MakeShape("Tank", MakeField("Capacity", "Volume")));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // v0.3 — User-defined generics arity checking
    // =========================================================================

    [Fact]
    public void GenericShape_UsedWithCorrectArity_NoErrors()
    {
        // Items is List<T>: a bare `List` is itself an arity error since #463.
        var genericShape = new ShapeDecl(
            "Page", ["T"], [],
            [new FieldDecl("Items", new TypeRef("List", [TypeRef.Simple("T")], Loc), [], null, null, Loc)],
            [], null, [], [], [], null, Loc);

        var consumer = MakeShape("Catalog",
            new FieldDecl("Products", new TypeRef("Page", [TypeRef.Simple("String")], Loc), [], null, null, Loc));

        var diagnostics = CheckModule(genericShape, consumer);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
    }

    [Fact]
    public void GenericShape_UsedWithWrongArity_ProducesTRULIC2019()
    {
        var genericShape = new ShapeDecl(
            "Page", ["T"], [],
            [MakeField("Items", "List")],
            [], null, [], [], [], null, Loc);

        // Page expects 1 type arg, but we provide 2
        var consumer = MakeShape("Catalog",
            new FieldDecl("Products",
                new TypeRef("Page", [TypeRef.Simple("String"), TypeRef.Simple("Integer")], Loc),
                [], null, null, Loc));

        var diagnostics = CheckModule(genericShape, consumer);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
    }

    [Fact]
    public void GenericUnion_UsedWithCorrectArity_NoErrors()
    {
        var genericUnion = new UnionDecl(
            "AsyncState", ["T"],
            [new UnionVariant("Idle", [], null, Loc), new UnionVariant("Loading", [], null, Loc)],
            null, Loc);

        var consumer = MakeShape("View",
            new FieldDecl("State", new TypeRef("AsyncState", [TypeRef.Simple("String")], Loc), [], null, null, Loc));

        var diagnostics = CheckModule(genericUnion, consumer);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
    }

    // =========================================================================
    // v0.5 — Rejection call-graph analysis
    // =========================================================================

    [Fact]
    public void Function_CallsRejecter_WithoutRejectsContract_ProducesTRULIC2027()
    {
        var error = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "ValidateOrder",
            [MakeParam("order", "String")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        // Parent calls child but does NOT declare rejects
        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrder",
            [MakeParam("order", "String")],
            TypeRef.Simple("String"),
            null, // Missing rejects!
            [], [], [],
            new Block([
                new LetStatement("validated", null,
                    new CallExpr(
                        new IdentifierExpr("ValidateOrder", Loc),
                        [new IdentifierExpr("order", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(error, child, parent);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            && d.Message.Contains("ValidateOrder")
            && d.Message.Contains("OrderError"));
    }

    [Fact]
    public void Function_CallsBareExtern_WithoutRejects_ProducesTRULIC2027_ForExternFault()
    {
        var child = new FunctionDecl(
            FunctionKind.Extern, "Sha256",
            [MakeParam("data", "Bytes")],
            TypeRef.Simple("Bytes"),
            null,
            [], [], [], null, null, [], Loc);

        var parent = new FunctionDecl(
            FunctionKind.Pure, "Digest",
            [MakeParam("data", "Bytes")],
            TypeRef.Simple("Bytes"),
            null,
            [], [], [],
            new Block([
                new LetStatement("hashed", null,
                    new CallExpr(
                        new IdentifierExpr("Sha256", Loc),
                        [new IdentifierExpr("data", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(child, parent);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            && d.Message.Contains("Sha256")
            && d.Message.Contains("ExternFault"));
    }

    [Fact]
    public void Function_CallsUnresolvedFunction_DoesNotCrashRejectionAnalysis()
    {
        // Regression: the rejection call graph must skip unresolved callees
        // (e.g. typos) instead of dereferencing a null FunctionDecl.
        var parent = new FunctionDecl(
            FunctionKind.Pure, "Process",
            [MakeParam("data", "String")],
            TypeRef.Simple("String"),
            null,
            [], [], [],
            new Block([
                new LetStatement("result", null,
                    new CallExpr(
                        new IdentifierExpr("Missing", Loc),
                        [new IdentifierExpr("data", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(parent);
        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            || d.Code == DiagnosticCodes.IncompatibleRejection);
    }

    [Fact]
    public void Function_CallsRejecter_WithSameRejectsType_NoErrors()
    {
        var error = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "ValidateOrder",
            [MakeParam("order", "String")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrder",
            [MakeParam("order", "String")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"), // Same type — auto-propagation
            [], [], [],
            new Block([
                new LetStatement("validated", null,
                    new CallExpr(
                        new IdentifierExpr("ValidateOrder", Loc),
                        [new IdentifierExpr("order", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(error, child, parent);
        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            || d.Code == DiagnosticCodes.IncompatibleRejection);
    }

    [Fact]
    public void Function_CallsRejecter_WithDifferentRejectsType_ProducesTRULIC2028()
    {
        var errorA = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));
        var errorB = MakeError("PaymentError",
            new UnionVariant("Declined", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "ChargePayment",
            [MakeParam("amount", "Integer")],
            TypeRef.Simple("String"),
            TypeRef.Simple("PaymentError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrder",
            [MakeParam("amount", "Integer")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"), // Different type!
            [], [], [],
            new Block([
                new LetStatement("result", null,
                    new CallExpr(
                        new IdentifierExpr("ChargePayment", Loc),
                        [new IdentifierExpr("amount", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(errorA, errorB, child, parent);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.IncompatibleRejection
            && d.Message.Contains("ChargePayment")
            && d.Message.Contains("PaymentError"));
    }

    /// <summary>The handling form the rewriter records on a match over a
    /// rejecting call (language reference §4.2). A hand-built tree skips the
    /// rewriter, so a test that means the handling form says so; the checker
    /// reads only that it is set.</summary>
    private static readonly RejectionHandling HandlingForm =
        new(TypeRef.Simple("String"), TypeRef.Simple("Error"), null, []);

    [Fact]
    public void Function_CallsRejecter_InMatchSubject_NoErrors()
    {
        var errorA = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));
        var errorB = MakeError("PaymentError",
            new UnionVariant("Declined", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "ChargePayment",
            [MakeParam("amount", "Integer")],
            TypeRef.Simple("String"),
            TypeRef.Simple("PaymentError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        // Parent uses match to explicitly handle the rejection — no error
        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrder",
            [MakeParam("amount", "Integer")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"),
            [], [], [],
            new Block([
                new LetStatement("result", null,
                    new MatchExpr(
                        new CallExpr(
                            new IdentifierExpr("ChargePayment", Loc),
                            [new IdentifierExpr("amount", Loc)],
                            Loc),
                        [
                            new MatchArm(
                                new IdentifierExpr("_", Loc),
                                null,
                                new LiteralExpr(LiteralKind.String, "ok", Loc),
                                Loc)
                        ],
                        Loc) { Handling = HandlingForm },
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(errorA, errorB, child, parent);
        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            || d.Code == DiagnosticCodes.IncompatibleRejection);
    }

    [Fact]
    public void Function_CallInsideLambdaBody_IsStillAnalyzedForRejection()
    {
        // The parent calls ValidateOrder (a rejecter) inside a lambda body
        // passed to `.map(...)`. The call-graph walker must traverse through
        // LambdaExpr.Body or the UnhandledRejection diagnostic will be missed.
        var error = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "ValidateOrder",
            [MakeParam("order", "String")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        // ProcessOrders(orders) { return orders.map(o => ValidateOrder(o)); }
        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrders",
            [MakeParam("orders", "String")],
            TypeRef.Simple("String"),
            null, // Missing rejects — should still be detected through the lambda
            [], [], [],
            new Block([
                new ReturnStatement(
                    new CallExpr(
                        new MemberAccessExpr(
                            new IdentifierExpr("orders", Loc),
                            "map",
                            Loc),
                        [new LambdaExpr("o",
                            new CallExpr(
                                new IdentifierExpr("ValidateOrder", Loc),
                                [new IdentifierExpr("o", Loc)],
                                Loc),
                            Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(error, child, parent);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            && d.Message.Contains("ValidateOrder"));
    }

    [Fact]
    public void Function_CallsNonRejecter_NoErrors()
    {
        var child = new FunctionDecl(
            FunctionKind.Pure, "FormatName",
            [MakeParam("name", "String")],
            TypeRef.Simple("String"),
            null, // No rejects
            [], [], [], EmptyBlock(), null, [], Loc);

        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrder",
            [MakeParam("name", "String")],
            TypeRef.Simple("String"),
            null,
            [], [], [],
            new Block([
                new LetStatement("formatted", null,
                    new CallExpr(
                        new IdentifierExpr("FormatName", Loc),
                        [new IdentifierExpr("name", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(child, parent);
        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            || d.Code == DiagnosticCodes.IncompatibleRejection);
    }

    [Fact]
    public void Function_LambdaBodyMatchHandlesRejecter_NoUnhandledDiagnostic()
    {
        // When a rejecter is the subject of a `match` inside a lambda body,
        // FindMatchSubjectCallTargets must recognize it as "handled" so no
        // spurious UnhandledRejection fires.
        var error = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "ValidateOrder",
            [MakeParam("order", "String")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        // ProcessOrders(orders) { return orders.map(o => match ValidateOrder(o) { _ => "" }); }
        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrders",
            [MakeParam("orders", "String")],
            TypeRef.Simple("String"),
            null,
            [], [], [],
            new Block([
                new ReturnStatement(
                    new CallExpr(
                        new MemberAccessExpr(
                            new IdentifierExpr("orders", Loc),
                            "map",
                            Loc),
                        [new LambdaExpr("o",
                            new MatchExpr(
                                new CallExpr(
                                    new IdentifierExpr("ValidateOrder", Loc),
                                    [new IdentifierExpr("o", Loc)],
                                    Loc),
                                [new MatchArm(
                                    new IdentifierExpr("_", Loc),
                                    null,
                                    new LiteralExpr(LiteralKind.String, "", Loc),
                                    Loc)],
                                Loc) { Handling = HandlingForm },
                            Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(error, child, parent);
        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection);
    }

    [Fact]
    public void Function_TwoCallsSameRejecter_OneMatchHandled_OtherStillFlagged()
    {
        // #468(a): match-handling must be tracked per call *site*, not by
        // callee name. One handled `match ValidateOrder(a)` must not suppress a
        // separate, genuinely unhandled `ValidateOrder(b)` in the same function.
        var error = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "ValidateOrder",
            [MakeParam("order", "String")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        // Parent has no rejects clause. First call is a match subject (handled);
        // second is a bare let-binding (unhandled).
        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrder",
            [MakeParam("a", "String"), MakeParam("b", "String")],
            TypeRef.Simple("String"),
            null,
            [], [], [],
            new Block([
                new LetStatement("handled", null,
                    new MatchExpr(
                        new CallExpr(
                            new IdentifierExpr("ValidateOrder", Loc),
                            [new IdentifierExpr("a", Loc)],
                            Loc),
                        [new MatchArm(
                            new IdentifierExpr("_", Loc),
                            null,
                            new LiteralExpr(LiteralKind.String, "ok", Loc),
                            Loc)],
                        Loc) { Handling = HandlingForm },
                    Loc),
                new LetStatement("unhandled", null,
                    new CallExpr(
                        new IdentifierExpr("ValidateOrder", Loc),
                        [new IdentifierExpr("b", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(error, child, parent);

        // Exactly one unhandled-rejection diagnostic — for the second call.
        var unhandled = Assert.Single(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection);
        Assert.Contains("ValidateOrder", unhandled.Message);
        Assert.Contains("OrderError", unhandled.Message);
    }

    [Fact]
    public void Function_MatchSubjectRejecter_SecondUnhandledDifferentType_ProducesTRULIC2028()
    {
        // Same per-site principle for the incompatible-type diagnostic: a
        // handled `match Charge(a)` must not mask an unhandled `Charge(b)`
        // whose rejection type differs from the caller's declared rejects.
        var errorA = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));
        var errorB = MakeError("PaymentError",
            new UnionVariant("Declined", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "Charge",
            [MakeParam("amount", "Integer")],
            TypeRef.Simple("String"),
            TypeRef.Simple("PaymentError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        var parent = new FunctionDecl(
            FunctionKind.Pure, "ProcessOrder",
            [MakeParam("a", "Integer"), MakeParam("b", "Integer")],
            TypeRef.Simple("String"),
            TypeRef.Simple("OrderError"),
            [], [], [],
            new Block([
                new LetStatement("handled", null,
                    new MatchExpr(
                        new CallExpr(
                            new IdentifierExpr("Charge", Loc),
                            [new IdentifierExpr("a", Loc)],
                            Loc),
                        [new MatchArm(
                            new IdentifierExpr("_", Loc),
                            null,
                            new LiteralExpr(LiteralKind.String, "ok", Loc),
                            Loc)],
                        Loc) { Handling = HandlingForm },
                    Loc),
                new LetStatement("unhandled", null,
                    new CallExpr(
                        new IdentifierExpr("Charge", Loc),
                        [new IdentifierExpr("b", Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(errorA, errorB, child, parent);

        var incompatible = Assert.Single(diagnostics, d =>
            d.Code == DiagnosticCodes.IncompatibleRejection);
        Assert.Contains("Charge", incompatible.Message);
        Assert.Contains("PaymentError", incompatible.Message);
    }

    [Fact]
    public void Function_CallReachedThroughIfExpr_IsAnalyzedForRejection()
    {
        // #468: the call-graph walk must reach every expression form,
        // including a rejecter reached only through an if-expression branch
        // `if (x > 0) Risky(x) else 0`.
        var error = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "Risky",
            [MakeParam("x", "Integer")],
            TypeRef.Simple("Integer"),
            TypeRef.Simple("OrderError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        var parent = new FunctionDecl(
            FunctionKind.Pure, "Caller",
            [MakeParam("x", "Integer")],
            TypeRef.Simple("Integer"),
            null,
            [], [], [],
            new Block([
                new LetStatement("y", null,
                    new IfExpr(
                        new BinaryExpr(new IdentifierExpr("x", Loc), ">",
                            new LiteralExpr(LiteralKind.Integer, "0", Loc), Loc),
                        new CallExpr(new IdentifierExpr("Risky", Loc),
                            [new IdentifierExpr("x", Loc)], Loc),
                        new LiteralExpr(LiteralKind.Integer, "0", Loc),
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(error, child, parent);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection && d.Message.Contains("Risky"));
    }

    [Fact]
    public void Function_CallReachedThroughListLiteral_IsAnalyzedForRejection()
    {
        // A second expression form (a list element) confirms the walk is
        // complete rather than special-cased to if-expressions.
        var error = MakeError("OrderError",
            new UnionVariant("TooMany", [MakeField("Msg", "String")], null, Loc));

        var child = new FunctionDecl(
            FunctionKind.Pure, "Risky",
            [MakeParam("x", "Integer")],
            TypeRef.Simple("Integer"),
            TypeRef.Simple("OrderError"),
            [], [], [], EmptyBlock(), null, [], Loc);

        var parent = new FunctionDecl(
            FunctionKind.Pure, "Caller",
            [MakeParam("x", "Integer")],
            TypeRef.Simple("Integer"),
            null,
            [], [], [],
            new Block([
                new LetStatement("items", null,
                    new ListExpr(
                        [new CallExpr(new IdentifierExpr("Risky", Loc),
                            [new IdentifierExpr("x", Loc)], Loc)],
                        Loc),
                    Loc)
            ], null, Loc),
            null, [], Loc);

        var diagnostics = CheckModule(error, child, parent);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection && d.Message.Contains("Risky"));
    }

    [Fact]
    public void Function_LambdaBodyWithExpression_ValidatesFieldNames()
    {
        // A with-expression inside a lambda body is reached by the field-name
        // rule's walk, so an invalid field name is InvalidFieldAccess.
        var diagnostics = AnalyzeParsed("""
            module Test.With
            shape Order { Total: Decimal }
            pure Fn(orders: List<Order>): List<Order> {
              return orders.map(o => Order { Total: 0.0 } with { BogusField: 1 });
            }
            """);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.InvalidFieldAccess
            && d.Message.Contains("BogusField"));
    }

    // =========================================================================
    // Duplicate field names (TRULIC2036)
    // =========================================================================

    [Fact]
    public void Shape_WithDuplicateFieldName_ProducesTRULIC2036()
    {
        var diagnostics = CheckModule(
            MakeShape("Order",
                MakeField("Total", "Decimal"),
                MakeField("Total", "Integer")));

        var dup = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.DuplicateFieldName);
        Assert.Contains("Shape", dup.Message);
        Assert.Contains("'Order'", dup.Message);
        Assert.Contains("'Total'", dup.Message);
    }

    [Fact]
    public void Entity_WithDuplicateFieldName_ProducesTRULIC2036()
    {
        var entity = new EntityDecl(
            "Product", [], [],
            [MakeField("Id", "Uuid"), MakeField("Id", "String")],
            [], null, [], [], [], null, null, Loc);

        var diagnostics = CheckModule(entity);

        var dup = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.DuplicateFieldName);
        Assert.Contains("Entity", dup.Message);
        Assert.Contains("'Product'", dup.Message);
        Assert.Contains("'Id'", dup.Message);
    }

    [Fact]
    public void Shape_WithDuplicateFieldName_DoesNotCrashTraitConformance()
    {
        // Duplicate field names must surface as diagnostics rather than a
        // ToDictionary throw that terminates semantic analysis.
        var trait = MakeTrait("Identifiable", MakeField("Id", "Uuid"));
        var shape = MakeShapeWithTraits("Order",
            [TypeRef.Simple("Identifiable")],
            MakeField("Id", "Uuid"),
            MakeField("Id", "String"));

        var diagnostics = CheckModule(trait, shape);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.DuplicateFieldName);
    }

    // =========================================================================
    // #463 — built-in generic arity & type args on non-generic types
    // =========================================================================

    /// <summary>The whole analysis, for a rule the type checker hands to a
    /// later phase (a `with` field name is FieldNameAnalyzer's, #1353).</summary>
    private static IReadOnlyList<Diagnostic> AnalyzeParsed(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static IReadOnlyList<Diagnostic> CheckParsed(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return new TypeChecker(symbols).Check(module);
    }

    [Theory]
    [InlineData("List", 1)]
    [InlineData("Option", 1)]
    [InlineData("Map", 2)]
    [InlineData("Result", 2)]
    public void BareBuiltInGeneric_ProducesTRULIC2019(string name, int expectedArity)
    {
        var diagnostics = CheckParsed($$"""
            module Test.Arity
            shape Holder {
              Value: {{name}}
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains($"'{name}'", error.Message);
        Assert.Contains($"expects {expectedArity}", error.Message);
        Assert.Contains("got 0", error.Message);
        Assert.Equal(3, error.Location.Line);
    }

    [Fact]
    public void MapWithOneArg_ProducesTRULIC2019()
    {
        var diagnostics = CheckParsed("""
            module Test.Arity
            shape Holder {
              Value: Map<String>
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
        Assert.Contains("'Map'", error.Message);
        Assert.Contains("expects 2", error.Message);
        Assert.Contains("got 1", error.Message);
    }

    [Fact]
    public void TypeArgsOnNonGenericShape_ProducesTRULIC2019()
    {
        var diagnostics = CheckParsed("""
            module Test.Arity
            shape Point {
              X: Integer
            }
            shape Holder {
              Value: Point<Integer>
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
        Assert.Contains("'Point'", error.Message);
        Assert.Contains("got 1", error.Message);
        Assert.Equal(6, error.Location.Line);
    }

    [Fact]
    public void TypeArgsOnBuiltInScalar_ProducesTRULIC2019()
    {
        var diagnostics = CheckParsed("""
            module Test.Arity
            shape Holder {
              Value: Integer<String>
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
        Assert.Contains("'Integer'", error.Message);
    }

    [Fact]
    public void BuiltInGenerics_CorrectArity_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Arity
            error ParseError { Bad }
            shape Holder {
              Items: List<Integer>
              Index: Map<String, Integer>
              Maybe: Option<Instant>
              Nested: List<Map<String, List<Integer>>>
            }
            pure Parse(raw: String): Result<Integer, ParseError> {
              return Result.Ok(1);
            }
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
    }

    [Fact]
    public void MultipleArityErrors_AllReported()
    {
        var diagnostics = CheckParsed("""
            module Test.Arity
            shape Holder {
              A: List
              B: Map<String>
            }
            """);
        var errors = diagnostics.Where(d => d.Code == DiagnosticCodes.GenericArityMismatch).ToList();
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Message.Contains("'List'") && e.Location.Line == 3);
        Assert.Contains(errors, e => e.Message.Contains("'Map'") && e.Location.Line == 4);
    }

    // =========================================================================
    // #463 — trait conformance compares full parameterized types
    // =========================================================================

    [Fact]
    public void TraitField_GenericTypeArgMismatch_ProducesTRULIC2005()
    {
        var diagnostics = CheckParsed("""
            module Test.Traits
            trait Priced {
              Amounts: List<Decimal>
            }
            shape Order : Priced {
              Amounts: List<Money>
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
        Assert.Contains("'Amounts'", error.Message);
        Assert.Contains("List<Money>", error.Message);
        Assert.Contains("List<Decimal>", error.Message);
    }

    [Fact]
    public void TraitField_GenericTypeArgsMatch_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Traits
            trait Priced {
              Amounts: List<Decimal>
            }
            shape Order : Priced {
              Amounts: List<Decimal>
            }
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    [Fact]
    public void TraitField_AliasMapped_TypeMismatch_ProducesTRULIC2005()
    {
        // The implement block maps the trait field to an existing shape field of
        // the wrong type.
        var diagnostics = CheckParsed("""
            module Test.Traits
            trait Billable {
              Total: Money
            }
            shape Order : Billable {
              GrandTotal: Integer
              implement Billable {
                Total = GrandTotal
              }
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
        Assert.Contains("'Total'", error.Message);
        Assert.Contains("GrandTotal", error.Message);
        Assert.Contains("Integer", error.Message);
        Assert.Contains("Money", error.Message);
        Assert.Equal(8, error.Location.Line);
    }

    [Fact]
    public void TraitField_AliasMapped_NestedPath_TypeMatch_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Traits
            trait Billable {
              Total: Money
            }
            shape Pricing {
              GrandTotal: Money
            }
            shape Order : Billable {
              Prices: Pricing
              implement Billable {
                Total = Prices.GrandTotal
              }
            }
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    [Fact]
    public void TraitField_AliasMapped_NestedPath_TypeMismatch_ProducesTRULIC2005()
    {
        var diagnostics = CheckParsed("""
            module Test.Traits
            trait Billable {
              Total: Money
            }
            shape Pricing {
              GrandTotal: Integer
            }
            shape Order : Billable {
              Prices: Pricing
              implement Billable {
                Total = Prices.GrandTotal
              }
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
        Assert.Contains("Prices.GrandTotal", error.Message);
        Assert.Contains("Money", error.Message);
    }

    // =========================================================================
    // #391 — "did you mean?" suggestions on TRULIC2001
    // =========================================================================

    [Fact]
    public void UndefinedType_CloseToDeclaredType_SuggestsIt()
    {
        var diagnostics = CheckParsed("""
            module Test.Suggest
            shape Order { Total: Decimal }
            pure Use(o: Ordr): Decimal {
              return 0.0;
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
        Assert.Contains("'Ordr'", error.Message);
        Assert.Contains("did you mean 'Order'?", error.Message);
        Assert.Equal(3, error.Location.Line);
    }

    [Fact]
    public void UndefinedType_CloseToBuiltIn_SuggestsIt()
    {
        var diagnostics = CheckParsed("""
            module Test.Suggest
            shape Holder { Amount: Decimel }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
        Assert.Contains("'Decimel'", error.Message);
        Assert.Contains("did you mean 'Decimal'?", error.Message);
    }

    [Fact]
    public void UndefinedType_NoCloseName_NoSuggestion()
    {
        var diagnostics = CheckParsed("""
            module Test.Suggest
            shape Holder { Value: Zzzzqqqq }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
        Assert.Contains("'Zzzzqqqq'", error.Message);
        Assert.DoesNotContain("did you mean", error.Message);
    }

    // =========================================================================
    // #463 — with-expression field validation in nested positions. The rule
    // is FieldNameAnalyzer's since #1353, so these read the whole analysis.
    // =========================================================================

    [Fact]
    public void WithExpr_NestedInBinaryExpr_InvalidField_ProducesTRULIC2010()
    {
        var diagnostics = AnalyzeParsed("""
            module Test.With
            shape Point { X: Integer }
            pure Bump(p: Point): Boolean {
              return (Point { X: 1 } with { BadField: 2 }) == p;
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
        Assert.Contains("'BadField'", error.Message);
        Assert.Contains("'Point'", error.Message);
        Assert.Equal(4, error.Location.Line);
    }

    [Fact]
    public void WithExpr_NestedInListLiteral_InvalidField_ProducesTRULIC2010()
    {
        var diagnostics = AnalyzeParsed("""
            module Test.With
            shape Point { X: Integer }
            pure Bumps(p: Point): List<Point> {
              return [Point { X: 1 } with { BadField: 2 }];
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
        Assert.Contains("'BadField'", error.Message);
    }

    [Fact]
    public void WithExpr_NestedInConstructValue_InvalidField_ProducesTRULIC2010()
    {
        var diagnostics = AnalyzeParsed("""
            module Test.With
            shape Point { X: Integer }
            shape Wrapper { Inner: Point }
            pure Wrap(p: Point): Wrapper {
              return Wrapper { Inner: Point { X: 1 } with { BadField: 2 } };
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
        Assert.Contains("'BadField'", error.Message);
    }

    [Fact]
    public void WithExpr_NestedInMatchArmBlockBody_InvalidField_ProducesTRULIC2010()
    {
        var diagnostics = AnalyzeParsed("""
            module Test.With
            union Kind { Simple, Fancy }
            shape Point { X: Integer }
            pure Pick(k: Kind, p: Point): Point {
              return match k {
                Simple => { return Point { X: 1 } with { BadField: 2 }; }
                Fancy  => p
              };
            }
            """);
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
        Assert.Contains("'BadField'", error.Message);
    }

    [Fact]
    public void WithExpr_MultipleInvalidFields_AllReported()
    {
        var diagnostics = AnalyzeParsed("""
            module Test.With
            shape Point { X: Integer }
            pure Bump(p: Point): Boolean {
              return (Point { X: 1 } with { Bad1: 2 }) == (Point { X: 2 } with { Bad2: 3 });
            }
            """);
        var errors = diagnostics.Where(d => d.Code == DiagnosticCodes.InvalidFieldAccess).ToList();
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Message.Contains("'Bad1'"));
        Assert.Contains(errors, e => e.Message.Contains("'Bad2'"));
    }

    // -----------------------------------------------------------------
    // #1037: every type position resolves through CheckTypeRef
    // -----------------------------------------------------------------

    [Theory]
    [InlineData("trait Holder {\n  V: Subject\n}", 4, 6)]
    [InlineData("pure Use(): Integer {\n  let v: Subject = 1;\n  return 1;\n}", 4, 10)]
    [InlineData("pure Use(): Integer {\n  let v = Subject { Amount: 1 };\n  return 1;\n}", 4, 11)]
    [InlineData("pure Use(n: Integer): Integer\n  verify \"p\" forall (s: Subject) {\n    (1) == 1\n  }\n{\n  return n;\n}", 4, 25)]
    [InlineData("union S {\n  A\n}\n\nshape Door {\n  Status: S\n\n  transitions on Status {\n    Go(s: Subject) {\n      A => A\n    }\n  }\n}", 11, 11)]
    public void AnUndeclaredNameInAnyTypePosition_IsUndefinedType(string body, int line, int column)
    {
        var diagnostics = CheckParsed("module Test.Positions\n\n" + body);

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
        Assert.Equal("Type 'Subject' is not defined", error.Message);
        Assert.Equal((line, column), (error.Location.Line, error.Location.Column));
    }

    [Theory]
    [InlineData("shape Holder {\n  V: Subject\n}")]
    [InlineData("shape Holder {\n  V: List<Subject>\n}")]
    [InlineData("type Holder: Subject")]
    [InlineData("pure Use(v: Subject): Integer {\n  return 1;\n}")]
    [InlineData("pure Use(): Integer {\n  let v = Subject { Amount: 1 };\n  return 1;\n}")]
    public void ATagInATypePosition_IsRefused(string body)
    {
        var diagnostics = CheckParsed("module Test.Positions\n\ntag Subject\n\n" + body);

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TagInTypePosition);
        Assert.Equal(
            "'Subject' is a tag, not a type; a tag marks a field or a parameter (write '@Subject' before it), "
                + "and no value has a tag as its type",
            error.Message);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void ATagApplication_IsNotATypePosition()
    {
        var diagnostics = CheckParsed("""
            module Test.Positions

            tag Subject

            shape Holder {
              @Subject V: Integer
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TagInTypePosition);
    }

    [Theory]
    [InlineData("shape Base {\n  Amount: Integer\n}", "Shape")]
    [InlineData("union Base {\n  A\n}", "Shape")]
    public void ImplementingANonTrait_IsRefused(string declaration, string kind)
    {
        var diagnostics = CheckParsed(
            "module Test.Impl\n\n" + declaration + "\n\nshape Holder : Base {\n  Amount: Integer\n}");

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ImplementsNonTrait);
        Assert.Equal($"{kind} 'Holder' implements 'Base', which is not a trait; only a 'trait' can follow ':'", error.Message);
    }

    [Fact]
    public void ImplementingATrait_IsNotRefused()
    {
        var diagnostics = CheckParsed("""
            module Test.Impl

            trait Base {
              Amount: Integer
            }

            shape Holder : Base {
              Amount: Integer
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ImplementsNonTrait);
    }

    [Fact]
    public void AConstructionOfAVariant_IsNotUndefinedType()
    {
        var diagnostics = CheckParsed("""
            module Test.Construct

            union Status {
              Draft(Note: String)
            }

            pure Use(): Status {
              return Status.Draft { Note: "x" };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Theory]
    [InlineData("union Subject {\n  A\n}")]
    [InlineData("enum Subject {\n  A\n}")]
    [InlineData("error Subject {\n  A\n}")]
    [InlineData("trait Subject {\n  Amount: Integer\n}")]
    [InlineData("type Subject: Integer")]
    public void AConstructionOfANonRecord_IsRefused(string declaration)
    {
        var diagnostics = CheckParsed("module Test.Construct\n\n" + declaration + """


            pure Use(): Integer {
              let v = Subject { Amount: 1 };
              return 1;
            }
            """);

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ConstructionOfNonRecord);
        Assert.Equal(
            "'Subject' is not a shape or an entity, so '{ … }' cannot build it; "
                + "a construction builds a shape, an entity or a variant with named fields",
            error.Message);
    }

    [Theory]
    [InlineData("Integer { Amount: 1 }", "Integer")]
    [InlineData("Integer { }", "Integer")]
    [InlineData("String { }", "String")]
    [InlineData("Uuid { }", "Uuid")]
    [InlineData("Option<Integer> { }", "Option")]
    [InlineData("List<Integer> { Count: 1 }", "List")]
    [InlineData("Map { Count: 1 }", "Map")]
    public void AConstructionOfABuiltIn_IsRefused(string construction, string name)
    {
        var diagnostics = CheckParsed($$"""
            module Test.Construct

            pure Use(): Integer {
              let v = {{construction}};
              return 1;
            }
            """);

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ConstructionOfNonRecord);
        Assert.StartsWith($"'{name}' is not a shape or an entity", error.Message);
    }

    [Theory]
    [InlineData("List<Integer> { }")]
    [InlineData("Map<String, Integer> { }")]
    [InlineData("Map<String, Integer> { \"a\": 1 }")]
    // The type arguments the typing pass infers (#1241, D11).
    [InlineData("Map { }")]
    [InlineData("Map { \"a\": 1 }")]
    public void ACollectionLiteral_IsNotRefused(string construction)
    {
        var diagnostics = CheckParsed($$"""
            module Test.Construct

            pure Use(): Integer {
              let v = {{construction}};
              return 1;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ConstructionOfNonRecord);
    }

    [Fact]
    public void AConstructionThatLeavesAFieldOut_IsRefused()
    {
        var diagnostics = CheckParsed("""
            module Test.Construct

            entity Pair {
              Id: Integer
              A: Integer
              B: Integer
            }

            pure Use(): Integer {
              let v = Pair { A: 1 };
              return 1;
            }
            """);

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ConstructionMissingField);
        Assert.Equal(
            "Construction of 'Pair' does not assign fields 'Id', 'B'; a construction builds the full record, "
                + "so every field must be assigned",
            error.Message);
    }

    [Fact]
    public void APatternThatNamesSomeFields_IsNotAConstruction()
    {
        var diagnostics = CheckParsed("""
            module Test.Construct

            shape Point {
              X: Integer
              Y: Integer
            }

            union Wrap {
              Pt(P: Point)
            }

            pure Use(p: Point, w: Wrap): Integer {
              let a = match p {
                Point { X: 0 } => 1
                _ => 0
              };
              return match w {
                Pt(Point { X: x }) => x
                _ => a
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ConstructionMissingField);
    }

    [Theory]
    [InlineData("tag Audit", "Audit")]
    [InlineData("enum Audit {\n  A\n}", "Audit")]
    [InlineData("", "Duration")]
    public void ABareVariantThatSharesAName_BuildsTheVariant(string other, string variant)
    {
        var diagnostics = CheckParsed($$"""
            module Test.Construct

            {{other}}

            union Change {
              {{variant}}(Days: Integer)
              Other
            }

            pure Use(): Change {
              return {{variant}} { Days: 3 };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code is DiagnosticCodes.ConstructionOfNonRecord
            or DiagnosticCodes.TagInTypePosition or DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void AnAliasOverATrait_IsRefused()
    {
        var diagnostics = CheckParsed("""
            module Test.Alias

            trait Totalled {
              Total: Integer
            }

            type Billed: Totalled
            """);

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.AliasOverTrait);
        Assert.Equal(
            "Alias 'Billed' names trait 'Totalled'; an alias wraps a value of its base, "
                + "and a trait has no values of its own. Use the trait directly",
            error.Message);
        Assert.Equal((7, 14), (error.Location.Line, error.Location.Column));
    }

    [Theory]
    [InlineData("pure Use(n: Integer): Integer rejects Integer {\n  return n;\n}")]
    [InlineData("shape P {\n  Amount: Integer\n\n  transitions {\n    init { Amount: 0 }\n\n    Ev {\n      Tick: _ => unchanged\n        check true rejects Integer.A\n    }\n  }\n}\n\nunion Ev {\n  Tick(Amount: Integer)\n}")]
    public void RejectingABuiltInThatIsNotAnError_IsRefused(string body)
    {
        var diagnostics = CheckParsed("module Test.Rejects\n\n" + body);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch && d.Message.Contains("'Integer'"));
    }

    [Fact]
    public void FunctionParameter_DuplicateOrMatchingCapability_ProducesTRULIC2003()
    {
        var capCollision = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe

            contextual Echo(moment: String): String
              using [Moment]
              verify "ok" { ("ok", Moment: "2026-01-20T00:00:00Z") == "ok" }
            {
              return moment;
            }
            """)]);
        var capError = Assert.Single(capCollision.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Equal(3, capError.Location.Line);
        Assert.Contains("moment", capError.Message);
        Assert.Contains("Moment", capError.Message);

        var repeated = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe

            pure Echo(reason: String, reason: String): String
              verify "ok" { ("ok", "ok") == "ok" }
            {
              return reason;
            }
            """)]);
        var dupError = Assert.Single(repeated.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Equal(3, dupError.Location.Line);
        Assert.Contains("reason", dupError.Message);
    }

    [Fact]
    public void DecoratingTransitionBlockCapability_CollidingWithUnionParameter_ProducesTRULIC2003()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe

            union St {
              Off
              On(Reason: String)
              transitions {
                Move(moment: String): Off => On(moment)
              }
            }

            shape Box {
              State: St
              Tag: String
              transitions on State {
                using [Moment]
                Move with { Tag: "x" }
              }
            }
            """)]);
        var error = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("Move", error.Message);
        Assert.Contains("Moment", error.Message);
        Assert.Contains("moment", error.Message);

        // Silence: distinct parameter names emit no TRULIC2003.
        var clean = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe

            contextual Echo(text: String): String
              using [Moment]
              verify "ok" { ("ok", Moment: "2026-01-20T00:00:00Z") == "ok" }
            {
              return text;
            }

            private pure CaseDistinct(X: Integer, x: Integer): Integer {
              return X + x;
            }
            """)]);
        Assert.DoesNotContain(clean.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);

        // Public function with a module type alias emits a facade that camel-cases parameters.
        var facadeCollision = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe

            type Amount: Integer check value >= 0 rejects Neg("neg")

            pure Add(Amount: Amount, amount: Integer): Integer
              verify "ok" { (Amount(1), 2) == 3 }
            {
              return Amount.Value + amount;
            }
            """)]);
        Assert.Single(facadeCollision.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }
}
