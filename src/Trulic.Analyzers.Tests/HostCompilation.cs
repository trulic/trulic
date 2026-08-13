using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Trulic.SourceGenerator;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// Builds the compilation a real host gets: the host's own C# plus the output of
/// the real <see cref="TrulicGenerator"/>, run through a real
/// <see cref="CSharpGeneratorDriver"/>. The analyzer decides what is generated
/// from the file paths Roslyn gives generator output, so nothing here may stand
/// in for the generator — a fake would pin the harness instead of the rule.
/// </summary>
internal static class HostCompilation
{
    internal const string HostFilePath = "/host/HostCode.cs";

    /// <summary>
    /// The domain every host snippet is written against. It declares an instant
    /// through every construct that lowers one, so the emitters — not a list in
    /// this file — decide which generated members take a
    /// <c>System.DateTimeOffset</c>:
    /// <c>ShapeEmitter</c>, <c>EntityEmitter</c>, <c>UnionEmitter</c>,
    /// <c>TypeEmitter</c>, and <c>CommonEmitter</c>'s capability parameter.
    /// <c>GeneratedIngressTests</c> reads that set back out of the generated
    /// assembly and holds the rule to it.
    /// </summary>
    internal const string DomainModule = """
        module Host.Domain

        shape Booking {
          Id: String
          PlacedAt: DateTime
        }

        entity Reservation(Id) {
          Id: String
          HeldUntil: DateTime
        }

        union Event {
          Created(At: DateTime)
          Cancelled
        }

        type Deadline: DateTime

        pure Elapsed(at: DateTime, now: DateTime): Boolean
          verify "later is later" {
            ("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z") == true
          }
        {
          return now >= at;
        }

        contextual Stamp(label: String, at: DateTime): String
          using [Moment]
          verify "keeps the label" {
            ("ready", "2026-01-01T00:00:00Z") == "ready"
          }
        {
          return label;
        }
        """;

    internal static ImmutableArray<Diagnostic> Analyze(string hostSource) => Run(Generate(hostSource));

    /// <summary>The generated domain alone, for tests that read the emitters' own output.</summary>
    internal static Compilation GeneratedDomain() => Generate(hostSource: "");

    private static ImmutableArray<Diagnostic> Run(Compilation compilation)
    {
        var hostErrors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(
            hostErrors.Count == 0,
            "the host snippet must compile, or a silence assertion proves nothing:\n  "
                + string.Join("\n  ", hostErrors));

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new HostInstantConversionAnalyzer());
        var diagnostics = compilation
            .WithAnalyzers(analyzers, new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty))
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();

        // AD0001 is the analyzer itself throwing. Roslyn swallows it into a
        // diagnostic, so an unasserted crash would read as silence.
        var crashes = diagnostics.Where(d => d.Id == "AD0001").ToList();
        Assert.True(crashes.Count == 0, "the analyzer threw:\n  " + string.Join("\n  ", crashes));

        return diagnostics;
    }

    /// <summary>
    /// The same host code, but with the generated domain already compiled into a
    /// referenced assembly. The receiving symbols then come from metadata and
    /// carry no declaration to read, which is the documented decline: the
    /// analyzer cannot determine positively that the site is generated, so it
    /// must say nothing rather than guess.
    /// </summary>
    internal static ImmutableArray<Diagnostic> AnalyzeAgainstReferencedDomain(string hostSource)
    {
        var generated = Generate(hostSource: "");
        var domain = CSharpCompilation.Create(
            assemblyName: "Host.Domain.Compiled",
            syntaxTrees: generated.SyntaxTrees,
            references: References(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var image = new MemoryStream();
        var emit = domain.Emit(image);
        Assert.True(
            emit.Success,
            "the generated domain must compile on its own:\n  "
                + string.Join("\n  ", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;

        var references = References().ToList();
        references.Add(MetadataReference.CreateFromStream(image));

        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.AnalyzerHost",
            syntaxTrees: [CSharpSyntaxTree.ParseText(hostSource, path: HostFilePath)],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        return Run(compilation);
    }

    private static CSharpCompilation Generate(string hostSource)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.AnalyzerHost",
            syntaxTrees: [CSharpSyntaxTree.ParseText(hostSource, path: HostFilePath)],
            references: References(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(
            generators: [new TrulicGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText("/domain/Domain.trulic", DomainModule)],
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest));

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);

        var generatorErrors = generatorDiagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(
            generatorErrors.Count == 0,
            "the fixture module must compile:\n  " + string.Join("\n  ", generatorErrors));

        return (CSharpCompilation)updated;
    }

    private static List<MetadataReference> References()
    {
        var platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = platform
            .Split(Path.PathSeparator)
            .Where(p => p.EndsWith(".dll", StringComparison.Ordinal))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(Trulic.Runtime.Option<>).Assembly.Location));
        return references;
    }

    private sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default)
            => SourceText.From(text);
    }
}
