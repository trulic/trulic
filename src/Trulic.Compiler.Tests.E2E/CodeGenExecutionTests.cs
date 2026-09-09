using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Parses Trulic source, emits C#, compiles it to an in-memory assembly,
/// loads it, and invokes the generated methods. This is a stronger guarantee
/// than <see cref="CodeGenCompilationTests"/>: it proves the generated code
/// not only compiles but produces the expected runtime results.
/// </summary>
public class CodeGenExecutionTests
{
    private static Assembly CompileToAssembly(string trulicSource, params string[] csharpSources)
    {
        var module = TrulicParser.Parse(trulicSource);
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        syntaxTrees.AddRange(
            csharpSources.Select((source, index) =>
                CSharpSyntaxTree.ParseText(source, path: $"Impl{index}.cs")));

        var compilation = CSharpCompilation.Create(
            "TrulicExecTest_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    private static MethodInfo GetFunction(Assembly asm, string moduleName, string functionName)
    {
        var className = moduleName.Split('.').Last() + "Functions";
        var fullTypeName = $"{moduleName}.{className}";
        var type = asm.GetType(fullTypeName)
            ?? throw new InvalidOperationException($"Type '{fullTypeName}' not found in emitted assembly");
        return type.GetMethod(functionName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{functionName}' not found on '{fullTypeName}'");
    }

    // -----------------------------------------------------------------
    // ADR-0011 (#452): capability params are required host-supplied values —
    // codegen injects no default, and a supplied value flows through verbatim.
    // -----------------------------------------------------------------

    [Fact]
    public void ContextualFunction_CapabilityParam_IsRequiredNonNullable()
    {
        var asm = CompileToAssembly("""
            module Test.Cap
            contextual Stamp(): Instant
              using [Moment]
            {
              return Moment;
            }
            """);

        var method = GetFunction(asm, "Test.Cap", "Stamp");
        var momentParam = Assert.Single(method.GetParameters());

        // ADR-0011 (#452): the capability is a required, non-nullable
        // parameter — the host must supply it. No optional default, no
        // Nullable<T> shape, so omission is a C# compile error at the call
        // site instead of a silently injected UtcNow.
        Assert.Equal(typeof(DateTimeOffset), momentParam.ParameterType);
        Assert.False(momentParam.IsOptional,
            "Capability parameters must not be optional — the host owns the default policy.");
        Assert.False(momentParam.HasDefaultValue);
    }

    [Fact]
    public void ContextualFunction_ProvidedMoment_IsUsedVerbatim()
    {
        var asm = CompileToAssembly("""
            module Test.Cap
            contextual Stamp(): Instant
              using [Moment]
            {
              return Moment;
            }
            """);

        var method = GetFunction(asm, "Test.Cap", "Stamp");
        var explicitMoment = new DateTimeOffset(2026, 1, 20, 12, 0, 0, TimeSpan.Zero);

        // A supplied value flows through unchanged — the default is only for
        // the omitted case (this is what keeps verification deterministic).
        var result = (DateTimeOffset)method.Invoke(null, new object?[] { explicitMoment })!;

        Assert.Equal(explicitMoment, result);
    }

    // -----------------------------------------------------------------
    // Lambda collection intrinsics — verify runtime behavior, not just
    // that the emitted C# compiles.
    // -----------------------------------------------------------------

    [Fact]
    public void Lambda_InMap_TransformsEachElement()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Transform(items: List<Int32>): List<Int32>
            {
              return items.map(x => x + 1);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Transform");
        var input = TrulicList.Of(1, 2, 3);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(2, 3, 4), result);
    }

    [Fact]
    public void Lambda_InFilter_KeepsMatchingElements()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Positives(items: List<Int32>): List<Int32>
            {
              return items.filter(x => x > 0);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Positives");
        var input = TrulicList.Of(-1, 0, 1, 2, -3, 4);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(1, 2, 4), result);
    }

    [Fact]
    public void Lambda_UnderscoreDiscardParameter_IgnoresInput()
    {
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Zeros(items: List<Int32>): List<Int32>
            {
              return items.map(_ => 0);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Zeros");
        var input = TrulicList.Of(5, 10, 15);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(0, 0, 0), result);
    }

    [Fact]
    public void ThrowingExternImpl_ReturnsExternFaultError_InsteadOfThrowing()
    {
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            public extern Sha256(data: Bytes): Bytes
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial TrulicBytes Sha256__Impl(TrulicBytes data) =>
                    throw new InvalidOperationException("boom");
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "Sha256");
        var result = method.Invoke(null, [Trulic.Runtime.TrulicBytes.Empty])!;

        Assert.True((bool)PropertyOf(result, "IsError")!);
        var error = PropertyOf(result, "Error")!;
        Assert.Equal("Unexpected", error.GetType().Name);
        Assert.Equal("Test.Ext.Sha256", PropertyOf(error, "Extern"));
        Assert.Contains("InvalidOperationException", (string)PropertyOf(error, "ExceptionType")!);
        Assert.Equal("boom", PropertyOf(error, "Detail"));
    }

