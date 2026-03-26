using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Analysis;

public class TypeCheckerTests
{
    private static SourceLocation Loc => new(0, 0);

    private static ModuleDecl MakeModule(params AstNode[] decls) =>
        new("Test.Module", Array.Empty<ImportDecl>(), decls, null, Loc);

    private static ShapeDecl MakeShape(string name, params FieldDecl[] fields) =>
        new(name, [], [], fields, [], null, [], [], null, Loc);

    private static ShapeDecl MakeShapeWithTraits(string name, IReadOnlyList<TypeRef> traits, params FieldDecl[] fields) =>
        new(name, [], traits, fields, [], null, [], [], null, Loc);

    private static FieldDecl MakeField(string name, string typeName) =>
        new(name, TypeRef.Simple(typeName), [], null, null, Loc);

    private static FunctionDecl MakeFunction(
        string name,
        TypeRef returnType,
        IReadOnlyList<ParamDecl>? parameters = null,
        TypeRef? rejects = null,
        TypeRef? emits = null,
        IReadOnlyList<string>? capabilities = null,
        FunctionKind kind = FunctionKind.Pure) =>
        new(kind, name, parameters ?? [], returnType, rejects, emits,
            capabilities ?? [], [], EmptyBlock(), null, Loc);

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
            new UnionVariant("Invalid", [MakeField("Reason", "String")], Loc));
        var func = MakeFunction("Process", TypeRef.Simple("String"),
            rejects: TypeRef.Simple("ProcessError"));

        var diagnostics = CheckModule(error, func);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }

    [Fact]
    public void Function_EmitsNonUnionDecl_ProducesTRULIC2004()
    {
        var shape = MakeShape("NotAUnion", MakeField("X", "String"));
        var func = MakeFunction("Process", TypeRef.Simple("String"),
            emits: TypeRef.Simple("NotAUnion"));

        var diagnostics = CheckModule(shape, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }

    [Fact]
    public void Function_EmitsUnionDecl_NoTypeMismatch()
    {
        var union = MakeUnion("OrderEvents",
            new UnionVariant("Created", [MakeField("Id", "Uuid")], Loc));
        var func = MakeFunction("Process", TypeRef.Simple("String"),
            emits: TypeRef.Simple("OrderEvents"));

        var diagnostics = CheckModule(union, func);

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
            ], null, Loc)],
            [], null, Loc);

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
            ], null, Loc)],
            [], null, Loc);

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
            TypeRef.Simple("Point"), null, null, [], [], body, null, Loc);

        var diagnostics = CheckModule(shape, func);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    [Fact]
    public void WithExpression_OnShapeWithInvalidField_ProducesTRULIC2010()
    {
        var shape = MakeShape("Point", MakeField("X", "Integer"), MakeField("Y", "Integer"));
        var constructBase = new ConstructExpr(
            TypeRef.Simple("Point"),
            [new FieldAssignment(["X"], new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc)],
            Loc);
        var withExpr = new WithExpr(
            constructBase,
            [new FieldAssignment(["Z"], new LiteralExpr(LiteralKind.Integer, "3", Loc), Loc)],
            Loc);
        var body = new Block(
            [new ReturnStatement(withExpr, Loc)],
            null, Loc);
        var func = new FunctionDecl(
            FunctionKind.Pure, "UpdatePoint",
            [MakeParam("p", "Point")],
            TypeRef.Simple("Point"), null, null, [], [], body, null, Loc);

        var diagnostics = CheckModule(shape, func);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    // =========================================================================
    // Projection type reference validation
    // =========================================================================

    [Fact]
    public void Projection_ReferencingValidUnion_NoErrors()
    {
        var union = MakeUnion("OrderEvent",
            new UnionVariant("Created", [MakeField("Id", "Uuid")], Loc));
        var projection = new ProjectionDecl(
            "OrderView", TypeRef.Simple("OrderEvent"),
            EmptyBlock(),
            [new WhenHandler("Created", "e", EmptyBlock(), Loc)],
            Loc);

        var diagnostics = CheckModule(union, projection);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Projection_ReferencingUndefinedType_ProducesTRULIC2001()
    {
        var projection = new ProjectionDecl(
            "OrderView", TypeRef.Simple("GhostEvent"),
            EmptyBlock(),
            [new WhenHandler("Created", "e", EmptyBlock(), Loc)],
            Loc);

        var diagnostics = CheckModule(projection);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // DivisionError scoping — only valid in rejects context
    // =========================================================================

    [Fact]
    public void DivisionError_AsFieldType_ProducesTRULIC2001()
    {
        var diagnostics = CheckModule(
            MakeShape("Order", MakeField("Err", "DivisionError")));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void DivisionError_AsParamType_ProducesTRULIC2001()
    {
        var diagnostics = CheckModule(
            MakeFunction("Process", TypeRef.Simple("String"),
                parameters: [MakeParam("err", "DivisionError")]));

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void DivisionError_InRejectsClause_NoErrors()
    {
        var diagnostics = CheckModule(
            MakeFunction("Divide", TypeRef.Simple("Decimal"),
                rejects: TypeRef.Simple("DivisionError")));

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }
}
