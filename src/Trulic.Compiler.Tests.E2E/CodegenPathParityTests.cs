using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.SourceGenerator;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Parity harness for issue #234: the build-time source generator
/// (<see cref="TrulicGenerator"/>, driven here through a real
/// <see cref="CSharpGeneratorDriver"/>) and the <c>trulic compile</c> CLI emit
/// path must produce <b>byte-identical</b> C# and the <b>same</b> diagnostic
/// codes/positions for the same input and consumer configuration. A diff is a
/// bug — see <c>docs/architecture.md</c>.
/// <para>
/// Both paths share one emit orchestration (<see cref="CodeGenPipeline"/>) and
/// the same parse → analyse front-end, so this suite is the executable proof
/// that neither has drifted. The two paths are driven with identical inputs
/// (same source file path strings, same <see cref="TrulicProjectConfig"/>) so
/// any difference is genuine divergence, never an incidental input mismatch.
/// </para>
/// </summary>
public partial class CodegenPathParityTests
{
    private static string Root => GoldenFile.RepoRoot();

    // ---------------------------------------------------------------------
    // Corpus
    // ---------------------------------------------------------------------

    /// <summary>
    /// Valid inputs that must emit identically. The #231 codegen snapshots are
    /// the canonical pinned forms (one self-contained module each); the
    /// shipped <c>examples/</c> and <c>stdlib/</c> corpora are each exercised
    /// as one multi-module compilation, which is the canonical adopter
    /// command over a directory and the way both are verified.
    /// </summary>
    public static IEnumerable<object[]> ValidCorpus()
    {
        var snapshots = Path.Combine(Root, "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots");
        foreach (var f in Directory.GetFiles(snapshots, "*.trulic").OrderBy(p => p, StringComparer.Ordinal))
            yield return new object[] { "snapshot:" + Path.GetFileNameWithoutExtension(f), new[] { f } };

        var examples = Directory.GetFiles(Path.Combine(Root, "examples"), "*.trulic")
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();
        yield return new object[] { "examples (group)", examples };

        // The stdlib is ONE compilation, like the examples: `Standard.Security`
        // imports the fixed-length aliases `Standard.Digests` declares, so a
        // module on its own no longer names every type it uses.
        var stdlib = Directory.GetFiles(Path.Combine(Root, "stdlib"), "*.trulic")
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();
        yield return new object[] { "stdlib (group)", stdlib };
    }

    /// <summary>Invalid inputs whose diagnostics must match across both paths.</summary>
    public static IEnumerable<object[]> InvalidCorpus()
    {
        foreach (var f in Directory.GetFiles(Path.Combine(Root, "samples", "bad"), "*.trulic")
                     .OrderBy(p => p, StringComparer.Ordinal))
            yield return new object[] { Path.GetFileName(f), f };
    }

    /// <summary>
    /// `trulic.json` scenarios both paths must agree on: no config at all, an
    /// empty object, a codegen-affecting setting (<c>namespace_prefix</c>), and
    /// codegen-irrelevant settings (formatting / diagnostic overrides). The
    /// build generator and `trulic.exe` must load the *same* config from the
    /// same file and therefore emit the same C# — see #234. `null` means no
    /// `trulic.json` is written.
    /// </summary>
    public static IEnumerable<object[]> ConfigVariants()
    {
        yield return new object[] { "none", null! };
        yield return new object[] { "empty", "{}" };
        yield return new object[] { "namespace_prefix", "{ \"namespace_prefix\": \"Acme.Billing.Domain\" }" };
        yield return new object[]
        {
            "codegen-irrelevant settings",
            "{ \"formatting\": { \"indentStyle\": \"Spaces2\" }, \"diagnostics\": { \"TRULIC6001\": \"error\" } }",
        };
    }

    private const string SampleModuleSource =
        "module Demo.Billing\n\n" +
        "shape Invoice {\n  Amount: Integer\n\n  example Sample {\n    Amount: 100\n  }\n}\n\n" +
        "pure Doubled(invoice: Invoice): Integer\n" +
        "{\n  return invoice.Amount + invoice.Amount;\n\n" +
        "  verify \"doubles the amount\" {\n    (Invoice.Sample) == 200\n  }\n}\n";