    [Fact]
    public void ThrowingResultExternImpl_ReturnsInjectedUnexpectedVariant()
    {
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            error DecodeError {
              Bad(Position: Int32)
            }

            public extern FromHex(text: String): Result<Bytes, DecodeError>
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<TrulicBytes, DecodeError> FromHex__Impl(string text) =>
                    throw new FormatException("bad hex");
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "FromHex");
        var result = method.Invoke(null, ["0g"])!;

        Assert.True((bool)PropertyOf(result, "IsError")!);
        var error = PropertyOf(result, "Error")!;
        Assert.Equal("Unexpected", error.GetType().Name);
        Assert.Equal("Test.Ext.FromHex", PropertyOf(error, "Extern"));
        Assert.Contains("FormatException", (string)PropertyOf(error, "ExceptionType")!);
        Assert.Equal("bad hex", PropertyOf(error, "Detail"));
    }

    [Fact]
    public void ExternWithCheckClause_RejectsBelowFloor_AndRunsImplAboveIt()
    {
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            error HashError {
              WeakSalt(ActualLength: Int32, MinimumLength: Int32)
            }

            public extern Derive(password: String, salt: Bytes): Result<String, HashError>
              check salt.length >= 8 rejects HashError.WeakSalt(salt.length, 8)
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<string, HashError> Derive__Impl(string password, TrulicBytes salt) =>
                    Result.Ok<string, HashError>(password + ":" + salt.Length);
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "Derive");

        // Below the floor: the guard rejects before the impl runs.
        var rejected = method.Invoke(null, ["pw", Trulic.Runtime.TrulicBytes.From(new byte[4])])!;
        Assert.True((bool)PropertyOf(rejected, "IsError")!);
        var error = PropertyOf(rejected, "Error")!;
        Assert.Equal("WeakSalt", error.GetType().Name);
        Assert.Equal(4, PropertyOf(error, "ActualLength"));
        Assert.Equal(8, PropertyOf(error, "MinimumLength"));

        // At the floor: the impl executes normally.
        var accepted = method.Invoke(null, ["pw", Trulic.Runtime.TrulicBytes.From(new byte[8])])!;
        Assert.True((bool)PropertyOf(accepted, "IsOk")!);
        Assert.Equal("pw:8", PropertyOf(accepted, "Value"));
    }

    [Fact]
    public void ExternWithCheckClause_ThrowingImpl_StillMapsToUnexpected()
    {
        // Checks must not disturb the exception boundary: an impl throw is
        // still converted to the injected Unexpected variant.
        var asm = CompileToAssembly("""
            extern module Test.Ext impl "Ext.impl.cs"

            error HashError {
              WeakSalt(ActualLength: Int32, MinimumLength: Int32)
            }

            public extern Derive(password: String, salt: Bytes): Result<String, HashError>
              check salt.length >= 8 rejects HashError.WeakSalt(salt.length, 8)
            """, """
            using System;
            using Trulic.Runtime;
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial Result<string, HashError> Derive__Impl(string password, TrulicBytes salt) =>
                    throw new InvalidOperationException("boom");
            }
            """);

        var method = GetFunction(asm, "Test.Ext", "Derive");
        var result = method.Invoke(null, ["pw", Trulic.Runtime.TrulicBytes.From(new byte[8])])!;

        Assert.True((bool)PropertyOf(result, "IsError")!);
        var error = PropertyOf(result, "Error")!;
        Assert.Equal("Unexpected", error.GetType().Name);
        Assert.Equal("boom", PropertyOf(error, "Detail"));
    }

    [Fact]
    public void Lambda_ParameterCollidesWithCSharpKeyword_RunsCorrectly()
    {
        // `params` collides with a C# reserved keyword; the emitter must
        // escape it as `@params` in *both* the parameter position and every
        // reference inside the body for the generated code to run.
        var asm = CompileToAssembly("""
            module Test.Lambda
            pure Shift(items: List<Int32>): List<Int32>
            {
              return items.map(params => params + 1);
            }
            """);

        var method = GetFunction(asm, "Test.Lambda", "Shift");
        var input = TrulicList.Of(10, 20, 30);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(11, 21, 31), result);
    }

    // -----------------------------------------------------------------
    // UFCS — verify the rewrite produces runnable C#, not just
    // compilable C#. The `CodeGenCompilationTests` suite only checks
    // that emitted code compiles; these cases pin down argument order
    // and that the rewrite fires inside nested AST positions.
    // -----------------------------------------------------------------

    [Fact]
    public void Ufcs_SingleArgument_PassesReceiverAsFirstArg()
    {
        var asm = CompileToAssembly("""
            module Test.Ufcs
            pure Double(n: Int32): Int32 { return n * 2; }
            pure Run(x: Int32): Int32 {
              return x.Double();
            }
            """);

        var method = GetFunction(asm, "Test.Ufcs", "Run");
        var result = (int)method.Invoke(null, [21])!;

        Assert.Equal(42, result);
    }

    [Fact]
    public void Ufcs_ExtraArgument_PreservesArgumentOrder()
    {
        // Receiver must become the *first* argument; the explicit `(y)`
        // argument must follow. Swapping them would still compile but
        // produce the wrong answer for non-commutative functions.
        var asm = CompileToAssembly("""
            module Test.Ufcs
            pure Subtract(a: Int32, b: Int32): Int32 { return a - b; }
            pure Run(x: Int32, y: Int32): Int32 {
              return x.Subtract(y);
            }
            """);

        var method = GetFunction(asm, "Test.Ufcs", "Run");
        var result = (int)method.Invoke(null, [10, 3])!;

        Assert.Equal(7, result);
    }

    [Fact]
    public void Ufcs_InsideConstructExpr_RunsCorrectly()
    {
        // Regression guard for the ConstructExpr traversal gap: the
        // rewriter must descend into `Box { Value: i.Triple() }` so
        // that the emitted C# constructs the shape with the transformed
        // value, not with a literal method call on an int.
        var asm = CompileToAssembly("""
            module Test.Ufcs
            shape Box { Value: Int32 }
            pure Triple(n: Int32): Int32 { return n * 3; }
            pure Make(i: Int32): Box {
              return Box { Value: i.Triple() };
            }
            """);

        var method = GetFunction(asm, "Test.Ufcs", "Make");
        var box = method.Invoke(null, [4])!;
        var value = (int)box.GetType().GetProperty("Value")!.GetValue(box)!;

        Assert.Equal(12, value);
    }

    // -----------------------------------------------------------------
    // Transitions — the emitter produces a `<Shape>Transitions` class of
    // static `Result`-returning methods. Compilation tests only prove
    // these build; here each transition outcome (valid move, invalid
    // source state, failing guard) is executed and its result inspected.
    // -----------------------------------------------------------------

    private const string TransitionSpec = """
        module Test.Trans

        union Light {
          Red
          Green
        }

        error AccessError {
          WrongPin
        }

        shape Signal {
          State: Light

          transitions on State {
            Go() {
              Red => Green
            }
          }
        }

        shape Vault {
          State: Light
          Pin: Int32

          transitions on State {
            Open(attempt: Int32) {
              Red => Green
                check attempt == Pin rejects AccessError.WrongPin
                  because "the attempt must match the stored pin"
            }
          }
        }
        """;

    private const string TransitionMultipleChecksSpec = """
        module Test.TransChecks

        union DocStatus {
          Draft
          Published
        }

        error DocError {
          BadTitle
          BadBody
        }

        shape Doc {
          Title: String
          Body: String
          State: DocStatus

          transitions on State {
            Publish() {
              Draft => Published
                check Title != "" rejects DocError.BadTitle
                check Body != "" rejects DocError.BadBody
            }
          }
        }
        """;

    private const string TransitionDeepWithSpec = """
        module Test.TransDeep

        union Light {
          Red
          Green
        }

        shape Leaf {
          Note: String
        }

        shape Nested {
          Leaf: Leaf
        }

        shape Outer {
          State: Light
          Nested: Nested

          transitions on State {
            Complete() {
              Red => Green
                with { Nested.Leaf.Note: "done" }
            }
          }
        }
        """;

    [Fact]
    public void Transition_FromValidSourceState_MovesToTargetState()
    {
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var signal = EmittedType(asm, "Test.Trans.Signal");

        var redSignal = Activator.CreateInstance(signal, StaticMember(light, "Red"));
        var result = InvokeStatic(EmittedType(asm, "Test.Trans.SignalTransitions"), "Go", redSignal)!;

        Assert.True((bool)PropertyOf(result, "IsOk")!);
        var next = PropertyOf(result, "Value")!;
        Assert.Equal(StaticMember(light, "Green"), PropertyOf(next, "State"));
    }

    [Fact]
    public void Transition_FromInvalidSourceState_IsRejected()
    {
        // `Go` only declares `Red => Green`; invoked on a `Green` signal it
        // must fall through to the `_ => Error` arm rather than silently
        // producing a state.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var signal = EmittedType(asm, "Test.Trans.Signal");

        var greenSignal = Activator.CreateInstance(signal, StaticMember(light, "Green"));
        var result = InvokeStatic(EmittedType(asm, "Test.Trans.SignalTransitions"), "Go", greenSignal)!;

        Assert.False((bool)PropertyOf(result, "IsOk")!);
    }

    [Fact]
    public void Transition_WithGuard_RejectsWhenCheckFails_AndPassesWhenCheckHolds()
    {
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var vault = EmittedType(asm, "Test.Trans.Vault");
        var transitions = EmittedType(asm, "Test.Trans.VaultTransitions");

        var locked = Activator.CreateInstance(vault, StaticMember(light, "Red"), 1234);

        var wrong = InvokeStatic(transitions, "Open", locked, 9999)!;
        Assert.False((bool)PropertyOf(wrong, "IsOk")!);

        var right = InvokeStatic(transitions, "Open", locked, 1234)!;
        Assert.True((bool)PropertyOf(right, "IsOk")!);
        Assert.Equal(StaticMember(light, "Green"), PropertyOf(PropertyOf(right, "Value")!, "State"));
    }

    [Fact]
    public void Transition_WithMultipleGuards_EnforcesEveryCheckInOrder()
    {
        var asm = CompileToAssembly(TransitionMultipleChecksSpec);
        var status = EmittedType(asm, "Test.TransChecks.DocStatus");
        var doc = EmittedType(asm, "Test.TransChecks.Doc");
        var docError = EmittedType(asm, "Test.TransChecks.DocError");
        var transitions = EmittedType(asm, "Test.TransChecks.DocTransitions");
        var draft = StaticMember(status, "Draft");

        // Assert the whole guard mapping, not just the regression path: an
        // empty title trips the first guard, a present title with an empty
        // body trips the second, and both present succeeds. The first failing
        // check wins even when a later one would also fail.
        var noTitle = InvokeStatic(transitions, "Publish",
            Activator.CreateInstance(doc, "", "", draft))!;
        Assert.False((bool)PropertyOf(noTitle, "IsOk")!);
        var titleError = PropertyOf(noTitle, "Error")!;
        Assert.IsAssignableFrom(docError, titleError);
        Assert.Equal("BadTitle", titleError.GetType().Name);

        var noBody = InvokeStatic(transitions, "Publish",
            Activator.CreateInstance(doc, "Title", "", draft))!;
        Assert.False((bool)PropertyOf(noBody, "IsOk")!);
        var bodyError = PropertyOf(noBody, "Error")!;
        Assert.IsAssignableFrom(docError, bodyError);
        Assert.Equal("BadBody", bodyError.GetType().Name);

        var ok = InvokeStatic(transitions, "Publish",
            Activator.CreateInstance(doc, "Title", "Body", draft))!;
        Assert.True((bool)PropertyOf(ok, "IsOk")!);
        Assert.Equal(StaticMember(status, "Published"),
            PropertyOf(PropertyOf(ok, "Value")!, "State"));
    }

    [Fact]
    public void Transition_WithDeepWithUpdate_UpdatesNestedLeaf()
    {
        var asm = CompileToAssembly(TransitionDeepWithSpec);
        var light = EmittedType(asm, "Test.TransDeep.Light");
        var leaf = EmittedType(asm, "Test.TransDeep.Leaf");
        var nested = EmittedType(asm, "Test.TransDeep.Nested");
        var outer = EmittedType(asm, "Test.TransDeep.Outer");
        var transitions = EmittedType(asm, "Test.TransDeep.OuterTransitions");

        var originalLeaf = Activator.CreateInstance(leaf, "todo");
        var originalNested = Activator.CreateInstance(nested, originalLeaf);
        var originalOuter = Activator.CreateInstance(outer, StaticMember(light, "Red"), originalNested);
        var result = InvokeStatic(transitions, "Complete", originalOuter)!;

        Assert.True((bool)PropertyOf(result, "IsOk")!);
        var next = PropertyOf(result, "Value")!;
        Assert.Equal(StaticMember(light, "Green"), PropertyOf(next, "State"));
        Assert.Equal("done", PropertyOf(PropertyOf(PropertyOf(next, "Nested")!, "Leaf")!, "Note"));
    }

    [Fact]
    public void Transition_GuardFailure_ReturnsTypedDomainError_NotObjectOrString()
    {
        // #415: a failing guard returns the declared error union typed, not a
        // boxed `object`. The error is the AccessError.WrongPin variant.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var vault = EmittedType(asm, "Test.Trans.Vault");
        var accessError = EmittedType(asm, "Test.Trans.AccessError");
        var transitions = EmittedType(asm, "Test.Trans.VaultTransitions");

        var locked = Activator.CreateInstance(vault, StaticMember(light, "Red"), 1234);
        var wrong = InvokeStatic(transitions, "Open", locked, 9999)!;

        var error = PropertyOf(wrong, "Error")!;
        Assert.IsAssignableFrom(accessError, error);   // typed as the declared union, not object
        Assert.Equal("WrongPin", error.GetType().Name);
    }

    [Fact]
    public void Transition_InvalidState_OnRejectingBlock_ReturnsInjectedTypedInvalidState()
    {
        // #415: the invalid-state fallback is a typed InvalidState variant
        // injected into the block's declared union — not the old magic string.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var vault = EmittedType(asm, "Test.Trans.Vault");
        var accessError = EmittedType(asm, "Test.Trans.AccessError");
        var transitions = EmittedType(asm, "Test.Trans.VaultTransitions");

        // Open declares only `Red => Green`; invoked on a Green vault it falls
        // through to invalid-state.
        var open = Activator.CreateInstance(vault, StaticMember(light, "Green"), 1234);
        var result = InvokeStatic(transitions, "Open", open, 1234)!;

        Assert.False((bool)PropertyOf(result, "IsOk")!);
        var error = PropertyOf(result, "Error")!;
        Assert.IsAssignableFrom(accessError, error);
        Assert.Equal("InvalidState", error.GetType().Name);
    }

    [Fact]
    public void Transition_InvalidState_OnNonRejectingBlock_ReturnsRuntimeInvalidStateError()
    {
        // #415: a block with no domain rejection uses the runtime
        // InvalidStateError as its typed error channel, never `object`/string.
        var asm = CompileToAssembly(TransitionSpec);
        var light = EmittedType(asm, "Test.Trans.Light");
        var signal = EmittedType(asm, "Test.Trans.Signal");

        var greenSignal = Activator.CreateInstance(signal, StaticMember(light, "Green"));
        var result = InvokeStatic(EmittedType(asm, "Test.Trans.SignalTransitions"), "Go", greenSignal)!;

        Assert.False((bool)PropertyOf(result, "IsOk")!);
        var error = PropertyOf(result, "Error")!;
        Assert.IsAssignableFrom<InvalidStateError>(error);
        Assert.Equal("InvalidState", error.GetType().Name);
    }

    // -----------------------------------------------------------------
    // Cross-module traits — a trait declared in one module, implemented in
    // another, and consumed polymorphically. Expressible in emitted C# only
    // because the trait interface is emitted exactly once, in its declaring
    // module's namespace (#255): per-namespace copies would make the
    // implementing shape and the trait-typed parameter incompatible CLR types.
    // -----------------------------------------------------------------

    private static Assembly CompileModulesToAssembly(params string[] trulicSources)
    {
        var modules = trulicSources.Select(TrulicParser.Parse).ToList();

        // The analyzer is the gate that admits cross-module trait usage;
        // run it so the test exercises the same path `compile verify` does.
        var analysis = Analysis.SemanticAnalyzer.Analyze(modules);
        var analysisErrors = analysis.Diagnostics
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
            "TrulicExecTest_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    [Fact]
    public void CrossModuleTrait_ShapeFromImportingModule_FlowsThroughTraitTypedFunction()
    {
        var asm = CompileModulesToAssembly(
            """
            module Lib.Billing

            trait Billable {
              Total: Decimal
            }

            shape Subscription : Billable {
              Plan: String
              Total: Decimal

              example Basic {
                Plan: "basic"
                Total: 10.00
              }
            }

            pure ApplyDiscount(item: Billable, rate: Decimal): Decimal
              verify "10% off a subscription" {
                (Subscription.Basic, 0.10) == 9.00
              }
            {
              return item.Total * (1.0 - rate);
            }
            """,
            """
            module App.Invoicing

            import Lib.Billing

            shape Invoice : Billable {
              Number: String
              Total: Decimal

              example Sample {
                Number: "INV-1"
                Total: 100.00
              }
            }

            pure DiscountedTotal(invoice: Invoice, rate: Decimal): Decimal
              verify "10% off an invoice" {
                (Invoice.Sample, 0.10) == 90.00
              }
            {
              return ApplyDiscount(invoice, rate);
            }
            """);

        // Both modules see one IBillable: the implementing shape's interface
        // is the same CLR type as the trait-typed parameter.
        var billable = EmittedType(asm, "Lib.Billing.IBillable");
        var invoiceType = EmittedType(asm, "App.Invoicing.Invoice");
        Assert.True(billable.IsAssignableFrom(invoiceType));

        var invoice = Activator.CreateInstance(invoiceType, "INV-1", 100.00m);

        // Cross-module call: App.Invoicing's function passes its own shape to
        // Lib.Billing's trait-typed function.
        var viaConsumer = GetFunction(asm, "App.Invoicing", "DiscountedTotal").Invoke(null, [invoice, 0.10m]);
        Assert.Equal(90.00m, viaConsumer);

        // Direct polymorphic call into the declaring module.
        var direct = GetFunction(asm, "Lib.Billing", "ApplyDiscount").Invoke(null, [invoice, 0.50m]);
        Assert.Equal(50.00m, direct);
    }

    // -----------------------------------------------------------------
    // Projections — the emitter produces a `<Name>Projection` reducer with
    // `Initial` and `Apply`. These execute the fold so a handler that
    // mis-accumulates is caught, not merely a non-compiling reducer.
    // -----------------------------------------------------------------

    private const string ProjectionSpec = """
        module Test.Proj

        union CountEvent {
          Incremented(By: Int32)
          Reset
        }

        shape Counter {
          Total: Int32
        }

        projection Counter handles CountEvent {
          init {
            Total: 0,
          }

          when Incremented(evt) {
            return state with { Total: state.Total + evt.By };
          }

          when Reset(evt) {
            return state with { Total: 0 };
          }
        }
        """;

    [Fact]
    public void Projection_Initial_UsesDeclaredInitState()
    {
        var asm = CompileToAssembly(ProjectionSpec);
        var initial = StaticMember(EmittedType(asm, "Test.Proj.CounterProjection"), "Initial")!;

        Assert.Equal(0, PropertyOf(initial, "Total"));
    }

    [Fact]
    public void Projection_Apply_FoldsEventSequenceIntoState()
    {
        var asm = CompileToAssembly(ProjectionSpec);
        var projection = EmittedType(asm, "Test.Proj.CounterProjection");
        var countEvent = EmittedType(asm, "Test.Proj.CountEvent");

        object Apply(object state, object @event) => InvokeStatic(projection, "Apply", state, @event)!;
        object Incremented(int by) => InvokeStatic(countEvent, "Incremented", by)!;

        var state = StaticMember(projection, "Initial")!;
        state = Apply(state, Incremented(5));
        state = Apply(state, Incremented(3));
        Assert.Equal(8, PropertyOf(state, "Total"));

        state = Apply(state, StaticMember(countEvent, "Reset")!);
        Assert.Equal(0, PropertyOf(state, "Total"));
    }

    [Fact]
    public void ProjectionHandler_PreservesGenericPayloadTypeForIntrinsics()
    {
        var asm = CompileToAssembly("""
            module Test.Payload

            union Event {
              Added(Items: List<Integer>)
            }
            shape State {
              Final: Option<Integer>
            }
            projection State handles Event {
              init { Final: None }
              when Added(evt) {
                return state with { Final: evt.Items.last };
              }
            }
            """);

        var reducer = EmittedType(asm, "Test.Payload.StateProjection");
        var eventType = EmittedType(asm, "Test.Payload.Event");
        var initial = StaticMember(reducer, "Initial")!;
        var added = InvokeStatic(eventType, "Added", TrulicList.Of(1L, 2L, 3L))!;
        var state = InvokeStatic(reducer, "Apply", initial, added)!;
        var final = PropertyOf(state, "Final")!;

        Assert.True((bool)PropertyOf(final, "IsSome")!);
        Assert.Equal(3L, PropertyOf(final, "Value"));
    }

    [Fact]
    public void StringLiteralIntrinsic_RemainsResolvedWhenStringIsShadowed()
    {
        var asm = CompileToAssembly("""
            module Test.StringShadow

            type String: Integer

            pure HasPrefix(): Boolean {
              return "alphabet".startsWith("alpha");
            }
            """);

        Assert.True((bool)GetFunction(asm, "Test.StringShadow", "HasPrefix").Invoke(null, [])!);
    }

    private static Type EmittedType(Assembly asm, string fullName) =>
        asm.GetType(fullName)
        ?? throw new InvalidOperationException($"Type '{fullName}' not found in emitted assembly");

    private static object? InvokeStatic(Type type, string method, params object?[] args)
    {
        var methodInfo = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Static method '{method}' not found on '{type}'");
        return UnwrapReflectionException(() => methodInfo.Invoke(null, args));
    }

    private static object? StaticMember(Type type, string name)
    {
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
        if (field is not null) return UnwrapReflectionException(() => field.GetValue(null));
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Static member '{name}' not found on '{type}'");
        return UnwrapReflectionException(() => property.GetValue(null));
    }

    private static object? PropertyOf(object instance, string name)
    {
        var property = instance.GetType().GetProperty(name)
            ?? throw new InvalidOperationException($"Property '{name}' not found on '{instance.GetType()}'");
        return UnwrapReflectionException(() => property.GetValue(instance));
    }

    /// <summary>
    /// Reflection wraps exceptions thrown by the invoked member in
    /// <see cref="TargetInvocationException"/>; rethrowing the inner
    /// exception with its original stack trace makes a generated-code
    /// failure surface in the test report as the actual exception
    /// rather than a reflection wrapper.
    /// </summary>
    private static object? UnwrapReflectionException(Func<object?> action)
    {
        try
        {
            return action();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw; // unreachable
        }
    }

    // -----------------------------------------------------------------
    // Emitter correctness sweep round-trips (#465, #502): compile AND run
    // the repro shapes, asserting the produced values.
    // -----------------------------------------------------------------

    [Fact]
    public void KeywordNamedBindings_ExecuteCorrectly()
    {
        var asm = CompileToAssembly("""
            module Test.Kw

            pure Handle(event: String): String {
              let lock = event;
              return lock;
            }
            """);

        var method = GetFunction(asm, "Test.Kw", "Handle");
        Assert.Equal("payload", (string)method.Invoke(null, ["payload"])!);
    }

    [Fact]
    public void IntegerLiteralAboveIntRange_ComputesIn64Bits()
    {
        var asm = CompileToAssembly("""
            module Test.Big

            pure Grow(x: Integer): Integer {
              let base = 3000000000;
              return base + x;
            }
            """);

        var method = GetFunction(asm, "Test.Big", "Grow");
        Assert.Equal(3_000_000_001L, (long)method.Invoke(null, [1L])!);
    }

    [Fact]
    public void EmptyListLiteral_ReturnsEmptyTrulicList()
    {
        var asm = CompileToAssembly("""
            module Test.Empty

            pure NoItems(): List<Integer> {
              return [];
            }
            """);

        var method = GetFunction(asm, "Test.Empty", "NoItems");
        var result = (TrulicList<long>)method.Invoke(null, [])!;
        Assert.Equal(0, result.Length);
    }

    [Fact]
    public void ListLiteral_LandsAtDeclared64BitWidth()
    {
        var asm = CompileToAssembly("""
            module Test.Widths

            pure Items(): List<Integer> {
              return [1, 2, 3];
            }
            """);

        var method = GetFunction(asm, "Test.Widths", "Items");
        var result = (TrulicList<long>)method.Invoke(null, [])!;
        Assert.Equal(3, result.Length);
    }

    [Fact]
    public void TwoHeadCalls_EvaluateIndependently()
    {
        var asm = CompileToAssembly("""
            module Test.Heads

            pure SameHead(a: List<Integer>, b: List<Integer>): Boolean {
              return a.head() == b.head();
            }
            """);

        var method = GetFunction(asm, "Test.Heads", "SameHead");
        var xs = TrulicList.Of(1L, 2L);
        var ys = TrulicList.Of(1L, 9L);
        var zs = TrulicList.Of(5L);
        Assert.True((bool)method.Invoke(null, [xs, ys])!);
        Assert.False((bool)method.Invoke(null, [xs, zs])!);
    }

    [Fact]
    public void WithExpressionOperand_ComparesAgainstWithResult()
    {
        // `q == (p with { X: 1 })` — the regrouped emission compared
        // (q == p) first and then applied `with` to a bool.
        var asm = CompileToAssembly("""
            module Test.WithRt

            shape Pt {
              X: Integer
            }

            pure MatchesBumped(p: Pt, q: Pt): Boolean {
              return q == (p with { X: 1 });
            }
            """);

        var ptType = asm.GetType("Test.WithRt.Pt")!;
        var make = (long x) => Activator.CreateInstance(ptType, x)!;
        var method = GetFunction(asm, "Test.WithRt", "MatchesBumped");

        Assert.True((bool)method.Invoke(null, [make(7), make(1)])!);
        Assert.False((bool)method.Invoke(null, [make(7), make(7)])!);
    }

    // -----------------------------------------------------------------
    // #370 — the projection error channel. A projection that declares a
    // `rejects` contract folds as Result<State, E> and SHORT-CIRCUITS on the
    // first rejection: the events after it are never applied.
    // -----------------------------------------------------------------

    private const string ShortCircuitProjection = """
        module Test.Proj

        error FoldError {
          SecondFailed
          ThirdFailed
        }

        union Tick {
          Add(N: Integer)
          Bad
          Worse
        }

        shape Counter {
          Total: Integer
        }

        projection Counter handles Tick rejects FoldError {
          init { Total: 0 }

          when Add(evt) {
            return state with { Total: state.Total + evt.N };
          }

          when Bad(evt) {
            reject FoldError.SecondFailed;
          }

          when Worse(evt) {
            reject FoldError.ThirdFailed;
          }
        }
        """;

    private static object InvokeReplay(Assembly asm, params object[] events)
    {
        var reducer = asm.GetType("Test.Proj.CounterProjection")
            ?? throw new InvalidOperationException("CounterProjection not emitted");
        var eventType = asm.GetType("Test.Proj.Tick")!;
        var replay = reducer.GetMethod("Replay", [typeof(IEnumerable<>).MakeGenericType(eventType)])
            ?? throw new InvalidOperationException("Replay(IEnumerable<Tick>) not emitted");
        var array = Array.CreateInstance(eventType, events.Length);
        for (var i = 0; i < events.Length; i++)
            array.SetValue(events[i], i);
        return replay.Invoke(null, [array])!;
    }

    [Fact]
    public void RejectingProjection_Replay_ShortCircuitsOnTheFirstRejection()
    {
        var asm = CompileToAssembly(ShortCircuitProjection);
        var tick = asm.GetType("Test.Proj.Tick")!;
        var add = (long n) => tick.GetMethod("Add")!.Invoke(null, [n])!;
        var bad = tick.GetField("Bad")!.GetValue(null)!;
        var worse = tick.GetField("Worse")!.GetValue(null)!;

        // 2nd of 3 events rejects: the fold must stop there. If the third were
        // still applied the error would be ThirdFailed, not SecondFailed.
        var outcome = InvokeReplay(asm, add(1), bad, worse);
        var type = outcome.GetType();
        Assert.True((bool)type.GetProperty("IsError")!.GetValue(outcome)!);
        var error = type.GetProperty("Error")!.GetValue(outcome)!;
        Assert.Equal("SecondFailed", error.GetType().Name);
    }

    [Fact]
    public void RejectingProjection_Replay_FoldsEveryEventWhenNoneReject()
    {
        var asm = CompileToAssembly(ShortCircuitProjection);
        var tick = asm.GetType("Test.Proj.Tick")!;
        var add = (long n) => tick.GetMethod("Add")!.Invoke(null, [n])!;

        var outcome = InvokeReplay(asm, add(1), add(10), add(100));
        var type = outcome.GetType();
        Assert.True((bool)type.GetProperty("IsOk")!.GetValue(outcome)!);
        var state = type.GetProperty("Value")!.GetValue(outcome)!;
        Assert.Equal(111L, state.GetType().GetProperty("Total")!.GetValue(state));
    }

    [Fact]
    public void RejectingProjection_Apply_ReturnsResultPerStep()
    {
        var asm = CompileToAssembly(ShortCircuitProjection);
        var reducer = asm.GetType("Test.Proj.CounterProjection")!;
        var tick = asm.GetType("Test.Proj.Tick")!;
        var initial = reducer.GetProperty("Initial")!.GetValue(null)!;
        var apply = reducer.GetMethod("Apply")!;

        var ok = apply.Invoke(null, [initial, tick.GetMethod("Add")!.Invoke(null, [5L])!])!;
        Assert.True((bool)ok.GetType().GetProperty("IsOk")!.GetValue(ok)!);

        var err = apply.Invoke(null, [initial, tick.GetField("Bad")!.GetValue(null)!])!;
        Assert.True((bool)err.GetType().GetProperty("IsError")!.GetValue(err)!);
    }

    [Fact]
    public void TotalProjection_KeepsBareStateSurface_AndGainsReplay()
    {
        // Without a contract the fold stays total: Apply returns the state
        // itself (no Result wrapper) and Replay is the plain left fold.
        var asm = CompileToAssembly("""
            module Test.Total

            union Tick {
              Add(N: Integer)
            }

            shape Counter {
              Total: Integer
            }

            projection Counter handles Tick {
              init { Total: 0 }

              when Add(evt) {
                return state with { Total: state.Total + evt.N };
              }
            }
            """);

        var reducer = asm.GetType("Test.Total.CounterProjection")!;
        var counter = asm.GetType("Test.Total.Counter")!;
        var tick = asm.GetType("Test.Total.Tick")!;
        Assert.Equal(counter, reducer.GetMethod("Apply")!.ReturnType);

        var replay = reducer.GetMethod("Replay", [typeof(IEnumerable<>).MakeGenericType(tick)])!;
        Assert.Equal(counter, replay.ReturnType);

        var add = (long n) => tick.GetMethod("Add")!.Invoke(null, [n])!;
        var events = Array.CreateInstance(tick, 2);
        events.SetValue(add(3), 0);
        events.SetValue(add(4), 1);
        var state = replay.Invoke(null, [events])!;
        Assert.Equal(7L, counter.GetProperty("Total")!.GetValue(state));
    }
}
