using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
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
/// <see cref="CSharpGeneratorDriver"/>) and the <c>compile verify</c> CLI emit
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
public class CodegenPathParityTests
{
    private static string Root => GoldenFile.RepoRoot();

    // ---------------------------------------------------------------------
    // Corpus
    // ---------------------------------------------------------------------

    /// <summary>
    /// Valid inputs that must emit identically. The #231 codegen snapshots are
    /// the canonical pinned forms (one self-contained module each); the shipped
    /// <c>examples/</c> corpus is exercised as one multi-module compilation
    /// (the canonical adopter command verifies the whole directory); each
    /// <c>stdlib</c> module — including the extern ones — is exercised on its
    /// own, matching how the stdlib is verified.
    /// </summary>
    public static IEnumerable<object[]> ValidCorpus()
    {
        var snapshots = Path.Combine(Root, "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots");
        foreach (var f in Directory.GetFiles(snapshots, "*.trulic").OrderBy(p => p, StringComparer.Ordinal))
            yield return new object[] { "snapshot:" + Path.GetFileNameWithoutExtension(f), new[] { f } };

        var examples = Directory.GetFiles(Path.Combine(Root, "examples"), "*.trulic")
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();
        yield return new object[] { "examples (group)", examples };

        foreach (var f in Directory.GetFiles(Path.Combine(Root, "stdlib"), "*.trulic").OrderBy(p => p, StringComparer.Ordinal))
            yield return new object[] { "stdlib:" + Path.GetFileNameWithoutExtension(f), new[] { f } };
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
        "  verify \"doubles the amount\" {\n    (Invoice.Sample) == 200\n  }\n" +
        "{\n  return invoice.Amount + invoice.Amount;\n}\n";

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
            // (exactly what CompileVerifyCommand does). The generator can't touch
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

    [Fact]
    public void Builtin_Error_Owner_Is_Deterministic_Regardless_Of_Input_Order()
    {
        // Two modules reject the built-in (undeclared) DivisionError, so exactly
        // one synthesises `DivisionError.g.cs` — the canonically-first module
        // (Alpha.M). The owner (and thus the synthetic error's namespace) must
        // not depend on the order files are handed in, or the generator and CLI
        // could emit it into different namespaces in production.
        var alpha = (Path: "/p/Alpha.trulic",
            Source: "module Alpha.M\n\npure Div(total: Integer, parts: Integer): Decimal\n" +
                    "  rejects DivisionError\n  check parts != 0 rejects DivisionError.DivideByZero\n  verify \"exact\" {\n    (20, 2) == 10\n  }\n{\n  return total / parts;\n}\n");
        var zeta = (Path: "/p/Zeta.trulic",
            Source: "module Zeta.M\n\npure Div(total: Integer, parts: Integer): Decimal\n" +
                    "  rejects DivisionError\n  check parts != 0 rejects DivisionError.DivideByZero\n  verify \"exact\" {\n    (20, 2) == 10\n  }\n{\n  return total / parts;\n}\n");

        var (forward, fDiags) = RunCliEmit(new[] { alpha, zeta }, config: null);
        var (reverse, rDiags) = RunCliEmit(new[] { zeta, alpha }, config: null);
        Assert.DoesNotContain(fDiags, d => d.Severity == CompilerSeverity.Error);
        Assert.DoesNotContain(rDiags, d => d.Severity == CompilerSeverity.Error);

        Assert.True(forward.ContainsKey("DivisionError.g.cs"));
        // Byte-identical regardless of input order, and owned by the first module
        // in canonical order (Alpha.M), not whichever was passed first.
        Assert.Equal(forward["DivisionError.g.cs"], reverse["DivisionError.g.cs"]);
        Assert.Contains("namespace Alpha.M", forward["DivisionError.g.cs"]);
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
        // A top-of-function `if (cond) { reject E; }` guard yields an overridable
        // TRULIC6xxx suggestion. trulic.json can escalate or suppress it, and the
        // generator must surface the same severity the CLI renders via
        // ApplyOverrides (#234).
        const string src =
            "module Demo.Guard\n\nerror E {\n  Bad\n}\n\n" +
            "pure F(x: Integer): Integer\n  rejects E\n  verify \"ok\" {\n    (1) == 1\n  }\n" +
            "  verify \"bad\" {\n    (0) rejects E.Bad\n  }\n{\n  if (x == 0) {\n    reject E.Bad;\n  }\n  return x;\n}\n";
        var input = new[] { (Path: "/g/Guard.trulic", Source: src) };

        // Baseline (no config): the suggestion is reported below error severity.
        var (_, baseDiags) = RunCliEmit(input, config: null);
        var suggestion = baseDiags.FirstOrDefault(d => d.Code.StartsWith("TRULIC6", StringComparison.Ordinal));
        Assert.NotNull(suggestion);
        Assert.NotEqual(CompilerSeverity.Error, suggestion!.Severity);

        // Escalated to error: the generator reports it as an error (and still
        // emits, like the CLI compiles regardless of overrides).
        var escalate = $"{{ \"diagnostics\": {{ \"{suggestion.Code}\": \"error\" }} }}";
        var (sgUpSources, sgUpDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: escalate));
        Assert.Contains(sgUpDiags, d => d.Id == suggestion.Code && d.Severity == RoslynSeverity.Error);
        Assert.NotEmpty(sgUpSources); // an escalated suggestion doesn't stop codegen

        // Suppressed: the generator drops it entirely.
        var suppress = $"{{ \"diagnostics\": {{ \"{suggestion.Code}\": \"none\" }} }}";
        var (_, sgOffDiags) = RunGenerator(input, (Path: "/g/trulic.json", Source: suppress));
        Assert.DoesNotContain(sgOffDiags, d => d.Id == suggestion.Code);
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
    /// The CLI / <c>compile verify</c> codegen path: parse every file, analyse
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
        var modules = new List<ModuleDecl>();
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

        var sources = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!diagnostics.Any(d => d.Severity == CompilerSeverity.Error))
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

        // The generator only reads AdditionalTexts and emits source text, so the
        // host compilation needs neither syntax trees nor metadata references.
        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.ParityHost",
            syntaxTrees: Array.Empty<SyntaxTree>(),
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

        return (sources, result.Diagnostics.ToList());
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
}
