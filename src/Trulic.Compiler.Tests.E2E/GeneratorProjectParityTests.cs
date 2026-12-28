using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.SourceGenerator;
using Trulic.Verification;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A .csproj whose folder holds its own <c>trulic.json</c> is one Trulic project (ADR-0050). The source generator
/// opens it by the rules <c>trulic compile</c> uses and reads the modules of its references. So for one project both
/// report the same findings, and the generator emits only the project's own modules. Each case writes the projects
/// to disk for the CLI side and gives the generator the same files as AdditionalTexts, with the build properties
/// MSBuild sets.
/// </summary>
public sealed class GeneratorProjectParityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-generator-projects-" + Guid.NewGuid().ToString("N"));

    public GeneratorProjectParityTests() => Directory.CreateDirectory(Path.Combine(_root, ".git"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string Write(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private string Folder(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private const string Money = """
        module Lib.Money

        type Amount: Integer

        pure Add(a: Amount, b: Amount): Amount
        {
          return Amount(a.Value + b.Value)

          verify "adds" {
            (Amount(1), Amount(2)) == Amount(3)
          }
        }
        """;

    private const string Orders = """
        module App.Orders

        import Lib.Money

        pure Total(a: Amount, b: Amount): Amount
        {
          return Add(a, b)

          verify "adds" {
            (Amount(1), Amount(2)) == Amount(3)
          }
        }
        """;

    private void LibAndApp(string money = Money, string libConfig = "{}", string appConfig = """{ "references": ["../Lib"] }""")
    {
        Write("Lib/trulic.json", libConfig);
        Write("Lib/Money.trulic", money);
        Write("App/trulic.json", appConfig);
        Write("App/Orders.trulic", Orders);
    }

    [Fact]
    public void AProjectWithAReference_BuildsClean_AndEmitsOnlyItsOwnModules()
    {
        LibAndApp();

        var generator = RunGenerator("App", projectReferences: ["Lib"]);

        AssertSameFindings("App", generator);
        Assert.DoesNotContain(generator.Diagnostics, d => d.Severity == CompilerSeverity.Error);
        Assert.Contains(generator.Sources, s => s.Text.Contains("namespace App.Orders", StringComparison.Ordinal));
        Assert.DoesNotContain(generator.Sources, s => s.Text.Contains("namespace Lib.Money", StringComparison.Ordinal));
    }

    [Fact]
    public void AReferencedModule_EmitsUnderItsOwnProjectsNamespacePrefix()
    {
        LibAndApp(libConfig: """{ "namespace_prefix": "Vendor" }""", appConfig: """{ "references": ["../Lib"], "namespace_prefix": "Acme" }""");

        var generator = RunGenerator("App", projectReferences: ["Lib"]);

        Assert.DoesNotContain(generator.Diagnostics, d => d.Severity == CompilerSeverity.Error);
        var orders = Assert.Single(generator.Sources, s => s.Hint == "OrdersFunctions.g.cs");
        Assert.Contains("namespace Acme.App.Orders", orders.Text, StringComparison.Ordinal);
        Assert.Contains("Vendor.Lib.Money", orders.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnImportFromAReferenceOfAReference_IsTheSameErrorInBothTools()
    {
        Write("Core/trulic.json", "{}");
        Write("Core/Money.trulic", Money);
        Write("Lib/trulic.json", """{ "references": ["../Core"] }""");
        Write("Lib/Prices.trulic", """
            module Lib.Prices

            import Lib.Money

            pure Twice(a: Amount): Amount
            {
              return Add(a, a)

              verify "doubles" {
                (Amount(2)) == Amount(4)
              }
            }
            """);
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/Orders.trulic", Orders);

        var generator = RunGenerator("App", projectReferences: ["Lib"]);

        AssertSameFindings("App", generator);
        Assert.Contains(generator.Diagnostics, d => d.Code == DiagnosticCodes.ImportFromUnreferencedProject);
        Assert.Empty(generator.Sources);
    }

    [Fact]
    public void AReferenceThatDoesNotAnalyze_IsOneTrulic4018InBothTools()
    {
        LibAndApp(money: Money.Replace("return Amount(a.Value + b.Value)", "return Amount(a.Value + missing)", StringComparison.Ordinal));

        var generator = RunGenerator("App", projectReferences: ["Lib"]);

        AssertSameFindings("App", generator);
        Assert.Equal([DiagnosticCodes.ReferenceDoesNotAnalyze], generator.Diagnostics.Where(d => d.Severity == CompilerSeverity.Error).Select(d => d.Code));
    }

    [Fact]
    public void AWorkspacesSettings_ReachAMemberBuiltByTheGenerator()
    {
        // The rows pass two Amount values by position, which is warning TRULIC6006 unless a setting raises it.
        Write("trulic.json", """{ "projects": ["Lib", "App"], "namespace_prefix": "Acme", "diagnostics": { "TRULIC6006": "error" } }""");
        LibAndApp();

        var generator = RunGenerator("App", projectReferences: ["Lib"]);

        AssertSameFindings("App", generator);
        Assert.Contains(generator.Diagnostics, d => d.Code == "TRULIC6006" && d.Severity == CompilerSeverity.Error);
        Assert.Empty(generator.Sources);
    }

    [Fact]
    public void AReferenceWithNoProjectReference_IsTrulic4020()
    {
        LibAndApp();

        var generator = RunGenerator("App", projectReferences: []);

        var mismatch = Assert.Single(generator.Diagnostics);
        Assert.Equal((DiagnosticCodes.ProjectReferenceMismatch, CompilerSeverity.Error), (mismatch.Code, mismatch.Severity));
        Assert.Contains("'../Lib'", mismatch.Message, StringComparison.Ordinal);
        Assert.Empty(generator.Sources);
    }

    [Fact]
    public void AProjectReferenceToATrulicProjectThatReferencesDoesNotList_IsTrulic4020()
    {
        LibAndApp(appConfig: "{}");
        Write("App/Orders.trulic", "module App.Orders\n\npure One(): Integer\n{\n  return 1\n\n  verify \"one\" {\n    () == 1\n  }\n}\n");
        Write("Plain/Plain.csproj", "<Project />");

        var generator = RunGenerator("App", projectReferences: ["Lib", "Plain"]);

        var mismatch = Assert.Single(generator.Diagnostics);
        Assert.Equal(DiagnosticCodes.ProjectReferenceMismatch, mismatch.Code);
        Assert.Contains(Folder("Lib"), mismatch.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReferenceOfAReferenceTheBuildDoesNotGive_SaysItIsNotInTheBuild()
    {
        Write("Core/trulic.json", "{}");
        Write("Core/Money.trulic", Money);
        Write("Lib/trulic.json", """{ "references": ["../Core"] }""");
        Write("Lib/Prices.trulic", "module Lib.Prices\n\nimport Lib.Money\n");
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/Orders.trulic", "module App.Orders\n\nimport Lib.Prices\n");

        var generator = RunGenerator("App", projectReferences: ["Lib"], leaveOut: "Core");

        var missing = Assert.Single(generator.Diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigInvalidReference, missing.Code);
        Assert.Contains("is not in the build", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AModuleInAWorkspaceFolder_IsTrulic4019InTheGenerator()
    {
        Write("trulic.json", """{ "projects": ["Lib"] }""");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic", Money);
        Write("Stray.trulic", "module Stray\n");

        var generator = RunGenerator(".", projectReferences: []);

        var stray = Assert.Single(generator.Diagnostics);
        Assert.Equal(DiagnosticCodes.SourceOutsideWorkspaceMember, stray.Code);
        Assert.Empty(generator.Sources);
    }

    [Fact]
    public void TwoDirectReferences_ThatAgreeWithReferences_BuildClean()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib", "../Tax"] }""");
        Write("Tax/trulic.json", "{}");
        Write("Tax/Rates.trulic", "module Tax.Rates\n\npure Ten(): Integer\n{\n  return 10\n\n  verify \"ten\" {\n    () == 10\n  }\n}\n");

        var generator = RunGenerator("App", projectReferences: ["Lib", "Tax"]);

        AssertSameFindings("App", generator);
        Assert.DoesNotContain(generator.Diagnostics, d => d.Severity == CompilerSeverity.Error);
    }

    [Fact]
    public void AProjectThatListsItsOwnFiles_KeepsThemWhenAnExcludeMatchesAFileItDidNotList()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib"], "exclude": ["Draft.trulic"] }""");
        Write("App/Draft.trulic", "module App.Draft\n");

        var generator = RunGenerator("App", projectReferences: ["Lib"], leaveOut: "App/Draft.trulic", defaultItems: false);

        AssertSameFindings("App", generator);
        Assert.Contains(generator.Sources, s => s.Hint == "OrdersFunctions.g.cs");
    }

    [Fact]
    public void AHostWithNoConfigUnderAWorkspace_DoesNotCallAMembersFileAStray()
    {
        Write("trulic.json", """{ "projects": ["Member"] }""");
        Write("Member/trulic.json", "{}");
        Write("Member/Member.trulic", "module Member\n");
        Write("Host/Host.trulic", "module Host\n");

        var generator = RunGenerator("Host", projectReferences: []);

        var stray = Assert.Single(generator.Diagnostics);
        Assert.Equal(DiagnosticCodes.SourceOutsideWorkspaceMember, stray.Code);
        Assert.Contains("Host.trulic", stray.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOverrideOfTrulic4020_IsReportedBesideTheMismatch()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib"], "diagnostics": { "TRULIC4020": "none" } }""");

        var generator = RunGenerator("App", projectReferences: []);

        Assert.Contains(generator.Diagnostics, d => d.Code == DiagnosticCodes.ConfigNonOverridableDiagnosticCode);
        Assert.Contains(generator.Diagnostics, d => d.Code == DiagnosticCodes.ProjectReferenceMismatch && d.Severity == CompilerSeverity.Error);
    }

    [Fact]
    public void AReferencesUnmatchedExclude_IsReportedEvenWhenTheImporterListsItsOwnFiles()
    {
        LibAndApp(libConfig: """{ "exclude": ["Nothing.trulic"] }""");

        var generator = RunGenerator("App", projectReferences: ["Lib"], defaultItems: false);

        AssertSameFindings("App", generator);
        Assert.Contains(generator.Diagnostics, d => d.Code == DiagnosticCodes.ConfigInvalidReference);
    }

    [Fact]
    public void AReferencedFolderWithAProjectReferenceButNoTrulicJson_IsTrulic4015AsInTheCli()
    {
        LibAndApp();
        File.Delete(Path.Combine(Folder("Lib"), "trulic.json"));

        var generator = RunGenerator("App", projectReferences: ["Lib"]);

        AssertSameFindings("App", generator);
        Assert.Equal([DiagnosticCodes.ConfigInvalidReference], generator.Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void AHostWithNoConfigUnderAWorkspace_LeavesAProjectTheWorkspaceExcludesAlone()
    {
        Write("trulic.json", """{ "projects": ["Member"], "exclude": ["Host/Detached/trulic.json"] }""");
        Write("Member/trulic.json", "{}");
        Write("Member/Member.trulic", "module Member\n");
        Write("Host/Detached/trulic.json", "{}");
        Write("Host/Detached/Draft.trulic", "module Draft\n");

        var generator = RunGenerator("Host", projectReferences: []);

        Assert.DoesNotContain(generator.Diagnostics, d => d.Code == DiagnosticCodes.SourceOutsideWorkspaceMember);
    }

    /// <summary>In a folder that a link leads to, MSBuild gives an absolute path by the link, and the compiler gives an
    /// item of the project folder by the path the link leads to (#2015). The project builds as it does by its own path,
    /// and its findings name the path the user opened.</summary>
    [Theory]
    [InlineData("", "App", "App/trulic.json", """{ "references": ["../Lib"], "exclude": ["Draft/**"] }""")]
    [InlineData("App", "App", "App/trulic.json", """{ "exclude": ["Draft/**", "Orders.trulic"] }""")]
    [InlineData("", "App", "trulic.json", """{ "exclude": ["App/Draft/**", "App/Orders.trulic"] }""")]
    [InlineData("/", "App", "App/trulic.json", """{ "references": ["../Lib"], "exclude": ["Draft/**"] }""")]
    public void AProjectOpenedThroughAFolderLink_BuildsAsByItsOwnPath(string linked, string project, string config, string settings)
    {
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic", Money);
        Write(config, settings);
        Write("App/Orders.trulic", Orders);
        Write("App/Rates.trulic", "module App.Rates\n\npure Ten(unused: Integer): Integer\n{\n  return 10\n\n  verify \"ten\" {\n    (1) == 10\n  }\n}\n");
        Write("App/Draft/trulic.json", "{}");
        Write("App/Draft/Draft.trulic", "module App.Draft\n\nshape {\n");
        var below = linked == "/" ? _root : Folder(linked);
        var target = linked == "/" ? Path.GetPathRoot(_root)! : ProjectFolders.Canonical(below);
        var link = _root + "-link";
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows needs a privilege to create a link; the Linux and macOS runs pin the rule.
            return;
        }

        try
        {
            string[] references = settings.Contains("../Lib", StringComparison.Ordinal) ? ["Lib"] : [];
            var direct = RunGenerator(project, references);
            var through = RunGenerator(project, references, link: (target, link));

            string ByLink(string text) => text.Replace(below + Path.DirectorySeparatorChar, ByTheLink((target, link), below) + Path.DirectorySeparatorChar);
            Assert.All(direct.Diagnostics, finding => Assert.Equal(CompilerSeverity.Warning, finding.Severity));
            Assert.Contains(direct.Diagnostics, finding => finding.File == Folder("App/Rates.trulic"));
            Assert.Equal(direct.Diagnostics.Select(finding => finding with { File = ByLink(finding.File!) }), through.Diagnostics);
            Assert.Contains(direct.Sources, source => source.Hint == "RatesFunctions.g.cs");
            Assert.Equal(direct.Sources.Select(source => (source.Hint, ByLink(source.Text))), through.Sources);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    // ---------------------------------------------------------------------

    private sealed record Finding(string Code, CompilerSeverity Severity, string? File, int Line, int Column, string Message);

    private sealed record GeneratorRun(IReadOnlyList<Finding> Diagnostics, IReadOnlyList<(string Hint, string Text)> Sources);

    private static string ByTheLink((string Target, string Opened) link, string path) =>
        Path.Combine(link.Opened, ProjectFolders.Canonical(path)[link.Target.Length..].TrimStart(Path.DirectorySeparatorChar))
            .TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>The generator as MSBuild drives it in <paramref name="project"/>: every file under the test root
    /// (but <paramref name="leaveOut"/>) as AdditionalTexts, the project folder, and its direct project references. With
    /// <paramref name="link"/> the user opened the folder <c>Target</c> through the link <c>Opened</c>.</summary>
    private GeneratorRun RunGenerator(
        string project, string[] projectReferences, string? leaveOut = null, bool defaultItems = true, (string Target, string Opened)? link = null)
    {
        string Opened(string path) => link is { } by ? ByTheLink(by, path) : path;
        string Given(string path) => link is null ? path
            : ProjectFolders.IsAtOrBelow(Folder(project), path) && path != Path.Combine(Folder(project), "trulic.json")
                ? ProjectFolders.Canonical(path)
                : ProjectFolders.IsAtOrBelow(link.Value.Target, ProjectFolders.Canonical(path)) ? Opened(path) : path;
        var additional = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".trulic", StringComparison.Ordinal) || Path.GetFileName(path) == "trulic.json")
            .Where(path => leaveOut is null || !ProjectFolders.IsAtOrBelow(Folder(leaveOut), path) && !ProjectFolders.SamePath(Folder(leaveOut), path))
            .Select(path => (AdditionalText)new InMemoryAdditionalText(Given(path), File.ReadAllText(path)))
            .ToList();
        var options = new Dictionary<string, string>
        {
            ["build_property.ProjectDir"] = Opened(Folder(project)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            // MSBuild joins the folders with '|': in the editorconfig the generator reads, ';' starts a comment.
            ["build_property.TrulicProjectReferences"] = string.Join("|", projectReferences.Select(r => Opened(Folder(r)) + Path.DirectorySeparatorChar)),
            ["build_property.EnableDefaultTrulicItems"] = defaultItems ? "true" : "false",
        };

        var compilation = CSharpCompilation.Create(
            "Trulic.ProjectParityHost", [], [], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            [new TrulicGenerator().AsSourceGenerator()],
            additional,
            new CSharpParseOptions(LanguageVersion.Latest),
            new OptionsProvider(options));
        var result = driver.RunGenerators(compilation).GetRunResult().Results.Single();
        Assert.True(result.Exception is null, "generator threw: " + result.Exception);

        var diagnostics = result.Diagnostics.Select(d =>
        {
            var severity = d.Severity switch
            {
                RoslynSeverity.Error => CompilerSeverity.Error,
                RoslynSeverity.Warning => CompilerSeverity.Warning,
                _ => CompilerSeverity.Info,
            };
            if (d.Location == Location.None)
                return new Finding(d.Id, severity, null, 0, 0, d.GetMessage());
            var span = d.Location.GetLineSpan();
            return new Finding(d.Id, severity, span.Path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, d.GetMessage());
        }).ToList();
        return new GeneratorRun(diagnostics, [.. result.GeneratedSources.Select(s => (s.HintName, s.SourceText.ToString()))]);
    }

    /// <summary>What <c>trulic compile</c> reports in <paramref name="project"/> before it runs anything: the
    /// project's own config findings, then the analysis of its modules with its references.</summary>
    private IReadOnlyList<Finding> RunCli(string project)
    {
        var root = TrulicRoot.Open(Path.Combine(Folder(project), TrulicProjectConfigLoader.FileName));
        var findings = TrulicProjectConfigLoader.ApplyOverrides(root.Diagnostics, root.Config)
            .Select(d => Of(d, null))
            .ToList();
        if (root.HasErrors)
            return findings;

        var projects = ProjectBoundaries.For(root);
        var sources = root.Sources.Concat(projects?.ReferenceFiles ?? [])
            .Select(path => ParsedSource.Parse(path, File.ReadAllText(path)))
            .ToList();
        var run = VerifyRunner.RunParsed(
            sources, cacheRoot: null, root.Config, root.Directory, proofClaimSink: null,
            CancellationToken.None, execute: false, projects);
        findings.AddRange(TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, root.Config)
            .Select(md => Of(md.Diagnostic, md.ModuleName is not null && run.ModuleFiles.TryGetValue(md.ModuleName, out var file) ? file : null)));
        return findings;

        static Finding Of(Trulic.Compiler.Diagnostics.Diagnostic d, string? file) =>
            d.Location.Line < 1 || d.Location.Column < 1
                ? new Finding(d.Code, d.Severity, null, 0, 0, d.Message)
                : new Finding(d.Code, d.Severity, file, d.Location.Line, d.Location.Column, d.Message);
    }

    private void AssertSameFindings(string project, GeneratorRun generator)
    {
        static string Render(IEnumerable<Finding> findings) => string.Join("\n  ", findings
            .Select(f => $"{f.Code} {f.Severity} {f.File}({f.Line},{f.Column}) {f.Message}")
            .Order(StringComparer.Ordinal));

        var cli = Render(RunCli(project));
        var built = Render(generator.Diagnostics);
        Assert.True(cli == built, $"the generator and `trulic compile` disagree.\n--- generator ---\n  {built}\n--- trulic compile ---\n  {cli}");
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content, Encoding.UTF8);

        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    private sealed class OptionsProvider(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Options.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Options.Empty;
    }

    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public static Options Empty { get; } = new([]);

        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
