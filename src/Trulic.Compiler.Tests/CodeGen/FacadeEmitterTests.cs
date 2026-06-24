using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class FacadeEmitterTests
{
    private static readonly SourceLocation Loc = new(1, 1);

    private static FunctionDecl MakeFunction(
        string name = "ProcessOrder",
        FunctionKind kind = FunctionKind.Pure,
        IReadOnlyList<ParamDecl>? parameters = null,
        TypeRef? returnType = null,
        TypeRef? rejects = null,
        IReadOnlyList<string>? capabilities = null)
    {
        return new FunctionDecl(
            kind,
            name,
            parameters ?? [new ParamDecl("Amount", TypeRef.Simple("Money"), [], Loc)],
            returnType ?? TypeRef.Simple("Boolean"),
            rejects,
            capabilities ?? [],
            [],
            [],
            new Block([], null, Loc),
            null,
            [],
            Loc);
    }

    private static TypeAliasDecl MakeAlias(
        string name = "Money",
        string baseType = "Decimal",
        IReadOnlyList<CheckClause>? checks = null)
    {
        return new TypeAliasDecl(name, TypeRef.Simple(baseType), checks ?? [], null, null, Loc);
    }

    [Fact]
    public void Emit_NoAliasParams_ReturnsNull()
    {
        var func = MakeFunction(parameters: [new ParamDecl("Name", TypeRef.Simple("String"), [], Loc)]);
        var result = FacadeEmitter.Emit([func], [MakeAlias()]);

        Assert.Null(result);
    }

    [Fact]
    public void Emit_EmptyFunctions_ReturnsNull()
    {
        var result = FacadeEmitter.Emit([], [MakeAlias()]);
        Assert.Null(result);
    }

    [Fact]
    public void Emit_WithAliasParam_GeneratesFacadeClass()
    {
        var func = MakeFunction();
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("public static class Facade", result);
        Assert.Contains("ProcessOrder", result);
    }

    [Fact]
    public void Emit_WithFunctionsClassName_UsesPrefixedFacadeName()
    {
        var func = MakeFunction();
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias], functionsClassName: "OrderFunctions");

        Assert.NotNull(result);
        Assert.Contains("public static class OrderFunctionsFacade", result);
    }

    [Fact]
    public void Emit_WithFunctionsClassName_Null_UsesDefaultFacadeName()
    {
        var func = MakeFunction();
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias], functionsClassName: null);

        Assert.NotNull(result);
        Assert.Contains("public static class Facade", result);
    }

    [Fact]
    public void Emit_ExternFunction_Skipped()
    {
        var func = MakeFunction(kind: FunctionKind.Extern);
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.Null(result);
    }

    [Fact]
    public void Emit_ContextualFunction_AddsCapabilityParams()
    {
        var func = MakeFunction(kind: FunctionKind.Contextual, capabilities: ["Moment", "CauseId", "Seed"]);
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        // Capabilities are nullable optionals (#414) so the underlying function
        // can tell "omitted" from a real value and inject the runtime default.
        Assert.Contains("DateTimeOffset? moment = null", result);
        Assert.Contains("Guid? causeId = null", result);
        Assert.Contains("ulong? seed = null", result);
    }

    [Fact]
    public void Emit_FunctionWithRejects_UsesDeclaredUnionErrorType()
    {
        // The facade rides the function's own typed error channel rather than
        // erasing it to `object`.
        var func = MakeFunction(rejects: TypeRef.Simple("OrderError"));
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("Result<bool, OrderError>", result);
        Assert.DoesNotContain("Result<bool, object>", result);
        Assert.Contains("result.IsError", result);
    }

    [Fact]
    public void Emit_RejectingFunction_ValidationFailure_ConstructsInvalidInput()
    {
        // A validation failure on a rejecting function's facade is reported as
        // the union's injected InvalidInput variant naming the bad parameter,
        // on the same typed channel as a domain rejection.
        var check = new CheckClause(
            new LiteralExpr(LiteralKind.Boolean, "true", Loc),
            new LiteralExpr(LiteralKind.String, "invalid", Loc),
            null,
            Loc);
        var alias = MakeAlias(checks: [check]);
        var func = MakeFunction(rejects: TypeRef.Simple("OrderError"));
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("Money.Validate(amount)", result);
        Assert.Contains("OrderError.InvalidInput(\"amount\")", result);
        // No string message and no object erasure on a typed channel.
        Assert.DoesNotContain("\"Invalid Money", result);
        Assert.DoesNotContain(", object>", result);
    }

    [Fact]
    public void Emit_FunctionWithoutRejects_UsesStringErrorType()
    {
        var func = MakeFunction(rejects: null);
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("Result<bool, string>", result);
        Assert.DoesNotContain("result.IsError", result);
    }

    [Fact]
    public void Emit_AliasWithChecks_EmitsValidation()
    {
        var check = new CheckClause(
            new LiteralExpr(LiteralKind.Boolean, "true", Loc),
            new LiteralExpr(LiteralKind.String, "invalid", Loc),
            null,
            Loc);
        var alias = MakeAlias(checks: [check]);
        var func = MakeFunction();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("Money.Validate(amount)", result);
        Assert.Contains("Invalid Money", result);
    }

    [Fact]
    public void Emit_AliasWithoutChecks_SkipsValidation()
    {
        var alias = MakeAlias(checks: []);
        var func = MakeFunction();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.DoesNotContain("Validate", result);
    }

    [Fact]
    public void Emit_MixedAliasAndNonAliasParams()
    {
        var func = MakeFunction(parameters: [
            new ParamDecl("Amount", TypeRef.Simple("Money"), [], Loc),
            new ParamDecl("Name", TypeRef.Simple("String"), [], Loc)
        ]);
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("decimal amount", result);
        Assert.Contains("string name", result);
        Assert.Contains("new Money(amount)", result);
    }

    [Fact]
    public void Emit_QualifiedFunctionCall_WithClassName()
    {
        var func = MakeFunction();
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias], functionsClassName: "Orders");

        Assert.NotNull(result);
        Assert.Contains("Orders.ProcessOrder(", result);
    }

    [Theory]
    [InlineData("Moment", "DateTimeOffset")]
    [InlineData("CauseId", "Guid")]
    [InlineData("Seed", "ulong")]
    [InlineData("Unknown", "object")]
    public void Emit_CapabilityTypeMapping(string capability, string expectedType)
    {
        var func = MakeFunction(kind: FunctionKind.Contextual, capabilities: [capability]);
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        // Nullable optional (#414): `<Type>? <name> = null`.
        Assert.Contains($"{expectedType}? ", result);
    }
}
