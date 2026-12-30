using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TypeCheckerTests
{
    [Fact]
    public void FunctionCheck_RejectsUpdateOfAnErrorValue()
    {
        var error = Assert.Single(AnalyzeParsed("""
            module Test.Clause
            error E { Bad }
            pure F(x: Integer): Integer
              rejects E
              check x > 0 rejects E.Bad with { Total: x }
            {
              return x

              verify "values" {
                (1) == 1
                (0) rejects E.Bad
              }
            }
            """));
        Assert.Equal(("TRULIC2010", DiagnosticSeverity.Error, 5, 23),
            (error.Code, error.Severity, error.Location.Line, error.Location.Column));
        Assert.Equal("`with` copies a shape or an entity, and `E.Bad` is a `E`, which has no fields to set.", error.Message);
    }

    [Theory]
    [InlineData("shape S { X: Integer\n check X > 0 rejects X == 0 ? E.Bad : E.Worse }", "shape 'S'", 4, 22)]
    [InlineData("shape S { X: Integer\n check X > 0 rejects true ? E.Bad : E.Worse }", "shape 'S'", 4, 22)]
    [InlineData("shape S { X: Integer\n check X > 0 rejects match X { 0 => E.Bad, _ => E.Worse } }", "shape 'S'", 4, 22)]
    [InlineData("entity En { Id: Integer\n check Id > 0 rejects Id == 0 ? E.Bad : E.Worse }", "entity 'En'", 4, 23)]
    [InlineData("type A: Integer\n check value > 0 rejects value == 0 ? E.Bad : E.Worse", "alias 'A'", 4, 26)]
    public void ConstructionCheck_ReportsAChosenRejection(string declaration, string subject, int line, int column)
    {
        var error = Assert.Single(AnalyzeParsed($$"""
            module Test.Clause
            error E { Bad, Worse }
            {{declaration}}
            """), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("TRULIC2208", line, column), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal($"The check of {subject} chooses between rejections. "
            + "A check of an alias, a shape or an entity names one rejection.", error.Message);
        Assert.Equal("Write one check for each rejection, with the condition that selects it: "
            + "`check … rejects E.Bad`, `check … rejects E.Worse`.", error.Help);
    }

    [Fact]
    public void ConstructionCheck_NamesNoValueAmongItsRejections()
    {
        var error = Assert.Single(AnalyzeParsed("""
            module Test.Clause
            error E { Bad }
            shape S {
              X: Integer
              H: E
              check X > 0 rejects X == 0 ? H : "negative"
            }
            """), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("TRULIC2208", 6, 23), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("Write one check for each rejection, with the condition that selects it, and name each rejection; "
            + "a check of an alias, a shape or an entity does not reject with a value.", error.Help);
    }

    [Fact]
    public void AliasCheck_RefusesAMessageThatCallsARejectingFunction()
    {
        var error = Assert.Single(AnalyzeParsed("""
            module Test.Clause
            error F { Far }
            pure Describe(x: Integer): String
              rejects F
              check x > -10 rejects F.Far
            {
              return "a"

              verify "far" {
                (0) == "a"
                (-10) rejects F.Far
              }
            }
            type A: Integer check value > 0 rejects value == 0 ? Describe(value) : "negative"
            """), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("TRULIC2141", 14, 54), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("Alias 'A' calls 'Describe' (which rejects 'F') in its rejection, which is lowered as a value "
            + "and cannot carry the call's effect; call a function that neither rejects nor emits", error.Message);
    }

    [Fact]
    public void ShapeCheck_RejectsUpdateOfAnErrorValue()
    {
        var error = Assert.Single(AnalyzeParsed("""
            module Test.Clause
            error E { Bad }
            shape Amount {
              Total: Integer
              check Total > 0 rejects E.Bad with { Total: 1 }
            }
            """), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(("TRULIC2010", 5, 27), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("`with` copies a shape or an entity, and `E.Bad` is a `E`, which has no fields to set.", error.Message);
    }

    [Theory]
    [InlineData("union Box<T, T> { Empty transitions { Create: init => Empty } }")]
    [InlineData("""
        shape Box<T, T> { Item: T }
        pure F(b: Box<Integer, String>): Integer
        {
          return b.Item

          verify "field" { (Box<Integer, String> { Item: 1 }) == 1 }
        }
        """)]
    [InlineData("""
        union Box<T, T> { Empty, Full(V: T) }
        pure F(b: Box<Integer, String>): Integer
        {
          return match b { Full(v) => v, Empty => 2 }

          verify "payload" {
            (Box.Empty) == 2
            (Box.Full(1)) == 1
          }
        }
        """)]
    [InlineData("shape Box<T, T> { Item: T }\nshape Index { Items: Map<Box<Integer, String>, Integer> }")]
    [InlineData("union Box<T, T> { Empty, Full(V: T) }\nshape Index { Items: Map<Box<Integer, String>, Integer> }")]
    public void DuplicateTypeParameterReportsTheRepeatedName(string declaration)
    {
        var error = Assert.Single(AnalyzeParsed("module Test.Generic\n" + declaration));
        Assert.Equal(("TRULIC2003", DiagnosticSeverity.Error, 2, 14),
            (error.Code, error.Severity, error.Location.Line, error.Location.Column));
        Assert.Equal("Box declares the type parameter 'T' twice.", error.Message);
    }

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

    // =========================================================================
    // Type reference validation
    // =========================================================================

    [Fact]
    public void Shape_WithDefinedFieldType_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Address {
              City: String
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Shape_WithUndefinedFieldType_ProducesTRULIC2001()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Order {
              Data: UnknownType
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Function_WithUndefinedReturnType_ProducesTRULIC2001()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            pure Compute(): NonExistent {
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Function_WithUndefinedParamType_ProducesTRULIC2001()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            pure Process(input: MissingType): String {
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Shape_ReferencingAnotherDeclaredShape_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Address {
              Street: String
            }

            shape Customer {
              Home: Address
            }
            """);

        Assert.Empty(diagnostics);
    }

    // =========================================================================
    // Trait conformance
    // =========================================================================

    [Fact]
    public void Shape_ImplementsTrait_HasAllFields_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            trait Identifiable {
              Id: Uuid
            }

            shape Order : Identifiable {
              Id: Uuid
              Total: Decimal
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    [Fact]
    public void Shape_ImplementsTrait_MissingField_ProducesTRULIC2005()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            trait Identifiable {
              Id: Uuid
            }

            shape Order : Identifiable {
              Total: Decimal
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    [Fact]
    public void Shape_ImplementsTrait_FieldTypeMismatch_ProducesTRULIC2005()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            trait Identifiable {
              Id: Uuid
            }

            shape Order : Identifiable {
              Id: String
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    // =========================================================================
    // Capability validation
    // =========================================================================

    [Fact]
    public void ContextualFunction_WithValidCapabilities_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            contextual DoWork(): String
              using [Moment, CauseId]
            {
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InvalidCapability);
    }

    [Fact]
    public void ContextualFunction_WithInvalidCapability_ProducesTRULIC2008()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            contextual DoWork(): String
              using [BadCap]
            {
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidCapability);
    }

    // =========================================================================
    // Function signature validation
    // =========================================================================

    [Fact]
    public void Function_RejectsNonErrorDecl_ProducesTRULIC2004()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape NotAnError {
              X: String
            }

            pure Process(): String
              rejects NotAnError
            {
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }

    [Fact]
    public void Function_RejectsErrorDecl_NoTypeMismatch()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(): String
              rejects ProcessError
            {
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
    }

    // =========================================================================
    // Shape example field validation
    // =========================================================================

    [Fact]
    public void ShapeExample_WithValidFieldNames_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Order {
              Id: Uuid
              Total: Decimal

              example Sample {
                Id: "abc"
                Total: 10.0
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    [Fact]
    public void ShapeExample_WithInvalidFieldName_ProducesError()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Order {
              Id: Uuid

              example Sample {
                NonExistent: "x"
              }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    // =========================================================================
    // With-expression field validation
    // =========================================================================

    [Fact]
    public void WithExpression_OnShapeWithValidField_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Point {
              X: Integer
              Y: Integer
            }

            pure UpdatePoint(p: Point): Point {
              return Point { X: 1, Y: 0 } with { Y: 2 }
            }
            """);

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
              return Point { X: 1, Y: 2 } with { Z: 3 }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidFieldAccess);
    }

    [Fact]
    public void Projection_ReferencingValidUnion_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            union OrderEvent {
              Created(Id: Uuid)
            }

            projection OrderView handles OrderEvent {
              init {
                Count: 0
              }

              when Created(e) {
                return state
              }
            }
            """);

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
        var diagnostics = CheckParsed("""
            module Test.Module

            pure Divide(): Decimal
              rejects ExternFault
            {
            }
            """);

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
        var diagnostics = CheckParsed("""
            module Test.Module

            pure Divide(): Decimal
              rejects DivisionError
            {
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // Domain unit types
    // =========================================================================

    [Fact]
    public void Shape_WithUndeclaredWeightField_IsUndefined()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Package {
              Mass: Weight
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Shape_WithUndeclaredLengthField_IsUndefined()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Route {
              Distance: Length
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    [Fact]
    public void Shape_WithUndeclaredVolumeField_IsUndefined()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Tank {
              Capacity: Volume
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // v0.3 — User-defined generics arity checking
    // =========================================================================

    [Fact]
    public void GenericShape_UsedWithCorrectArity_NoErrors()
    {
        // Items is List<T>: a bare `List` is itself an arity error since #463.
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Page<T> {
              Items: List<T>
            }

            shape Catalog {
              Products: Page<String>
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
    }

    [Fact]
    public void GenericShape_UsedWithWrongArity_ProducesTRULIC2019()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            shape Page<T> {
              Items: List<T>
            }

            shape Catalog {
              Products: Page<String, Integer>
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
    }

    [Fact]
    public void GenericUnion_UsedWithCorrectArity_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            union AsyncState<T> {
              Idle
              Loading
            }

            shape View {
              State: AsyncState<String>
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GenericArityMismatch);
    }

    // =========================================================================
    // v0.5 — Rejection call-graph analysis
    // =========================================================================

    [Fact]
    public void Function_CallsRejecter_WithoutRejectsContract_ProducesTRULIC2027()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            pure ValidateOrder(order: String): String
              rejects OrderError
            {
            }

            pure ProcessOrder(order: String): String {
              let validated = ValidateOrder(order)
            }
            """);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            && d.Message.Contains("ValidateOrder")
            && d.Message.Contains("OrderError"));
    }

    [Fact]
    public void Function_CallsBareExtern_WithoutRejects_ProducesTRULIC2027_ForExternFault()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            extern Sha256(data: Bytes): Bytes

            pure Digest(data: Bytes): Bytes {
              let hashed = Sha256(data)
            }
            """);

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
        var diagnostics = CheckParsed("""
            module Test.Module

            pure Process(data: String): String {
              let result = Missing(data)
            }
            """);

        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            || d.Code == DiagnosticCodes.IncompatibleRejection);
    }

    [Fact]
    public void Function_CallsRejecter_WithSameRejectsType_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            pure ValidateOrder(order: String): String
              rejects OrderError
            {
            }

            pure ProcessOrder(order: String): String
              rejects OrderError
            {
              let validated = ValidateOrder(order)
            }
            """);

        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            || d.Code == DiagnosticCodes.IncompatibleRejection);
    }

    [Fact]
    public void Function_CallsRejecter_WithDifferentRejectsType_ProducesTRULIC2028()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            error PaymentError {
              Declined(Msg: String)
            }

            pure ChargePayment(amount: Integer): String
              rejects PaymentError
            {
            }

            pure ProcessOrder(amount: Integer): String
              rejects OrderError
            {
              let result = ChargePayment(amount)
            }
            """);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.IncompatibleRejection
            && d.Message.Contains("ChargePayment")
            && d.Message.Contains("PaymentError"));
    }

    [Fact]
    public void Function_CallsRejecter_InMatchSubject_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            error PaymentError {
              Declined(Msg: String)
            }

            pure ChargePayment(amount: Integer): String
              rejects PaymentError
            {
            }

            pure ProcessOrder(amount: Integer): String
              rejects OrderError
            {
              let result = match ChargePayment(amount) {
                _ => "ok"
              }
            }
            """);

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
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            pure ValidateOrder(order: String): String
              rejects OrderError
            {
            }

            pure ProcessOrders(orders: String): String {
              return orders.map(o => ValidateOrder(o))
            }
            """);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection
            && d.Message.Contains("ValidateOrder"));
    }

    [Fact]
    public void Function_CallsNonRejecter_NoErrors()
    {
        var diagnostics = CheckParsed("""
            module Test.Module

            pure FormatName(name: String): String {
            }

            pure ProcessOrder(name: String): String {
              let formatted = FormatName(name)
            }
            """);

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
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            pure ValidateOrder(order: String): String
              rejects OrderError
            {
            }

            pure ProcessOrders(orders: String): String {
              return orders.map(o => match ValidateOrder(o) {
                _ => ""
              })
            }
            """);

        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection);
    }

    [Fact]
    public void Function_TwoCallsSameRejecter_OneMatchHandled_OtherStillFlagged()
    {
        // #468(a): match-handling must be tracked per call *site*, not by
        // callee name. One handled `match ValidateOrder(a)` must not suppress a
        // separate, genuinely unhandled `ValidateOrder(b)` in the same function.
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            pure ValidateOrder(order: String): String
              rejects OrderError
            {
            }

            pure ProcessOrder(a: String, b: String): String {
              let handled = match ValidateOrder(a) {
                _ => "ok"
              }
              let unhandled = ValidateOrder(b)
            }
            """);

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
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            error PaymentError {
              Declined(Msg: String)
            }

            pure Charge(amount: Integer): String
              rejects PaymentError
            {
            }

            pure ProcessOrder(a: Integer, b: Integer): String
              rejects OrderError
            {
              let handled = match Charge(a) {
                _ => "ok"
              }
              let unhandled = Charge(b)
            }
            """);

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
        // `if (x > 0) { Risky(x) } else { 0 }`.
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            pure Risky(x: Integer): Integer
              rejects OrderError
            {
            }

            pure Caller(x: Integer): Integer {
              let y = x > 0 ? Risky(x) : 0
            }
            """);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnhandledRejection && d.Message.Contains("Risky"));
    }

    [Fact]
    public void Function_CallReachedThroughListLiteral_IsAnalyzedForRejection()
    {
        // A second expression form (a list element) confirms the walk is
        // complete rather than special-cased to if-expressions.
        var diagnostics = CheckParsed("""
            module Test.Module

            error OrderError {
              TooMany(Msg: String)
            }

            pure Risky(x: Integer): Integer
              rejects OrderError
            {
            }

            pure Caller(x: Integer): Integer {
              let items = [Risky(x)]
            }
            """);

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
              return orders.map(o => Order { Total: 0.0 } with { BogusField: 1 })
            }
            """);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.InvalidFieldAccess
            && d.Message.Contains("BogusField"));
    }

    // =========================================================================
    // Duplicate field names (TRULIC2036)
    // =========================================================================

    [Theory]
    [InlineData("shape Order {\n  Total: Decimal\n  Total: Integer\n}", "5:3 Shape 'Order' declares duplicate field 'Total'")]
    [InlineData("entity Product {\n  Id: Uuid\n  Name: String\n  Name: String\n}", "6:3 Entity 'Product' declares duplicate field 'Name'")]
    [InlineData("trait Priced {\n  Total: Decimal\n  Total: Decimal\n}\nshape Bill : Priced {\n  Total: Decimal\n}",
        "5:3 Trait 'Priced' declares duplicate field 'Total'")]
    [InlineData("trait Named {\n  Id: Uuid\n}\nshape Bill : Named {\n  Id: Uuid\n  Id: String\n}",
        "8:3 Shape 'Bill' declares duplicate field 'Id'")]
    [InlineData("union Event {\n  Paid(Id: Integer, Id: Integer)\n}", "4:21 Case 'Paid' of 'Event' declares duplicate field 'Id'")]
    [InlineData("error Refused {\n  Low(Limit: Integer, Limit: String)\n}",
        "4:23 Case 'Low' of 'Refused' declares duplicate field 'Limit'")]
    [InlineData("tag Level {\n  Rank: Integer\n  Rank: Integer\n}", "5:3 Tag 'Level' declares duplicate field 'Rank'")]
    public void ADuplicateField_ProducesTRULIC2036_AtTheSecondField(string declaration, string expected)
    {
        var errors = AnalyzeParsed("module Test.Module\n\n" + declaration)
            .Where(d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(["TRULIC2036 " + expected], errors.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    [Theory]
    [InlineData("shape Bill : Named, Priced, Named {\n  Id: Uuid\n  Total: Decimal\n}", "Shape 'Bill'")]
    [InlineData("entity Bill : Named, Priced, Named {\n  Id: Uuid\n  Total: Decimal\n}", "Entity 'Bill'")]
    public void ATraitListedTwice_ProducesTRULIC2003_AtTheSecondOne(string declaration, string owner)
    {
        var error = Assert.Single(
            AnalyzeParsed("module Test.Module\ntrait Named { Id: Uuid }\ntrait Priced { Total: Decimal }\n" + declaration),
            d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal((DiagnosticCodes.DuplicateDeclaration, $"{owner} lists the trait 'Named' twice.", "Remove this one."),
            (error.Code, error.Message, error.Help));
        Assert.Equal((4, declaration.LastIndexOf("Named", StringComparison.Ordinal) + 1), (error.Location.Line, error.Location.Column));
    }

    // =========================================================================
    // #463 — built-in generic arity & type args on non-generic types
    // =========================================================================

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

    /// <summary>A type with the wrong number of arguments names no type, so the values around it report what they
    /// report beside an undefined type.</summary>
    [Theory]
    [InlineData("Option", "Option<Integer>", "Some(1)")]
    [InlineData("Option<>", "Option<Integer>", "None")]
    [InlineData("Option<Integer, Integer>", "Option<Integer>", "Some(1)")]
    [InlineData("List", "List<Integer>", "[1]")]
    [InlineData("List<Integer, Integer>", "List<Integer>", "[1]")]
    [InlineData("Map", "Map<Integer, Integer>", "Map { 1: 2 }")]
    [InlineData("Map<Integer>", "Map<Integer, Integer>", "Map { 1: 2 }")]
    [InlineData("Pair", "Pair<Integer, Integer>", "Pair { A: 1, B: 2 }")]
    [InlineData("Pair<Integer>", "Pair<Integer, Integer>", "Pair { A: 1, B: 2 }")]
    [InlineData("Integer<Integer>", "Integer", "1")]
    public void AWrongArgumentCount_ReportsWhatAnUndefinedTypeReports(string wrong, string right, string value)
    {
        IEnumerable<string> Errors(string type, string code) => AnalyzeParsed($$"""
            module Test.Arity

            shape Pair<K, V> {
              A: K
              B: V
            }

            pure Give(x: {{type}}): {{right}} {
              let y: {{type}} = {{value}}
              return x == y && x == {{value}} ? x : {{value}}

              verify "row" {
                ({{value}}) == {{value}}
              }
            }

            pure Take(x: {{right}}): {{type}} {
              return x

              verify "row" {
                ({{value}}) == {{value}}
              }
            }
            """)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{(d.Code == code ? "names no type" : d.Code)} {d.Location.Line}");

        var expected = Errors("Missing", DiagnosticCodes.UndefinedType).ToList();
        Assert.Equal(3, expected.Count(error => error.StartsWith("names no type", StringComparison.Ordinal)));
        Assert.Equal(expected, Errors(wrong, DiagnosticCodes.GenericArityMismatch));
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
              return Result.Ok(1)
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
              return 0.0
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
              return (Point { X: 1 } with { BadField: 2 }) == p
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
              return [Point { X: 1 } with { BadField: 2 }]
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
              return Wrapper { Inner: Point { X: 1 } with { BadField: 2 } }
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
                Simple => { return Point { X: 1 } with { BadField: 2 } }
                Fancy  => p
              }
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
              return (Point { X: 1 } with { Bad1: 2 }) == (Point { X: 2 } with { Bad2: 3 })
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
    [InlineData("pure Use(): Integer {\n  let v: Subject = 1\n  return 1\n}", 4, 10)]
    [InlineData("pure Use(): Integer {\n  let v = Subject { Amount: 1 }\n  return 1\n}", 4, 11)]
    [InlineData("pure Use(n: Integer): Integer\n{\n  return n\n\n  verify \"p\" forall (s: Subject) {\n    (1) == 1\n  }\n}", 7, 25)]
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
    [InlineData("pure Use(v: Subject): Integer {\n  return 1\n}")]
    [InlineData("pure Use(): Integer {\n  let v = Subject { Amount: 1 }\n  return 1\n}")]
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
              return Status.Draft { Note: "x" }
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
              let v = Subject { Amount: 1 }
              return 1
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
              let v = {{construction}}
              return 1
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
              let v = {{construction}}
              return 1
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
              let v = Pair { A: 1 }
              return 1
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
              }
              return match w {
                Pt(Point { X: x }) => x
                _ => a
              }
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
              return {{variant}} { Days: 3 }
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
    [InlineData("pure Use(n: Integer): Integer rejects Integer {\n  return n\n}")]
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
            {
              return moment

              verify "ok" { ("ok", Moment: "2026-01-20T00:00:00Z") == "ok" }
            }
            """)]);
        var capError = Assert.Single(capCollision.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Equal(3, capError.Location.Line);
        Assert.Contains("moment", capError.Message);
        Assert.Contains("Moment", capError.Message);

        var repeated = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe

            pure Echo(reason: String, reason: String): String
            {
              return reason

              verify "ok" { ("ok", "ok") == "ok" }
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

            shape Switch {
              State: St
              transitions on State { }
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
        Assert.Equal("Transition 'Move' of union 'St' already takes a parameter named 'moment', "
            + "which collides with the capability 'Moment' of shape 'Box' as 'moment'. Rename this parameter.", error.Message);
        Assert.Equal((7, 10), (error.Location.Line, error.Location.Column));

        // Silence: distinct parameter names emit no TRULIC2003.
        var clean = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe

            contextual Echo(text: String): String
              using [Moment]
            {
              return text

              verify "ok" { ("ok", Moment: "2026-01-20T00:00:00Z") == "ok" }
            }
            """)]);
        Assert.Empty(clean.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
    }
}
