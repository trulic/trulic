using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.SourceGenerator;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// C# 15 closed hierarchy and .NET 11 host contract checks (#1772):
/// exhaustive switch without fallback, CS8509 on an added case, CS9382 on external direct
/// subclasses (including via the protected record copy constructor), internal-subclass
/// switch miss in an isolated compiler test, JSON round-trip through both generation paths,
/// construction/restoration independence, generated docs, and CLI-vs-consumer agreement.
/// </summary>
public sealed class ClosedHierarchyCSharp15Tests
{
    private const string DomainV1 = """
        module Shop.Closed

        error PaymentError {
          InsufficientFunds(Needed: Integer)
          Declined(Reason: String)
        }

        union ShipmentStatus {
          Pending
          Dispatched(Carrier: String)
        }

        union TicketState {
          Open
          Closed(Resolution: String)

          transitions {
            init Open

            Resolve(note: String): Open => Closed(note)

            verify "ticket lifecycle" {
              Resolve(TicketState.Open, "fixed") == TicketState.Closed("fixed")
            }
          }
        }

        pure DescribeShipment(status: ShipmentStatus): String
          verify "describes both cases" {
            (ShipmentStatus.Pending) == "pending"
            (ShipmentStatus.Dispatched("UPS")) == "dispatched:UPS"
          }
        {
          return match status {
            Pending => "pending"
            Dispatched(carrier) => "dispatched:" + carrier
          };
        }
        """;

    private const string DomainV2 = """
        module Shop.Closed

        error PaymentError {
          InsufficientFunds(Needed: Integer)
          Declined(Reason: String)
          TimedOut
        }

        union ShipmentStatus {
          Pending
          Dispatched(Carrier: String)
          Delivered(Proof: String)
        }

        union TicketState {
          Open
          Closed(Resolution: String)

          transitions {
            init Open

            Resolve(note: String): Open => Closed(note)

            verify "ticket lifecycle" {
              Resolve(TicketState.Open, "fixed") == TicketState.Closed("fixed")
            }
          }
        }

        pure DescribeShipment(status: ShipmentStatus): String
          verify "describes all three cases" {
            (ShipmentStatus.Pending) == "pending"
            (ShipmentStatus.Dispatched("UPS")) == "dispatched:UPS"
            (ShipmentStatus.Delivered("sig-1")) == "delivered:sig-1"
          }
        {
          return match status {
            Pending => "pending"
            Dispatched(carrier) => "dispatched:" + carrier
            Delivered(proof) => "delivered:" + proof
          };
        }
        """;

    private const string ConsumerSwitchV1 = """
        using Shop.Closed;

        namespace Consumer;

        public static class Switches
        {
            public static string HandleShipment(ShipmentStatus status) => status switch
            {
                ShipmentStatus.Variants.Pending => "pending",
                ShipmentStatus.Variants.Dispatched d => "dispatched:" + d.Carrier,
            };

            public static string HandleError(PaymentError error) => error switch
            {
                PaymentError.Variants.InsufficientFunds f => "short:" + f.Needed,
                PaymentError.Variants.Declined d => "declined:" + d.Reason,
            };

            public static string HandleTicket(TicketState ticket) => ticket switch
            {
                TicketState.Variants.Open => "open",
                TicketState.Variants.Closed c => "closed:" + c.Resolution,
            };
        }
        """;

    private static CSharpParseOptions CSharp15Options =>
        new(LanguageVersion.CSharp15);

    private static CSharpCompilation CompileLibrary(
        string trulicSource,
        string assemblyName,
        bool viaSourceGenerator,
        string? extraLibraryCSharp = null)
    {
        var trees = new List<SyntaxTree>();
        if (viaSourceGenerator)
        {
            var hostComp = CSharpCompilation.Create(
                assemblyName,
                extraLibraryCSharp is null ? [] : [CSharpSyntaxTree.ParseText(extraLibraryCSharp, CSharp15Options)],
                RoslynReferences.Shared,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                    .WithNullableContextOptions(NullableContextOptions.Enable)
                    .WithConcurrentBuild(false));

            var driver = CSharpGeneratorDriver.Create(
                generators: [new TrulicGenerator().AsSourceGenerator()],
                additionalTexts: [new InMemoryAdditionalText("Closed.trulic", trulicSource)],
                parseOptions: CSharp15Options);
            driver.RunGeneratorsAndUpdateCompilation(hostComp, out var updated, out var genDiags);
            Assert.DoesNotContain(genDiags, d => d.Severity == DiagnosticSeverity.Error);
            return (CSharpCompilation)updated;
        }

        var module = TrulicParser.Parse(trulicSource);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        foreach (var (_, sourceText) in CodeGenPipeline.EmitProject([module], ["Closed.trulic"], config: null, EmitMode.Production))
            trees.Add(CSharpSyntaxTree.ParseText(sourceText, CSharp15Options));
        if (extraLibraryCSharp is not null)
            trees.Add(CSharpSyntaxTree.ParseText(extraLibraryCSharp, CSharp15Options));

        return CSharpCompilation.Create(
            assemblyName,
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithNullableContextOptions(NullableContextOptions.Enable)
                .WithConcurrentBuild(false));
    }

