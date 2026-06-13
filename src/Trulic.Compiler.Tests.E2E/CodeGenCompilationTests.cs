using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Verifies that C# code emitted by the compiler actually compiles without errors.
/// Each test parses a Trulic source, emits C#, and feeds it to Roslyn.
/// </summary>
public class CodeGenCompilationTests
{
    private static void AssertEmittedCodeCompiles(string trulicSource)
    {
        var module = TrulicParser.Parse(trulicSource);

        // The pipeline never bypasses semantic analysis: invalid Trulic must
        // fail here rather than reach the emitter.
        var analysisErrors = Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();

        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        RoslynCompilationAssert.NoErrors(compilation, emitted, "Emitted code has compilation errors");
    }

    [Fact]
    public void TypeAlias_Simple_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Types
            type Money: Decimal
            """);
    }

    /// <summary>
    /// A user-defined parseable generic instantiated with the new scalar widths
    /// must pass boundary-parser analysis (no TRULIC2052) — the analyzer's scalar
    /// set has to recognize Int32/Int64 the same way the emitter does.
    /// </summary>
    [Fact]
    public void GenericInstantiation_WithInt32AndInt64_PassesBoundaryAnalysis()
    {
        AssertEmittedCodeCompiles("""
            module Test.GenWidths
            shape Box<T> { Value: T }
            shape Holder {
              Narrow: Box<Int32>
              Wide: Box<Int64>
            }
            """);
    }

    /// <summary>
    /// #359: a `rounded ... to 0` whole-number result used in an Int32-returning
    /// function casts to `int`, so the generated method compiles and verifies
    /// rather than emitting a `long` into an `int` method.
    /// </summary>
    [Fact]
    public void RoundedToZero_InInt32Function_CompilesAndVerifies()
    {
        AssertEmittedCodeCompiles("""
            module Test.RoundInt32
            pure Pages(items: Int32, perPage: Int32): Int32
              rejects DivisionError check perPage != 0 rejects DivisionError.DivideByZero
              verify "page count" { (105, 10) == 11 }
            { return items / perPage rounded Ceiling to 0; }
            """);
    }

    /// <summary>
    /// The explicit-width integer types compile to their C# counterparts
    /// (`Int32`→`int`, `Int64`→`long`) and `Integer` is the 64-bit default, so a
    /// module mixing all three — including width-preserving arithmetic — builds.
    /// </summary>
    [Fact]
    public void IntegerWidths_Int32AndInt64_Compile()
    {
        AssertEmittedCodeCompiles("""
            module Test.Widths
            shape Counts { Small: Int32, Big: Int64, Default: Integer }
            pure SumSmall(a: Int32, b: Int32): Int32
              verify "adds" { (2, 3) == 5 }
            { return a + b; }
            pure SumBig(a: Int64, b: Int64): Int64
              verify "adds" { (2, 3) == 5 }
            { return a + b; }
            pure SumDefault(a: Integer, b: Integer): Integer
              verify "adds" { (2, 3) == 5 }
            { return a + b; }
            """);
    }

    /// <summary>
    /// Every rounding-mode keyword the parser accepts must emit C# that
    /// compiles. Three modes (HalfDown, Truncate, Away) previously emitted a
    /// `/* Mode */` comment in place of the rounding argument and never
    /// compiled; this exercises all seven through the full pipeline, in both
    /// the Decimal (`to N`) and Integer (`to 0`) result shapes.
    /// </summary>
    [Fact]
    public void DecoratedDivision_AllRoundingModes_Compile()
    {
        // 10 / 3 = 3.3333... — chosen so the directed modes (Ceiling, Away)
        // diverge from the nearest/truncating ones, which would all be 3.33.
        AssertEmittedCodeCompiles("""
            module Test.Rounding
            pure RHalfUp(x: Integer, y: Integer): Decimal
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "rounds" { (10, 3) == 3.33 }
            { return x / y rounded HalfUp to 2; }
            pure RHalfEven(x: Integer, y: Integer): Decimal
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "rounds" { (10, 3) == 3.33 }
            { return x / y rounded HalfEven to 2; }
            pure RHalfDown(x: Integer, y: Integer): Decimal
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "rounds" { (10, 3) == 3.33 }
            { return x / y rounded HalfDown to 2; }
            pure RTruncate(x: Integer, y: Integer): Decimal
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "truncates" { (10, 3) == 3.33 }
            { return x / y rounded Truncate to 2; }
            pure RFloor(x: Integer, y: Integer): Decimal
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "floors" { (10, 3) == 3.33 }
            { return x / y rounded Floor to 2; }
            pure RCeiling(x: Integer, y: Integer): Decimal
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "ceils up" { (10, 3) == 3.34 }
            { return x / y rounded Ceiling to 2; }
            pure RAway(x: Integer, y: Integer): Decimal
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "away from zero" { (10, 3) == 3.34 }
            { return x / y rounded Away to 2; }
            pure PageCount(x: Integer, y: Integer): Integer
              rejects DivisionError check y != 0 rejects DivisionError.DivideByZero
              verify "page count" { (105, 10) == 11 }
            { return x / y rounded Ceiling to 0; }
            pure NearestNickel(price: Decimal): Decimal
              verify "snaps to 0.05 grid" {
                (2.07) == 2.05
                (2.08) == 2.10
              }
            { return price / 1 rounded HalfUp by 0.05; }
            """);
    }

    /// <summary>
    /// #344 — emitting WITH a source path threads `#line` directives into the
    /// generated C#. Roslyn must still compile the directive-laden output, and
    /// the directives must actually be present (otherwise the mapping is a no-op).
    /// </summary>
    [Fact]
    public void SourceMapping_LineDirectives_StillCompile()
    {
        var module = TrulicParser.Parse("""
            module Test.Mapped
            pure Classify(n: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
            {
              let doubled = n + n;
              if (doubled > 0) {
                return doubled;
              }
              return 0;
            }
            """);

        var emitted = CSharpEmitter.Emit(module, sourceFile: "Classify.trulic").ToList();
        Assert.NotEmpty(emitted);

        var combined = string.Join("\n", emitted.Select(e => e.SourceText));
        Assert.Contains("#line ", combined);
        Assert.Contains("\"Classify.trulic\"", combined);
        Assert.Contains("#line default", combined);
        // The verified function also carries value-trace binding instrumentation
        // (#344), which must compile alongside the #line directives.
        Assert.Contains("VerificationContext.RecordBinding(", combined);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        RoslynCompilationAssert.NoErrors(compilation, emitted, "Emitted #line-mapped code has compilation errors");
    }

    [Fact]
    public void Shape_WithFields_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Shapes

            shape Address {
              Street: String
              City: String
              ZipCode: String
            }
            """);
    }

    [Fact]
    public void Shape_WithChecks_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Shapes

            shape Order {
              Total: Decimal
              check Total >= 0.0 rejects InvalidOrder("Total must be non-negative")
            }
            """);
    }

    [Fact]
    public void Union_Simple_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Unions

            union PaymentMethod {
              CreditCard(Number: String, Expiry: String)
              BankTransfer(Iban: String)
              Cash
            }
            """);
    }

    [Fact]
    public void Error_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Errors

            error OrderError {
              NotFound
              InvalidAmount(Amount: Decimal)
            }
            """);
    }

    [Fact]
    public void PureFunction_Simple_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Functions

            pure Add(a: Integer, b: Integer): Integer
              verify "sums its operands" {
                (2, 3) == 5
              }
            {
              return a + b;
            }
            """);
    }

    [Fact]
    public void MatchWithComparisonPredicates_Compiles()
    {
        // #289: a single-input predicate-dispatch match must lower to valid C#
        // (relational switch patterns) and compile cleanly through Roslyn.
        AssertEmittedCodeCompiles("""
            module Test.Match

            pure Classify(amount: Decimal): String
              verify "tiers" {
                (500.00) == "high"
                (50.00)  == "medium"
                (1.00)   == "low"
              }
            {
              return match amount {
                > 100.00 => "high"
                > 10.00  => "medium"
                _        => "low"
              };
            }
            """);
    }

    [Fact]
    public void MatchWithNegativeLiteralOverAlias_Compiles()
    {
        // #289: a negative-literal arm (`-10.00`, a UnaryExpr) over a
        // constrained-alias subject must unwrap to `.Value` and emit a valid
        // C# constant pattern. Regression for the alias-unwrap gating.
        AssertEmittedCodeCompiles("""
            module Test.Match

            type Balance: Decimal

            pure Describe(amount: Balance): String
              verify "balances" {
                (-10.00) == "overdrawn"
                (10.00)  == "ok"
              }
            {
              return match amount {
                -10.00 => "overdrawn"
                _      => "ok"
              };
            }
            """);
    }

    [Fact]
    public void MatchWithComparisonOverAliasChain_Compiles()
    {
        // #289: when the match subject is an alias whose base is itself an
        // alias, the relational switch must be lowered over the underlying
        // primitive — `amount.Value.Value`, not the intermediate `Cents`
        // wrapper — or Roslyn rejects the relational pattern. Regression for
        // multi-level alias unwrapping.
        AssertEmittedCodeCompiles("""
            module Test.Match

            type Cents: Integer
            type Amount: Cents

            pure Tier(amount: Amount): String
              verify "tiers" {
                (500) == "high"
                (5)   == "low"
              }
            {
              return match amount {
                >= 100 => "high"
                _      => "low"
              };
            }
            """);
    }

    [Fact]
    public void TableWithComparisonOverAliasChain_Compiles()
    {
        // The decision-table path shares the alias-unwrap logic, so a table
        // input typed by a multi-level alias chain must unwrap the full depth.
        AssertEmittedCodeCompiles("""
            module Test.Table

            type Cents: Integer
            type Amount: Cents

            pure Tier(amount: Amount): String
              verify "tiers" {
                (500) == "high"
                (5)   == "low"
              }
            {
              return table (amount) {
                (>= 100) => "high"
                (_)      => "low"
              };
            }
            """);
    }

    [Fact]
    public void PureFunction_WithReject_Compiles()
    {
        // Use CSharpEmitter.Emit(module) to get the full module output
        // (includes both error and function declarations)
        var source = """
            module Test.F

            error CalcError {
              Overflow
              DivByZero
            }

            pure SafeCalc(x: Integer): Integer
              rejects CalcError
              verify "computes a value" {
                (1) == 1
              }
            {
              reject CalcError.Overflow;
            }
            """;

        // Parse to verify declarations
        var module = TrulicParser.Parse(source);
        Assert.Equal(2, module.Declarations.Count);
        AssertEmittedCodeCompiles(source);
    }

    [Fact]
    public void PureFunction_WithRejectInBody_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.F

            error CalcError {
              Overflow
              DivByZero
            }

            pure SafeCalc(x: Integer): Integer
              rejects CalcError
              verify "computes a value" {
                (1) == 1
              }
            {
              reject CalcError.Overflow;
            }
            """);
    }

    [Fact]
    public void Trait_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Traits

            trait Billable {
              Total: Decimal
            }
            """);
    }

    [Fact]
    public void Tag_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Tags

            tag PII
            tag Encrypted
            """);
    }

    [Fact]
    public void MixedDeclarations_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Mixed
            type Money: Decimal
            union Status { Active }
            trait Auditable { CreatedAt: DateTime }
            error SomeError { Bad(Reason: String) }
            tag Public
            pure Add(a: Integer, b: Integer): Integer
              verify "sums its operands" {
                (2, 3) == 5
              }
            { return a + b; }
            """);
    }

    [Fact]
    public void FullPipeline_SharedExample_Compiles()
    {
        var source = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "examples", "Shared.trulic"));
        AssertEmittedCodeCompiles(source);
    }

    // -----------------------------------------------------------------
    // Full pipeline (parse → analyze → emit → Roslyn compile)
    // -----------------------------------------------------------------

    [Fact]
    public void FullPipeline_AnalyzeAndEmit_MixedModule_Compiles()
    {
        var source = """
            module Test.Pipeline

            type Money: Decimal

            trait Billable {
              Total: Money
            }

            shape Invoice {
              Amount: Money
              Paid: Boolean
              check Amount >= 0.0 rejects InvalidInvoice("Amount must be non-negative")
            }

            error InvoiceError {
              NotFound
              AlreadyPaid
            }

            union InvoiceStatus {
              Draft
              Sent
              Paid(PaidAt: DateTime)
            }

            pure CalculateTotal(qty: Integer, price: Decimal): Decimal
              verify "multiplies quantity by price" {
                (3, 4.00) == 12.00
              }
            {
              return qty * price;
            }

            tag Auditable
            """;

        var module = TrulicParser.Parse(source);
        var result = Analysis.SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);
        AssertEmittedCodeCompiles(source);
    }

    [Fact]
    public void ManifestEmitter_NoVerifyBlocks_ProducesNoManifest()
    {
        var source = """
            module Test.TG

            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """;

        var module = TrulicParser.Parse(source);
        var outputs = ManifestEmitter.Emit(module).ToList();
        Assert.Empty(outputs);
    }

    [Fact]
    public void ParseError_ThrowsParseException()
    {
        Assert.Throws<Syntax.ParseException>(() =>
            TrulicParser.Parse("not valid trulic source"));
    }

    [Fact]
    public void EmptyModule_ProducesNoEmittedFiles()
    {
        var module = TrulicParser.Parse("module Test.Empty");
        var outputs = CSharpEmitter.Emit(module).ToList();
        Assert.Empty(outputs);
    }

    [Fact]
    public void UfcsPureFunction_EmittedCode_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Ufcs

            shape Order {
              Total: Integer

              example Sample {
                Total: 7
              }
            }

            pure GetTotal(order: Order): Integer
              verify "reads the total" {
                (Order.Sample) == 7
              }
            {
              return order.Total;
            }

            pure Process(order: Order): Integer
              verify "processes the order" {
                (Order.Sample) == 7
              }
            {
              return order.GetTotal();
            }
            """);
    }

    // =========================================================================
    // v0.4: Stdlib compilation
    // =========================================================================

    private static readonly string StdlibDir =
        Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static string LoadStdlib(string name) =>
        File.ReadAllText(Path.Combine(StdlibDir, name));

    /// <summary>
    /// Compiles a stdlib extern module's emitted C# together with the host
    /// implementation `.cs` bound by its `impl "…"` clause (ADR-0005). The
    /// emitted partials are unimplemented declarations; without the impl this
    /// would fail to compile — which is exactly the binding the C# compiler
    /// enforces.
    /// </summary>
    private static void AssertExternModuleWithImplCompiles(string trulicName, params string[] implNames)
    {
        var module = TrulicParser.Parse(LoadStdlib(trulicName));

        var analysisErrors = Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        foreach (var impl in implNames)
        {
            var implText = File.ReadAllText(Path.Combine(StdlibDir, impl));
            trees.Add(CSharpSyntaxTree.ParseText(implText, path: impl));
        }

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        RoslynCompilationAssert.NoErrors(compilation, emitted, "Extern module + impl has compilation errors");
    }

    [Fact]
    public void StdlibSecurity_GeneratedCodeWithImpl_Compiles()
    {
        AssertExternModuleWithImplCompiles("Security.trulic", "Security.impl.cs");
    }

    [Fact]
    public void StdlibEncoding_GeneratedCodeWithImpl_Compiles()
    {
        AssertExternModuleWithImplCompiles("Encoding.trulic", "Encoding.impl.cs");
    }

    [Fact]
    public void StdlibMoney_GeneratedCode_Compiles()
    {
        AssertEmittedCodeCompiles(LoadStdlib("Money.trulic"));
    }

    // -----------------------------------------------------------------
    // Rejection composition (same-type auto-propagation)
    // -----------------------------------------------------------------

    [Fact]
    public void SameTypeRejection_AutoPropagation_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.RejectionComposition

            error OrderError {
              EmptyOrder(Reason: String)
              InvalidItem(Reason: String)
            }

            pure ValidateOrder(orderId: String): String
              rejects OrderError
              verify "accepts a non-empty order id" {
                ("ORD-1") == "ORD-1"
              }
            {
              if (orderId == "") {
                reject OrderError.EmptyOrder("No order ID");
              }
              return orderId;
            }

            pure ProcessOrder(orderId: String): String
              rejects OrderError
              verify "passes a valid order through" {
                ("ORD-1") == "ORD-1"
              }
            {
              let validated = ValidateOrder(orderId);
              return validated;
            }
            """);
    }

    [Fact]
    public void SameTypeRejection_ReturnPassthrough_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.RejectionPassthrough

            error CalcError {
              Overflow
            }

            pure Compute(x: Integer): Integer
              rejects CalcError
              verify "returns a positive input" {
                (5) == 5
              }
            {
              if (x <= 0) {
                reject CalcError.Overflow;
              }
              return x;
            }

            pure Run(x: Integer): Integer
              rejects CalcError
              verify "passes a positive input through" {
                (5) == 5
              }
            {
              return Compute(x);
            }
            """);
    }

    // -----------------------------------------------------------------
    // Lambda expressions — verify the emitted C# actually compiles
    // for the collection-intrinsic forms introduced in PR #142.
    // -----------------------------------------------------------------

    [Fact]
    public void Lambda_InMap_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Lambda
            pure Transform(items: List<Integer>): List<Integer>
              verify "increments each item" {
                ([1, 2]) == [2, 3]
              }
            {
              return items.map(x => x + 1);
            }
            """);
    }

    [Fact]
    public void Lambda_InFilter_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Lambda
            pure Positives(items: List<Integer>): List<Integer>
              verify "keeps positive items" {
                ([1, -1, 2]) == [1, 2]
              }
            {
              return items.filter(x => x > 0);
            }
            """);
    }

    [Fact]
    public void Lambda_UnderscoreDiscardParameter_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Lambda
            pure Zeros(items: List<Int32>): List<Int32>
              verify "zeroes each item" {
                ([1, 2]) == [0, 0]
              }
            {
              return items.map(_ => 0);
            }
            """);
    }

    [Fact]
    public void Lambda_ParameterCollidesWithCSharpKeyword_Compiles()
    {
        // `params` is a C# reserved keyword; the emitter must produce
        // `@params => (@params + 1)` for this to compile at all.
        AssertEmittedCodeCompiles("""
            module Test.Lambda
            pure Shift(items: List<Integer>): List<Integer>
              verify "shifts each item" {
                ([1, 2]) == [2, 3]
              }
            {
              return items.map(params => params + 1);
            }
            """);
    }

    [Fact]
    public void ExtensionMethod_DualCallable_Compiles()
    {
        // Verify that the generated code can be called both as a static method
        // (XFunctions.Fn(obj)) and as an extension method (obj.Fn()).
        const string trulicSource = """
            module Test.Ext

            shape Order {
              Total: Integer
            }

            pure GetTotal(order: Order): Integer {
              return order.Total;
            }
            """;

        var module = TrulicParser.Parse(trulicSource);
        var emitted = CSharpEmitter.Emit(module).ToList();

        Assert.NotEmpty(emitted);

        // Host file that exercises both calling conventions
        const string hostSource = """
            using Test.Ext;

            var order = new Order(42);
            long r1 = ExtFunctions.GetTotal(order);
            long r2 = order.GetTotal();
            """;

        var allTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(CSharpSyntaxTree.ParseText(hostSource, path: "Host.cs"))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            allTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));

        RoslynCompilationAssert.NoErrors(compilation, emitted, "Dual-callable extension method test failed");
    }

    [Fact]
    public void ContextualFunction_DualCallable_WithCapabilityInjection_Compiles()
    {
        // Companion to ExtensionMethod_DualCallable_Compiles: a contextual
        // function's trailing capability params (Moment, Seed, CauseId) must
        // remain callable from a C# host through every combination of
        //   {static, extension} × {omitted, positional, named}
        // capability injection. This closes the gap where the PR only
        // string-asserted the `this` modifier for contextual functions.
        const string trulicSource = """
            module Test.Ctx

            shape Order {
              Total: Integer
            }

            contextual Process(order: Order): Integer
              using [Moment, Seed]
            {
              return order.Total;
            }
            """;

        var module = TrulicParser.Parse(trulicSource);
        var emitted = CSharpEmitter.Emit(module).ToList();

        Assert.NotEmpty(emitted);

        const string hostSource = """
            using System;
            using Test.Ctx;

            var order = new Order(42);
            var now = DateTimeOffset.UtcNow;
            ulong seed = 7UL;

            // Static form, capabilities omitted (defaults to null).
            long r1 = CtxFunctions.Process(order);
            // Static form, capabilities passed positionally.
            long r2 = CtxFunctions.Process(order, now, seed);
            // Static form, capabilities passed by name.
            long r3 = CtxFunctions.Process(order, moment: now, seed: seed);
            // Extension form, capabilities omitted.
            long r4 = order.Process();
            // Extension form, capabilities passed positionally.
            long r5 = order.Process(now, seed);
            // Extension form, capabilities passed by name.
            long r6 = order.Process(moment: now, seed: seed);
            """;

        var allTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(CSharpSyntaxTree.ParseText(hostSource, path: "Host.cs"))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            allTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));

        RoslynCompilationAssert.NoErrors(compilation, emitted, "Contextual dual-callable test failed");
    }

    // =========================================================================
    // Entity declarations — identity-based equality
    // =========================================================================

    [Fact]
    public void Entity_ConventionalId_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Entities

            union OrderStatus {
              Draft
              Confirmed
              Paid
            }

            entity Order {
              Id: Uuid
              Status: OrderStatus
            }
            """);
    }

    [Fact]
    public void Entity_ConventionalEntityNameId_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Entities

            entity User {
              UserId: Uuid
              Email: String
            }
            """);
    }

    [Fact]
    public void Entity_ExplicitSingleIdentity_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Entities

            entity Customer(Email) {
              Email: String
              Name: String
            }
            """);
    }

    [Fact]
    public void Entity_ExplicitCompositeKey_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Entities

            entity Enrollment(StudentId, CourseId) {
              StudentId: Uuid
              CourseId: Uuid
              Grade: Option<String>
            }
            """);
    }

    [Fact]
    public void Entity_WithTrait_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Entities

            trait Billable {
              Total: Decimal
            }

            entity Order : Billable {
              Id: Uuid
              Total: Decimal
            }
            """);
    }

    [Fact]
    public void Entity_WithTransitions_Compiles()
    {
        AssertEmittedCodeCompiles("""
            module Test.Entities

            union OrderStatus {
              Draft
              Confirmed
            }

            entity Order {
              Id: Uuid
              Status: OrderStatus

              transitions on Status {
                Confirm() {
                  Draft => Confirmed
                }
              }
            }
            """);
    }

    // =========================================================================
    // Projections — the reducer must emit structurally valid C#
    // =========================================================================

    [Fact]
    public void Projection_EmittedCode_Compiles()
    {
        // Standalone projection fixture: a state shape with primitive-only
        // fields so the reducer's Initial / Apply output is exercised without
        // depending on constrained-alias coercion (tracked separately in #258).
        AssertEmittedCodeCompiles("""
            module Test.Projections

            union MyEvent {
              Created(At: DateTime)
              Updated(At: DateTime)
            }

            shape Counter {
              Count: Integer
              Label: String
            }

            projection Counter handles MyEvent {
              init {
                Count: 0,
                Label: "",
              }

              when Created(evt) {
                return state with { Count: state.Count + 1 };
              }

              when Updated(evt) {
                return state;
              }

              verify "increments on Created" {
                [ MyEvent.Created { At: "2026-01-01T00:00:00Z" } ] is { Count: 1 }
              }
            }
            """);
    }

    // =========================================================================
    // Multi-module emitted C# — cross-module references must compile as a set
    // =========================================================================

    private static readonly string ExamplesDir =
        Path.Combine(AppContext.BaseDirectory, "examples");

    /// <summary>
    /// Emits every module of a multi-module example set together (so
    /// cross-module function and type references are resolved against the
    /// real declaring modules) and feeds the combined output to Roslyn. This
    /// is the coverage <see cref="CodeGenCompilationTests"/> previously
    /// lacked — every other case here compiles a single module standalone.
    /// </summary>
    private static void AssertExampleSetCompiles(string targetFile, params string[] dependencyFiles)
    {
        var modules = dependencyFiles.Append(targetFile)
            .Select(f => TrulicParser.Parse(File.ReadAllText(Path.Combine(ExamplesDir, f))))
            .ToList();

        var analysisErrors = Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (diagnostics.Count > 0)
        {
            var errors = string.Join(Environment.NewLine,
                diagnostics.Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail($"Emitted multi-module code has compilation errors:\n{errors}\n\nGenerated sources:\n{sources}");
        }
    }

    [Fact]
    public void MultiModule_FunctionImports_EmittedCode_Compiles()
    {
        // Cross-module function calls (both the bare and alias-qualified
        // forms) must qualify with the imported module's `<Module>Functions`
        // class — see #255.
        AssertExampleSetCompiles("FunctionImports.trulic", "Shared.trulic");
    }

    public static IEnumerable<object[]> MultiModuleExampleSets()
    {
        yield return ["Core.trulic", new[] { "Shared.trulic" }];
        // EventsAndProjections implements Examples.Core's Billable trait, so
        // its minimal compilation set includes Core.
        yield return ["EventsAndProjections.trulic", new[] { "Shared.trulic", "Core.trulic" }];
        yield return ["Governance.trulic", new[] { "Shared.trulic" }];
        yield return ["AdvancedPatterns.trulic", new[] { "Shared.trulic" }];
    }

    [Theory]
    [MemberData(nameof(MultiModuleExampleSets))]
    public void MultiModule_ExampleSet_EmittedCode_Compiles(string targetFile, string[] dependencyFiles)
        => AssertExampleSetCompiles(targetFile, dependencyFiles);

    [Fact]
    public void MultiModule_FullExamplesCorpus_EmittedCode_Compiles()
    {
        // The whole examples/ directory emitted as one compilation — what
        // `compile verify --input examples` does. Pair-wise sets miss the
        // case where a trait is emitted into the namespace of a module that
        // never imports the trait's type dependencies (e.g. Billable.Total:
        // Money emitted into PropertyVerification, which imports nothing).
        // Relative paths (not bare file names) so the test stays correct if
        // the examples corpus ever gains subdirectories.
        var allFiles = Directory.GetFiles(ExamplesDir, "*.trulic", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(ExamplesDir, p))
            .ToArray();
        Assert.True(allFiles.Length >= 2, "examples/ corpus should contain multiple modules");

        AssertExampleSetCompiles(allFiles[0], allFiles.Skip(1).ToArray());
    }

    [Fact]
    public void MultiModule_ExternReturningImportedErrorType_EmittedCode_Compiles()
    {
        // An extern in one module returning Result<_, SharedError> where
        // SharedError is declared in another module: the extern wrapper emits
        // SharedError.Unexpected(...), so the declaring module's generated
        // class must gain the injected variant or the set fails to compile.
        var errorsModule = TrulicParser.Parse("""
            module Lib.Errors

            error SharedError {
              Bad(Reason: String)
            }
            """);
        var externModule = TrulicParser.Parse("""
            extern module Lib.Ext impl "Ext.impl.cs"

            import Lib.Errors

            public extern Decode(text: String): Result<Bytes, SharedError>
            """);

        var modules = new List<Trulic.Compiler.Ast.ModuleDecl> { errorsModule, externModule };

        var analysisErrors = Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        // Host implementation for the extern partial — required for the
        // partial method declaration to compile.
        trees.Add(CSharpSyntaxTree.ParseText("""
            using System;
            using Trulic.Runtime;
            using Lib.Errors;
            namespace Lib.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<byte[], SharedError> Decode__Impl(string text) =>
                    throw new FormatException("not implemented");
            }
            """, path: "Ext.impl.cs"));

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (diagnostics.Count > 0)
        {
            var compileErrors = string.Join(Environment.NewLine,
                diagnostics.Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail($"Emitted multi-module code has compilation errors:\n{compileErrors}\n\nGenerated sources:\n{sources}");
        }
    }

    [Fact]
    public void FullPipeline_PropertyVerificationExample_Compiles()
    {
        // PropertyVerification.trulic is self-contained (no imports), but
        // its proof and conjecture blocks still need to round-trip through
        // semantic analysis and codegen without producing invalid C#.
        var source = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "examples", "PropertyVerification.trulic"));
        AssertEmittedCodeCompiles(source);
    }

    [Fact]
    public void MultiModule_NamespacePrefixes_EmittedCode_Compiles()
    {
        // #306: a library module pinned with a file-level `namespace` clause,
        // a consumer picking up a project-wide `namespace_prefix`, and a
        // cross-module call between them. The emitted set must compile —
        // namespace lines, `using` directives, and qualified Functions
        // references all have to agree on the resolved emit namespaces.
        var shared = TrulicParser.Parse("""
            module Lib.Shared
            namespace Acme.Platform

            shape Money {
              Amount: Decimal
              Currency: String
            }

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer
              verify "passes through in-range values" {
                (5, 0, 100) == 5
              }
            {
              if (value < min) { return min; }
              return value;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App.Orders

            import Lib.Shared as Shared { Money, Clamp }

            shape Order {
              Id: String
              Total: Money
            }

            pure Normalize(raw: Integer): Integer
              verify "clamps below minimum" {
                (-5) == 0
              }
            {
              return Shared.Clamp(raw, 0, 100);
            }
            """);

        var modules = new List<Trulic.Compiler.Ast.ModuleDecl> { shared, consumer };

        var analysisErrors = Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        // The consumer module gets its prefix from trulic.json.
        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme.Apps");

        var emitted = modules
            .SelectMany(m => CSharpEmitter.Emit(m, modules, config: config))
            .ToList();
        Assert.NotEmpty(emitted);

        var combined = string.Join("\n", emitted.Select(e => e.SourceText));
        Assert.Contains("namespace Acme.Platform.Lib.Shared;", combined);
        Assert.Contains("namespace Acme.Apps.App.Orders;", combined);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (diagnostics.Count > 0)
        {
            var errors = string.Join(Environment.NewLine,
                diagnostics.Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail($"Emitted multi-module code has compilation errors:\n{errors}\n\nGenerated sources:\n{sources}");
        }
    }
}
