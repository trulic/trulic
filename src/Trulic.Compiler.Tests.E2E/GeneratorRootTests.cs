using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Trulic.SourceGenerator;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The generator's half of the root system (#922, #1186). The package props
/// add the root <c>trulic.json</c>, every <c>**/*.trulic</c> file and every
/// <c>trulic.json</c> below the project folder; the generator drops every
/// <c>.trulic</c> file the root's source rule leaves out, however it was
/// added, and warns (TRULIC4011) when .trulic files build with no
/// <c>trulic.json</c>.
/// </summary>
public class GeneratorRootTests
{
    private const string Root = "/g";

    private static string Module(string name) =>
        $"module {name}\n\npure One(): Integer\n  verify \"one\" {{\n    () == 1\n  }}\n{{\n  return 1;\n}}\n";

    private sealed record Input(string Path, string Source);

    private static (ImmutableArray<GeneratedSourceResult> Sources, ImmutableArray<Diagnostic> Diagnostics) Run(
        params Input[] inputs) => RunIn(projectDirectory: null, inputs);

    /// <summary>
    /// Runs the generator as MSBuild does for a project in
    /// <paramref name="projectDirectory"/>: the SDK hands the generator
    /// <c>ProjectDir</c>, with its trailing separator.
    /// </summary>
    private static (ImmutableArray<GeneratedSourceResult> Sources, ImmutableArray<Diagnostic> Diagnostics) RunIn(
        string? projectDirectory, params Input[] inputs)
    {
        var texts = inputs.Select(i => (AdditionalText)new Text(i.Path, i.Source)).ToList();

        var driver = CSharpGeneratorDriver.Create(
            generators: [new TrulicGenerator().AsSourceGenerator()],
            additionalTexts: texts,
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            optionsProvider: new Options(projectDirectory is null
                ? []
                : new Dictionary<string, string> { ["build_property.ProjectDir"] = projectDirectory + "/" }));
        var compilation = CSharpCompilation.Create(
            "Trulic.RootHost",
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var result = driver.RunGenerators(compilation).GetRunResult().Results.Single();
        Assert.True(result.Exception is null, "generator threw: " + result.Exception);
        return (result.GeneratedSources, result.Diagnostics);
    }

    private static List<string> Namespaces(ImmutableArray<GeneratedSourceResult> sources) =>
    [
        .. sources
            .Select(s => s.SourceText.ToString())
            .SelectMany(text => text.Split('\n'))
            .Where(line => line.StartsWith("namespace ", StringComparison.Ordinal))
            .Select(line => line["namespace ".Length..].TrimEnd(';', '\r'))
            .Distinct()
            .Order(StringComparer.Ordinal),
    ];

    [Fact]
    public void A_File_The_Root_Excludes_Is_Not_Compiled()
    {
        var (sources, diagnostics) = Run(
            new Input($"{Root}/trulic.json", """{ "exclude": ["fixtures/**"] }"""),
            new Input($"{Root}/src/Kept.trulic", Module("Root.Kept")),
            new Input($"{Root}/fixtures/Dropped.trulic", Module("Root.Dropped")));

        Assert.Empty(diagnostics);
        Assert.Equal(["Root.Kept", "Root.Kept.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_File_In_A_Build_Folder_Is_Not_Compiled()
    {
        var (sources, _) = Run(
            new Input($"{Root}/trulic.json", "{}"),
            new Input($"{Root}/src/Kept.trulic", Module("Root.Kept")),
            new Input($"{Root}/src/obj/Copied.trulic", Module("Root.Copied")));

        Assert.Equal(["Root.Kept", "Root.Kept.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_File_The_Project_Lists_By_Hand_Is_Not_Compiled_When_Excluded()
    {
        // EnableDefaultTrulicItems=false: the author names the files, and the
        // root's rule still decides which are sources, as the CLI's does.
        var (sources, diagnostics) = Run(
            new Input($"{Root}/trulic.json", """{ "exclude": ["fixtures/**"] }"""),
            new Input($"{Root}/fixtures/Listed.trulic", Module("Root.Listed")),
            new Input($"{Root}/src/Kept.trulic", Module("Root.Kept")));

        Assert.Empty(diagnostics);
        Assert.Equal(["Root.Kept", "Root.Kept.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_Nested_Root_Whose_Trulic_Json_Is_Excluded_Keeps_Its_Whole_Folder()
    {
        // The glob names the nested trulic.json alone. Its folder belongs to
        // that root, whichever order the files arrive in.
        var (sources, diagnostics) = Run(
            new Input($"{Root}/tools/trulic.json", """{ "exclude": ["nothing/**"] }"""),
            new Input($"{Root}/tools/Tool.trulic", Module("Root.Tool")),
            new Input($"{Root}/trulic.json", """{ "exclude": ["tools/trulic.json"] }"""),
            new Input($"{Root}/src/Kept.trulic", Module("Root.Kept")));

        Assert.Empty(diagnostics);
        Assert.Equal(["Root.Kept", "Root.Kept.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_Trulic_Json_Below_The_Project_Is_Not_The_Root()
    {
        // The props add every trulic.json below the project folder so that a
        // nested root can claim its folder. With no trulic.json at or above
        // the project, the project still has no root.
        var (sources, diagnostics) = RunIn(
            $"{Root}/proj",
            new Input($"{Root}/proj/tools/trulic.json", """{ "namespace_prefix": "Nested" }"""),
            new Input($"{Root}/proj/tools/Tool.trulic", Module("Root.Tool")),
            new Input($"{Root}/proj/Domain.trulic", Module("Root.Domain")));

        Assert.Equal(
            [Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig],
            diagnostics.Select(d => d.Id));
        Assert.Equal(
            ["Root.Domain", "Root.Domain.Verification", "Root.Tool", "Root.Tool.Verification"],
            Namespaces(sources));
    }

    [Fact]
    public void The_Trulic_Json_Above_The_Project_Is_The_Root_And_One_Below_It_Is_Nested()
    {
        var (sources, diagnostics) = RunIn(
            $"{Root}/proj",
            new Input($"{Root}/proj/tools/trulic.json", "{}"),
            new Input($"{Root}/proj/tools/Tool.trulic", Module("Root.Tool")),
            new Input($"{Root}/trulic.json", """{ "namespace_prefix": "Top", "exclude": ["proj/tools/trulic.json"] }"""),
            new Input($"{Root}/proj/Domain.trulic", Module("Root.Domain")));

        Assert.Empty(diagnostics);
        Assert.Equal(["Top.Root.Domain", "Top.Root.Domain.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_Trulic_Json_Path_With_No_Folder_Filters_Nothing()
    {
        // A host may hand the generator a bare file name; there is then no
        // root folder to read the files against.
        var (sources, diagnostics) = Run(
            new Input("trulic.json", "{}"),
            new Input("Domain.trulic", Module("Root.Domain")));

        Assert.Empty(diagnostics);
        Assert.Equal(["Root.Domain", "Root.Domain.Verification"], Namespaces(sources));
    }

    [Fact]
    public void Trulic_Files_With_No_Trulic_Json_Warn_Trulic4011()
    {
        var (sources, diagnostics) = Run(new Input("/p/Domain.trulic", Module("Root.Domain")));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(Location.None, diagnostic.Location);
        Assert.Equal(
            "No trulic.json was found above this project, up to the folder that holds .git, so the Trulic sources build with the default settings. Run 'trulic init' to create one, or add TRULIC4011 to NoWarn.",
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        // The sources still build, with the default settings.
        Assert.Equal(["Root.Domain", "Root.Domain.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_Trulic_Json_Silences_Trulic4011()
    {
        var (_, diagnostics) = Run(
            new Input($"{Root}/trulic.json", "{}"),
            new Input($"{Root}/Domain.trulic", Module("Root.Domain")));

        Assert.DoesNotContain(diagnostics, d => d.Id == Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig);
    }

    [Fact]
    public void A_Project_With_No_Trulic_File_Does_Not_Warn_Trulic4011()
    {
        var (_, diagnostics) = Run();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void NoWarn_Silences_Trulic4011()
    {
        // What <NoWarn>TRULIC4011</NoWarn> becomes on the compilation.
        var driver = CSharpGeneratorDriver.Create(
            generators: [new TrulicGenerator().AsSourceGenerator()],
            additionalTexts: [new Text("/p/Domain.trulic", Module("Root.Domain"))],
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create(
            "Trulic.RootHost",
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithSpecificDiagnosticOptions([new(Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig, ReportDiagnostic.Suppress)]));

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

        Assert.DoesNotContain(diagnostics, d => d.Id == Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig);
        Assert.DoesNotContain(
            updated.GetDiagnostics(),
            d => d.Id == Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig);
    }

    private sealed class Options(IReadOnlyDictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        private static readonly AnalyzerConfigOptions None = new Values(new Dictionary<string, string>());

        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => None;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => None;

        private sealed class Values(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
        {
            // Trulic.Compiler polyfills NotNullWhen too, so the override
            // cannot name it; a non-null out parameter still satisfies it.
            public override bool TryGetValue(string key, out string value)
            {
                var found = values.TryGetValue(key, out var text);
                value = text ?? string.Empty;
                return found;
            }
        }
    }

    private sealed class Text(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content, Encoding.UTF8);

        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }
}
