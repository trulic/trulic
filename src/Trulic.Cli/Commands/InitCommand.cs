using System.ComponentModel;
using System.Text;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Verification;

namespace Trulic.Cli.Commands;

/// <summary>
/// <c>trulic init</c> — scaffolds a buildable, toolchain-wired Trulic project
/// (#342). It writes a host <c>.csproj</c> referencing
/// <c>Trulic.SourceGenerator</c> (which flows <c>Trulic.Runtime</c> to the
/// generated code), a local tool manifest pinning the <c>trulic</c> CLI, a
/// starter <c>trulic.json</c>, a starter domain module, a CI workflow that runs
/// <c>trulic compile verify</c> as the gate (ADR-0016), and a <c>.gitignore</c>.
/// After <c>init</c>, <c>dotnet tool restore &amp;&amp; dotnet build</c> emits the
/// domain code with no manual wiring. Individual pieces can be skipped with the
/// <c>--no-*</c> flags for adding Trulic to an existing solution.
/// </summary>
public sealed class InitCommand : Command<InitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[DIRECTORY]")]
        [Description("Directory to initialize (created if missing; default: current directory)")]
        public string Directory { get; init; } = ".";

        [CommandOption("--name <NAME>")]
        [Description("Project name for the host .csproj (default: the directory name)")]
        public string? Name { get; init; }

        [CommandOption("--no-csproj")]
        [Description("Do not scaffold the host .csproj (for adding Trulic to an existing project)")]
        public bool NoCsproj { get; init; }

        [CommandOption("--no-tool-manifest")]
        [Description("Do not scaffold .config/dotnet-tools.json pinning the trulic CLI")]
        public bool NoToolManifest { get; init; }

        [CommandOption("--no-config")]
        [Description("Do not scaffold the starter trulic.json")]
        public bool NoConfig { get; init; }

        [CommandOption("--no-ci")]
        [Description("Do not scaffold the CI workflow that runs `trulic compile verify`")]
        public bool NoCi { get; init; }

        [CommandOption("--force")]
        [Description("Overwrite files that already exist (default: existing files are left untouched)")]
        public bool Force { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var targetDir = Path.GetFullPath(settings.Directory);
        System.IO.Directory.CreateDirectory(targetDir);

        var projectName = SanitizeProjectName(settings.Name ?? new DirectoryInfo(targetDir).Name);
        var version = TrulicVersion.Current;

        var created = new List<string>();
        var skipped = new List<string>();

        void WriteFile(string relativePath, string contents)
        {
            var full = Path.Combine(targetDir, relativePath);
            if (File.Exists(full) && !settings.Force)
            {
                skipped.Add(relativePath);
                return;
            }

            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            // Emit LF line endings and no BOM regardless of host OS so the
            // scaffold is byte-identical across platforms and reviews cleanly.
            File.WriteAllText(full, contents, new UTF8Encoding(false));
            created.Add(relativePath);
        }

        // Starter domain module — a verified pure function so `compile verify`
        // has something to prove and the CI gate is green on first push.
        WriteFile(
            Path.Combine("domain", "Sample.trulic"),
            StarterModule());

        if (!settings.NoConfig)
            WriteFile("trulic.json", StarterConfig());

        if (!settings.NoCsproj)
            WriteFile($"{projectName}.csproj", HostCsproj(version));

        if (!settings.NoToolManifest)
            WriteFile(Path.Combine(".config", "dotnet-tools.json"), ToolManifest(version));

        if (!settings.NoCi)
            WriteFile(Path.Combine(".github", "workflows", "trulic-verify.yml"), CiWorkflow());

        // .gitignore is appended-to rather than overwritten so an existing one
        // (e.g. from `dotnet new gitignore`) keeps its entries; only the Trulic
        // lines are added, and only if absent.
        EnsureGitignore(targetDir, created, skipped);

        PrintSummary(targetDir, settings.Directory, projectName, created, skipped);
        return 0;
    }

    // -------------------------------------------------------------------------

    private static string StarterModule() =>
        // 2-space indent to match the starter trulic.json's Spaces2 setting.
        """
        module Sample.Domain

        rationale {
          Starter module scaffolded by trulic init. Replace the type and
          function below with your own domain rules, then run:
          dotnet trulic compile verify --input domain
        }

        type Quantity: Integer

        pure Double(n: Quantity): Quantity
          verify "doubling three yields six" {
            (3) == 6
          }
        {
          return n * 2;
        }

        """;

    private static string StarterConfig() =>
        """
        {
          "$schema": "https://raw.githubusercontent.com/trulic/trulic/main/vscode-extension/schemas/trulic.schema.json",
          "formatting": {
            "indentStyle": "Spaces2"
          }
        }

        """;

    private static string HostCsproj(string version) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk">

          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
          </PropertyGroup>

          <ItemGroup>
            <!-- Compiles domain/*.trulic into C# during the build. Trulic.Runtime
                 (Option/Result/TrulicList/TrulicMap) flows transitively for the
                 generated code — no separate reference needed. -->
            <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
          </ItemGroup>

          <ItemGroup>
            <!-- The generator reads .trulic sources and trulic.json through Roslyn
                 AdditionalFiles; they are not compiled as C# directly. -->
            <AdditionalFiles Include="domain/**/*.trulic" />
            <AdditionalFiles Include="trulic.json" Condition="Exists('trulic.json')" />
          </ItemGroup>

        </Project>

        """;

    private static string ToolManifest(string version) =>
        // The tool key is the (lowercased) NuGet package id; the command it
        // exposes is `trulic`. `dotnet tool restore` reads this file.
        $$"""
        {
          "version": 1,
          "isRoot": true,
          "tools": {
            "trulic.cli": {
              "version": "{{version}}",
              "commands": [
                "trulic"
              ],
              "rollForward": false
            }
          }
        }

        """;

    private static string CiWorkflow() =>
        // ADR-0016: CI is the gate-time verification channel. `trulic compile
        // verify` is the enforcement point, wired here by default so every
        // project born from `init` enforces verification from day one.
        """
        name: Trulic Verify

        on:
          push:
            branches: [main]
          pull_request:

        jobs:
          verify:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4

              - name: Setup .NET
                uses: actions/setup-dotnet@v4
                with:
                  dotnet-version: '10.0.x'

              - name: Restore tools
                run: dotnet tool restore

              - name: Build (emits domain code)
                run: dotnet build -c Release

              # Gate-time verification (ADR-0016): the pipeline fails if any
              # verify row or forall claim does not hold. This is the enforcement
              # point — `dotnet build` never runs verification by default.
              - name: Verify domain logic
                run: dotnet trulic compile verify --input domain

        """;

    private static void EnsureGitignore(string targetDir, List<string> created, List<string> skipped)
    {
        var path = Path.Combine(targetDir, ".gitignore");
        var trulicEntries = new[] { "bin/", "obj/", ".trulic/" };

        if (!File.Exists(path))
        {
            File.WriteAllText(
                path,
                "# Build output\nbin/\nobj/\n\n# Trulic proof cache\n.trulic/\n",
                new UTF8Encoding(false));
            created.Add(".gitignore");
            return;
        }

        var existing = File.ReadAllLines(path);
        var present = new HashSet<string>(existing.Select(l => l.Trim()), StringComparer.Ordinal);
        var missing = trulicEntries.Where(e => !present.Contains(e)).ToList();
        if (missing.Count == 0)
        {
            skipped.Add(".gitignore");
            return;
        }

        var sb = new StringBuilder(File.ReadAllText(path));
        if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
            sb.Append('\n');
        sb.Append("\n# Trulic\n");
        foreach (var entry in missing)
            sb.Append(entry).Append('\n');
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        created.Add(".gitignore (updated)");
    }

    /// <summary>
    /// Reduces an arbitrary directory name to a valid MSBuild/C# project name:
    /// identifier segments joined by dots, each starting with a letter or
    /// underscore. Falls back to <c>Domain</c> when nothing usable remains.
    /// </summary>
    private static string SanitizeProjectName(string raw)
    {
        var segments = raw.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var cleaned = new List<string>();
        foreach (var segment in segments)
        {
            var sb = new StringBuilder();
            foreach (var c in segment)
            {
                if (char.IsLetterOrDigit(c) || c == '_')
                    sb.Append(c);
            }
            if (sb.Length == 0)
                continue;
            if (!char.IsLetter(sb[0]) && sb[0] != '_')
                sb.Insert(0, '_');
            cleaned.Add(sb.ToString());
        }

        return cleaned.Count > 0 ? string.Join('.', cleaned) : "Domain";
    }

    private static void PrintSummary(
        string targetDir,
        string displayDir,
        string projectName,
        List<string> created,
        List<string> skipped)
    {
        foreach (var file in created)
            AnsiConsole.MarkupLine($"  [green]created[/] {Markup.Escape(file)}");
        foreach (var file in skipped)
            AnsiConsole.MarkupLine($"  [yellow]exists, skipped[/] {Markup.Escape(file)} [dim](use --force to overwrite)[/]");

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[green]Initialized Trulic project[/] [bold]{Markup.Escape(projectName)}[/] in {Markup.Escape(displayDir)}.");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Next steps:[/]");
        AnsiConsole.MarkupLine("  [cyan]dotnet tool restore[/]                    restore the pinned trulic CLI");
        AnsiConsole.MarkupLine("  [cyan]dotnet build[/]                           compile domain/*.trulic into C#");
        AnsiConsole.MarkupLine("  [cyan]dotnet trulic compile check[/]            parse and analyze the domain");
        AnsiConsole.MarkupLine("  [cyan]dotnet trulic compile verify[/] [dim]--input domain[/]  run verifications (the CI gate)");
        AnsiConsole.MarkupLine("  [cyan]dotnet trulic compile docs[/] [dim]--input domain[/]    render living documentation");
    }
}
