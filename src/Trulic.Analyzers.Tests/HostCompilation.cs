using System.Collections.Concurrent;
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
    /// The small domain the fire and silence snippets are written against. It
    /// declares an instant through every emitter family that lowers one —
    /// <c>ShapeEmitter</c>, <c>EntityEmitter</c>, <c>UnionEmitter</c>,
    /// <c>TypeEmitter</c>, <c>TransitionEmitter</c>, and <c>CommonEmitter</c>'s
    /// capability parameter — so each has a named fire test.
    /// <para>
    /// This is a fixture, not the gate's axis. <see cref="GeneratedIngressTests"/>
    /// derives its axis from the shipped corpus, because a fixture written here
    /// can only cover the constructs whoever wrote it thought of.
    /// </para>
    /// </summary>
    internal const string DomainModule = """
        module Host.Domain

        shape Booking {
          Id: String
          PlacedAt: Instant
        }

        // The zoneless half of ADR-0029. `MissingTimeZone` narrows to
        // `Instant`, so a `LocalDateTime` parameter takes a host System.DateTime of
        // any Kind. The boundary parser cannot cover the DIRECT call path. So
        // the analyzer's silence here is the only thing that states it.
        shape Opening {
          Id: String
          Label: LocalDateTime
        }

        pure OpensBefore(a: LocalDateTime, b: LocalDateTime): Boolean
        {
          return a < b

          verify "earlier is earlier" {
            ("2026-01-01T09:30", "2026-01-01T17:00") == true
          }
        }

        entity Reservation(Id) {
          Id: String
          HeldUntil: Instant
          Status: Slot

          transitions on Status {
            using [Moment]
            init Held

            Extend(until: Instant) {
              Held => Held
                with { HeldUntil: until }
            }

            verify "extends a hold" {
              Extend(Reservation.Holding, "2026-02-01T00:00:00Z", Moment: "2026-01-01T00:00:00Z")
                is { Status: Slot.Held }
            }
          }

          example Holding {
            Id: "r-1"
            HeldUntil: "2026-01-01T00:00:00Z"
            Status: Slot.Held
          }
        }

        union Slot {
          Held
          Released
        }

        union Event {
          Created(At: Instant)
          Cancelled
        }

        type Deadline: Instant

        pure Elapsed(at: Instant, now: Instant): Boolean
        {
          return now >= at

          verify "later is later" {
            ("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z") == true
          }
        }

        contextual Stamp(label: String, at: Instant): String
          using [Moment]
        {
          return label

          verify "keeps the label" {
            ("ready", "2026-01-01T00:00:00Z") == "ready"
          }
        }
        """;

    internal static ImmutableArray<Diagnostic> Analyze(string hostSource) => Run(Generate(hostSource));

    /// <summary>The generated domain alone, for tests that read the emitters' own output.</summary>
    internal static Compilation GeneratedDomain() => Generate(hostSource: "");

    /// <summary>
    /// The same, for arbitrary Trulic modules. <see cref="GeneratedIngressTests"/>
    /// drives the shipped corpus through this so the emitters, not a list in a
    /// test, decide which generated members take an instant.
    /// </summary>
    internal static Compilation GeneratedFrom(IReadOnlyList<string> modulePaths)
    {
        var modules = modulePaths
            .Select(path => (AdditionalText)new InMemoryAdditionalText(path, File.ReadAllText(path)))
            .ToArray();
        // A project compiles the extern implementations beside its modules; the
        // generator rejects a declared impl the compilation lacks (TRULIC3012).
        var impls = modulePaths
            .Select(Path.GetDirectoryName)
            .Distinct(StringComparer.Ordinal)
            .SelectMany(dir => Directory.GetFiles(dir!, "*.impl.cs"))
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path))
            .ToArray();
        return Generate(hostSource: "", modules, impls);
    }

    private static ImmutableArray<Diagnostic> Run(Compilation compilation, DiagnosticAnalyzer? analyzer = null)
    {
        var hostErrors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(
            hostErrors.Count == 0,
            "the host snippet must compile, or a silence assertion proves nothing:\n  "
                + string.Join("\n  ", hostErrors));

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(analyzer ?? new HostInstantConversionAnalyzer());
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

    private static readonly Lazy<ImmutableArray<MetadataReference>> CachedReferences = new(() =>
    {
        var platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = platform
            .Split(Path.PathSeparator)
            .Where(p => p.EndsWith(".dll", StringComparison.Ordinal))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(Trulic.Runtime.Option<>).Assembly.Location));
        references.Add(MetadataReference.CreateFromFile(typeof(Trulic.HostTesting.HostReport).Assembly.Location));
        return [.. references];
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly ConcurrentDictionary<string, ImmutableArray<SyntaxTree>> CachedGeneratedTrees = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, MetadataReference> CachedReferencedDomains = new(StringComparer.Ordinal);

    /// <summary>Compiles the generated domain separately so the analyzer receives metadata symbols.</summary>
    internal static ImmutableArray<Diagnostic> AnalyzeAgainstReferencedDomain(string hostSource, string? module = null, DiagnosticAnalyzer? analyzer = null)
    {
        var domainRef = CachedReferencedDomains.GetOrAdd(module ?? DomainModule, static source =>
        {
            var generated = Generate(hostSource: "", [new InMemoryAdditionalText("/domain/Discard.trulic", source)]);
            var domain = CSharpCompilation.Create(
                assemblyName: "Host.Domain.Compiled",
                syntaxTrees: generated.SyntaxTrees,
                references: CachedReferences.Value,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            using var image = new MemoryStream();
            var emit = domain.Emit(image);
            Assert.True(
                emit.Success,
                "the generated domain must compile on its own:\n  "
                    + string.Join("\n  ", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            return MetadataReference.CreateFromImage(image.ToArray());
        });

        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.AnalyzerHost",
            syntaxTrees: [CSharpSyntaxTree.ParseText(hostSource, path: HostFilePath)],
            references: CachedReferences.Value.Add(domainRef),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        return Run(compilation, analyzer);
    }

    internal static ImmutableArray<Diagnostic> AnalyzeDiscards(string hostSource, string module, bool referenced)
        => referenced
            ? AnalyzeAgainstReferencedDomain(hostSource, module, new DiscardedOutcomeAnalyzer())
            : Run(GenerateForCachedSingleModule(hostSource, "/domain/Discard.trulic", module), new DiscardedOutcomeAnalyzer());

    internal static ImmutableArray<Diagnostic> AnalyzeAliasDefaults(string hostSource, string module, bool referenced)
        => AnalyzeAliases(new AliasDefaultAnalyzer(), hostSource, module, referenced);

    internal static ImmutableArray<Diagnostic> AnalyzeAliasEqualities(string hostSource, string module, bool referenced)
        => AnalyzeAliases(new SiblingAliasEqualityAnalyzer(), hostSource, module, referenced);

    private static ImmutableArray<Diagnostic> AnalyzeAliases(DiagnosticAnalyzer analyzer, string hostSource, string module, bool referenced)
        => referenced
            ? AnalyzeAgainstReferencedDomain(hostSource, module, analyzer)
            : Run(GenerateForCachedSingleModule(hostSource, "/domain/Aliases.trulic", module), analyzer);

    private static CSharpCompilation GenerateForCachedSingleModule(string hostSource, string modulePath, string moduleSource)
    {
        var generatedTrees = CachedGeneratedTrees.GetOrAdd(modulePath + "\0" + moduleSource, _ =>
        {
            var baseCompilation = CSharpCompilation.Create(
                assemblyName: "Trulic.AnalyzerHost",
                syntaxTrees: [],
                references: CachedReferences.Value,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var driver = CSharpGeneratorDriver.Create(
                generators: [new TrulicGenerator().AsSourceGenerator()],
                additionalTexts: [new InMemoryAdditionalText(modulePath, moduleSource)],
                parseOptions: new CSharpParseOptions(LanguageVersion.Latest));

            driver.RunGeneratorsAndUpdateCompilation(baseCompilation, out var updated, out var generatorDiagnostics);
            var generatorErrors = generatorDiagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            Assert.True(
                generatorErrors.Count == 0,
                "the fixture module must compile:\n  " + string.Join("\n  ", generatorErrors));
            return updated.SyntaxTrees.ToImmutableArray();
        });

        return CSharpCompilation.Create(
            assemblyName: "Trulic.AnalyzerHost",
            syntaxTrees: generatedTrees.Insert(0, CSharpSyntaxTree.ParseText(hostSource, path: HostFilePath)),
            references: CachedReferences.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static CSharpCompilation Generate(string hostSource, AdditionalText[]? modules = null, SyntaxTree[]? impls = null)
    {
        if (modules is null && impls is null)
            return GenerateForCachedSingleModule(hostSource, "/domain/Domain.trulic", DomainModule);

        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.AnalyzerHost",
            syntaxTrees: [CSharpSyntaxTree.ParseText(hostSource, path: HostFilePath), .. impls ?? []],
            references: CachedReferences.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(
            generators: [new TrulicGenerator().AsSourceGenerator()],
            additionalTexts: modules ?? [new InMemoryAdditionalText("/domain/Domain.trulic", DomainModule)],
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

    private sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default)
            => SourceText.From(text);
    }
}
