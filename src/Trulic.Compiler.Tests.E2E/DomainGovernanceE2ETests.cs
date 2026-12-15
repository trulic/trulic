using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end host proofs with analyzers disabled for:
/// #1762 (example isolation in Debug and Release),
/// #1764 (checked record validated With / private ctors),
/// #1765 (governed records, read models, and standalone unions in same-assembly and external hosts),
/// #1766 (explicit DomainRestorer without ambient state), and
/// #1759 (full Order domain integrity acceptance across Trulic, C#, JSON, and generated docs).
/// </summary>
public sealed class DomainGovernanceE2ETests
{
    private const string FullDomainSource = """
        module Shop.Domain

        tag PII propagates blocks [Logging]

        error DomainError {
          InvalidRange
          NegativeTotal
          InvalidPayment
          EmptyItem
        }

        shape DateRange {
          Start: Integer
          End: Integer
          Label: Option<String>

          check Start <= End rejects DomainError.InvalidRange
        }

        shape Point {
          X: Integer
          Y: Integer
        }

        union OrderStatus {
          Draft
          Paid
          Shipped
          Cancelled(Reason: String)
          Archived
        }

        shape LineItem {
          @PII Code: String
          Qty: Integer
          check Qty > 0 rejects DomainError.EmptyItem
        }

        entity Order {
          Id: String
          Total: Integer
          Status: OrderStatus
          Items: List<LineItem>

          check Total >= 0 rejects DomainError.NegativeTotal

          transitions on Status {
            init Draft

            UpdateTotal(amount: Integer): Draft => unchanged
              with { Total: amount }

            Pay(amount: Integer): Draft => Paid
              check amount == Total rejects DomainError.InvalidPayment

            Ship: Paid => Shipped

            Cancel(reason: String): [Draft, Paid] => Cancelled(reason)

            never ever Shipped => Draft because "shipped orders cannot return to draft"

            verify "lifecycle" {
              Pay(Order.DraftOrder, 100) is { Status: OrderStatus.Paid }
              Ship(Order.PaidOrder) is { Status: OrderStatus.Shipped }
              UpdateTotal(Order.DraftOrder, 150) is { Total: 150, Status: OrderStatus.Draft }
              Cancel(Order.DraftOrder, "changed mind") is { Status: OrderStatus.Cancelled { Reason: "changed mind" } }
            }
          }

          example DraftOrder {
            Id: "ord-1"
            Total: 100
            Status: OrderStatus.Draft
            Items: [LineItem { Code: "secret-sku-1", Qty: 2 }]
          }

          example PaidOrder {
            Id: "ord-2"
            Total: 100
            Status: OrderStatus.Paid
            Items: [LineItem { Code: "secret-sku-2", Qty: 1 }]
          }
        }

        shape NoInitOrder {
          Status: OrderStatus

          transitions on Status {
            Pay: Draft => Paid
          }
        }

        shape Box<T> {
          Item: T
        }

        union OrderEnvelope {
          Single(Order: Order)
          Empty
        }

        shape Batch {
          Primary: Order
          Optional: Option<Order>
          Items: List<Order>
          ByKey: Map<String, Order>
          Boxed: Box<Order>
          Envelope: OrderEnvelope
        }

        union DeletionStatus {
          NotAttempted
          DeletionCandidate
          Deleted

          transitions {
            init NotAttempted
            MarkForReview: NotAttempted => DeletionCandidate
            Complete: DeletionCandidate => Deleted

            verify "deletion" {
              MarkForReview(NotAttempted) == DeletionCandidate
              Complete(DeletionCandidate) == Deleted
            }
          }
        }
        """;

