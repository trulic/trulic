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
/// add the root <c>trulic.json</c> and every <c>**/*.trulic</c> file with the
/// <c>TrulicDefaultItem</c> metadata; the generator drops the default items
/// the root's source rule leaves out, keeps a file the project lists by hand,
/// and warns (TRULIC4011) when .trulic files build with no <c>trulic.json</c>.
/// </summary>
public class GeneratorRootTests
{
    private const string Root = "/g";

    private static string Module(string name) =>
        $"module {name}\n\npure One(): Integer\n  verify \"one\" {{\n    () == 1\n  }}\n{{\n  return 1;\n}}\n";

    private sealed record Input(string Path, string Source, bool DefaultItem = true);

    private static (ImmutableArray<GeneratedSourceResult> Sources, ImmutableArray<Diagnostic> Diagnostics) Run(
        params Input[] inputs)
    {
        var texts = inputs.Select(i => (AdditionalText)new Text(i.Path, i.Source)).ToList();
        var defaults = inputs.Where(i => i.DefaultItem).Select(i => i.Path).ToHashSet(StringComparer.Ordinal);

        var driver = CSharpGeneratorDriver.Create(
            generators: [new TrulicGenerator().AsSourceGenerator()],
            additionalTexts: texts,
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            optionsProvider: new DefaultItemOptions(defaults));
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
    public void A_Default_Item_The_Root_Excludes_Is_Not_Compiled()
    {
        var (sources, diagnostics) = Run(
            new Input($"{Root}/trulic.json", """{ "exclude": ["fixtures/**"] }""", DefaultItem: false),
            new Input($"{Root}/src/Kept.trulic", Module("Root.Kept")),
            new Input($"{Root}/fixtures/Dropped.trulic", Module("Root.Dropped")));

        Assert.Empty(diagnostics);
        Assert.Equal(["Root.Kept", "Root.Kept.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_Default_Item_In_A_Build_Folder_Is_Not_Compiled()
    {
        var (sources, _) = Run(
            new Input($"{Root}/trulic.json", "{}", DefaultItem: false),
            new Input($"{Root}/src/Kept.trulic", Module("Root.Kept")),
            new Input($"{Root}/src/obj/Copied.trulic", Module("Root.Copied")));

        Assert.Equal(["Root.Kept", "Root.Kept.Verification"], Namespaces(sources));
    }

    [Fact]
    public void A_File_The_Project_Lists_By_Hand_Is_Compiled_Even_When_Excluded()
    {
        // EnableDefaultTrulicItems=false: the author names the files, and the
        // exclude list does not second-guess that choice.
        var (sources, _) = Run(
            new Input($"{Root}/trulic.json", """{ "exclude": ["fixtures/**"] }""", DefaultItem: false),
            new Input($"{Root}/fixtures/Listed.trulic", Module("Root.Listed"), DefaultItem: false));

        Assert.Equal(["Root.Listed", "Root.Listed.Verification"], Namespaces(sources));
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
            new Input($"{Root}/trulic.json", "{}", DefaultItem: false),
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

    private sealed class Text(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content, Encoding.UTF8);

        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    /// <summary>The metadata the props attach to the files their glob adds.</summary>
    private sealed class DefaultItemOptions(HashSet<string> defaultItems) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(null);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(null);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            new Options(defaultItems.Contains(textFile.Path) ? "true" : null);

        // NotNullWhen exists both in the BCL and in Trulic.Compiler's
        // netstandard2.0 polyfill, so this override is written without it.
#nullable disable
        private sealed class Options(string defaultItem) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                value = key == "build_metadata.AdditionalFiles.TrulicDefaultItem" ? defaultItem : null;
                return value is not null;
            }
        }
#nullable restore
    }
}
