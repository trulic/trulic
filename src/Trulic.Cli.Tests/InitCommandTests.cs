using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Trulic.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Tests for <c>trulic init</c> (#342): the scaffolded file set makes a
/// buildable, toolchain-wired project — host csproj referencing the source
/// generator, pinned tool manifest, starter trulic.json, CI verify gate
/// (ADR-0016) — with opt-out flags for each piece, and next-steps output that
/// references only current commands (no <c>compile run</c>).
/// </summary>
[Collection("CliConsole")]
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
        Assert.True(File.Exists(PathOf(Path.Combine("domain", "Sample.trulic"))), "starter module missing");
        Assert.True(File.Exists(PathOf("trulic.json")), "starter trulic.json missing");
        Assert.True(File.Exists(PathOf("Acme.Domain.csproj")), "host csproj missing");
        Assert.True(File.Exists(PathOf(Path.Combine(".config", "dotnet-tools.json"))), "tool manifest missing");
        Assert.True(File.Exists(PathOf(Path.Combine(".github", "workflows", "trulic-verify.yml"))), "CI workflow missing");
        Assert.True(File.Exists(PathOf(".gitignore")), ".gitignore missing");
    }

    [Fact]
    public void Csproj_ReferencesSourceGenerator_AndListsNoSources()
    {
        var (exit, _) = RunInit(_dir, "--name", "Acme.Domain");
        Assert.Equal(0, exit);

        var csproj = ReadFile("Acme.Domain.csproj");
        // The generator reference is what makes `dotnet build` emit domain code;
        // Trulic.Runtime flows transitively so no separate reference is needed.
        Assert.Contains("Trulic.SourceGenerator", csproj);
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
    public void CiWorkflow_WiresCompileVerifyAsGate()
    {
        var (exit, _) = RunInit(_dir);
        Assert.Equal(0, exit);

        var workflow = ReadFile(Path.Combine(".github", "workflows", "trulic-verify.yml"));
        // ADR-0016: CI is the gate-time channel; `trulic compile verify` is the
        // enforcement point, restored via the pinned local tool.
        Assert.Contains("dotnet tool restore", workflow);
        Assert.Contains("dotnet trulic compile verify", workflow);
        Assert.DoesNotContain("--input", workflow);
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
    public void StarterModule_PassesCompileVerify()
    {
        // The acceptance path: the scaffolded domain must verify green so the
        // scaffolded CI gate is green on first push. Runs the real verify
        // command over the scaffolded tree.
        var (initExit, _) = RunInit(_dir);
        Assert.Equal(0, initExit);

        var (verifyExit, verifyOutput) = CliCommandHarness.RunIn<CompileVerifyCommand>(
            Path.Combine(_dir, "domain"), "verify", "--no-cache");

        Assert.Equal(0, verifyExit);
        Assert.Contains("All verifications passed", verifyOutput);
    }

    [Fact]
    public void ScaffoldedGate_CannotBeGreenOnAnEmptyDomain()
    {
        // The scaffolded `trulic-verify.yml` gates on `compile verify` over
        // the system. An emptied or renamed domain directory must fail that
        // gate, or the workflow reports a green build for a project with no
        // rules at all.
        var (initExit, _) = RunInit(_dir);
        Assert.Equal(0, initExit);

        var domain = Path.Combine(_dir, "domain");
        foreach (var module in Directory.GetFiles(domain, "*.trulic", SearchOption.AllDirectories))
            File.Delete(module);

        var (verifyExit, verifyOutput) = CliCommandHarness.RunIn<CompileVerifyCommand>(
            domain, "verify", "--no-cache");

        Assert.Equal(1, verifyExit);
        Assert.Contains(
            $"Error: no .trulic files found under the root {_dir}.", verifyOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void StarterProject_PassesCompileCheck_WithItsOwnConfig()
    {
        // The starter trulic.json (Spaces2) and the starter module must agree:
        // `compile check` runs the formatting gate, so a starter module that
        // doesn't match its own config would warn out of the box.
        var (initExit, _) = RunInit(_dir);
        Assert.Equal(0, initExit);

        var (checkExit, checkOutput) = CliCommandHarness.RunIn<CompileCheckCommand>(
            Path.Combine(_dir, "domain"), "check");

        Assert.Equal(0, checkExit);
        Assert.Contains("Check passed", checkOutput);
        Assert.DoesNotContain("TRULIC9001", checkOutput);
    }

    // ---------------------------------------------------------------------
    // Next-steps output
    // ---------------------------------------------------------------------

    [Fact]
    public void NextSteps_ReferenceOnlyCurrentCommands()
    {
        var (exit, output) = RunInit(_dir);

        Assert.Equal(0, exit);
        // ADR-0002 removed `compile run`. The current surface is
        // check/verify and a bare compile, over the whole system (#922).
        Assert.DoesNotContain("compile run", output);
        Assert.DoesNotContain("--input", output);
        Assert.Contains("compile check", output);
        Assert.Contains("compile verify", output);
        Assert.Contains("build the system and render its docs", output);
        Assert.Contains("dotnet tool restore", output);
        Assert.Contains("dotnet build", output);
    }

    // ---------------------------------------------------------------------
    // Opt-out flags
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

    [Fact]
    public void NoToolManifest_SkipsOnlyTheManifest()
    {
        var (exit, _) = RunInit(_dir, "--no-tool-manifest");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(PathOf(Path.Combine(".config", "dotnet-tools.json"))));
        Assert.True(File.Exists(PathOf("trulic.json")));
    }

    [Fact]
    public void NoConfig_SkipsOnlyTrulicJson()
    {
        var (exit, _) = RunInit(_dir, "--no-config");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(PathOf("trulic.json")));
        Assert.True(File.Exists(PathOf(Path.Combine("domain", "Sample.trulic"))));
    }

    [Fact]
    public void NoCi_SkipsOnlyTheWorkflow()
    {
        var (exit, _) = RunInit(_dir, "--no-ci");

        Assert.Equal(0, exit);
        Assert.False(Directory.Exists(PathOf(".github")));
        Assert.True(File.Exists(PathOf(Path.Combine("domain", "Sample.trulic"))));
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
        Assert.Contains("formatting", ReadFile("trulic.json"));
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
        Assert.Contains(".trulic/", gitignore);
        Assert.Contains("obj/", gitignore);
        Assert.Equal(1, gitignore.Split('\n').Count(l => l.Trim() == "bin/"));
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
}