    // ---------------------------------------------------------------------
    // Tests
    // ---------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(ValidCorpus))]
    public void Codegen_Is_Identical_Across_Paths(string label, string[] files)
    {
        var inputs = files.Select(f => (Path: f, Source: File.ReadAllText(f))).ToArray();

        var (cli, cliDiags) = RunCliEmit(inputs, config: null);
        Assert.DoesNotContain(cliDiags, d => d.Severity == CompilerSeverity.Error);
        Assert.NotEmpty(cli); // a valid corpus must actually emit something

        var (sg, sgDiags) = RunGenerator(inputs, configFile: null);
        Assert.DoesNotContain(sgDiags, d => d.Severity == RoslynSeverity.Error);

        AssertSourcesEqual(label, sourceGenerator: sg, cli: cli);
    }

    [Theory]
    [MemberData(nameof(ConfigVariants))]
    public void Same_Config_Loaded_By_Both_Paths_Yields_Identical_Codegen(string label, string? configJson)
    {
        // Exercise the *real* config-loading entry points on each side, from one
        // on-disk trulic.json — the generator must end up with the same config
        // as `trulic.exe`, or it emits divergent C# for the same project.
        var dir = Directory.CreateTempSubdirectory("trulic-config-parity-").FullName;
        try
        {
            var trulicPath = Path.Combine(dir, "Sample.trulic");
            File.WriteAllText(trulicPath, SampleModuleSource);

            (string Path, string Source)? configFile = null;
            if (configJson is not null)
            {
                var configPath = Path.Combine(dir, TrulicProjectConfigLoader.FileName);
                File.WriteAllText(configPath, configJson);
                configFile = (configPath, configJson);
            }

            // CLI / trulic.exe loads via walk-up Discover from the input dir
            // (exactly what CompileCommand does). The generator can't touch
            // the filesystem, so it Parses the trulic.json handed to it as an
            // AdditionalFile. Both must yield the same config from the same bytes.
            var (cliConfig, cliConfigDiags) = TrulicProjectConfigLoader.Discover(dir);
            var (sgConfig, _) = configFile is { } cf
                ? TrulicProjectConfigLoader.Parse(cf.Source, cf.Path)
                : (TrulicProjectConfig.Empty, (IReadOnlyList<CompilerDiagnostic>)System.Array.Empty<CompilerDiagnostic>());
            Assert.DoesNotContain(cliConfigDiags, d => d.Severity == CompilerSeverity.Error);
            AssertConfigEqual(label, cliConfig, sgConfig);

            var input = new[] { (Path: trulicPath, Source: SampleModuleSource) };

            var (cli, cliDiags) = RunCliEmit(input, cliConfig);
            Assert.DoesNotContain(cliDiags, d => d.Severity == CompilerSeverity.Error);
            Assert.NotEmpty(cli);

            var (sg, sgDiags) = RunGenerator(input, configFile);
            Assert.DoesNotContain(sgDiags, d => d.Severity == RoslynSeverity.Error);

            AssertSourcesEqual($"config={label}", sourceGenerator: sg, cli: cli);

            // Sanity: the codegen-affecting setting actually reached emission, so
            // this isn't passing only because the config was ignored on both sides.
            if (label == "namespace_prefix")
                Assert.Contains(cli.Values, v => v.Contains("namespace Acme.Billing.Domain", StringComparison.Ordinal));
        }
        finally
        {
            // Best-effort cleanup: a transient file lock in CI must not fail the
            // run or mask a real test failure from the try block.
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Theory]
    [InlineData(null, RoslynSeverity.Warning, 1)]
    [InlineData("warning", RoslynSeverity.Warning, 1)]
    [InlineData("error", RoslynSeverity.Error, 1)]
    [InlineData("info", RoslynSeverity.Info, 1)]
    [InlineData("none", RoslynSeverity.Info, 0)]
    public void ComplexityCeiling_UsesTheSharedConfigInTheGenerator(string? severity, RoslynSeverity expected, int count)
    {
        const string source = """
            module Test.Metrics
            pure Pick(b: Boolean): Integer
            {
              return b ? 1 : 0

              verify "both" { (true) == 1
                (false) == 0 }
            }
            """;
        var config = "{\"complexity\":{\"max\":1}" + (severity is null ? "" : ",\"diagnostics\":{\"TRULIC3023\":\"" + severity + "\"}") + "}";
        var (_, diagnostics) = RunGenerator([(Path: "/g/Ceiling.trulic", Source: source)], (Path: "/g/trulic.json", Source: config));
        var findings = diagnostics.Where(d => d.Id == "TRULIC3023").ToArray();
        Assert.Equal(count, findings.Length);
        if (count != 0) Assert.Equal(expected, findings[0].Severity);
    }

    [Fact]
    public void AnIncompleteVariantMatch_StopsBothGenerators()
    {
        const string source = """
            module Incomplete
            union State { A, B }
            pure Pick(s: State): Integer
            {
              return match s { A => 1 }

              verify "a" { (State.A) == 1 }
            }
            """;
        var input = new[] { (Path: "/g/Incomplete.trulic", Source: source) };
        var (cli, cliDiagnostics) = RunCliEmit(input, TrulicProjectConfig.Empty);
        Assert.Empty(cli);
        Assert.Equal(new[] { ("TRULIC2077", CompilerSeverity.Error) },
            cliDiagnostics.Select(d => (d.Code, d.Severity)).ToArray());
        var (generated, diagnostics) = RunGenerator(input, configFile: null);
        Assert.Empty(generated);
        Assert.Equal(new[] { ("TRULIC2077", RoslynSeverity.Error) },
            diagnostics.Select(d => (d.Id, d.Severity)).ToArray());
    }

    [Fact]
    public void Hint_Names_Are_Qualified_Only_When_They_Collide_Across_Modules()
    {
        // Two modules each declare a `Status` union (a legal cross-module name
        // clash) plus a uniquely-named shape. EmitProject must module-qualify
        // only the colliding files; the unique ones keep their bare hint names.
        var one = (Path: "/parity/One.trulic",
            Source: "module Acme.One\n\nunion Status {\n  Active\n  Closed\n}\n\n" +
                    "shape Alpha {\n  State: Status\n\n  example E {\n    State: Status.Active\n  }\n}\n");
        var two = (Path: "/parity/Two.trulic",
            Source: "module Acme.Two\n\nunion Status {\n  On\n  Off\n}\n\n" +
                    "shape Beta {\n  State: Status\n\n  example E {\n    State: Status.On\n  }\n}\n");

        var (sources, diags) = RunCliEmit(new[] { one, two }, config: null);
        Assert.DoesNotContain(diags, d => d.Severity == CompilerSeverity.Error);

        // The clashing union is qualified on both sides; the bare name is gone.
        Assert.Contains("Acme.One.Status.g.cs", sources.Keys);
        Assert.Contains("Acme.Two.Status.g.cs", sources.Keys);
        Assert.DoesNotContain("Status.g.cs", sources.Keys);

        // The uniquely-named shapes keep their short, unqualified hint names.
        Assert.Contains("Alpha.g.cs", sources.Keys);
        Assert.Contains("Beta.g.cs", sources.Keys);
        Assert.DoesNotContain("Acme.One.Alpha.g.cs", sources.Keys);
    }

    [Fact]
    public void Collision_Qualifier_Is_Injective_For_Dot_Vs_Underscore_Module_Names()
    {
        // `Acme.One` and `Acme_One` are distinct legal module names that a
        // sanitising prefix (Replace('.','_')) would collapse to the same token.
        // Both declare a `Status` union, so both files are qualified — the
        // qualifier must keep them distinct or AddSource throws.
        var dotted = (Path: "/parity/Dotted.trulic",
            Source: "module Acme.One\n\nunion Status {\n  Active\n  Closed\n}\n");
        var underscored = (Path: "/parity/Underscored.trulic",
            Source: "module Acme_One\n\nunion Status {\n  On\n  Off\n}\n");

        // RunGenerator asserts the generator didn't throw on AddSource; RunCliEmit
        // asserts no duplicate hint name — together they pin injectivity.
        var (cli, cliDiags) = RunCliEmit(new[] { dotted, underscored }, config: null);
        Assert.DoesNotContain(cliDiags, d => d.Severity == CompilerSeverity.Error);
        var (sg, _) = RunGenerator(new[] { dotted, underscored }, configFile: null);

        Assert.Contains("Acme.One.Status.g.cs", cli.Keys);
        Assert.Contains("Acme_One.Status.g.cs", cli.Keys);
        AssertSourcesEqual("dot-vs-underscore", sourceGenerator: sg, cli: cli);
    }

    /// <summary>The compiler of C# ignores the case of a file name, and a generic type is another type than a plain one
    /// with its name.</summary>
    [Fact]
    public void TypesOfOneName_ByArityOrByCase_GetTheirOwnFiles()
    {
        var input = new[]
        {
            (Path: "/parity/Box.trulic", Source: """
                module Acme.Box

                shape BoxFunctions<T> {
                  Value: T
                }

                shape Lid {
                  Width: Integer
                }

                shape LID {
                  Height: Integer
                }

                pure Twice(n: Integer): Integer {
                  return n * 2

                  verify "twice" { (1) == 2 }
                }
                """),
        };

        var (cli, diagnostics) = RunCliEmit(input, config: null);
        Assert.DoesNotContain(diagnostics, d => d.Severity == CompilerSeverity.Error);
        var (sg, _) = RunGenerator(input, configFile: null);

        Assert.Equal(2, cli.Keys.Count(name => name.StartsWith("Acme.Box.BoxFunctions", StringComparison.Ordinal)));
        Assert.Equal(cli.Count, cli.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        AssertSourcesEqual("arity-and-case", sourceGenerator: sg, cli: cli);
    }

    [Fact]
    public void Generator_Attaches_Source_File_To_Parse_Diagnostics()
    {
        // A parse diagnostic must report against its originating .trulic file so
        // IDE/MSBuild consumers can navigate to it (the generator knows each
        // AdditionalText.Path). The unclosed shape body yields a positioned
        // parse error.
        const string path = "/proj/Broken.trulic";
        var input = new[] { (Path: path, Source: "module Demo.Broken\n\nshape Order {\n  Total: Integer\n") };

        var (_, sgDiags) = RunGenerator(input, configFile: null);

        // The parse error carries its .trulic file and a non-zero character
        // offset (computed from the file text), not a TextSpan parked at char 0.
        Assert.Contains(sgDiags, d =>
            d.Location != Location.None
            && d.Location.GetLineSpan().Path == path
            && d.Location.SourceSpan.Start > 0);
    }

    [Fact]
    public void Generator_Applies_Config_Severity_Overrides_To_Reported_Diagnostics()
    {
        // Two same-typed positional row inputs yield TRULIC6006. trulic.json
        // can change or suppress it, and the
        // generator must surface the same severity the CLI renders via
        // ApplyOverrides (#234).
        const string src =
            "module Demo.RowLabels\n\n" +
            "pure Add(left: Integer, right: Integer): Integer\n" +
            "{\n  return left + right;\n\n" +
            "  verify \"row\" {\n    (1, 2) == 3\n  }\n}\n";
        var input = new[] { (Path: "/g/Guard.trulic", Source: src) };

        // Baseline (no config): the suggestion is reported below error severity.
        var (_, baseDiags) = RunCliEmit(input, config: null);
        var suggestion = baseDiags.FirstOrDefault(d => d.Code == "TRULIC6006");
        Assert.NotNull(suggestion);
        Assert.NotEqual(CompilerSeverity.Error, suggestion!.Severity);

        // Escalated to error: the generator reports it as an error (and still
        // emits, like the CLI compiles regardless of overrides).
        var escalate = $"{{ \"diagnostics\": {{ \"{suggestion.Code}\": \"error\" }} }}";
        var (sgUpSources, sgUpDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: escalate));
        Assert.Contains(sgUpDiags, d => d.Id == suggestion.Code && d.Severity == RoslynSeverity.Error);
        Assert.NotEmpty(sgUpSources); // an escalated suggestion doesn't stop codegen

        var inform = $"{{ \"diagnostics\": {{ \"{suggestion.Code}\": \"info\" }} }}";
        var (_, sgInfoDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: inform));
        Assert.Contains(sgInfoDiags, d => d.Id == suggestion.Code && d.Severity == RoslynSeverity.Info);

        // Suppressed: the generator drops it entirely.
        var suppress = $"{{ \"diagnostics\": {{ \"{suggestion.Code}\": \"none\" }} }}";
        var (_, sgOffDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: suppress));
        Assert.DoesNotContain(sgOffDiags, d => d.Id == suggestion.Code);
    }

    private const string ClaimOnlySource =
        "module Demo.ClaimOnly\n\n" +
        "pure Same(n: Integer): Integer\n" +
        "{\n  return n;\n\n" +
        "  verify \"identity\" forall (n: Integer) {\n    (n) == n\n  }\n}\n";

    [Fact]
    public void MissingSuccessRow_StopsBothPathsDespiteOverride()
    {
        var input = new[] { (Path: "/g/ClaimOnly.trulic", Source: ClaimOnlySource) };
        const string json = "{ \"diagnostics\": { \"TRULIC3001\": \"warning\" } }";
        var (config, configDiags) = TrulicProjectConfigLoader.Parse(json, "/g/trulic.json");
        Assert.Equal("TRULIC4006", Assert.Single(configDiags).Code);

        var (cli, cliDiags) = RunCliEmit(input, config);
        Assert.Contains(cliDiags, d => d.Code == "TRULIC3001" && d.Severity == CompilerSeverity.Error);
        Assert.Empty(cli);

        var (sg, sgDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: json));
        Assert.Equal(
            new[] { ("TRULIC4006", RoslynSeverity.Warning), ("TRULIC3001", RoslynSeverity.Error) },
            sgDiags.Select(d => (d.Id, d.Severity)).ToArray());
        Assert.Empty(sg);
    }

    [Fact]
    public void An_Error_Not_Lowered_Still_Stops_Codegen_On_Both_Paths()
    {
        var input = new[] { (Path: "/g/ClaimOnly.trulic", Source: ClaimOnlySource) };
        const string json = "{ \"diagnostics\": { \"TRULIC6001\": \"none\" } }";
        var (config, configDiags) = TrulicProjectConfigLoader.Parse(json, "/g/trulic.json");
        Assert.Empty(configDiags);

        var (cli, _) = RunCliEmit(input, config);
        Assert.Empty(cli);

        var (sg, sgDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: json));
        Assert.Empty(sg);
        Assert.Equal(
            new[] { ("TRULIC3001", RoslynSeverity.Error) },
            sgDiags.Select(d => (d.Id, d.Severity)).ToArray());
    }

    [Fact]
    public void An_Error_In_TrulicJson_Stops_Codegen_Even_When_It_Lowers_That_Error()
    {
        // The CLI stops on a trulic.json error before it reads a source, so the
        // generator must too, even when the same file lowers the code it raised.
        // Both report it as written, an error (pass-8 N16): the generator
        // reported it at the severity the erroneous file gave it, a warning,
        // where `trulic compile` printed ERR and exited 1.
        var input = new[] { (Path: "/g/Sample.trulic", Source: SampleModuleSource) };
        const string json =
            "{ \"namespace_prefix\": \"1bad\", \"diagnostics\": { \"TRULIC4008\": \"warning\" } }";
        var (_, configDiags) = TrulicProjectConfigLoader.Parse(json, "/g/trulic.json");

        var (sg, sgDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: json));
        Assert.Empty(sg);
        Assert.Equal(
            new[] { ("TRULIC4008", RoslynSeverity.Error) },
            sgDiags.Select(d => (d.Id, d.Severity)).ToArray());
        Assert.Equal(
            new[] { ("TRULIC4008", CompilerSeverity.Error) },
            configDiags.Select(d => (d.Code, d.Severity)).ToArray());
    }

    [Theory]
    [MemberData(nameof(InvalidCorpus))]
    public void Diagnostics_Are_Identical_Across_Paths(string name, string file)
    {
        var inputs = new[] { (Path: file, Source: File.ReadAllText(file)) };

        var (_, cliDiags) = RunCliEmit(inputs, config: null);
        var (_, sgDiags) = RunGenerator(inputs, configFile: null);

        // Every bad sample is invalid by construction: both paths must reject it.
        Assert.Contains(cliDiags, d => d.Severity == CompilerSeverity.Error);

        var cli = cliDiags.Select(d => DiagKey(d.Code, d.Severity, d.Location.Line, d.Location.Column)).ToList();
        var sg = sgDiags.Select(ToKey).ToList();

        AssertDiagnosticsEqual(name, sourceGenerator: sg, cli: cli);
    }

    // ---------------------------------------------------------------------
    // Path drivers
    // ---------------------------------------------------------------------

    /// <summary>
    /// The CLI / <c>trulic compile</c> codegen path: parse every file, analyse
    /// whatever parsed (reporting parse + semantic diagnostics together, like
    /// the runner), and — only when there are no errors — emit through the
    /// shared <see cref="CodeGenPipeline"/>. This mirrors
    /// <c>VerificationPipeline.EmitAll</c> exactly without pulling in the
    /// Roslyn-compile / execute tail the CLI does afterwards.
    /// </summary>
    private static (SortedDictionary<string, string> Sources, List<CompilerDiagnostic> Diagnostics) RunCliEmit(
        IReadOnlyList<(string Path, string Source)> trulicFiles,
        TrulicProjectConfig? config)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        var modules = new List<ParsedModule>();
        var paths = new List<string>();

        foreach (var (path, source) in trulicFiles)
        {
            var (module, fileDiags) = TrulicParser.TryParse(source);
            diagnostics.AddRange(fileDiags);
            if (module is not null)
            {
                modules.Add(module);
                paths.Add(path);
            }
        }

        if (modules.Count > 0)
            diagnostics.AddRange(SemanticAnalyzer.Analyze(modules, config).Diagnostics);

        // Gated by the runner's own predicate, so the harness cannot keep a
        // copy of the rule the runner has since changed: an error trulic.json
        // lowers no longer stops emission, one it leaves an error does (#1276).
        var sources = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Trulic.Verification.Internal.VerificationPipeline.StopTheRun(diagnostics, config))
        {
            foreach (var (hintName, text) in CodeGenPipeline.EmitProject(modules, paths, config))
            {
                // Mirror AddSource: a duplicate hint name is a project-wide
                // collision bug, not something to silently overwrite.
                Assert.False(sources.ContainsKey(hintName),
                    $"EmitProject produced a duplicate hint name '{hintName}'.");
                sources[hintName] = text;
            }
        }

        return (sources, diagnostics);
    }

    /// <summary>
    /// The build-time path: run the real <see cref="TrulicGenerator"/> through a
    /// <see cref="CSharpGeneratorDriver"/> with the inputs as AdditionalTexts,
    /// then read back its generated sources and reported diagnostics.
    /// </summary>
    private static (SortedDictionary<string, string> Sources, List<Diagnostic> Diagnostics) RunGenerator(
        IReadOnlyList<(string Path, string Source)> trulicFiles,
        (string Path, string Source)? configFile)
    {
        var additional = new List<AdditionalText>();
        foreach (var (path, source) in trulicFiles)
            additional.Add(new InMemoryAdditionalText(path, source));
        if (configFile is { } cf)
            additional.Add(new InMemoryAdditionalText(cf.Path, cf.Source));

        // The generator emits source text, so the host needs no metadata
        // references. It does check that the project compiles each declared
        // extern impl, so the impl files beside on-disk modules join the host.
        var impls = trulicFiles
            .Select(f => Path.GetDirectoryName(f.Path))
            .Where(Directory.Exists)
            .Distinct(StringComparer.Ordinal)
            .SelectMany(dir => Directory.GetFiles(dir!, "*.impl.cs"))
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path))
            .ToArray();
        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.ParityHost",
            syntaxTrees: impls,
            references: Array.Empty<MetadataReference>(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(
            generators: new[] { new TrulicGenerator().AsSourceGenerator() },
            additionalTexts: additional,
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest));

        var run = driver.RunGenerators(compilation).GetRunResult();
        var result = run.Results.Single();
        Assert.True(result.Exception is null, "generator threw: " + result.Exception);

        var sources = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var generated in result.GeneratedSources)
            sources[generated.HintName] = generated.SourceText.ToString();

        // TRULIC4011 is the generator's own note that no trulic.json reached
        // it; the CLI never builds without one, so it has no counterpart here.
        return (sources, result.Diagnostics
            .Where(d => d.Id != Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig)
            .ToList());
    }

    // ---------------------------------------------------------------------
    // Comparisons
    // ---------------------------------------------------------------------

    private static void AssertSourcesEqual(
        string label,
        SortedDictionary<string, string> sourceGenerator,
        SortedDictionary<string, string> cli)
    {
        var onlySg = sourceGenerator.Keys.Except(cli.Keys).ToList();
        var onlyCli = cli.Keys.Except(sourceGenerator.Keys).ToList();
        if (onlySg.Count > 0 || onlyCli.Count > 0)
        {
            Assert.Fail(
                $"[{label}] generated file set differs between paths.\n" +
                $"  only in SourceGenerator: {string.Join(", ", onlySg)}\n" +
                $"  only in CLI emit:        {string.Join(", ", onlyCli)}");
        }

        foreach (var hint in cli.Keys)
        {
            if (!string.Equals(sourceGenerator[hint], cli[hint], StringComparison.Ordinal))
            {
                Assert.Fail(
                    $"[{label}] generated source for '{hint}' differs between the SourceGenerator and CLI paths.\n" +
                    "--- SourceGenerator ---\n" + sourceGenerator[hint] +
                    "\n--- CLI emit ---\n" + cli[hint]);
            }
        }
    }

    private static void AssertDiagnosticsEqual(
        string name,
        List<(string Code, CompilerSeverity Severity, int Line, int Column)> sourceGenerator,
        List<(string Code, CompilerSeverity Severity, int Line, int Column)> cli)
    {
        static string Render(IEnumerable<(string Code, CompilerSeverity Severity, int Line, int Column)> ds) =>
            string.Join("\n  ", ds
                .OrderBy(d => d.Code, StringComparer.Ordinal)
                .ThenBy(d => d.Line).ThenBy(d => d.Column).ThenBy(d => d.Severity)
                .Select(d => $"{d.Code} {d.Severity} ({d.Line},{d.Column})"));

        var sgSorted = sourceGenerator
            .OrderBy(d => d.Code, StringComparer.Ordinal).ThenBy(d => d.Line).ThenBy(d => d.Column).ThenBy(d => d.Severity)
            .ToList();
        var cliSorted = cli
            .OrderBy(d => d.Code, StringComparer.Ordinal).ThenBy(d => d.Line).ThenBy(d => d.Column).ThenBy(d => d.Severity)
            .ToList();

        if (!sgSorted.SequenceEqual(cliSorted))
        {
            Assert.Fail(
                $"[{name}] diagnostics differ between the SourceGenerator and CLI paths.\n" +
                "--- SourceGenerator ---\n  " + Render(sourceGenerator) +
                "\n--- CLI emit ---\n  " + Render(cli));
        }
    }

    /// <summary>
    /// Assert two <see cref="TrulicProjectConfig"/> values are equal field by
    /// field. Record equality won't do — `Trackers` and `Diagnostics` are
    /// dictionaries compared by reference — so the maps are compared by content.
    /// This is the precise "the generator sees the same config as trulic.exe"
    /// guarantee (#234).
    /// </summary>
    private static void AssertConfigEqual(string label, TrulicProjectConfig cli, TrulicProjectConfig sg)
    {
        Assert.Equal(cli.NamespacePrefix, sg.NamespacePrefix);
        Assert.Equal(cli.TrulicLang, sg.TrulicLang);
        Assert.Equal(cli.Verify?.MaxParallelSmt, sg.Verify?.MaxParallelSmt);
        Assert.Equal(cli.Formatting?.LineWidth, sg.Formatting?.LineWidth);
        Assert.Equal(cli.Formatting?.IndentStyle, sg.Formatting?.IndentStyle);

        static IEnumerable<KeyValuePair<string, T>> Sorted<T>(IReadOnlyDictionary<string, T> m) =>
            m.OrderBy(kv => kv.Key, StringComparer.Ordinal);

        Assert.True(
            Sorted(cli.Trackers).SequenceEqual(Sorted(sg.Trackers)),
            $"[{label}] tracker maps differ between the CLI and generator config loaders.");
        Assert.True(
            Sorted(cli.Diagnostics).SequenceEqual(Sorted(sg.Diagnostics)),
            $"[{label}] diagnostic-override maps differ between the CLI and generator config loaders.");
    }

    /// <summary>
    /// Project a CLI-side Trulic diagnostic onto the comparison key, applying the
    /// same position normalisation the generator does (a position with a
    /// non-positive line/column has no Roslyn location, so both sides report it
    /// at (0,0)).
    /// </summary>
    private static (string, CompilerSeverity, int, int) DiagKey(string code, CompilerSeverity severity, int line, int column)
        => line < 1 || column < 1 ? (code, severity, 0, 0) : (code, severity, line, column);

    /// <summary>Project a generator-side Roslyn diagnostic onto the comparison key.</summary>
    private static (string Code, CompilerSeverity Severity, int Line, int Column) ToKey(Diagnostic d)
    {
        var severity = d.Severity switch
        {
            RoslynSeverity.Error => CompilerSeverity.Error,
            RoslynSeverity.Warning => CompilerSeverity.Warning,
            _ => CompilerSeverity.Info,
        };

        if (d.Location == Location.None)
            return (d.Id, severity, 0, 0);

        var start = d.Location.GetLineSpan().StartLinePosition;
        return (d.Id, severity, start.Line + 1, start.Character + 1);
    }

    private sealed class InMemoryAdditionalText : AdditionalText
    {
        private readonly SourceText _text;

        public InMemoryAdditionalText(string path, string content)
        {
            Path = path;
            _text = SourceText.From(content, Encoding.UTF8);
        }

        public override string Path { get; }

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    [Fact]
    public void SourceGenerator_AttributesSemanticDiagnosticsToModuleFilePathAndSpan()
    {
        const string alphaPath = "/workspace/src/Alpha.trulic";
        const string betaPath = "/workspace/src/Beta.trulic";
        const string alphaSource = """
            module Alpha

            pure Good(x: Integer): Integer {
              return x + 1
            }
            """;
        const string betaSource = """
            module Beta

            pure Bad(x: Integer): Integer {
              return unknownName
            }
            """;

        var (_, diagnostics) = RunGenerator(
            [(alphaPath, alphaSource), (betaPath, betaSource)],
            ("/workspace/trulic.json", "{}"));

        var undefinedRef = Assert.Single(diagnostics, d => d.Id == "TRULIC2002");
        var betaSpan = undefinedRef.Location.GetLineSpan();
        Assert.Equal(betaPath, betaSpan.Path);
        Assert.Equal(4, betaSpan.StartLinePosition.Line + 1);
        Assert.Equal(10, betaSpan.StartLinePosition.Character + 1);
        Assert.True(undefinedRef.Location.SourceSpan.Start > 0);

        var alphaVerify = Assert.Single(diagnostics, d => d.Id == "TRULIC3001" && d.Location.GetLineSpan().Path == alphaPath);
        Assert.Equal(3, alphaVerify.Location.GetLineSpan().StartLinePosition.Line + 1);
    }
}
