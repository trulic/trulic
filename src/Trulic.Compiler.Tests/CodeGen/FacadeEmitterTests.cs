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
    public void Emit_TaggedAliasParam_EmitsParameterTagAttribute()
    {
        // #417: the facade is the public boundary surface a host reflects over
        // for governance. A `@PII`-tagged parameter must carry the same
        // attribute(s) on the facade method as on the underlying function —
        // even though the facade parameter is primitive-bound (here `decimal`).
        var piiTag = new TagApplication("PII", [], Loc);
        var func = MakeFunction(
            parameters: [new ParamDecl("Amount", TypeRef.Simple("Money"), [piiTag], Loc)]);
        var context = new EmitContext(
            new HashSet<string>(),
            new Dictionary<string, TagDecl>
            {
                ["PII"] = new TagDecl("PII", Propagates: true, Blocks: [], Fields: [], Loc),
            });

        var result = FacadeEmitter.Emit([func], [MakeAlias()], context: context);

        Assert.NotNull(result);
        Assert.Contains(
            "[param: global::Trulic.Runtime.TrulicTagAttribute(\"PII\", Propagates = true)] [param: PII] decimal amount",
            result);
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
    public void Emit_WithNamespace_QualifiesAliasValidation()
    {
        var check = new CheckClause(
            Label: null,
            new LiteralExpr(LiteralKind.Boolean, "true", Loc),
            new LiteralExpr(LiteralKind.String, "invalid", Loc),
            null,
            Loc);
        var result = FacadeEmitter.Emit(
            [MakeFunction(name: "Money")],
            [MakeAlias(checks: [check])],
            emittedNamespace: "Configured.Domain");

        Assert.Contains("global::Configured.Domain.Money.Validate(amount)", result);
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
        var func = MakeFunction(kind: FunctionKind.Contextual, capabilities: ["Moment", "CauseId"]);
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        // ADR-0011 (#452): capabilities are required, non-nullable host-supplied
        // parameters — the facade forwards them verbatim, no default injected.
        Assert.Contains("global::System.DateTimeOffset moment", result);
        Assert.Contains("global::System.Guid causeId", result);
        Assert.DoesNotContain("DateTimeOffset? moment", result);
        Assert.DoesNotContain("Guid? causeId", result);
        Assert.DoesNotContain("= null", result);
    }

    [Fact]
    public void Emit_FunctionWithRejects_NoValidatedAlias_UsesDeclaredUnionErrorType()
    {
        // No alias param has checks, so validation can't fail — the only error
        // source is the function's rejection, so the facade rides its typed
        // `U` channel rather than erasing to `object`.
        var func = MakeFunction(rejects: TypeRef.Simple("OrderError"));
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("Result<bool, OrderError>", result);
        Assert.DoesNotContain("Result<bool, object>", result);
        Assert.Contains("result.IsError", result);
    }

    [Fact]
    public void Emit_FunctionWithRejects_AndValidatedAlias_UsesObjectErrorType()
    {
        // A validated alias param introduces a second, heterogeneous error
        // source (the validation string), so the channel stays `object`.
        var check = new CheckClause(
            Label: null,
            new LiteralExpr(LiteralKind.Boolean, "true", Loc),
            new LiteralExpr(LiteralKind.String, "invalid", Loc),
            null,
            Loc);
        var func = MakeFunction(rejects: TypeRef.Simple("OrderError"));
        var alias = MakeAlias(checks: [check]);
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        Assert.Contains("Result<bool, object>", result);
        Assert.Contains("Invalid Money", result);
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
            Label: null,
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

    [Fact]
    public void Emit_EmittingFunction_WrapsSuccessInDomainOutcome()
    {
        // An emitting function returns DomainOutcome<T>, so the facade's success
        // payload — return type, the validation-failure early return, and the
        // Ok(...) — must all carry DomainOutcome<T>, never the bare T (#501).
        var func = MakeFunction();
        var check = new CheckClause(
            Label: null,
            new LiteralExpr(LiteralKind.Boolean, "true", Loc),
            new LiteralExpr(LiteralKind.String, "invalid", Loc),
            null,
            Loc);
        var alias = MakeAlias(checks: [check]);
        var result = FacadeEmitter.Emit([func], [alias], functionsClassName: "Orders",
            inferredEmits: new Dictionary<string, string> { ["ProcessOrder"] = "OrderEvent" });

        Assert.NotNull(result);
        Assert.Contains("global::Trulic.Runtime.Result<global::Trulic.Runtime.DomainOutcome<bool>, string> ProcessOrder", result);
        Assert.Contains("return global::Trulic.Runtime.Result.Error<global::Trulic.Runtime.DomainOutcome<bool>, string>(\"Invalid Money", result);
        Assert.Contains("return global::Trulic.Runtime.Result.Ok<global::Trulic.Runtime.DomainOutcome<bool>, string>(Orders.ProcessOrder(", result);
        // The bare Result<bool, …> success shape must not survive anywhere.
        Assert.DoesNotContain("Result<bool,", result);
    }

    [Fact]
    public void Emit_EmittingRejectingFunction_SuccessIsDomainOutcomeOverResultValue()
    {
        // A rejecting emitting function returns Result<DomainOutcome<T>, E>;
        // result.Value is already the DomainOutcome<T> the facade re-wraps.
        var func = MakeFunction(rejects: TypeRef.Simple("OrderError"));
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias],
            inferredEmits: new Dictionary<string, string> { ["ProcessOrder"] = "OrderEvent" });

        Assert.NotNull(result);
        Assert.Contains("global::Trulic.Runtime.Result<global::Trulic.Runtime.DomainOutcome<bool>, OrderError>", result);
        Assert.Contains("return global::Trulic.Runtime.Result.Ok<global::Trulic.Runtime.DomainOutcome<bool>, OrderError>(result.Value);", result);
        Assert.DoesNotContain("Result<bool,", result);
    }

    [Fact]
    public void Emit_NonEmittingFunction_KeepsBareSuccessType()
    {
        // Regression guard: absent an inferred-emits entry (or a null map) the
        // facade keeps the bare T success shape — no spurious DomainOutcome wrap.
        var func = MakeFunction();
        var alias = MakeAlias();

        var withEmptyMap = FacadeEmitter.Emit([func], [alias],
            inferredEmits: new Dictionary<string, string>());
        var withNullMap = FacadeEmitter.Emit([func], [alias], inferredEmits: null);

        Assert.NotNull(withEmptyMap);
        Assert.Equal(withNullMap, withEmptyMap);
        Assert.Contains("Result<bool, string>", withEmptyMap);
        Assert.DoesNotContain("DomainOutcome", withEmptyMap);
    }

    [Theory]
    [InlineData("Moment", "DateTimeOffset")]
    [InlineData("CauseId", "Guid")]
    [InlineData("Unknown", "object")]
    public void Emit_CapabilityTypeMapping(string capability, string expectedType)
    {
        var func = MakeFunction(kind: FunctionKind.Contextual, capabilities: [capability]);
        var alias = MakeAlias();
        var result = FacadeEmitter.Emit([func], [alias]);

        Assert.NotNull(result);
        // Required, non-nullable parameter (ADR-0011).
        Assert.Contains($"{expectedType} ", result);
        Assert.DoesNotContain($"{expectedType}? ", result);
    }
}
