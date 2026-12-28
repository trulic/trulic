using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Tests for <c>trulic init</c> (#342): the scaffolded file set makes a
/// buildable, toolchain-wired project — host csproj referencing the source
/// generator, pinned tool manifest, starter trulic.json — with an opt-out for
/// the csproj, no CI workflow (<c>trulic compile</c> is the gate, #922), and
/// next-steps output that references only current commands.
/// </summary>
public sealed class InitCommandTests : IDisposable
{
    private readonly string _dir;

    public InitCommandTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-init-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private (int ExitCode, string Output) RunInit(params string[] args) =>
        CliCommandHarness.Run<InitCommand>("init", args);

    private string PathOf(string relative) => Path.Combine(_dir, relative);

    private string ReadFile(string relative) => File.ReadAllText(PathOf(relative));

    // ---------------------------------------------------------------------
    // Default scaffold: the complete file set
    // ---------------------------------------------------------------------

    [Fact]
    public void Default_ScaffoldsCompleteFileSet()
    {
        var (exit, _) = RunInit(_dir, "--name", "Acme.Domain");

        Assert.Equal(0, exit);
        // No CI workflow and no agent configuration: `trulic compile` is the gate
        // wherever it runs, and an agent skill is installed only on request.
        Assert.Equal(
            [".config/dotnet-tools.json", ".gitignore", "Acme.Domain.csproj", "domain/Sample.trulic", "trulic.json"],
            Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(_dir, f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Csproj_ReferencesSourceGenerator_AndListsNoSources()
    {
        var (exit, _) = RunInit(_dir, "--name", "Acme.Domain");
        Assert.Equal(0, exit);

        var csproj = ReadFile("Acme.Domain.csproj");
        // A package of the library depends on the runtime alone.
        Assert.Contains($"<PackageReference Include=\"Trulic.SourceGenerator\" Version=\"{TrulicVersion.Current}\" PrivateAssets=\"all\" />", csproj);
        Assert.Contains($"<PackageReference Include=\"Trulic.Runtime\" Version=\"{TrulicVersion.Current}\" />", csproj);
        // The package's props add trulic.json and every .trulic file (#1186).
        Assert.DoesNotContain("AdditionalFiles", csproj);
    }

    [Fact]
    public void ToolManifest_PinsTrulicCli()
    {
        var (exit, _) = RunInit(_dir);
        Assert.Equal(0, exit);

        var manifest = ReadFile(Path.Combine(".config", "dotnet-tools.json"));
        // The package id keys the tool entry; the exposed command is `trulic`.
        Assert.Contains("\"trulic.cli\"", manifest);
        Assert.Contains("\"trulic\"", manifest);
        Assert.Contains("\"version\"", manifest);
    }

    [Fact]
    public void StarterConfig_IsTheSchemaLinkAlone()
    {
        // Every setting keeps its default, so a new project formats with the
        // default indent and renders the default docs format.
        RunInit(_dir);

        Assert.Equal(
            "{\n  \"$schema\": \"https://raw.githubusercontent.com/trulic/trulic/main/vscode-extension/schemas/trulic.schema.json\"\n}\n",
            ReadFile("trulic.json").ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ANewGitignore_IgnoresTheBuildOutput_TheProofCache_AndTheRenderedDocs()
    {
        RunInit(_dir);

        Assert.Equal(
            "# Build output\nbin/\nobj/\n\n# Trulic proof cache\n.trulic/\n\n# Docs trulic compile renders\ndocs/generated/\n",
            ReadFile(".gitignore"));
    }

    [Fact]
    public void StarterConfig_ValidatesAgainstShippedSchema()
    {
        // The config `trulic init` writes references the shipped schema by URL;
        // it must actually validate against that schema, or the editor flags the
        // very file the tool just scaffolded.
        var (exit, _) = RunInit(_dir);
        Assert.Equal(0, exit);

        var schemaPath = Path.Combine(
            TestRepo.RepoRoot(), "vscode-extension", "schemas", "trulic.schema.json");
        Assert.True(File.Exists(schemaPath), $"shipped schema not found at {schemaPath}");
        var schema = Json.Schema.JsonSchema.FromText(File.ReadAllText(schemaPath));

        var node = System.Text.Json.Nodes.JsonNode.Parse(ReadFile("trulic.json"));
        var result = schema.Evaluate(node, new Json.Schema.EvaluationOptions
        {
            OutputFormat = Json.Schema.OutputFormat.List,
        });

        if (!result.IsValid)
        {
            var messages = result.Details
                .Where(d => !d.IsValid && d.Errors is not null)
                .SelectMany(d => d.Errors!.Select(e => $"  {d.InstanceLocation} ({e.Key}): {e.Value}"));
            Assert.Fail("scaffolded trulic.json failed schema validation:\n"
                + string.Join("\n", messages));
        }
    }

    [Fact]
    public void StarterProject_Builds_WithItsOwnConfig()
    {
        // The acceptance path: the scaffolded project builds green, from the
        // domain folder up to its root. The starter module must be in the
        // default format the starter trulic.json leaves in place, or the build
        // warns out of the box.
        var (initExit, _) = RunInit(_dir);
        Assert.Equal(0, initExit);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_dir, "domain"), "compile");

        Assert.Equal(0, exit);
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal(
            [
                "Mutation: measuring 1 variant(s) in 1 declaration(s).",
                "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 0 survivor(s).",
            ],
            lines.Where(line => line.StartsWith("Mutation:", StringComparison.Ordinal)));
        Assert.Equal("Build passed.", lines[^1]);
        Assert.True(File.Exists(PathOf(Path.Combine(".trulic", "mutation-results.json"))));
        Assert.False(File.Exists(PathOf("mutation-baseline.json")));
        Assert.DoesNotContain("TRULIC9001", output, StringComparison.Ordinal);
        Assert.True(File.Exists(PathOf(Path.Combine(
            "docs", "generated", InitCommand.StarterModuleName(Path.GetFileName(_dir)) + ".md"))));
    }

    [Fact]
    public void StarterProject_CannotBeGreenOnAnEmptyDomain()
    {
        // An emptied or renamed domain directory must fail the build, or it
        // reports green for a project with no rules at all.
        var (initExit, _) = RunInit(_dir);
        Assert.Equal(0, initExit);

        var domain = Path.Combine(_dir, "domain");
        foreach (var module in Directory.GetFiles(domain, "*.trulic", SearchOption.AllDirectories))
            File.Delete(module);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(domain, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC4014", output, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------
    // Next-steps output
    // ---------------------------------------------------------------------

    [Fact]
    public void NextSteps_ReferenceOnlyCurrentCommands()
    {
        var (exit, output) = RunInit(_dir);

        Assert.Equal(0, exit);
        // The build is one command over the whole system (#922).
        Assert.Equal(
            "Next steps:\n"
            + "  dotnet tool restore      restore the pinned trulic CLI\n"
            + "  dotnet build             compile the standalone domain library (reference it via <ProjectReference>)\n"
            + "  dotnet trulic compile    verify the system and render its docs\n"
            + "  dotnet trulic guide      read a short guide to the language\n",
            output[output.IndexOf("Next steps:", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void InHostFlag_WritesInHostLayout_AndValidatesAgainstSchema()
    {
        var (exit, output) = RunInit(_dir, "--name", "Acme.App", "--in-host");

        Assert.Equal(0, exit);
        Assert.Contains("Initialized in-host Trulic project", output, StringComparison.Ordinal);
        Assert.Equal(
            "{\n  \"$schema\": \"https://raw.githubusercontent.com/trulic/trulic/main/vscode-extension/schemas/trulic.schema.json\",\n  \"layout\": \"in-host\"\n}\n",
            ReadFile("trulic.json").ReplaceLineEndings("\n"));

        var schemaPath = Path.Combine(
            TestRepo.RepoRoot(), "vscode-extension", "schemas", "trulic.schema.json");
        var schema = Json.Schema.JsonSchema.FromText(File.ReadAllText(schemaPath));
        var result = schema.Evaluate(System.Text.Json.Nodes.JsonNode.Parse(ReadFile("trulic.json")));
        Assert.True(result.IsValid);

        // Handwritten C# beside .trulic files is permitted in "in-host" layout.
        File.WriteAllText(PathOf("HostHelper.cs"), "public static class HostHelper { }\n");
        var (compileExit, compileOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.True(compileExit == 0, compileOutput);
    }

    [Fact]
    public void DefaultStandaloneLibraryWithoutProject_RejectsUndeclaredCSharpInCliCompile()
    {
        var (initExit, _) = RunInit(_dir, "--no-csproj");
        Assert.Equal(0, initExit);

        File.WriteAllText(PathOf("SneakyHelper.cs"), "public static class SneakyHelper { }\n");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4024", output, StringComparison.Ordinal);
        Assert.Contains("SneakyHelper.cs", output, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultStandaloneLibraryWithProject_LeavesUndeclaredCSharpToTheBuild()
    {
        // Only the compiler sees a project's real C# inputs, so dotnet build owns TRULIC4024 there (ADR-0058).
        var (initExit, _) = RunInit(_dir);
        Assert.Equal(0, initExit);

        File.WriteAllText(PathOf("SneakyHelper.cs"), "public static class SneakyHelper { }\n");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(0, exit);
        Assert.DoesNotContain("TRULIC4024", output, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceWithInHostFlag_IsRejected()
    {
        Directory.CreateDirectory(PathOf("App"));
        File.WriteAllText(PathOf("App/trulic.json"), "{}");

        var (exit, output) = RunInit(_dir, "--workspace", "--in-host");
        Assert.Equal(1, exit);
        Assert.Contains("--in-host cannot be used with --workspace", output, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultInit_InFolderWithExistingCSharp_PrintsInHostMigrationNote()
    {
        File.WriteAllText(PathOf("Existing.cs"), "public class Existing { }\n");

        var (exit, output) = RunInit(_dir, "--no-csproj");
        Assert.Equal(0, exit);
        Assert.Contains("existing .cs files", output, StringComparison.Ordinal);
        Assert.Contains("--in-host", output, StringComparison.Ordinal);
    }

    [Fact]
    public void NameWithDomainSuffix_DoesNotDoubleModuleName()
    {
        var (exit, _) = RunInit(_dir, "--name", "Orders.Domain", "--no-csproj");
        Assert.Equal(0, exit);
        var module = ReadFile(Path.Combine("domain", "Sample.trulic"));
        Assert.StartsWith("module Orders.Domain\n", module.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------
    // Opt-out flag
    // ---------------------------------------------------------------------

    [Fact]
    public void NoCsproj_SkipsOnlyTheCsproj()
    {
        var (exit, _) = RunInit(_dir, "--name", "Acme.Domain", "--no-csproj");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(PathOf("Acme.Domain.csproj")));
        Assert.True(File.Exists(PathOf(Path.Combine(".config", "dotnet-tools.json"))));
        Assert.True(File.Exists(PathOf("trulic.json")));
    }

    // ---------------------------------------------------------------------
    // Existing files: skip by default, --force overwrites, .gitignore appends
    // ---------------------------------------------------------------------

    [Fact]
    public void ExistingFile_IsLeftUntouched_AndReportedAsSkipped()
    {
        File.WriteAllText(PathOf("trulic.json"), "{ \"custom\": true }");

        var (exit, output) = RunInit(_dir);

        Assert.Equal(0, exit);
        Assert.Equal("{ \"custom\": true }", ReadFile("trulic.json"));
        Assert.Contains("skipped", output);
        Assert.Contains("trulic.json", output);
    }

    [Fact]
    public void Force_OverwritesExistingFile()
    {
        File.WriteAllText(PathOf("trulic.json"), "{ \"custom\": true }");

        var (exit, _) = RunInit(_dir, "--force");

        Assert.Equal(0, exit);
        Assert.DoesNotContain("custom", ReadFile("trulic.json"));
        Assert.Contains("\"$schema\"", ReadFile("trulic.json"));
    }

    [Fact]
    public void ExistingGitignore_IsAppendedNotOverwritten()
    {
        File.WriteAllText(PathOf(".gitignore"), "node_modules/\nbin/\n");

        var (exit, _) = RunInit(_dir);

        Assert.Equal(0, exit);
        var gitignore = ReadFile(".gitignore");
        // Pre-existing entries survive; only missing Trulic entries are added,
        // and already-present ones (bin/) are not duplicated.
        Assert.Contains("node_modules/", gitignore);
        Assert.Equal("node_modules/\nbin/\n\n# Trulic\nobj/\n.trulic/\ndocs/generated/\n", gitignore);
    }

    // ---------------------------------------------------------------------
    // Project naming
    // ---------------------------------------------------------------------

    [Fact]
    public void ProjectName_DefaultsToDirectoryName()
    {
        var named = Path.Combine(_dir, "my-billing");
        var (exit, _) = RunInit(named);

        Assert.Equal(0, exit);
        // "my-billing" sanitizes to "mybilling" (hyphen is not a C# identifier char).
        Assert.True(File.Exists(Path.Combine(named, "mybilling.csproj")));
    }

    [Fact]
    public void Directory_IsCreatedWhenMissing()
    {
        var fresh = Path.Combine(_dir, "sub", "new-project");
        var (exit, _) = RunInit(fresh);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(fresh, Path.Combine("domain", "Sample.trulic"))));
    }

    // ---------------------------------------------------------------------
    // Workspaces (ADR-0050)
    // ---------------------------------------------------------------------

    [Fact]
    public void Workspace_ListsTheFoldersBelowThatHoldATrulicJson()
    {
        Directory.CreateDirectory(PathOf("src/Orders"));
        File.WriteAllText(PathOf("src/Orders/trulic.json"), "{}");
        Directory.CreateDirectory(PathOf("Billing"));
        File.WriteAllText(PathOf("Billing/trulic.json"), "{}");
        Directory.CreateDirectory(PathOf("Billing/bin/Debug"));
        File.WriteAllText(PathOf("Billing/bin/Debug/trulic.json"), "{}");

        var (exit, output) = RunInit(_dir, "--workspace");

        Assert.True(exit == 0, output);
        Assert.Equal(
            """
            {
              "$schema": "https://raw.githubusercontent.com/trulic/trulic/main/vscode-extension/schemas/trulic.schema.json",
              "projects": [
                "Billing",
                "src/Orders"
              ]
            }

            """.ReplaceLineEndings("\n"),
            ReadFile("trulic.json"));
        Assert.False(File.Exists(PathOf(Path.Combine("domain", "Sample.trulic"))));
        Assert.Empty(Directory.GetFiles(_dir, "*.csproj"));
        Assert.True(File.Exists(PathOf(Path.Combine(".config", "dotnet-tools.json"))));
        Assert.Contains("Initialized Trulic workspace", output, StringComparison.Ordinal);
        var (config, diagnostics, _) = Trulic.Compiler.Config.TrulicRoot.SettingsOf(PathOf("trulic.json"));
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(["Billing", "src/Orders"], config.Projects);
    }

    [Fact]
    public void Workspace_WithNoProjectBelow_WritesAnEmptyListAndSaysWhatToDo()
    {
        var (exit, output) = RunInit(_dir, "--workspace");

        Assert.True(exit == 0, output);
        Assert.Contains("\"projects\": []", ReadFile("trulic.json"), StringComparison.Ordinal);
        Assert.Contains("No folder below holds a trulic.json.", output, StringComparison.Ordinal);
        var (_, diagnostics, _) = Trulic.Compiler.Config.TrulicRoot.SettingsOf(PathOf("trulic.json"));
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void AProjectBelowAWorkspaceThatDoesNotListIt_GetsANote()
    {
        File.WriteAllText(PathOf("trulic.json"), """{ "projects": [] }""");

        var (exit, output) = RunInit(PathOf("Orders"), "--no-csproj");

        Assert.True(exit == 0, output);
        Assert.Contains("add Orders to projects in", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectAWorkspaceListsAlready_GetsNoNote()
    {
        File.WriteAllText(PathOf("trulic.json"), """{ "projects": ["Orders"] }""");

        var (exit, output) = RunInit(PathOf("Orders"), "--no-csproj");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("Note:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectNestedInAListedMembersFolder_GetsANote()
    {
        File.WriteAllText(PathOf("trulic.json"), """{ "projects": ["src/Orders"] }""");
        Directory.CreateDirectory(PathOf("src/Orders"));
        File.WriteAllText(PathOf("src/Orders/trulic.json"), "{}");

        var (exit, output) = RunInit(PathOf("src/Orders/Shipping"), "--no-csproj");

        Assert.True(exit == 0, output);
        Assert.Contains("add src/Orders/Shipping to projects in", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Workspace_DoesNotListAWorkspaceBelow_AndSaysWhy()
    {
        Directory.CreateDirectory(PathOf("Billing"));
        File.WriteAllText(PathOf("Billing/trulic.json"), "{}");
        Directory.CreateDirectory(PathOf("Child/A"));
        File.WriteAllText(PathOf("Child/trulic.json"), """{ "projects": ["A"] }""");
        File.WriteAllText(PathOf("Child/A/trulic.json"), "{}");

        var (exit, output) = RunInit(_dir, "--workspace");

        Assert.True(exit == 0, output);
        var (config, _, _) = Trulic.Compiler.Config.TrulicRoot.SettingsOf(PathOf("trulic.json"));
        Assert.Equal(["Billing"], config.Projects);
        Assert.Contains("Child is a workspace", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Billing", "Billing.Domain")]
    [InlineData("Orders.Domain", "Orders.Domain")]
    [InlineData("Acme.Orders", "Acme.Orders.Domain")]
    [InlineData("order-service", "OrderService.Domain")]
    [InlineData("2fa", "Sample2fa.Domain")]
    [InlineData("---", "Sample.Domain")]
    [InlineData("Åre-smörgås", "AreSmorgas.Domain")]
    public void TheStarterModule_IsNamedForItsFolder(string folder, string module) =>
        Assert.Equal(module, InitCommand.StarterModuleName(folder));

    [Fact]
    public void TwoStartersInOneWorkspace_Compile()
    {
        Assert.Equal(0, RunInit(PathOf("Billing"), "--no-csproj").ExitCode);
        Assert.Equal(0, RunInit(PathOf("Orders"), "--no-csproj").ExitCode);
        Assert.Equal(0, RunInit(_dir, "--workspace").ExitCode);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        Assert.True(exit == 0, output);
        Assert.Contains("Workspace build passed (2 member(s)).", output, StringComparison.Ordinal);
    }
}
