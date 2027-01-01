using System.ComponentModel;
using System.Text;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.CommandPolicy;
using Trulic.Verification;

namespace Trulic.Cli.Commands;

public sealed class InitCommand : Command<InitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[DIRECTORY]")]
        [Description("Directory to initialize (created if missing; default: current directory)")]
        public string Directory { get; init; } = ".";

        [CommandOption("--name <NAME>")]
        [Description("Project name for the standalone domain library .csproj (default: the directory name)")]
        public string? Name { get; init; }

        [CommandOption("--no-csproj")]
        [Description("Do not scaffold the .csproj (for adding Trulic to an existing project)")]
        public bool NoCsproj { get; init; }

        [CommandOption("--in-host")]
        [Description("Allow handwritten C# beside .trulic files (writes \"layout\": \"in-host\" in trulic.json instead of the default standalone library)")]
        public bool InHost { get; init; }

        [CommandOption("--workspace")]
        [Description("Scaffold a workspace instead: a trulic.json whose projects are the folders below that hold a trulic.json")]
        public bool Workspace { get; init; }

        [CommandOption("--force")]
        [Description("Overwrite files that already exist (default: existing files are left untouched)")]
        public bool Force { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var targetDir = Path.GetFullPath(settings.Directory);
        System.IO.Directory.CreateDirectory(targetDir);
        if (!CommandPolicyFunctions.ValidLayout(settings.Workspace, settings.InHost))
        {
            AnsiConsole.MarkupLine("[red]Error:[/] --in-host cannot be used with --workspace. Set \"layout\": \"in-host\" on each in-host member project instead.");
            return 1;
        }
        if (settings.Workspace)
            return InitWorkspace(targetDir, settings);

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
            File.WriteAllText(full, contents, new UTF8Encoding(false));
            created.Add(relativePath);
        }

        WriteFile(
            Path.Combine("domain", "Sample.trulic"),
            StarterModule(StarterModuleName(settings.Name ?? new DirectoryInfo(targetDir).Name)));

        WriteFile("trulic.json", StarterConfig(settings.InHost));

        if (!settings.NoCsproj)
            WriteFile($"{projectName}.csproj", LibraryCsproj(version, settings.InHost));

        WriteFile(Path.Combine(".config", "dotnet-tools.json"), ToolManifest(version));

        EnsureGitignore(targetDir, created, skipped);

        PrintSummary(targetDir, settings.Directory, projectName, settings.InHost, created, skipped);
        if (!settings.InHost && HasExistingCSharpFiles(targetDir))
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine(
                "[yellow]Note:[/] existing .cs files were found in this folder. A standalone domain library rejects undeclared C# files (TRULIC4024); move them to a host project or re-run with [cyan]--in-host --force[/] (or set [cyan]\"layout\": \"in-host\"[/] in trulic.json).");
        }
        if (WorkspaceAbove(targetDir) is { } workspace)
        {
            var folder = Path.GetRelativePath(Path.GetDirectoryName(workspace)!, targetDir).Replace('\\', '/');
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine(
                $"[yellow]Note:[/] add [bold]{Markup.Escape(folder)}[/] to [cyan]projects[/] in {Markup.Escape(workspace)}, so the workspace compiles it.");
        }
        return 0;
    }

    /// <summary>A workspace (ADR-0050) over the projects below <paramref name="targetDir"/>: each folder that holds
    /// a trulic.json is a member. It owns no module and needs no .csproj.</summary>
    private static int InitWorkspace(string targetDir, Settings settings)
    {
        var created = new List<string>();
        var skipped = new List<string>();
        var projects = ProjectsBelow(targetDir, out var workspaces);
        var config = Path.Combine(targetDir, "trulic.json");
        if (File.Exists(config) && !settings.Force)
        {
            skipped.Add("trulic.json");
        }
        else
        {
            File.WriteAllText(config, WorkspaceConfig(projects), new UTF8Encoding(false));
            created.Add("trulic.json");
        }

        var manifest = Path.Combine(targetDir, ".config", "dotnet-tools.json");
        if (File.Exists(manifest) && !settings.Force)
        {
            skipped.Add(Path.Combine(".config", "dotnet-tools.json"));
        }
        else
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            File.WriteAllText(manifest, ToolManifest(TrulicVersion.Current), new UTF8Encoding(false));
            created.Add(Path.Combine(".config", "dotnet-tools.json"));
        }
        EnsureGitignore(targetDir, created, skipped);

        foreach (var file in created)
            AnsiConsole.MarkupLine($"  [green]created[/] {Markup.Escape(file)}");
        foreach (var file in skipped)
            AnsiConsole.MarkupLine($"  [yellow]exists, skipped[/] {Markup.Escape(file)} [dim](use --force to overwrite)[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(
            $"[green]Initialized Trulic workspace[/] in {Markup.Escape(settings.Directory)} with {projects.Count} project(s).");
        foreach (var workspace in workspaces)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]Note:[/] {Markup.Escape(workspace)} is a workspace, and a workspace lists projects, not other workspaces. List its projects here instead and remove its trulic.json, or add [bold]{Markup.Escape(workspace)}/**[/] to [cyan]exclude[/].");
        }
        if (projects.Count == 0 && workspaces.Count == 0)
            AnsiConsole.MarkupLine("No folder below holds a trulic.json. Run [cyan]trulic init <folder>[/] for each project, then list the folders in [cyan]projects[/].");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Next steps:[/]");
        AnsiConsole.MarkupLine("  [cyan]dotnet tool restore[/]      restore the pinned trulic CLI");
        AnsiConsole.MarkupLine("  [cyan]dotnet trulic compile[/]    verify every project and render the docs of the workspace");
        return 0;
    }

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.Ordinal) { "bin", "obj", ".git", ".trulic", "node_modules" };

    /// <summary>The folders below <paramref name="root"/> that hold a project's trulic.json, relative to it with
    /// <c>/</c> between segments, in ordinal order. <paramref name="workspaces"/> gets the folders that hold a
    /// workspace's instead; the walk does not enter them.</summary>
    internal static List<string> ProjectsBelow(string root, out List<string> workspaces)
    {
        var found = new List<string>();
        workspaces = [];
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            IEnumerable<string> children;
            try
            {
                children = System.IO.Directory.EnumerateDirectories(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var child in children)
            {
                var info = new DirectoryInfo(child);
                if (SkippedFolders.Contains(info.Name) || info.LinkTarget is not null)
                    continue;
                var config = Path.Combine(child, "trulic.json");
                if (File.Exists(config))
                {
                    var relative = Path.GetRelativePath(root, child).Replace('\\', '/');
                    if (Trulic.Compiler.Config.TrulicProjectConfigLoader.Load(config).Config.IsWorkspace)
                    {
                        workspaces.Add(relative);
                        continue;
                    }
                    found.Add(relative);
                }
                pending.Push(child);
            }
        }
        found.Sort(StringComparer.Ordinal);
        workspaces.Sort(StringComparer.Ordinal);
        return found;
    }

    private static string WorkspaceConfig(List<string> projects)
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append("  \"$schema\": \"https://raw.githubusercontent.com/trulic/trulic/main/vscode-extension/schemas/trulic.schema.json\",\n");
        sb.Append("  \"projects\": [");
        for (var i = 0; i < projects.Count; i++)
            sb.Append(i == 0 ? "\n" : ",\n").Append("    ").Append(System.Text.Json.JsonSerializer.Serialize(projects[i]));
        sb.Append(projects.Count == 0 ? "]\n" : "\n  ]\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    /// <summary>The trulic.json of a workspace above <paramref name="targetDir"/> that does not list it yet. The walk
    /// passes the trulic.json of a project, as a member nested in another member's folder is still the workspace's.
    /// </summary>
    private static string? WorkspaceAbove(string targetDir)
    {
        for (var dir = Path.GetDirectoryName(targetDir); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "trulic.json");
            if (!File.Exists(candidate))
                continue;
            var (config, diagnostics, _) = Trulic.Compiler.Config.TrulicRoot.SettingsOf(candidate);
            if (diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error))
                return null;
            if (!config.IsWorkspace)
                continue;
            var listed = config.Projects!.Any(folder =>
                Trulic.Compiler.Config.ProjectFolders.Resolve(dir, folder) is { } member
                && Trulic.Compiler.Config.ProjectFolders.SamePath(member, targetDir));
            return listed ? null : candidate;
        }
        return null;
    }

    // -------------------------------------------------------------------------

    /// <summary>The starter module's name: dotted segments from the project or folder name in Pascal case,
    /// each letter without its accent, appending <c>.Domain</c> unless it already ends with <c>Domain</c>, so the starters of two projects in one
    /// workspace do not declare one module (TRULIC2060) and <c>Orders.Domain</c> does not double to
    /// <c>OrdersDomain.Domain</c>.</summary>
    internal static string StarterModuleName(string folderName)
    {
        var rawSegments = folderName.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var segments = new List<string>();
        foreach (var raw in rawSegments)
        {
            var sb = new StringBuilder();
            var upper = true;
            foreach (var c in raw.Normalize(NormalizationForm.FormD))
            {
                if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
                    continue;
                if (char.IsAsciiLetterOrDigit(c))
                {
                    sb.Append(upper ? char.ToUpperInvariant(c) : c);
                    upper = false;
                }
                else
                {
                    upper = true;
                }
            }
            if (sb.Length == 0)
                continue;
            if (!char.IsAsciiLetter(sb[0]))
                sb.Insert(0, "Sample");
            segments.Add(sb.ToString());
        }

        if (segments.Count == 0)
            return "Sample.Domain";
        if (segments.Count >= 2 && string.Equals(segments[^1], "Domain", StringComparison.Ordinal))
            return string.Join('.', segments);
        return string.Join('.', segments) + ".Domain";
    }

    private static bool HasExistingCSharpFiles(string targetDir) =>
        Trulic.Compiler.Config.TrulicSources.ScanCSharpFiles(targetDir, []).Count > 0;

    private static string StarterModule(string moduleName) =>
        // In the default format (Spaces4), which the starter trulic.json keeps.
        $$"""
        module {{moduleName}}

        rationale {
            Starter module scaffolded by trulic init. Replace the type and
            function below with your own domain rules, then run:
            dotnet trulic compile
        }

        type Quantity: Rational

        pure Double(n: Quantity): Quantity {
            return n * 2

            verify "doubling three yields six" { (3) == 6 }
        }

        """;

    // The schema link alone for a standalone domain library (layout defaults to "library");
    // --in-host writes "layout": "in-host" so handwritten host C# can sit beside .trulic files.
    private static string StarterConfig(bool inHost) =>
        inHost
            ? """
              {
                "$schema": "https://raw.githubusercontent.com/trulic/trulic/main/vscode-extension/schemas/trulic.schema.json",
                "layout": "in-host"
              }

              """
            : """
              {
                "$schema": "https://raw.githubusercontent.com/trulic/trulic/main/vscode-extension/schemas/trulic.schema.json"
              }

              """;

    private static string LibraryCsproj(string version, bool inHost) =>
        inHost
            ? $"""
              <Project Sdk="Microsoft.NET.Sdk">

                <PropertyGroup>
                  <TargetFramework>net11.0</TargetFramework>
                  <ImplicitUsings>enable</ImplicitUsings>
                  <Nullable>enable</Nullable>
                </PropertyGroup>

                <ItemGroup>
                  <!-- Compiles every .trulic file under this folder into C# during the
                       build alongside this project's handwritten C# ("layout": "in-host"
                       in trulic.json). Trulic.Runtime flows transitively. -->
                  <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                </ItemGroup>

              </Project>

              """
            : $"""
              <Project Sdk="Microsoft.NET.Sdk">

                <PropertyGroup>
                  <TargetFramework>net11.0</TargetFramework>
                  <ImplicitUsings>enable</ImplicitUsings>
                  <Nullable>enable</Nullable>
                </PropertyGroup>

                <ItemGroup>
                  <!-- Standalone Trulic domain library (default layout): compiles every
                       .trulic file under this folder and declared extern impl files into
                       one assembly that host applications reference through
                       <ProjectReference> or as a package. The generator runs in this build
                       only; an application needs Trulic.Runtime alone. -->
                  <PackageReference Include="Trulic.SourceGenerator" Version="{version}" PrivateAssets="all" />
                  <PackageReference Include="Trulic.Runtime" Version="{version}" />
                </ItemGroup>

              </Project>

              """;

    private static string ToolManifest(string version) =>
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

    private static void EnsureGitignore(string targetDir, List<string> created, List<string> skipped)
    {
        var path = Path.Combine(targetDir, ".gitignore");
        // docs/generated is rendered by every build, so it is not source.
        var trulicEntries = new[] { "bin/", "obj/", ".trulic/", "docs/generated/" };

        if (!File.Exists(path))
        {
            File.WriteAllText(
                path,
                "# Build output\nbin/\nobj/\n\n# Trulic proof cache\n.trulic/\n\n# Docs trulic compile renders\ndocs/generated/\n",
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
        bool inHost,
        List<string> created,
        List<string> skipped)
    {
        foreach (var file in created)
            AnsiConsole.MarkupLine($"  [green]created[/] {Markup.Escape(file)}");
        foreach (var file in skipped)
            AnsiConsole.MarkupLine($"  [yellow]exists, skipped[/] {Markup.Escape(file)} [dim](use --force to overwrite)[/]");

        AnsiConsole.WriteLine();
        var kind = inHost ? "in-host Trulic project" : "Trulic domain library";
        AnsiConsole.MarkupLine($"[green]Initialized {kind}[/] [bold]{Markup.Escape(projectName)}[/] in {Markup.Escape(displayDir)}.");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Next steps:[/]");
        AnsiConsole.MarkupLine("  [cyan]dotnet tool restore[/]      restore the pinned trulic CLI");
        AnsiConsole.MarkupLine(inHost
            ? "  [cyan]dotnet build[/]             compile every .trulic file into C#"
            : "  [cyan]dotnet build[/]             compile the standalone domain library (reference it via <ProjectReference>)");
        AnsiConsole.MarkupLine("  [cyan]dotnet trulic compile[/]    verify the system and render its docs");
        AnsiConsole.MarkupLine("  [cyan]dotnet trulic guide[/]      read a short guide to the language");
    }
}
