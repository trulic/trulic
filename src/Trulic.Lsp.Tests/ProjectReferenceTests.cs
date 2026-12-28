using System.IO;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using DocumentFormattingParams = OmniSharp.Extensions.LanguageServer.Protocol.Models.DocumentFormattingParams;
using TextDocumentIdentifier = OmniSharp.Extensions.LanguageServer.Protocol.Models.TextDocumentIdentifier;
using TextEditContainer = OmniSharp.Extensions.LanguageServer.Protocol.Models.TextEditContainer;
using Trulic.Compiler.Config;
using Trulic.Lsp.Handlers;
using Trulic.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Lsp.Tests;

/// <summary>
/// The language server opens the <c>trulic.json</c> of its folder as <c>trulic compile</c> does (ADR-0050). A
/// project with references holds the modules of the projects it references and reports none of them; a workspace
/// holds each member with its references, and each module reports what <c>trulic compile</c> in its member's
/// folder reports.
/// </summary>
public sealed class ProjectReferenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-lsp-projects-" + Guid.NewGuid().ToString("N"));

    public ProjectReferenceTests() => Directory.CreateDirectory(Path.Combine(_root, ".git"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string Write(string relativePath, string content)
    {
        var full = Folder(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private string Folder(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Uri(string relative) => TrulicWorkspace.PathToUri(Folder(relative));

    // The rows pass two Amount values by position: warning TRULIC6006 unless a setting raises it.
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

    private const string Broken = "return Amount(a.Value + missing)";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecisionNamesUseTheProjectAndTheFullFolderName(bool multi)
    {
        if (multi)
            Write("trulic.json", """{"projects":["App","Second"]}""");
        foreach (var project in new[] { "App", "Second" })
        {
            Write($"{project}/trulic.json", """{"module_names":{"mode":"folders","prefix":"Shop"}}""");
            foreach (var folder in new[] { "east", "west" })
                Write($"{project}/{folder}/Rates.trulic", "module Rates\n[#Terms]: \"When?\"");
            Write($"{project}/Orders.trulic", "module Orders\nconst Fee: Integer = 2 [#Shop.east.Rates.Terms, #Shop.west.Rates.Terms]");
        }

        var (workspace, _) = Open(multi ? "" : "App");
        var orders = Uri("App/Orders.trulic");
        var east = Uri("App/east/Rates.trulic");
        var west = Uri("App/west/Rates.trulic");
        Assert.Empty(workspace.GetDiagnostics(orders).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Equal(new DefinitionResult(east, 2, 3), DefinitionResolver.Resolve(workspace, orders, 2, 44));
        Assert.Equal(new DefinitionResult(west, 2, 3), DefinitionResolver.Resolve(workspace, orders, 2, 67));
        var rename = Trulic.Lsp.Refactoring.RenameEngine.Rename(workspace, east, 2, 3, "Window");
        Assert.Null(rename.Refusal);
        Assert.Equal(new[] { east, orders }.Order(), rename.Edits!.Select(e => e.Uri).Order());
        Assert.Equal(new DefinitionResult(east, 1, 8), DefinitionResolver.Resolve(workspace, orders, 2, 37));
        Assert.Equal(new DefinitionResult(west, 1, 8), DefinitionResolver.Resolve(workspace, orders, 2, 61));
        var module = Trulic.Lsp.Refactoring.RenameEngine.Rename(workspace, east, 1, 8, "Prices");
        Assert.Null(module.Refusal);
        Assert.Equal(new[] { east, orders }.Order(), module.Edits!.Select(e => e.Uri).Order());
    }

    [Fact]
    public void ModuleRenameKeepsTheFolderPrefixOfADecision()
    {
        Write("trulic.json", """{"module_names":{"mode":"folders","prefix":"Shop"}}""");
        Write("east/Rates.trulic", "module Rates\ntype Money: Integer\n[#Terms]: \"When?\"");
        Write("Orders.trulic", "module Orders\nimport Shop.east.Rates { Money }\nconst Fee: Integer = 2 [#Shop.east.Rates.Terms]");
        var (workspace, _) = Open("");
        var rename = Trulic.Lsp.Refactoring.RenameEngine.Rename(workspace, Uri("east/Rates.trulic"), 1, 8, "Prices");
        Assert.Null(rename.Refusal);
        Assert.Equal(new[]
        {
            new Trulic.Lsp.Refactoring.RenameEdit(Uri("Orders.trulic"), 2, 18, 5, "Prices"),
            new Trulic.Lsp.Refactoring.RenameEdit(Uri("Orders.trulic"), 3, 36, 5, "Prices"),
        }, rename.Edits!.Where(e => e.Uri == Uri("Orders.trulic")));

        var references = ReferencesResolver.ResolveWithKinds(workspace, Uri("east/Rates.trulic"), 1, 8);
        Assert.NotNull(references);
        Assert.Equal(("Shop.east.Rates", ""), (references.Name, references.Module));

        Trulic.Lsp.Refactoring.RenameManifestWriter.Append(_root, rename);
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Folder(".trulic/renames.json")));
        var entry = Assert.Single(manifest.RootElement.GetProperty("renames").EnumerateArray());
        Assert.Equal("", entry.GetProperty("module").GetString());
        Assert.Equal("Shop.east.Rates", entry.GetProperty("oldName").GetString());
        Assert.Equal("Shop.east.Prices", entry.GetProperty("newName").GetString());
    }

    [Fact]
    public void AReferenceToAnUnknownModuleReservesItsNameInTheProjectThatWroteIt()
    {
        Write("Lib/trulic.json", "{}");
        Write("Lib/Shared.trulic", "module Shared\ntype Money: Integer");
        Write("App/trulic.json", """{"references":["../Lib"]}""");
        Write("App/Orders.trulic", "module Orders\nconst Fee: Integer = 2 [#Policy.Terms, #Prices.Terms]");
        Write("App/Policy.trulic", "module Policy\n[#Terms]: \"When?\"");
        var (workspace, _) = Open("App");
        var rename = Trulic.Lsp.Refactoring.RenameEngine.Rename(workspace, Uri("App/Policy.trulic"), 1, 8, "Prices");
        Assert.Null(rename.Edits);
        Assert.Equal(DiagnosticCodes.RenameConflict, rename.Refusal?.Code);
    }

    private void LibAndApp(string money = Money, string appConfig = """{ "references": ["../Lib"] }""")
    {
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic", money);
        Write("App/trulic.json", appConfig);
        Write("App/Orders.trulic", Orders);
    }

    [Fact]
    public void AProjectWithAReference_ReportsWhatTrulicCompileReports_AndNothingOnTheReference()
    {
        LibAndApp();

        var (workspace, _) = Open("App");

        AssertSameFindings(workspace, "App");
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri("App/Orders.trulic")), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(workspace.GetDiagnostics(Uri("App/Orders.trulic")), d => d.Code == "TRULIC6006");
        Assert.True(workspace.IsReadOnly(Uri("Lib/Money.trulic")));
        Assert.False(workspace.IsReadOnly(Uri("App/Orders.trulic")));
        Assert.Empty(workspace.GetDiagnostics(Uri("Lib/Money.trulic")));
        Assert.Empty(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator: null, Uri("Lib/Money.trulic")));
        Assert.Equal(Uri("Lib/Money.trulic"), workspace.GetUriForModule("Lib.Money"));
    }

    [Fact]
    public void EditorHelp_ResolvesAnOpenCallWithTheReferencedProjectsModulePrefix()
    {
        LibAndApp(Money.Replace("module Lib.Money", "module Money", StringComparison.Ordinal));
        Write("Lib/trulic.json", """{ "module_names": { "mode": "folders", "prefix": "Lib" } }""");
        var (workspace, _) = Open("App");
        var uri = Uri("App/Orders.trulic");
        const string call = "  return Add(b: b, ";
        workspace.ReceiveText(uri, Orders.Replace("  return Add(a, b)", call, StringComparison.Ordinal), version: 2);

        var items = CompletionProvider.GetCompletions(workspace, uri, 7, call.Length + 1);
        var help = SignatureHelpProvider.GetSignatureHelp(workspace, uri, 7, call.Length + 1, CancellationToken.None);

        Assert.Equal(["a:"], items.Select(item => item.Label));
        Assert.Equal("Add(a: Amount, b: Amount): Amount", help?.Label);
        Assert.Equal(0, help?.ActiveParameter);
    }

    [Fact]
    public void TheAnalysisSnapshot_MarksTheReferencesModulesReadOnly()
    {
        LibAndApp();

        var (workspace, _) = Open("App");
        var snapshot = workspace.CaptureAnalysisSnapshot();

        Assert.Equal(["App.Orders", "Lib.Money"], snapshot.AnalyzedModules.Select(m => m.Name));
        Assert.Equal([Uri("Lib/Money.trulic")], snapshot.ReadOnlyUris);
    }

    [Fact]
    public void AnImportFromAReferenceOfAReference_IsTrulic2195_AsInTrulicCompile()
    {
        Write("Core/trulic.json", "{}");
        Write("Core/Money.trulic", Money);
        Write("Lib/trulic.json", """{ "references": ["../Core"] }""");
        Write("Lib/Prices.trulic", "module Lib.Prices\n\nimport Lib.Money\n\npure Twice(a: Amount): Amount {\n  return Add(a, a)\n}\n");
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/Orders.trulic", Orders);

        var (workspace, _) = Open("App");

        AssertSameFindings(workspace, "App");
        Assert.Contains(workspace.GetDiagnostics(Uri("App/Orders.trulic")), d => d.Code == DiagnosticCodes.ImportFromUnreferencedProject);
    }

    [Fact]
    public void AReferenceThatDoesNotAnalyze_IsOneTrulic4018_AsInTrulicCompile()
    {
        LibAndApp(money: Money.Replace("return Amount(a.Value + b.Value)", Broken, StringComparison.Ordinal));

        var (workspace, _) = Open("App");

        AssertSameFindings(workspace, "App");
        Assert.Equal(
            [DiagnosticCodes.ReferenceDoesNotAnalyze],
            workspace.GetDiagnostics(Uri("App/Orders.trulic")).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Empty(workspace.GetDiagnostics(Uri("Lib/Money.trulic")));
    }

    [Fact]
    public void AnEditToAnOpenReference_ReachesTheProjectThatReadsIt()
    {
        LibAndApp();
        var (workspace, _) = Open("App");
        var orders = Uri("App/Orders.trulic");
        var money = Uri("Lib/Money.trulic");

        workspace.OpenDocument(money, Money.Replace("return Amount(a.Value + b.Value)", Broken, StringComparison.Ordinal), version: 1);
        Assert.Contains(workspace.GetDiagnostics(orders), d => d.Code == DiagnosticCodes.ReferenceDoesNotAnalyze);
        Assert.Empty(workspace.GetDiagnostics(money));

        workspace.UpdateDocument(money, Money, version: 2);
        Assert.DoesNotContain(workspace.GetDiagnostics(orders), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void AWorkspaceFolder_HoldsEachMember_AndEachReportsWhatTrulicCompileReportsInItsFolder()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App"], "diagnostics": { "TRULIC6006": "error" } }""");
        LibAndApp();

        var (workspace, published) = Open("");

        AssertSameFindings(workspace, "App");
        AssertSameFindings(workspace, "Lib");
        Assert.False(workspace.IsReadOnly(Uri("Lib/Money.trulic")));
        Assert.Contains(workspace.GetDiagnostics(Uri("Lib/Money.trulic")), d => d.Code == "TRULIC6006");
        Assert.Contains(
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator: null, Uri("App/Orders.trulic")),
            d => d.Code == "TRULIC6006" && d.Severity == OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error);
        Assert.Equal(
            [Uri("trulic.json"), Uri("Lib/trulic.json"), Uri("App/trulic.json")],
            published.Select(p => p.ConfigUri));
    }

    [Fact]
    public void AWorkspaceFolder_ReportsAModuleInNoMember_OnTheWorkspace()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App"] }""");
        LibAndApp();
        Write("Stray.trulic", "module Stray\n\ntype Id: Integer\n");

        var (workspace, published) = Open("");

        var stray = Assert.Single(published[0].Diagnostics);
        Assert.Equal(DiagnosticCodes.SourceOutsideWorkspaceMember, stray.Code);
        Assert.False(workspace.IsSourcePath(Folder("Other.trulic")));
        Assert.True(workspace.IsSourcePath(Folder("App/New.trulic")));
    }

    [Fact]
    public void AWorkspaceFolder_TrustsTheMutationResultsTheBuildMeasuredInEachMember()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App"] }""");
        LibAndApp();
        // `trulic compile` measures Lib.Money.Add in Lib, where App's rows of Total, which calls it, do not judge it.
        var (lib, _) = Open("Lib");
        var measured = Trulic.Verification.Mutation.MutationRatchet.Current(lib.GetAnalyzedModules())["Lib.Money.Add"];
        Write(".trulic/mutation-results.json",
            "{ \"SchemaVersion\": \"" + Trulic.Verification.Mutation.MutationResults.SchemaVersion + "\", \"Catalog\": " + Trulic.Verification.Mutation.MutationRatchet.CatalogVersion
            + ", \"Toolchain\": \"" + Trulic.Verification.TrulicVersion.ProofCacheKey + "\", \"Declarations\": { \"Lib.Money.Add\": { "
            + "\"Logic\": \"" + measured.Logic + "\", \"Rows\": \"" + measured.Rows + "\", "
            + "\"Variants\": 1, \"Killed\": 1, \"Equivalent\": 0, \"Survivors\": [] } } }");

        var (workspace, _) = Open("");

        Assert.NotEqual(
            measured.Rows,
            Lsp.Verification.MutationStatus.CurrentHashes(workspace.GetAnalyzedModules())["Lib.Money.Add"].Rows);
        var status = Lsp.Verification.MutationStatus.Find(workspace, "Lib.Money", "Add");
        Assert.NotNull(status);
        Assert.True(status.Current);
    }

    [Fact]
    public void ANewFile_IsASourceOfTheProjectWhoseFolderHoldsIt_UnderThatProjectsExclude()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib"], "exclude": ["drafts/**"] }""");

        var (workspace, _) = Open("App");

        Assert.True(workspace.IsSourcePath(Folder("App/New.trulic")));
        Assert.False(workspace.IsSourcePath(Folder("App/drafts/New.trulic")));
        Assert.True(workspace.IsSourcePath(Folder("Lib/New.trulic")));
        Assert.False(workspace.IsSourcePath(Folder("Elsewhere/New.trulic")));
    }

    [Fact]
    public void AMemberWithNoReferences_OpenedInItsOwnFolder_TakesItsWorkspacesSettings()
    {
        Write("trulic.json", """{ "projects": ["Lib"], "diagnostics": { "TRULIC6006": "error" } }""");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic", Money);

        var (workspace, _) = Open("Lib");

        Assert.Equal(ConfigSeverityOverride.Error, workspace.ProjectConfig!.Diagnostics["TRULIC6006"]);
        Assert.Contains(
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator: null, Uri("Lib/Money.trulic")),
            d => d.Code == "TRULIC6006" && d.Severity == OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error);
    }

    [Fact]
    public void AReloadToAProjectWithNoReferences_DropsTheReferencesModules()
    {
        LibAndApp();
        var (workspace, _) = Open("App");
        Assert.NotNull(workspace.GetDocumentModule(Uri("Lib/Money.trulic")));

        File.WriteAllText(Folder("App/trulic.json"), "{}");
        TrulicLanguageServer.ReloadProjectConfig(workspace, Folder("App"), (_, _) => { });

        Assert.Null(workspace.GetDocumentModule(Uri("Lib/Money.trulic")));
        Assert.False(workspace.IsReadOnly(Uri("Lib/Money.trulic")));
        Assert.Contains(workspace.GetDiagnostics(Uri("App/Orders.trulic")), d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void AReferencedExternWithNoImplementationFile_IsTrulic4018_AsInTrulicCompile()
    {
        LibAndApp();
        Write("Lib/Hashing.trulic", """
            extern module Lib.Hashing impl "Hashing.impl.cs"

            public extern Digest(data: Bytes): Bytes
              because "the host hashes"
              verify "empty" { (Bytes.Empty) == Bytes.Empty }
            """);

        var (workspace, _) = Open("App");

        AssertSameFindings(workspace, "App");
        Assert.Contains(workspace.GetDiagnostics(Uri("App/Orders.trulic")), d => d.Code == DiagnosticCodes.ReferenceDoesNotAnalyze);
    }

    [Fact]
    public void AHostFileChange_ChecksTheReferencesAgain()
    {
        LibAndApp();
        Write("Lib/Hashing.trulic", "extern module Lib.Hashing impl \"Hashing.impl.cs\"\n\npublic extern Digest(data: Bytes): Bytes\n  because \"the host hashes\"\n");
        var (workspace, _) = Open("App");
        Assert.Contains(workspace.GetDiagnostics(Uri("App/Orders.trulic")), d => d.Code == DiagnosticCodes.ReferenceDoesNotAnalyze);

        Write("Lib/Hashing.impl.cs", "namespace Lib.Hashing;\n");
        workspace.InvalidateReferenceChecks();

        Assert.Equal(CliFindings("App").Any(f => f.Code == DiagnosticCodes.ReferenceDoesNotAnalyze),
            workspace.GetDiagnostics(Uri("App/Orders.trulic")).Any(d => d.Code == DiagnosticCodes.ReferenceDoesNotAnalyze));
    }

    [Fact]
    public void AnOpenFileTheProjectExcludes_SuppliesNoModule()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib"], "exclude": ["drafts/**"] }""");
        Write("App/Uses.trulic", "module App.Uses\n\nimport App.Draft\n\ntype Id: Integer\n");
        var draft = Write("App/drafts/Draft.trulic", "module App.Draft\n\ntype Note: Integer\n");
        var (workspace, _) = Open("App");

        workspace.OpenDocument(TrulicWorkspace.PathToUri(draft), File.ReadAllText(draft), version: 1);

        Assert.Contains(workspace.GetDiagnostics(Uri("App/Uses.trulic")), d => d.Code == DiagnosticCodes.UnresolvedImport);
        AssertSameFindings(workspace, "App", except: "drafts");
    }

    [Fact]
    public void AnErrorOnlyTheProjectAnalysisSees_StopsALiveRun()
    {
        Write("Core/trulic.json", "{}");
        Write("Core/Money.trulic", Money);
        Write("Lib/trulic.json", """{ "references": ["../Core"] }""");
        Write("Lib/Prices.trulic", "module Lib.Prices\n\ntype Price: Integer\n");
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/Orders.trulic", Orders);

        var (workspace, _) = Open("App");

        Assert.Equal(DiagnosticCodes.ImportFromUnreferencedProject, workspace.ProjectBlocker([Uri("App/Orders.trulic")])?.Code);

        var plain = new TrulicWorkspace();
        plain.InitializeRoot(Folder("App"));
        Assert.Null(plain.ProjectBlocker([Uri("App/Orders.trulic")]));
    }

    [Fact]
    public void ADriverWithProjectRules_ListsNoEntryOfAReadOnlyFile_AndStopsOnTheBlocker()
    {
        var lib = SourceModule.Parse(Money);
        var blocker = new CompilerDiagnostic(DiagnosticCodes.ImportFromUnreferencedProject, "blocked", DiagnosticSeverity.Error, new SourceLocation(1, 1));
        var measured = Trulic.Verification.IncrementalDriver.Create([("lib", lib)], configuredSeverities: null);
        Assert.NotEmpty(measured.ListEntries());

        using var driver = Trulic.Verification.IncrementalDriver.Create(
            [("lib", lib)], configuredSeverities: null,
            projectRules: new Trulic.Verification.DriverProjectRules(file => file != "lib", _ => blocker));

        Assert.Empty(driver.ListEntries());
        Assert.Same(blocker, driver.ExecuteEntries(measured.ListEntries()).StoppedBy);
        measured.Dispose();
    }

    [Fact]
    public void AnEditToAReference_ReportsTheChangeOfTheFileThatReadsIt()
    {
        LibAndApp();
        var (workspace, _) = Open("App");
        workspace.TakeChangedDiagnostics();

        workspace.OpenDocument(Uri("Lib/Money.trulic"), Money.Replace("return Amount(a.Value + b.Value)", Broken, StringComparison.Ordinal), version: 1);

        Assert.Contains(Uri("App/Orders.trulic"), workspace.TakeChangedDiagnostics());
    }

    [Fact]
    public async Task FormatDocument_LeavesAModuleOfAReference_AndFormatsTheProjectsOwn()
    {
        LibAndApp();
        var (workspace, _) = Open("App");
        workspace.OpenDocument(Uri("Lib/Money.trulic"), Money, version: 1);
        workspace.OpenDocument(Uri("App/Orders.trulic"), Orders, version: 1);
        var handler = new TrulicDocumentFormattingHandler(workspace);
        Task<TextEditContainer?> FormatAsync(string relative) => handler.Handle(
            new DocumentFormattingParams { TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri(relative)) } },
            CancellationToken.None);

        // Both open the body on a line of its own, which the formatter moves to the signature line.
        Assert.Null(await FormatAsync("Lib/Money.trulic"));
        Assert.Equal(
            "module App.Orders\n\nimport Lib.Money\n\npure Total(a: Amount, b: Amount): Amount {\n    return Add(a, b)\n\n"
                + "    verify \"adds\" { (Amount(1), Amount(2)) == Amount(3) }\n}\n",
            Assert.Single((await FormatAsync("App/Orders.trulic"))!).NewText);
    }

    [Fact]
    public void ARenameThatWouldEditAReadOnlyModule_IsRefused()
    {
        // App, a workspace member, references Shared and the external Lib; Lib references Shared too.
        Write("W/trulic.json", """{ "projects": ["Shared", "App"] }""");
        Write("W/Shared/trulic.json", "{}");
        Write("W/Shared/Money.trulic", "module Shared.Money\n\ntype Amount: Integer\n");
        Write("Lib/trulic.json", """{ "references": ["../W/Shared"] }""");
        Write("Lib/Prices.trulic", "module Lib.Prices\n\nimport Shared.Money\n\ntype Price: Amount\n");
        Write("W/App/trulic.json", """{ "references": ["../Shared", "../../Lib"] }""");
        Write("W/App/Orders.trulic", "module App.Orders\n\nimport Shared.Money\nimport Lib.Prices\n\ntype Due: Price\n");

        var (workspace, _) = Open("W");
        Assert.True(workspace.IsReadOnly(Uri("Lib/Prices.trulic")));

        var outcome = Trulic.Lsp.Refactoring.RenameEngine.Rename(workspace, Uri("W/Shared/Money.trulic"), 3, 8, "Sum");

        Assert.Equal(DiagnosticCodes.RenameOutsideWorkspace, outcome.Refusal?.Code);
        Assert.Contains("Lib", outcome.Refusal!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMoveOutOfAReadOnlyModule_IsRefused()
    {
        LibAndApp();
        var (workspace, _) = Open("App");

        var outcome = Trulic.Lsp.Refactoring.MoveEngine.Move(workspace, Uri("Lib/Money.trulic"), 5, 7, "App.Orders");

        Assert.Equal(DiagnosticCodes.RenameOutsideWorkspace, outcome.Refusal?.Code);
    }

    [Fact]
    public void AMemberOpenedInItsOwnFolder_LeavesTheFolderOfAMemberInsideIt()
    {
        Write("trulic.json", """{ "projects": ["App", "App/Child"] }""");
        Write("App/trulic.json", "{}");
        Write("App/Orders.trulic", "module App.Orders\n\ntype Id: Integer\n");
        Write("App/Child/trulic.json", "{}");
        Write("App/Child/Items.trulic", "module Child.Items\n\ntype Item: Integer\n");

        var (workspace, published) = Open("App");

        Assert.Null(workspace.GetDocumentModule(Uri("App/Child/Items.trulic")));
        Assert.Empty(published.SelectMany(p => p.Diagnostics));
        Assert.False(workspace.IsSourcePath(Folder("App/Child/New.trulic")));
        Assert.True(workspace.IsSourcePath(Folder("App/New.trulic")));
    }

    [Fact]
    public void ALiveRunStops_OnAnErrorAnywhereInItsProject_AndNotOnAnotherMembers()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App", "Other"] }""");
        LibAndApp();
        Write("Other/trulic.json", """{ "references": ["../Lib"] }""");
        Write("Other/Broken.trulic", "module Other.Broken\n\nimport Lib.Money\n\ntype Id: Missing\n");
        var (workspace, _) = Open("");
        var rules = TrulicLanguageServer.ProjectRules(workspace);

        Assert.Null(rules.Blocker([Uri("App/Orders.trulic")]));
        Assert.NotNull(rules.Blocker([Uri("Other/Broken.trulic")]));

        // A file of App that no row imports still stops App's rows, as it stops trulic compile.
        workspace.OpenDocument(Uri("App/Draft.trulic"), "module App.Draft\n\ntype", version: 1);
        Assert.NotNull(rules.Blocker([Uri("App/Orders.trulic")]));
    }

    [Fact]
    public void ALiveRunStops_OnAnErrorInItsProjectsTrulicJson()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib", "../Missing"] }""");
        var (workspace, _) = Open("App");

        Assert.Equal(DiagnosticCodes.ConfigInvalidReference, TrulicLanguageServer.ProjectRules(workspace).Blocker([Uri("App/Orders.trulic")])?.Code);
    }

    [Fact]
    public void TheDriverMeasures_OnlyTheSourcesOfTheProjectsTheServerOwns()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib"], "exclude": ["drafts/**"] }""");
        var (workspace, _) = Open("App");
        var rules = TrulicLanguageServer.ProjectRules(workspace);

        Assert.True(rules.Measures(Uri("App/Orders.trulic")));
        Assert.False(rules.Measures(Uri("Lib/Money.trulic")));
        Assert.False(rules.Measures(Uri("App/drafts/Draft.trulic")));
        Assert.True(TrulicLanguageServer.ProjectRules(new TrulicWorkspace()).Measures(Uri("Anywhere.trulic")));
    }

    [Fact]
    public void AnExcludedNestedTrulicJson_LeavesItsFolderOutOfTheProject()
    {
        LibAndApp(appConfig: """{ "references": ["../Lib"], "exclude": ["drafts/trulic.json"] }""");
        Write("App/drafts/trulic.json", "{}");
        var draft = Write("App/drafts/Draft.trulic", "module App.Draft\n\ntype Note: Integer\n");
        var (workspace, _) = Open("App");

        workspace.OpenDocument(TrulicWorkspace.PathToUri(draft), File.ReadAllText(draft), version: 1);

        Assert.False(workspace.IsSourcePath(draft));
        Assert.DoesNotContain("App.Draft", workspace.CaptureAnalysisSnapshot().AnalyzedModules.Select(m => m.Name));
    }

    [Fact]
    public void AMoveThatWouldCreateAModuleInAReference_IsRefused()
    {
        LibAndApp();
        var (workspace, _) = Open("App");

        var outcome = Trulic.Lsp.Refactoring.MoveEngine.Move(workspace, Uri("App/Orders.trulic"), 5, 7, "Lib.New", Uri("Lib/New.trulic"));

        Assert.Equal(DiagnosticCodes.RenameOutsideWorkspace, outcome.Refusal?.Code);
    }

    [Fact]
    public void AReload_ClearsTheFindingsOfATrulicJsonThatLeftTheWorkspace()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App", "Empty"] }""");
        LibAndApp();
        Write("Empty/trulic.json", "{}");
        var workspace = new TrulicWorkspace();
        var published = new List<(string Uri, IReadOnlyList<CompilerDiagnostic> Diagnostics)>();
        TrulicLanguageServer.ReloadProjectConfig(workspace, _root, (uri, d) => published.Add((uri, d)));
        Assert.Contains(published, p => p.Uri == Uri("Empty/trulic.json") && p.Diagnostics.Count > 0);

        File.WriteAllText(Folder("trulic.json"), """{ "projects": ["Lib", "App"], "exclude": ["Empty/**"] }""");
        published.Clear();
        TrulicLanguageServer.ReloadProjectConfig(workspace, _root, (uri, d) => published.Add((uri, d)));

        Assert.Contains(published, p => p.Uri == Uri("Empty/trulic.json") && p.Diagnostics.Count == 0);
    }

    [Fact]
    public void ADeletedOpenModule_SuppliesNothingOnceClosed()
    {
        LibAndApp();
        var prices = Write("App/Prices.trulic", "module App.Prices\n\ntype Price: Integer\n");
        Write("App/Uses.trulic", "module App.Uses\n\nimport App.Prices\n\ntype Due: Price\n");
        var (workspace, _) = Open("App");
        var uri = TrulicWorkspace.PathToUri(prices);
        workspace.OpenDocument(uri, File.ReadAllText(prices), version: 1);

        // What the watcher does for a deleted module while the server holds projects.
        File.Delete(prices);
        workspace.DeleteDocument(uri);
        TrulicLanguageServer.ReloadProjectConfig(workspace, Folder("App"), (_, _) => { });
        workspace.CloseDocument(uri);

        Assert.Null(workspace.GetDocumentModule(uri));
        Assert.Contains(workspace.GetDiagnostics(Uri("App/Uses.trulic")), d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public async Task AReadOnlyModule_ShowsNoCodeLens()
    {
        LibAndApp();
        var (workspace, _) = Open("App");
        var handler = new TrulicCodeLensHandler(workspace, () => null);

        var lenses = await handler.Handle(
            new OmniSharp.Extensions.LanguageServer.Protocol.Models.CodeLensParams { TextDocument = new(Uri("Lib/Money.trulic")) },
            CancellationToken.None);
        var own = await handler.Handle(
            new OmniSharp.Extensions.LanguageServer.Protocol.Models.CodeLensParams { TextDocument = new(Uri("App/Orders.trulic")) },
            CancellationToken.None);

        Assert.Empty(lenses!);
        Assert.NotEmpty(own!);
    }

    private (TrulicWorkspace Workspace, IReadOnlyList<(string ConfigUri, IReadOnlyList<CompilerDiagnostic> Diagnostics)> Published) Open(string folder)
    {
        var workspace = new TrulicWorkspace();
        var published = TrulicLanguageServer.OpenFolder(workspace, Folder(folder));
        return (workspace, published);
    }

    private sealed record Finding(string Code, DiagnosticSeverity Severity, string? File, int Line, int Column, string Message);

    private static Finding Of(CompilerDiagnostic d, string? file) =>
        d.Location.Line < 1 || d.Location.Column < 1
            ? new Finding(d.Code, d.Severity, null, 0, 0, d.Message)
            : new Finding(d.Code, d.Severity, file, d.Location.Line, d.Location.Column, d.Message);

    /// <summary>What the server reports for <paramref name="project"/>: its trulic.json's findings and those of each
    /// of its modules, a project-wide finding once.</summary>
    private HashSet<Finding> ServerFindings(TrulicWorkspace workspace, string project, string? except = null)
    {
        var findings = new HashSet<Finding>();
        foreach (var uri in workspace.GetAllDocumentUris())
        {
            var path = TrulicWorkspace.UriToPath(uri)!;
            if (!ProjectFolders.IsAtOrBelow(Folder(project), path) || workspace.IsReadOnly(uri)
                || (except is not null && ProjectFolders.IsAtOrBelow(Folder(project + "/" + except), path)))
                continue;
            var config = workspace.ConfigFor(uri);
            var diagnostics = workspace.GetDiagnostics(uri);
            foreach (var d in config is null ? diagnostics : TrulicProjectConfigLoader.ApplyOverrides(diagnostics, config))
                findings.Add(Of(d, path));
        }
        return findings;
    }

    private HashSet<Finding> CliFindings(string project)
    {
        var root = TrulicRoot.Open(Path.Combine(Folder(project), TrulicProjectConfigLoader.FileName));
        var projects = ProjectBoundaries.For(root);
        var sources = root.Sources.Concat(projects?.ReferenceFiles ?? [])
            .Select(path => ParsedSource.Parse(path, File.ReadAllText(path)))
            .ToList();
        var run = VerifyRunner.RunParsed(
            sources, cacheRoot: null, root.Config, root.Directory, proofClaimSink: null,
            CancellationToken.None, execute: false, projects);
        return TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, root.Config)
            .Select(md => Of(md.Diagnostic, md.ModuleName is not null && run.ModuleFiles.TryGetValue(md.ModuleName, out var file) ? file : null))
            .ToHashSet();
    }

    private void AssertSameFindings(TrulicWorkspace workspace, string project, string? except = null)
    {
        string? Relative(string? value) => value?.Replace(_root, ".", ProjectFolders.Comparison);
        string Render(IEnumerable<Finding> findings) => string.Join("\n  ", findings
            .Select(f => $"{f.Code} {f.Severity} {Relative(f.File)}({f.Line},{f.Column}) {Relative(f.Message)}")
            .Order(StringComparer.Ordinal));

        var cli = Render(CliFindings(project));
        var server = Render(ServerFindings(workspace, project, except));
        Assert.True(cli == server, $"the language server and `trulic compile` disagree.\n--- server ---\n  {server}\n--- trulic compile ---\n  {cli}");
    }
}