    private static (List<(string HintName, string SourceText)> Files, byte[] AssemblyBytes) EmitDomain(
        string source, EmitMode mode, string assemblyName)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));

        var files = CodeGenPipeline.EmitProject(analysis.Modules, ["Domain.trulic"], config: null, mode).ToList();
        var compilation = CSharpCompilation.Create(
            assemblyName,
            files.Select(f => CSharpSyntaxTree.ParseText(f.SourceText, path: f.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithNullableContextOptions(NullableContextOptions.Enable));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, files, $"{assemblyName} ({mode}) failed to emit");
        return (files, pe.ToArray());
    }

    private static IReadOnlyList<Microsoft.CodeAnalysis.Diagnostic> CompileHostErrors(
        string hostSource,
        List<(string HintName, string SourceText)>? sameAssemblyDomainFiles = null,
        byte[]? externalDomainBytes = null)
    {
        var trees = new List<SyntaxTree>();
        var refs = RoslynReferences.Shared.ToList();
        if (sameAssemblyDomainFiles is not null)
        {
            trees.AddRange(sameAssemblyDomainFiles.Select(f => CSharpSyntaxTree.ParseText(f.SourceText, path: f.HintName)));
        }
        if (externalDomainBytes is not null)
        {
            refs.Add(MetadataReference.CreateFromImage(externalDomainBytes));
        }
        trees.Add(CSharpSyntaxTree.ParseText(hostSource, path: "Host.cs"));

        var compilation = CSharpCompilation.Create(
            "Host_" + Guid.NewGuid().ToString("N"),
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithNullableContextOptions(NullableContextOptions.Enable));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        return result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
    }

    private static void RunHost(
        string hostSource,
        List<(string HintName, string SourceText)>? sameAssemblyDomainFiles = null,
        byte[]? externalDomainBytes = null)
    {
        var trees = new List<SyntaxTree>();
        var refs = RoslynReferences.Shared.ToList();
        if (sameAssemblyDomainFiles is not null)
            trees.AddRange(sameAssemblyDomainFiles.Select(f => CSharpSyntaxTree.ParseText(f.SourceText, path: f.HintName)));
        if (externalDomainBytes is not null)
            refs.Add(MetadataReference.CreateFromImage(externalDomainBytes));
        trees.Add(CSharpSyntaxTree.ParseText(hostSource, path: "Host.cs"));

        var compilation = CSharpCompilation.Create(
            "HostRun_" + Guid.NewGuid().ToString("N"),
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithNullableContextOptions(NullableContextOptions.Enable));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe);
        Assert.True(emit.Success, "Host failed to compile:\n" + string.Join("\n",
            emit.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)));

        Assembly? externalAsm = externalDomainBytes is not null ? Assembly.Load(externalDomainBytes) : null;
        AppDomain.CurrentDomain.AssemblyResolve += ResolveExternal;
        try
        {
            var hostAsm = Assembly.Load(pe.ToArray());
            var run = hostAsm.GetType("HostRunner")!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
            run.Invoke(null, null);
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyResolve -= ResolveExternal;
        }

        Assembly? ResolveExternal(object? sender, ResolveEventArgs args) =>
            externalAsm is not null && string.Equals(args.Name, externalAsm.FullName, StringComparison.Ordinal)
                ? externalAsm
                : null;
    }

    // ── #1762 Example isolation across Verification (Debug) and Production (Release) ──

    [Fact]
    public void ExampleIsolation_BlocksHostAccessInDebugAndRelease_AndRefusesMalformedExampleAtVerify()
    {
        var (verFiles, verBytes) = EmitDomain(FullDomainSource, EmitMode.Verification, "ShopVer_" + Guid.NewGuid().ToString("N"));
        var (prodFiles, prodBytes) = EmitDomain(FullDomainSource, EmitMode.Production, "ShopProd_" + Guid.NewGuid().ToString("N"));

        // Verification runs all lifecycle rows using Order.DraftOrder and Order.PaidOrder.
        var verAsm = Assembly.Load(verBytes);
        var results = VerificationExecutor.Run(EmittedManifest.EntriesIn(verAsm));
        Assert.NotEmpty(results);
        Assert.All(results, r => Assert.Equal(VerificationState.Verified, r.State));

        // Neither Debug (Verification) nor Release (Production) exposes Order.PaidOrder on Order.
        const string accessExampleHost = """
            using Shop.Domain;
            public static class Host { public static Order Bad() => Order.PaidOrder; }
            """;
        Assert.NotEmpty(CompileHostErrors(accessExampleHost, sameAssemblyDomainFiles: verFiles));
        Assert.NotEmpty(CompileHostErrors(accessExampleHost, externalDomainBytes: verBytes));
        Assert.NotEmpty(CompileHostErrors(accessExampleHost, sameAssemblyDomainFiles: prodFiles));
        Assert.NotEmpty(CompileHostErrors(accessExampleHost, externalDomainBytes: prodBytes));

        // Release (Production) emits zero manifests and zero __Verify* helpers.
        Assert.DoesNotContain(prodFiles, f => f.HintName.Contains("__TrulicVerificationManifest", StringComparison.Ordinal));
        Assert.All(prodFiles, f =>
        {
            Assert.DoesNotContain("__VerifyNew", f.SourceText, StringComparison.Ordinal);
            Assert.DoesNotContain("__VerifyWith", f.SourceText, StringComparison.Ordinal);
            Assert.DoesNotContain("__VerifyCase_", f.SourceText, StringComparison.Ordinal);
            Assert.DoesNotContain("__Example_", f.SourceText, StringComparison.Ordinal);
        });

        // Even in same-assembly Debug (Verification), calling __Example_* outside VerificationExecutor fails because
        // VerificationToken has an internal constructor in Trulic.Runtime and RequireToken() throws outside a run.
        RunHost("""
            using System;
            using Shop.Domain;
            using Shop.Domain.Verification;
            using Trulic.Runtime.Internal.Verification;
            public static class HostRunner
            {
                public static void Run()
                {
                    try
                    {
                        _ = __TrulicVerificationManifest.__Example_5_Order_9_PaidOrder(VerificationContext.RequireToken());
                        throw new Exception("Expected RequireToken to refuse access outside a verification run");
                    }
                    catch (InvalidOperationException) { }
                }
            }
            """, sameAssemblyDomainFiles: verFiles);

        // Malformed example (violating check Total >= 0) is refused statically with TRULIC2173.
        var badAnalysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe.BadEx
            error E { Neg }
            union S { Draft, Paid }
            entity Order {
              Id: String
              Total: Integer
              Status: S
              check Total >= 0 rejects E.Neg
              transitions on Status {
                init Draft
                Pay: Draft => Paid
              }
              example BadPaid {
                Id: "x"
                Total: -5
                Status: S.Paid
              }
            }
            """)]);
        Assert.Contains(badAnalysis.Diagnostics, d => d.Code == "TRULIC2173");
    }

    // ── #1764 Checked record With & compile-time write-blocking (analyzers OFF) ──

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CheckedRecord_EnforcesValidatedCreateAndAtomicWith_AndBlocksUncheckedWrites(bool sameAssembly)
    {
        var (files, bytes) = EmitDomain(FullDomainSource, EmitMode.Production, "CheckedDom_" + Guid.NewGuid().ToString("N"));
        var same = sameAssembly ? files : null;
        var ext = sameAssembly ? null : bytes;

        // Compile-failure proofs with analyzers OFF: new DateRange(...), object initializer, C# `with`.
        Assert.NotEmpty(CompileHostErrors("""
            using Shop.Domain;
            using Trulic.Runtime;
            public static class H { public static DateRange B() => new DateRange(10, 1, Option.None<string>()); }
            """, same, ext));
        Assert.NotEmpty(CompileHostErrors("""
            using Shop.Domain;
            public static class H { public static DateRange B(DateRange r) => r with { Start = 999 }; }
            """, same, ext));

        // Runtime proofs: atomic multi-field With, refusal leaving original unchanged, clearing vs omitting Option,
        // unconstrained Point still supports `new` and `with`, and reflection confirms zero public/copy constructors.
        RunHost("""
            using System;
            using System.Linq;
            using System.Reflection;
            using Shop.Domain;
            using Trulic.Runtime;

            public static class HostRunner
            {
                public static void Run()
                {
                    var ctors = typeof(DateRange).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (ctors.Length != 1 || !ctors[0].IsPrivate)
                        throw new Exception($"Expected exactly 1 private ctor on DateRange, found {ctors.Length}");

                    var r1 = DateRange.Create(1, 5, Option.Some("week")).Value;

                    // Atomic two-field shift: Start=10 would fail alone against End=5, but Start=10 & End=20 succeeds!
                    var shifted = r1.With(Start: 10, End: 20);
                    if (!shifted.IsOk || shifted.Value.Start != 10 || shifted.Value.End != 20 || shifted.Value.Label != Option.Some("week"))
                        throw new Exception("Atomic two-field With failed or lost omitted Label");

                    // Invalid single-field change refuses and leaves r1 unchanged.
                    var bad = r1.With(Start: 10);
                    if (bad.IsOk || r1.Start != 1 || r1.End != 5)
                        throw new Exception("Invalid With must reject and leave original unchanged");

                    // Clearing optional field via explicit Option.None vs omitting Label.
                    var cleared = r1.With(Label: Option.None<string>());
                    if (!cleared.IsOk || !cleared.Value.Label.IsNone)
                        throw new Exception("Explicit Option.None must clear Label");
                    var kept = r1.With(End: 8);
                    if (!kept.IsOk || kept.Value.Label != Option.Some("week"))
                        throw new Exception("Omitted FieldUpdate must keep Label");

                    // Value equality works on sealed class DateRange.
                    var same = DateRange.Create(1, 5, Option.Some("week")).Value;
                    if (!r1.Equals(same) || r1 != same || r1.GetHashCode() != same.GetHashCode())
                        throw new Exception("Value equality failed on checked sealed class");

                    // Unconstrained Point remains a record with public ctor and C# `with`.
                    var p = new Point(1, 2) with { X = 9 };
                    if (p.X != 9 || p.Y != 2)
                        throw new Exception("Unconstrained record lost normal construction/with");
                }
            }
            """, same, ext);
    }

    // ── #1765 Governed records & unions + #1766 DomainRestorer + #1759 End-to-End Acceptance ──

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GovernedTypesAndDomainRestorer_EnforceAllRules_AcrossSameAssemblyAndExternalHosts(bool sameAssembly)
    {
        var (files, bytes) = EmitDomain(FullDomainSource, EmitMode.Production, "GovDom_" + Guid.NewGuid().ToString("N"));
        var same = sameAssembly ? files : null;
        var ext = sameAssembly ? null : bytes;

        // Compile-failure proofs (analyzers OFF): direct ctor, C# `with`, private __TransitionCopy,
        // private __Transitions.Pay__Body, non-initial governed union factory & Variants ctor.
        string[] forbiddenHosts =
        [
            "using Shop.Domain; using Trulic.Runtime; public static class H { public static Order B() => new Order(\"1\", 10, OrderStatus.Paid, TrulicList.Empty<LineItem>()); }",
            "using Shop.Domain; public static class H { public static Order B(Order o) => o with { Total = 999 }; }",
            "using Shop.Domain; public static class H { public static Order B(Order o) => o.__TransitionCopy(Total: 999); }",
            "using Shop.Domain; public static class H { public static object B(Order o) => Order.__Transitions.Pay__Body(o, 10); }",
            "using Shop.Domain; public static class H { public static DeletionStatus B() => DeletionStatus.Deleted; }",
            "using Shop.Domain; public static class H { public static DeletionStatus B() => new DeletionStatus.Variants.Deleted(); }",
        ];
        foreach (var forbidden in forbiddenHosts)
            Assert.NotEmpty(CompileHostErrors(forbidden, same, ext));

        // Runtime acceptance suite covering #1765, #1766, and #1759.
        RunHost("""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Reflection;
            using System.Text.Json;
            using System.Threading.Tasks;
            using Shop.Domain;
            using Trulic.Runtime;

            public static class HostRunner
            {
                public static void Run()
                {
                    // 1. Reflection probe: zero public/copy ctors on Order, DeletionStatus, and Variants.*; zero internal Pay__Body.
                    var orderCtors = typeof(Order).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (orderCtors.Length != 1 || !orderCtors[0].IsPrivate)
                        throw new Exception($"Order must have exactly 1 private ctor, found {orderCtors.Length}");
                    var dsCtors = typeof(DeletionStatus).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (dsCtors.Length != 1 || !dsCtors[0].IsPrivate)
                        throw new Exception("DeletionStatus must have exactly 1 private ctor");
                    foreach (var variantType in typeof(DeletionStatus.Variants).GetNestedTypes())
                    {
                        var vCtors = variantType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (vCtors.Length != 1 || !vCtors[0].IsPrivate)
                            throw new Exception($"Variant {variantType.Name} must have exactly 1 private ctor");
                    }
                    var innerTransitions = typeof(Order).GetNestedType("__Transitions", BindingFlags.NonPublic)!;
                    var payBody = innerTransitions.GetMethod("Pay__Body", BindingFlags.NonPublic | BindingFlags.Static)!;
                    if (!payBody.IsPrivate)
                        throw new Exception("Pay__Body must be private");

                    // 2. Declared creation (`init Draft`) omits Status; declared transitions move state and recheck invariants.
                    var item = LineItem.Create("secret-sku-99", 2).Value;
                    var created = Order.Create("ord-1", 100, TrulicList.Of(item));
                    if (!created.IsOk) throw new Exception("Order.Create failed");
                    var draft = created.Value;
                    if (!draft.Status.Equals(OrderStatus.Draft) || draft.Total != 100)
                        throw new Exception("Order.Create did not supply init Draft");

                    var updated = OrderTransitions.UpdateTotal(draft, 200);
                    if (!updated.IsOk || updated.Value.Total != 200 || !updated.Value.Status.Equals(OrderStatus.Draft))
                        throw new Exception("UpdateTotal (=> unchanged with) failed");
                    bool invalidUpdateRejected = false;
                    try
                    {
                        var negativeUpdate = OrderTransitions.UpdateTotal(draft, -5);
                        invalidUpdateRejected = !negativeUpdate.IsOk;
                    }
                    catch (RecordValidationException)
                    {
                        invalidUpdateRejected = true;
                    }
                    if (!invalidUpdateRejected)
                        throw new Exception("UpdateTotal must recheck Total >= 0");

                    var paid = OrderTransitions.Pay(draft, 100).Value;
                    // Entity equality compares Id only — assert Status and Total separately!
                    if (!draft.Equals(paid)) throw new Exception("Entity equality should match by Id");
                    if (draft.Status.Equals(paid.Status) || !paid.Status.Equals(OrderStatus.Paid))
                        throw new Exception("Paid order must hold Paid status");

                    var shipped = OrderTransitions.Ship(paid).Value;
                    if (!shipped.Status.Equals(OrderStatus.Shipped))
                        throw new Exception("Shipped order must hold Shipped status");

                    // 3. Parse / Input<T> / ordinary JsonSerializer enforce creation rules.
                    var parsedOmitted = Order.Parse(new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-p1",
                        ["Total"] = 50L,
                        ["Items"] = new object[] { new Dictionary<string, object?> { ["Code"] = "c1", ["Qty"] = 1L } },
                    });
                    if (!parsedOmitted.IsSuccess || !parsedOmitted.Value.Status.Equals(OrderStatus.Draft))
                        throw new Exception("Parse with omitted Status must supply Draft");

                    var parsedNonInit = Order.Parse(new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-p2",
                        ["Total"] = 50L,
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "Paid" },
                        ["Items"] = Array.Empty<object>(),
                    });
                    if (parsedNonInit.IsSuccess || !parsedNonInit.Errors.Any(e => e.Code == "InvalidInitialState" && e.Path == "Status"))
                        throw new Exception("Parse must reject non-initial Paid with InvalidInitialState at Status");

                    var parsedNullStatus = Order.Parse(new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-p3",
                        ["Total"] = 50L,
                        ["Status"] = null,
                        ["Items"] = Array.Empty<object>(),
                    });
                    if (parsedNullStatus.IsSuccess)
                        throw new Exception("Parse must reject null Status");

                    var noInitParsed = NoInitOrder.Parse(new Dictionary<string, object?>
                    {
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "Draft" },
                    });
                    if (noInitParsed.IsSuccess || !noInitParsed.Errors.Any(e => e.Code == "CreationNotAllowed"))
                        throw new Exception("NoInitOrder.Parse must reject with CreationNotAllowed");

                    // 4. Nested raw Paid child refused vs existing valid Paid child accepted across direct, Option, List, Map, Box<T>, union payload.
                    var rawPaidMap = new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-raw",
                        ["Total"] = 10L,
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "Paid" },
                        ["Items"] = Array.Empty<object>(),
                    };
                    var batchBad = Batch.Parse(new Dictionary<string, object?>
                    {
                        ["Primary"] = rawPaidMap,
                        ["Optional"] = rawPaidMap,
                        ["Items"] = new object[] { rawPaidMap },
                        ["ByKey"] = new Dictionary<string, object?> { ["k"] = rawPaidMap },
                        ["Boxed"] = new Dictionary<string, object?> { ["Item"] = rawPaidMap },
                        ["Envelope"] = new Dictionary<string, object?> { ["$type"] = "Single", ["Order"] = rawPaidMap },
                    });
                    if (batchBad.IsSuccess || batchBad.Errors.Count < 6 || !batchBad.Errors.All(e => e.Code == "InvalidInitialState"))
                        throw new Exception($"Expected 6 InvalidInitialState errors for nested raw Paid children, got {batchBad.Errors.Count}");

                    var batchExisting = Batch.Parse(new Dictionary<string, object?>
                    {
                        ["Primary"] = paid,
                        ["Optional"] = paid,
                        ["Items"] = new object[] { paid },
                        ["ByKey"] = new Dictionary<string, object?> { ["k"] = paid },
                        ["Boxed"] = new Dictionary<string, object?> { ["Item"] = paid },
                        ["Envelope"] = new Dictionary<string, object?> { ["$type"] = "Single", ["Order"] = paid },
                    });
                    if (!batchExisting.IsSuccess || !batchExisting.Value.Primary.Status.Equals(OrderStatus.Paid))
                        throw new Exception("Existing valid Paid child values must be accepted without recreating");

                    // 5. Standalone governed union StatusColumn.Parse & DomainRestorer.
                    if (!DeletionStatus.Parse("NotAttempted").IsSuccess)
                        throw new Exception("DeletionStatus.Parse(NotAttempted) must succeed");
                    var badDs = DeletionStatus.Parse("Deleted");
                    if (badDs.IsSuccess || !badDs.Errors.Any(e => e.Code == "InvalidInitialState"))
                        throw new Exception("DeletionStatus.Parse(Deleted) must fail with InvalidInitialState");

                    // 6. #1766 Explicit restoration via DomainRestorer (JSON + Restore<T> + concurrency + Input<T> + redaction + unreachable + no-init).
                    var restorer = new DomainRestorer();
                    var ordinaryOpts = new JsonSerializerOptions();
                    var restoreOpts = restorer.CreateJsonOptions();
                    var paidJson = JsonSerializer.Serialize(paid, ordinaryOpts);

                    // Ordinary JSON fails creation on Paid; restoration JSON succeeds.
                    bool ordinaryFailed = false;
                    try { _ = JsonSerializer.Deserialize<Order>(paidJson, ordinaryOpts); }
                    catch (JsonException ex) when (ex.Message.Contains("InvalidInitialState", StringComparison.Ordinal)) { ordinaryFailed = true; }
                    if (!ordinaryFailed) throw new Exception("Ordinary JSON must fail on Paid order with InvalidInitialState");

                    var restoredOrder = JsonSerializer.Deserialize<Order>(paidJson, restoreOpts)!;
                    if (!restoredOrder.Status.Equals(OrderStatus.Paid) || restoredOrder.Total != 100 || restoredOrder.Id != "ord-1")
                        throw new Exception("DomainRestorer JSON did not restore Paid order accurately");

                    // Concurrent deserialization in both orders proves zero ambient state leak.
                    Task.WaitAll(Enumerable.Range(0, 64).Select(i => Task.Run(() =>
                    {
                        if (i % 2 == 0)
                        {
                            var r = JsonSerializer.Deserialize<Order>(paidJson, restoreOpts)!;
                            if (!r.Status.Equals(OrderStatus.Paid)) throw new Exception("Concurrent restore failed");
                            bool threw = false;
                            try { _ = JsonSerializer.Deserialize<Order>(paidJson, ordinaryOpts); }
                            catch (JsonException) { threw = true; }
                            if (!threw) throw new Exception("Concurrent ordinary leaked restoration token");
                        }
                        else
                        {
                            bool threw = false;
                            try { _ = JsonSerializer.Deserialize<Order>(paidJson, ordinaryOpts); }
                            catch (JsonException) { threw = true; }
                            if (!threw) throw new Exception("Concurrent ordinary (reverse) leaked restoration token");
                            var r = JsonSerializer.Deserialize<Order>(paidJson, restoreOpts)!;
                            if (!r.Status.Equals(OrderStatus.Paid)) throw new Exception("Concurrent restore (reverse) failed");
                        }
                    })).ToArray());

                    // Input<Order> read with restoration options STILL uses creation on Parse()!
                    var inputFromRestoreOpts = JsonSerializer.Deserialize<Input<Order>>(paidJson, restoreOpts)!;
                    var parsedInput = Order.Parse(inputFromRestoreOpts);
                    if (parsedInput.IsSuccess || !parsedInput.Errors.Any(e => e.Code == "InvalidInitialState"))
                        throw new Exception("Input<Order> from restoration options must still enforce creation on Parse()");

                    // Restore<T> on JsonElement & dict: unreachable state (Archived), NoInitOrder, nested invalid item + @PII redaction, unknown tag, check failure.
                    var archived = restorer.Restore<Order>(new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-arch",
                        ["Total"] = 25L,
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "Archived" },
                        ["Items"] = Array.Empty<object>(),
                    });
                    if (!archived.IsSuccess || !archived.Value.Status.Equals(OrderStatus.Archived))
                        throw new Exception("DomainRestorer must restore valid unreachable Archived state");

                    var restoredNoInit = restorer.Restore<NoInitOrder>(new Dictionary<string, object?>
                    {
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "Paid" },
                    });
                    if (!restoredNoInit.IsSuccess || !restoredNoInit.Value.Status.Equals(OrderStatus.Paid))
                        throw new Exception("DomainRestorer must restore NoInitOrder");

                    var invalidItemRestore = restorer.Restore<Order>(new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-bad-item",
                        ["Total"] = 25L,
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "Paid" },
                        ["Items"] = new object[] { new Dictionary<string, object?> { ["Code"] = "SENSITIVE-PII-999", ["Qty"] = 0L } },
                    });
                    if (invalidItemRestore.IsSuccess)
                        throw new Exception("DomainRestorer must reject nested item failing check");
                    var itemErr = invalidItemRestore.Errors.Single();
                    if (!itemErr.Path.StartsWith("Items[0]", StringComparison.Ordinal))
                        throw new Exception($"Expected Items[0] path, got '{itemErr.Path}'");
                    if ((itemErr.Message ?? "").Contains("SENSITIVE-PII-999", StringComparison.Ordinal))
                        throw new Exception("PII leaked into restoration error message");

                    var unknownTagRestore = restorer.Restore<Order>(new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-unk",
                        ["Total"] = 25L,
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "RemovedLegacyState" },
                        ["Items"] = Array.Empty<object>(),
                    });
                    if (unknownTagRestore.IsSuccess || !unknownTagRestore.Errors.Any(e => e.Code == "UnknownUnionTag"))
                        throw new Exception("DomainRestorer must reject unknown union case with UnknownUnionTag");

                    var failedCheckRestore = restorer.Restore<Order>(new Dictionary<string, object?>
                    {
                        ["Id"] = "ord-neg",
                        ["Total"] = -1L,
                        ["Status"] = new Dictionary<string, object?> { ["$type"] = "Paid" },
                        ["Items"] = Array.Empty<object>(),
                    });
                    if (failedCheckRestore.IsSuccess)
                        throw new Exception("DomainRestorer must reject saved state violating current invariant check");

                    // Recursive restoration through generic Box<Order> and union OrderEnvelope.
                    var boxJson = JsonSerializer.Serialize(new Box<Order>(paid), ordinaryOpts);
                    var restoredBox = JsonSerializer.Deserialize<Box<Order>>(boxJson, restoreOpts)!;
                    if (!restoredBox.Item.Status.Equals(OrderStatus.Paid))
                        throw new Exception("Recursive restoration through generic Box<Order> failed");

                    var envJson = JsonSerializer.Serialize(OrderEnvelope.Single(paid), ordinaryOpts);
                    var restoredEnv = JsonSerializer.Deserialize<OrderEnvelope>(envJson, restoreOpts)!;
                    if (restoredEnv is not OrderEnvelope.Variants.Single s || !s.Order.Status.Equals(OrderStatus.Paid))
                        throw new Exception("Recursive restoration through union payload OrderEnvelope failed");

                    using var doc = JsonDocument.Parse(paidJson);
                    var restoredFromElement = restorer.Restore<Order>(doc.RootElement);
                    if (!restoredFromElement.IsSuccess || !restoredFromElement.Value.Status.Equals(OrderStatus.Paid))
                        throw new Exception("DomainRestorer.Restore<Order>(JsonElement) failed");
                }
            }
            """, same, ext);
    }

    // ── #1759 Generated living docs check alongside Order acceptance ──

    [Fact]
    public void OrderAcceptance_GeneratedLivingDocs_ShowLifecycleReachabilityFieldEffectsAndRedaction()
    {
        var module = TrulicParser.Parse(FullDomainSource);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));

        var system = DocSystemBuilder.Build([module], analysis).System;
        var mod = Assert.Single(system.Modules);
        var order = Assert.Single(mod.Entities, e => e.Name == "Order");

        Assert.NotNull(order.Lifecycle);
        Assert.Equal("init-state", order.Lifecycle!.CreationMode);
        Assert.Equal("Draft", order.Lifecycle.InitState);
        Assert.Contains("Draft", order.Lifecycle.ReachableStates);
        Assert.Contains("Shipped", order.Lifecycle.ReachableStates);
        Assert.Equal(["Archived"], order.Lifecycle.RestorableOnlyStates);

        var updateTotal = Assert.Single(order.Lifecycle.FieldEffects, a => a.Action == "UpdateTotal");
        Assert.True(updateTotal.PreservesStatus);
        Assert.Equal("changed", updateTotal.Fields.Single(f => f.Field == "Total").Effect);
        Assert.Equal("preserved", updateTotal.Fields.Single(f => f.Field == "Status").Effect);

        var md = DocumentationMarkdownEmitter.Emit(system, mod);
        var json = DocumentationJsonEmitter.Emit(system);
        Assert.Contains("**Creation and restoration:**", md, StringComparison.Ordinal);
        Assert.Contains("**Action field effects:**", md, StringComparison.Ordinal);
        Assert.Contains("`Archived`", md, StringComparison.Ordinal);
        Assert.Contains("_(keeps status)_", md, StringComparison.Ordinal);
        Assert.Contains($"\"version\": \"{Trulic.Compiler.Docs.DocSystem.ArtifactVersion}\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void CrossAssembly_CheckedAndGovernedConstruction_WithAndRestore_WorkAcrossProjects()
    {
        const string libSource = """
            module Cross.Lib

            error LibError {
              Invalid
            }

            shape Bounds {
              Start: Integer
              End: Integer
              check Start <= End rejects LibError.Invalid
            }

            union TicketState {
              Open
              Closed
            }

            shape Ticket {
              Id: String
              Amount: Integer
              State: TicketState
              check Amount > 0 rejects LibError.Invalid

              transitions on State {
                init Open
                Close: Open => Closed
              }
            }
            """;

        const string appSource = """
            module Cross.App
            import Cross.Lib

            pure MakeBounds(s: Integer, e: Integer): Bounds rejects LibError
              check s <= e rejects LibError.Invalid
              verify "bounds" {
                (2, 5) is { Start: 2, End: 5 }
                (5, 2) rejects LibError.Invalid
              }
            {
              return Bounds { Start: s, End: e };
            }

            pure MakeUnitBounds(): Bounds
              verify "unit" {
                () is { Start: 0, End: 1 }
              }
            {
              return Bounds { Start: 0, End: 1 };
            }

            pure WidenBounds(b: Bounds, extra: Integer): Bounds rejects LibError
              check extra >= 0 rejects LibError.Invalid
              verify "widen" {
                (Bounds { Start: 2, End: 5 }, 3) is { Start: 2, End: 8 }
                (Bounds { Start: 2, End: 5 }, -1) rejects LibError.Invalid
              }
            {
              return b with { End: b.End + extra };
            }

            pure MakeTicket(id: String, amt: Integer): Ticket rejects LibError
              check amt > 0 rejects LibError.Invalid
              verify "ticket" {
                ("t-1", 50) is { Id: "t-1", Amount: 50, State: TicketState.Open }
                ("t-1", 0) rejects LibError.Invalid
              }
            {
              return Ticket { Id: id, Amount: amt };
            }

            pure MakeDefaultTicket(id: String): Ticket
              verify "default ticket" {
                ("t-0") is { Id: "t-0", Amount: 1, State: TicketState.Open }
              }
            {
              return Ticket { Id: id, Amount: 1 };
            }

            shape TicketWrapper {
              Inner: Ticket
            }
            """;

        var libMod = TrulicParser.Parse(libSource);
        var appMod = TrulicParser.Parse(appSource);
        var analysis = SemanticAnalyzer.Analyze([libMod, appMod]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));

        // Emit Project A into its own compiled assembly (production mode).
        var (_, libBytes) = EmitDomain(libSource, EmitMode.Production, "CrossLib_" + Guid.NewGuid().ToString("N"));

        // Emit Project B separately with emitOnly + ReferenceBoundaries (ADR-0050), compiling against Project A's metadata reference.
        var appConfig = Config.TrulicProjectConfig.Empty with
        {
            ReferenceBoundaries = new Dictionary<string, Config.BoundaryConfig>(StringComparer.Ordinal)
            {
                ["Cross.Lib"] = Config.BoundaryConfig.Default,
            },
        };
        var appFiles = CodeGenPipeline.EmitProject(
            [libMod, appMod],
            ["Lib.trulic", "App.trulic"],
            config: appConfig,
            mode: EmitMode.Production,
            emitOnly: new HashSet<string>(StringComparer.Ordinal) { "Cross.App" }).ToList();

        const string hostRunner = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Cross.Lib;
            using Cross.App;
            using Trulic.Runtime;

            public static class HostRunner
            {
                public static void Run()
                {
                    var u = AppFunctions.MakeUnitBounds();
                    if (u.Start != 0 || u.End != 1) throw new Exception("MakeUnitBounds failed");
                    var b = AppFunctions.MakeBounds(2, 5).Value;
                    if (b.Start != 2 || b.End != 5) throw new Exception("MakeBounds failed");
                    var w = AppFunctions.WidenBounds(b, 3).Value;
                    if (w.End != 8) throw new Exception("WidenBounds failed");

                    var d = AppFunctions.MakeDefaultTicket("t-0");
                    if (!d.State.Equals(TicketState.Open) || d.Amount != 1) throw new Exception("MakeDefaultTicket failed");
                    var t = AppFunctions.MakeTicket("t-1", 50).Value;
                    if (!t.State.Equals(TicketState.Open) || t.Amount != 50) throw new Exception("MakeTicket failed");

                    var restorer = new DomainRestorer();
                    var restored = restorer.Restore<TicketWrapper>(new Dictionary<string, object?>
                    {
                        ["Inner"] = new Dictionary<string, object?>
                        {
                            ["Id"] = "t-2",
                            ["Amount"] = 75L,
                            ["State"] = new Dictionary<string, object?> { ["$type"] = "Closed" },
                        },
                    });
                    if (!restored.IsSuccess || !restored.Value.Inner.State.Equals(TicketState.Closed))
                        throw new Exception("Cross-assembly restore of TicketWrapper failed");

                    var created = TicketWrapper.Parse(new Dictionary<string, object?>
                    {
                        ["Inner"] = new Dictionary<string, object?>
                        {
                            ["Id"] = "t-3",
                            ["Amount"] = 75L,
                            ["State"] = new Dictionary<string, object?> { ["$type"] = "Closed" },
                        },
                    });
                    if (created.IsSuccess || !created.Errors.Any(e => e.Code == "InvalidInitialState"))
                        throw new Exception("Cross-assembly creation must reject Closed inner ticket");
                }
            }
            """;

        RunHost(hostRunner, sameAssemblyDomainFiles: appFiles, externalDomainBytes: libBytes);
    }

    [Fact]
    public void ReviewHardening_DraftElementParser_GovernedTypeUnionDefault_ParseCoreField_AndExampleEncoding()
    {
        const string source = """
            module Hardening.Core

            error E { Bad }

            shape Range {
              Low: Integer
              High: Integer
              check Low <= High rejects E.Bad
            }

            shape Packet {
              ParseCore: String
            }

            shape Card {
              Title: String
            }

            type Cards: List<Card> check value.Length > 0 rejects E.Bad

            shape Bag<T> {
              Items: List<T>
              check Items.Length > 0 rejects E.Bad
            }

            union Post(Card) {
              Draft

              transitions {
                init Draft
                Publish(c: Card): Draft => c
                verify "publish" {
                  Publish(Draft, Card { Title: "hello" }) == Card { Title: "hello" }
                }
              }
            }

            shape A_B {
              V: Integer
              example C { V: 1 }
            }

            shape A {
              V: Integer
              example B_C { V: 2 }
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));

        // Verification build proves A_B.C and A.B_C do not collide and Publish(Draft, Card) passes.
        var verOutcomes = ListSlotElementGridTests.RunRows([source]);
        Assert.NotEmpty(verOutcomes);
        Assert.All(verOutcomes, o => Assert.EndsWith(": Pass", o, StringComparison.Ordinal));

        // Production build proves draft ElementParser never returns invalid Range, default(Post) is null (class), and Packet.ParseCore works.
        var (_, prodBytes) = EmitDomain(source, EmitMode.Production, "HardeningProd_" + Guid.NewGuid().ToString("N"));
        const string host = """
            using System;
            using System.Collections.Generic;
            using Hardening.Core;
            using Trulic.Runtime;

            public static class HostRunner
            {
                public static void Run()
                {
                    // Finding 1: draft ElementParser must never return an invalid Range instance.
                    var draftRange = Input.ElementParser<Hardening.Core.Range>()(
                        new Dictionary<string, object?> { ["Low"] = 10L, ["High"] = 1L }, "", true);
                    if (draftRange.IsSuccess && draftRange.Value is not null)
                        throw new Exception("Draft ElementParser returned an invalid Range instance!");

                    // Finding 3: governed type-case union Post emits as reference type, so default(Post) is null.
                    Post? empty = default;
                    if (empty is not null || typeof(Post).IsValueType)
                        throw new Exception("Governed type-case union must be a reference type so default(Post) cannot forge case 0!");

                    // Legal transitions still work and produce non-null Post holding Card.
                    var published = PostTransitions.Publish(Post.Draft, new Card("ok"));
                    if (!published.IsOk || !published.Value.TryGet(out Card card) || card.Title != "ok")
                        throw new Exception("Publish transition failed");

                    // Finding 4: field named ParseCore compiles and parses cleanly.
                    var pkt = Packet.Parse(new Dictionary<string, object?> { ["ParseCore"] = "hi" });
                    if (!pkt.IsSuccess || pkt.Value.ParseCore != "hi")
                        throw new Exception("Packet.ParseCore failed");

                    // Round-2 Finding 1: alias over List<Card> succeeds in draft ParseInput on valid nonempty input.
                    var cardsInput = Cards.ParseInput(new object[] { new Dictionary<string, object?> { ["Title"] = "a" } });
                    if (!cardsInput.IsValid)
                        throw new Exception("Valid nonempty Cards.ParseInput must stay valid");

                    // Round-2 Finding 2: generic scalar list still enforces supplied-field check in ParseInput.
                    var emptyBag = Bag<long>.ParseInput(new Dictionary<string, object?> { ["Items"] = Array.Empty<object>() }, Input.ElementParser<long>());
                    if (emptyBag.IsValid)
                        throw new Exception("Bag<long>.ParseInput with empty Items must fail check Items.Length > 0");

                    // Round-2 Finding 4: JSON null must throw JsonException on governed class union Post.
                    bool nullThrew = false;
                    try { _ = System.Text.Json.JsonSerializer.Deserialize<Post>("null"); }
                    catch (System.Text.Json.JsonException) { nullThrew = true; }
                    if (!nullThrew)
                        throw new Exception("JsonSerializer.Deserialize<Post>(\"null\") must throw JsonException");
                }
            }
            """;
        RunHost(host, externalDomainBytes: prodBytes);

        // Non-initial Post(Card) constructor must remain inaccessible in external host.
        var badCtor = CompileHostErrors(
            "using Hardening.Core; public class X { public static Post F(Card c) => new Post(c); }",
            externalDomainBytes: prodBytes);
        Assert.NotEmpty(badCtor);
    }
}