    private static (byte[] Image, MetadataReference Reference) EmitLibrary(CSharpCompilation compilation)
    {
        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var bytes = ms.ToArray();
        return (bytes, MetadataReference.CreateFromImage(bytes));
    }

    private static CSharpCompilation CompileConsumer(
        MetadataReference libraryRef,
        string consumerCSharp,
        bool warningsAsErrors = true)
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithNullableContextOptions(NullableContextOptions.Enable)
            .WithConcurrentBuild(false)
            .WithGeneralDiagnosticOption(warningsAsErrors ? ReportDiagnostic.Error : ReportDiagnostic.Default)
            // SDK builds suppress CS1701 for netstandard2.0 -> net11.0 framework unification (System.Text.Json 9 -> 11).
            .WithSpecificDiagnosticOptions([new KeyValuePair<string, ReportDiagnostic>("CS1701", ReportDiagnostic.Suppress)]);
        return CSharpCompilation.Create(
            "Consumer_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(consumerCSharp, CSharp15Options)],
            [.. RoslynReferences.Shared, libraryRef],
            options);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExhaustiveSwitchWithoutFallback_CompilesClean_AndAddedCaseTriggersCS8509(bool viaSourceGenerator)
    {
        var libV1 = CompileLibrary(DomainV1, "ShopClosedV1", viaSourceGenerator);
        var (_, refV1) = EmitLibrary(libV1);
        var consumerV1 = CompileConsumer(refV1, ConsumerSwitchV1, warningsAsErrors: true);
        var v1Diags = consumerV1.GetDiagnostics().Where(RoslynReferences.IsUnexpectedDiagnostic).ToList();
        Assert.Empty(v1Diags);

        // Adding a case to ShipmentStatus and PaymentError must produce CS8509 with warnings as errors.
        var libV2 = CompileLibrary(DomainV2, "ShopClosedV2", viaSourceGenerator);
        var (_, refV2) = EmitLibrary(libV2);
        var consumerV2 = CompileConsumer(refV2, ConsumerSwitchV1, warningsAsErrors: true);
        var cs8509 = consumerV2.GetDiagnostics().Where(d => d.Id == "CS8509").ToList();
        Assert.True(cs8509.Count >= 2, "Expected CS8509 for both ShipmentStatus and PaymentError switches:\n" + string.Join("\n", consumerV2.GetDiagnostics()));
        Assert.All(cs8509, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    [Fact]
    public void ExternalDirectSubclass_IncludingProtectedCopyCtor_FailsWithCS9382()
    {
        var lib = CompileLibrary(DomainV1, "ShopClosedExternalCheck", viaSourceGenerator: true);
        var (_, libRef) = EmitLibrary(lib);

        const string externalUnionSubclass = """
            using Shop.Closed;
            public sealed record ForgedShipment() : ShipmentStatus;
            """;
        var unionComp = CompileConsumer(libRef, externalUnionSubclass);
        Assert.Contains(unionComp.GetDiagnostics(), d => d.Id == "CS9382" && d.Severity == DiagnosticSeverity.Error);

        const string externalCopyCtorSubclass = """
            using Shop.Closed;
            public sealed record ForgedCopyShipment : ShipmentStatus
            {
                public ForgedCopyShipment(ShipmentStatus original) : base(original) { }
            }
            """;
        var copyComp = CompileConsumer(libRef, externalCopyCtorSubclass);
        Assert.Contains(copyComp.GetDiagnostics(), d => d.Id == "CS9382" && d.Severity == DiagnosticSeverity.Error);

        const string externalErrorSubclass = """
            using Shop.Closed;
            public sealed record ForgedError : PaymentError
            {
                public ForgedError(PaymentError original) : base(original) { }
            }
            """;
        var errComp = CompileConsumer(libRef, externalErrorSubclass);
        Assert.Contains(errComp.GetDiagnostics(), d => d.Id == "CS9382" && d.Severity == DiagnosticSeverity.Error);

        const string externalGovernedSubclass = """
            using Shop.Closed;
            public sealed class ForgedTicket : TicketState
            {
                public override bool Equals(TicketState? other) => false;
                public override int GetHashCode() => 0;
            }
            """;
        var govComp = CompileConsumer(libRef, externalGovernedSubclass);
        Assert.Contains(govComp.GetDiagnostics(), d => d.Id == "CS9382" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void InternalDirectSubclassInDeclaringAssembly_CausesConsumerSwitchToMissIt()
    {
        // Isolated compiler test (#1772): a direct subclass inside the declaring assembly
        // is legal in C# 15 (using the synthesized protected record copy constructor),
        // and because it is internal, an external consumer switch over public variants
        // compiles without warning and misses it at runtime.
        const string internalSubclass = """
            namespace Shop.Closed;

            internal sealed record SneakyInternalShipment : ShipmentStatus
            {
                public SneakyInternalShipment(ShipmentStatus original) : base(original) { }
                public static ShipmentStatus Make() => new SneakyInternalShipment(ShipmentStatus.Pending);
            }

            public static class SneakyFactory
            {
                public static ShipmentStatus CreateInternal() => SneakyInternalShipment.Make();
            }
            """;

        var lib = CompileLibrary(DomainV1, "ShopClosedInternalGap", viaSourceGenerator: true, extraLibraryCSharp: internalSubclass);
        var (libImage, libRef) = EmitLibrary(lib);

        // With warnings as errors, C# 15 detects the hidden subclass in metadata and reports CS8509
        // because the consumer's switch over the public variants is no longer exhaustive.
        var strictConsumer = CompileConsumer(libRef, ConsumerSwitchV1, warningsAsErrors: true);
        Assert.Contains(strictConsumer.GetDiagnostics(), d => d.Id == "CS8509" && d.Severity == DiagnosticSeverity.Error);

        // When compiled without warnings as errors, the consumer switch misses the internal subclass at runtime.
        var consumerComp = CompileConsumer(libRef, ConsumerSwitchV1, warningsAsErrors: false);
        Assert.Contains(consumerComp.GetDiagnostics(), d => d.Id == "CS8509" && d.Severity == DiagnosticSeverity.Warning);
        using var consumerMs = new MemoryStream();
        var consumerEmit = consumerComp.Emit(consumerMs);
        Assert.True(consumerEmit.Success, string.Join("\n", consumerEmit.Diagnostics));

        var alc = new AssemblyLoadContext("ClosedInternalGap_" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            var libAsm = alc.LoadFromStream(new MemoryStream(libImage));
            var consumerAsm = alc.LoadFromStream(new MemoryStream(consumerMs.ToArray()));
            var sneaky = libAsm.GetType("Shop.Closed.SneakyFactory")!
                .GetMethod("CreateInternal", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, null)!;
            var handle = consumerAsm.GetType("Consumer.Switches")!
                .GetMethod("HandleShipment", BindingFlags.Public | BindingFlags.Static)!;

            var tie = Assert.Throws<TargetInvocationException>(() => handle.Invoke(null, [sneaky]));
            Assert.IsType<SwitchExpressionException>(tie.InnerException);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JsonRoundTripAndGovernance_WorkAcrossBothGenerationPaths(bool viaSourceGenerator)
    {
        var lib = CompileLibrary(DomainV2, "ShopClosedRoundTrip_" + (viaSourceGenerator ? "SG" : "CLI"), viaSourceGenerator);
        var (libImage, libRef) = EmitLibrary(lib);

        const string runnerCode = """
            using System;
            using System.Text.Json;
            using Shop.Closed;
            using Trulic.Runtime;

            namespace Consumer;

            public static class RoundTripProbe
            {
                public static string VerifyAll()
                {
                    // Non-governed union: every case survives JSON round-trip and exhaustive switch without fallback
                    ShipmentStatus[] statuses =
                    [
                        ShipmentStatus.Pending,
                        ShipmentStatus.Dispatched("DHL"),
                        ShipmentStatus.Delivered("signed"),
                    ];
                    foreach (var s in statuses)
                    {
                        var json = JsonSerializer.Serialize(s);
                        var back = JsonSerializer.Deserialize<ShipmentStatus>(json)!;
                        if (!Equals(s, back)) throw new InvalidOperationException($"Shipment mismatch: {s} != {back}");
                        var label = back switch
                        {
                            ShipmentStatus.Variants.Pending => "pending",
                            ShipmentStatus.Variants.Dispatched d => "dispatched:" + d.Carrier,
                            ShipmentStatus.Variants.Delivered d => "delivered:" + d.Proof,
                        };
                        var fromRule = ClosedFunctions.DescribeShipment(back);
                        if (label != fromRule) throw new InvalidOperationException($"Rule mismatch: {label} != {fromRule}");
                    }

                    // Error: exhaustive switch over every case without fallback, and concrete case records round-trip via JSON
                    PaymentError[] errors =
                    [
                        PaymentError.InsufficientFunds(42),
                        PaymentError.Declined("expired"),
                        PaymentError.TimedOut,
                    ];
                    foreach (var e in errors)
                    {
                        var runtimeType = e.GetType();
                        var json = JsonSerializer.Serialize(e, runtimeType);
                        var back = (PaymentError)JsonSerializer.Deserialize(json, runtimeType)!;
                        if (!Equals(e, back)) throw new InvalidOperationException($"Error mismatch: {e} != {back}");
                        _ = back switch
                        {
                            PaymentError.Variants.InsufficientFunds f => f.Needed.ToString(),
                            PaymentError.Variants.Declined d => d.Reason,
                            PaymentError.Variants.TimedOut => "timeout",
                        };
                    }

                    // Governed union: creation & restoration rules remain independent of switch coverage (#1759)
                    var openJson = JsonSerializer.Serialize(TicketState.Open);
                    var openBack = JsonSerializer.Deserialize<TicketState>(openJson)!;
                    if (!Equals(TicketState.Open, openBack)) throw new InvalidOperationException("Open mismatch");

                    var resolved = TicketStateTransitions.Resolve(openBack, "done").Value;
                    var closedJson = JsonSerializer.Serialize(resolved);
                    // Default JsonSerializer must still refuse forging non-initial Closed state
                    var forgedBlocked = false;
                    try { JsonSerializer.Deserialize<TicketState>(closedJson); }
                    catch (JsonException) { forgedBlocked = true; }
                    if (!forgedBlocked) throw new InvalidOperationException("Default JSON must refuse Closed state");

                    // DomainRestorer restores the saved Closed state
                    var restorer = new DomainRestorer();
                    var restored = JsonSerializer.Deserialize<TicketState>(closedJson, restorer.CreateJsonOptions())!;
                    if (!Equals(resolved, restored)) throw new InvalidOperationException("Restored mismatch");

                    return restored switch
                    {
                        TicketState.Variants.Open => "open",
                        TicketState.Variants.Closed c => "closed:" + c.Resolution,
                    };
                }
            }
            """;

        var consumerComp = CompileConsumer(libRef, runnerCode, warningsAsErrors: true);
        using var consumerMs = new MemoryStream();
        var consumerEmit = consumerComp.Emit(consumerMs);
        Assert.True(consumerEmit.Success, string.Join("\n", consumerEmit.Diagnostics));

        var alc = new AssemblyLoadContext("ClosedRoundTrip_" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            _ = alc.LoadFromStream(new MemoryStream(libImage));
            var consumerAsm = alc.LoadFromStream(new MemoryStream(consumerMs.ToArray()));
            var result = (string)consumerAsm.GetType("Consumer.RoundTripProbe")!
                .GetMethod("VerifyAll", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, null)!;
            Assert.Equal("closed:done", result);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void AddedCase_AppearsInGeneratedDocs_AndCliMatchesConsumer()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-closed-docs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(tempDir, "Closed.trulic"), DomainV2);

            var run = VerifyRunner.Run(tempDir);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
            Assert.NotEmpty(run.Results);
            Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));

            var ownModules = run.OwnModules.ToList();
            var analysis = SemanticAnalyzer.Analyze(ownModules);
            var docs = DocSystemBuilder.Build(ownModules, analysis).System;
            var mod = docs.Modules.Single();
            var md = DocumentationMarkdownEmitter.Emit(docs, mod);
            var json = DocumentationJsonEmitter.Emit(docs);
            var html = DocumentationHtmlEmitter.Emit(docs, [new HtmlDocPage("m-" + mod.Name, mod.Name, md, mod.Name)], "");

            Assert.Contains("Delivered", md, StringComparison.Ordinal);
            Assert.Contains("TimedOut", md, StringComparison.Ordinal);
            Assert.Contains("Delivered", json, StringComparison.Ordinal);
            Assert.Contains("TimedOut", json, StringComparison.Ordinal);
            Assert.Contains("Delivered", html, StringComparison.Ordinal);
            Assert.Contains("TimedOut", html, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;
        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(content, Encoding.UTF8);
    }
}
