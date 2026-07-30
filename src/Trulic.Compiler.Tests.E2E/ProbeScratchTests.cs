using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class ProbeScratchTests
{
    private static (List<string> codes, List<string> roslyn) Run(params string[] srcs)
    {
        var modules = srcs.Select(TrulicParser.Parse).ToList();
        var errs = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m))
            .Concat(modules.SelectMany(m => ManifestEmitter.Emit(m, modules))).ToList();
        var comp = CSharpCompilation.Create("Probe_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var rerr = comp.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id).Distinct().OrderBy(x => x).ToList();
        return (errs.Select(e => e.Code).Distinct().ToList(), rerr);
    }

    const string Pre = """
        module Probe.S
        union Other {
          Draft
          Nix
        }
        union Status {
          Draft
          Active
        }
        type SA: Status
        """;

    // (1) OVER-FIRE candidate: an alias-QUALIFIED value.
    [Fact]
    public void Probe_AliasQualifiedValue_ForeignTarget()
    {
        var r = Run(Pre + "\npure Make(flag: Boolean): Other {\n  return SA.Draft;\n}\n");
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    [Fact]
    public void Probe_AliasQualifiedValue_MatchingTarget()
    {
        // Is `SA.Draft` even a legal value when the target IS Status?
        var r = Run(Pre + "\npure Make(flag: Boolean): Status {\n  return SA.Draft;\n}\n");
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    [Fact]
    public void Probe_AliasTypedTarget_MustStillFire()
    {
        var r = Run(Pre + "\npure Make(flag: Boolean): SA {\n  return Other.Draft;\n}\n");
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    // (2) Selective import: Status NOT selected by the consumer.
    [Fact]
    public void Probe_SelectiveImportParameterType()
    {
        var lib = """
            module Probe.Lib
            union Status {
              Draft
              Active
            }
            pure Take(s: Status): Integer {
              return 1;
            }
            """;
        var consumer = """
            module Probe.Consumer
            import Probe.Lib { Take }
            union Other {
              Nix
            }
            pure Use(flag: Boolean): Integer {
              return Take(Other.Nix);
            }
            """;
        var r = Run(lib, consumer);
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    [Fact]
    public void Probe_SelectiveImport_SameUnionBaseline()
    {
        var lib = """
            module Probe.Lib
            union Status {
              Draft
              Active
            }
            pure Take(s: Status): Integer {
              return 1;
            }
            """;
        var consumer = """
            module Probe.Consumer
            import Probe.Lib { Take, Status }
            pure Use(flag: Boolean): Integer {
              return Take(Status.Draft);
            }
            """;
        var r = Run(lib, consumer);
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    // (3) Generic shape field instantiation.
    [Fact]
    public void Probe_GenericConstructField()
    {
        var r = Run(Pre + """

            shape Box<T> {
              Value: T
            }
            pure Make(flag: Boolean): Box<Status> {
              return Box<Status> { Value: Other.Nix };
            }
            """);
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    [Fact]
    public void Probe_GenericConstructField_SameUnion()
    {
        var r = Run(Pre + """

            shape Box<T> {
              Value: T
            }
            pure Make(flag: Boolean): Box<Status> {
              return Box<Status> { Value: Status.Draft };
            }
            """);
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    [Fact]
    public void Probe_GenericAnnotatedLetAndWith()
    {
        var r = Run(Pre + """

            shape Box<T> {
              Value: T
            }
            pure Make(b: Box<Status>): Box<Status> {
              let x: Box<Status> = b with { Value: Other.Nix };
              return x;
            }
            """);
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }

    [Fact]
    public void Probe_GenericVariantPayload()
    {
        var r = Run(Pre + """

            union Wrap<T> {
              Boxed(Inner: T)
            }
            pure Make(flag: Boolean): Wrap<Status> {
              return Wrap<Status>.Boxed(Other.Nix);
            }
            """);
        Assert.Fail($"analysis=[{string.Join(",", r.codes)}] roslyn=[{string.Join(",", r.roslyn)}]");
    }
}
