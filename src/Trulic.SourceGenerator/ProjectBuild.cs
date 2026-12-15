using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Trulic.Boundary;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using ConfigEntry = (Trulic.Compiler.Config.TrulicProjectConfig? Config, System.Collections.Generic.IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics, string Path, Microsoft.CodeAnalysis.Text.SourceText? Text);
using ModuleEntry = (Trulic.Compiler.Syntax.ParsedModule? Module, System.Collections.Generic.IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics, string Path, Microsoft.CodeAnalysis.Text.SourceText? Text);

namespace Trulic.SourceGenerator;

/// <summary>The build properties the generator reads. <see cref="ProjectReferences"/> holds the folders of the
/// .csproj's direct <c>&lt;ProjectReference&gt;</c> items, separated by <c>;</c>, or null when the build gives none.</summary>
internal readonly struct BuildOptions : IEquatable<BuildOptions>
{
    public BuildOptions(
        string? projectDir,
        bool productionEmit,
        string? projectReferences,
        bool defaultItems,
        string? sentinelPath = null,
        string? intermediateOutputPath = null)
    {
        ProjectDir = projectDir;
        ProductionEmit = productionEmit;
        ProjectReferences = projectReferences;
        DefaultItems = defaultItems;
        SentinelPath = sentinelPath;
        IntermediateOutputPath = intermediateOutputPath;
    }

    public string? ProjectDir { get; }

    public bool ProductionEmit { get; }

    public string? ProjectReferences { get; }

    public bool DefaultItems { get; }

    public string? SentinelPath { get; }

    public string? IntermediateOutputPath { get; }

    public bool RequireSentinel => !string.IsNullOrEmpty(SentinelPath);

    public string? ResolvedIntermediateOutputDir()
    {
        if (!string.IsNullOrEmpty(SentinelPath))
            return System.IO.Path.GetDirectoryName(SentinelPath);
        if (string.IsNullOrWhiteSpace(IntermediateOutputPath))
            return null;
        if (System.IO.Path.IsPathRooted(IntermediateOutputPath))
            return System.IO.Path.GetFullPath(IntermediateOutputPath);
        return string.IsNullOrWhiteSpace(ProjectDir)
            ? null
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(ProjectDir!, IntermediateOutputPath!));
    }

    public bool Equals(BuildOptions other) =>
        string.Equals(ProjectDir, other.ProjectDir, StringComparison.Ordinal)
        && ProductionEmit == other.ProductionEmit
        && string.Equals(ProjectReferences, other.ProjectReferences, StringComparison.Ordinal)
        && DefaultItems == other.DefaultItems
        && string.Equals(SentinelPath, other.SentinelPath, StringComparison.Ordinal)
        && string.Equals(IntermediateOutputPath, other.IntermediateOutputPath, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is BuildOptions other && Equals(other);

    public override int GetHashCode() =>
        (ProjectDir is null ? 0 : StringComparer.Ordinal.GetHashCode(ProjectDir))
        ^ (ProductionEmit ? 1 : 0)
        ^ (DefaultItems ? 2 : 0)
        ^ (SentinelPath is null ? 0 : StringComparer.Ordinal.GetHashCode(SentinelPath))
        ^ (IntermediateOutputPath is null ? 0 : StringComparer.Ordinal.GetHashCode(IntermediateOutputPath));
}

internal sealed class Reporter(SourceProductionContext context)
{
    public SourceProductionContext Context => context;

    public void Report(CompilerDiagnostic diag, string? path, SourceText? text) =>
        context.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
            TrulicGenerator.DescriptorFor(diag), TrulicGenerator.LocationFor(diag, path, text), diag.Message));
}

/// <summary>The build of a .csproj whose folder holds its own <c>trulic.json</c>: one Trulic project (ADR-0050). The
/// generator opens it by the rules the CLI uses, reads the modules of its references to resolve names, and emits only
/// its own modules.</summary>
internal static class ProjectBuild
{
    private const string NotInBuild =
        "is not in the build: the .csproj reaches no project in that folder through a <ProjectReference>";

    /// <summary>The <c>trulic.json</c> in the project folder, when there is one.</summary>
    public static ConfigEntry? OwnConfig(ImmutableArray<ConfigEntry> configs, string? projectDir)
    {
        if (projectDir is null)
            return null;
        foreach (var entry in configs)
            if (System.IO.Path.GetDirectoryName(entry.Path) is { Length: > 0 } directory && ProjectFolders.SamePath(directory, projectDir))
                return entry;
        return null;
    }

    /// <summary>Effective settings for a config entry over any workspace in <paramref name="configs"/> that lists it,
    /// without touching the filesystem.</summary>
    public static TrulicProjectConfig ResolveEffectiveConfig(ConfigEntry entry, ImmutableArray<ConfigEntry> configs)
    {
        var own = entry.Config!;
        if (own.IsWorkspace || own.WrittenKeys.Contains("layout") || !System.IO.Path.IsPathRooted(entry.Path))
            return own;
        var dir = System.IO.Path.GetDirectoryName(entry.Path);
        if (string.IsNullOrEmpty(dir))
            return own;
        var byPath = new Dictionary<string, ConfigEntry>(ProjectFolders.Comparer);
        foreach (var c in configs)
        {
            if (c.Config is not null && !c.Diagnostics.Any(static d => d.Severity == CompilerSeverity.Error))
                byPath[System.IO.Path.GetFullPath(c.Path)] = c;
        }
        for (var parent = System.IO.Path.GetDirectoryName(dir); parent is not null; parent = System.IO.Path.GetDirectoryName(parent))
        {
            var candidate = System.IO.Path.Combine(parent, TrulicProjectConfigLoader.FileName);
            if (!byPath.TryGetValue(System.IO.Path.GetFullPath(candidate), out var wsEntry) || !wsEntry.Config!.IsWorkspace)
                continue;
            var listsMember = wsEntry.Config.Projects!.Any(folder =>
                ProjectFolders.Resolve(parent, folder) is { } member && ProjectFolders.SamePath(member, dir!));
            return listsMember ? TrulicProjectConfigLoader.Inherit(wsEntry.Config, own) : own;
        }
        return own;
    }

    /// <summary>The files the build gave the generator, as the files a project opens with.</summary>
    public static TrulicFiles FilesOf(
        ImmutableArray<ModuleEntry> modules,
        ImmutableArray<ConfigEntry> configs,
        string? listedRoot = null,
        IReadOnlyCollection<string>? directFolders = null) =>
        TrulicFiles.InBuild(
            modules.Select(m => (m.Path, ""))
                .Concat(configs.Select(c => (c.Path, c.Text?.ToString() ?? ""))),
            listedRoot,
            directFolders,
            NotInBuild);

    /// <summary>The folders of the .csproj's direct <c>&lt;ProjectReference&gt;</c> items, or null when the build
    /// gives none.</summary>
    private static List<string>? DirectFolders(string? projectReferences) =>
        projectReferences?.Split('|', ';')
            .Select(folder => folder.Trim())
            .Where(folder => folder.Length > 0)
            .Select(System.IO.Path.GetFullPath)
            .ToList();

    public static void Run(
        Reporter report,
        ConfigEntry own,
        ImmutableArray<ModuleEntry> modules,
        ImmutableArray<ConfigEntry> configs,
        BuildOptions options,
        CSharpInputSnapshot csharpInputs,
        CancellationToken cancellationToken)
    {
        var configPath = own.Path;
        var directory = System.IO.Path.GetDirectoryName(configPath)!;
        if (own.Config is null)
            return;
        if (own.Diagnostics.Any(static d => d.Severity == CompilerSeverity.Error))
        {
            foreach (var diag in own.Diagnostics)
                report.Report(diag, configPath, own.Text);
            return;
        }

        var direct = DirectFolders(options.ProjectReferences);
        var root = TrulicRoot.Open(configPath, FilesOf(modules, configs, options.DefaultItems ? null : directory, direct));
        var config = root.Config;
        if (root.IsWorkspace)
        {
            // A workspace owns no module: its scan leaves the members' folders alone and reports the rest.
            foreach (var diag in TrulicProjectConfigLoader.ApplyOverrides(root.Diagnostics, config))
                report.Report(diag, configPath, own.Text);
            return;
        }

        var hasErrors = false;
        void Report(CompilerDiagnostic diag, string? path, SourceText? text)
        {
            var reported = TrulicGenerator.ApplyOverride(diag, config);
            if (diag.Severity == CompilerSeverity.Error && reported is { Severity: CompilerSeverity.Error })
                hasErrors = true;
            if (reported is not null)
                report.Report(reported, path, text);
        }

        var mismatches = Mismatches(root, configs, direct).ToList();
        foreach (var diag in root.Diagnostics)
        {
            // A project that lists its own files may list none here.
            if (!options.DefaultItems && diag.Code is DiagnosticCodes.ConfigNoSources)
                continue;
            // A reference with no <ProjectReference> is the mismatch below, not a second error.
            if (mismatches.Count > 0 && diag.Code == DiagnosticCodes.ConfigInvalidReference && diag.Message.Contains(NotInBuild))
                continue;
            Report(diag, configPath, own.Text);
        }
        foreach (var mismatch in mismatches)
            Report(mismatch, configPath, own.Text);
        if (hasErrors)
            return;

        var projects = ProjectBoundaries.For(root);
        var byPath = new Dictionary<string, ModuleEntry>(ProjectFolders.Comparer);
        foreach (var entry in modules)
            byPath[System.IO.Path.GetFullPath(entry.Path)] = entry;
        var ownFiles = new HashSet<string>(root.Sources, ProjectFolders.Comparer);
        var files = root.Sources.Concat(projects?.ReferenceFiles ?? [])
            .Where(byPath.ContainsKey)
            .Distinct(ProjectFolders.Comparer)
            .ToList();

        var parsed = new List<ParsedModule>();
        var paths = new List<string>();
        var texts = new List<SourceText?>();
        var hasUnparsedOwnFile = false;
        foreach (var path in files)
        {
            var entry = byPath[path];
            if (ownFiles.Contains(path))
                foreach (var diag in entry.Diagnostics)
                    Report(diag, entry.Path, entry.Text);
            if (entry.Module is null)
            {
                if (ownFiles.Contains(path))
                    hasUnparsedOwnFile = true;
                continue;
            }
            parsed.Add(entry.Module);
            paths.Add(path);
            texts.Add(entry.Text);
        }
        if (parsed.Count == 0)
        {
            if (config.Layout == ProjectLayout.Library && !hasUnparsedOwnFile)
            {
                var emptyImpls = new Dictionary<string, IReadOnlyList<ExternImplTarget>>(ProjectFolders.Comparer);
                foreach (var boundaryDiag in LibraryBoundary.ValidateLibraryInputs(
                    csharpInputs, options.ResolvedIntermediateOutputDir(), emptyImpls, directory))
                {
                    Report(boundaryDiag, boundaryDiag.SourceFile, null);
                }
            }
            return;
        }

        var analysis = SemanticAnalyzer.Analyze(parsed, config, paths, directory, projects);
        var resolved = analysis.Modules;
        var ownership = projects is null ? null : ReferenceAnalysis.Own(projects, parsed, resolved, paths);

        if (config.Layout == ProjectLayout.Library && !hasUnparsedOwnFile)
        {
            var ownModules = new List<ParsedModule>();
            var ownModulePaths = new List<string>();
            for (var i = 0; i < parsed.Count; i++)
            {
                if (!ownFiles.Contains(paths[i]))
                    continue;
                ownModules.Add(i < resolved.Count ? resolved[i] : parsed[i]);
                ownModulePaths.Add(paths[i]);
            }
            var declaredImpls = ExternImplPaths.CollectDeclaredTargets(ownModules, ownModulePaths, config);
            foreach (var boundaryDiag in LibraryBoundary.ValidateLibraryInputs(
                csharpInputs, options.ResolvedIntermediateOutputDir(), declaredImpls, directory))
            {
                Report(boundaryDiag, boundaryDiag.SourceFile, null);
            }
        }

        var moduleSources = new Dictionary<string, (string Path, SourceText? Text)>(StringComparer.Ordinal);
        for (var i = 0; i < parsed.Count; i++)
        {
            if (!ownFiles.Contains(paths[i]))
                continue;
            if (i < resolved.Count && !moduleSources.ContainsKey(resolved[i].Name))
                moduleSources[resolved[i].Name] = (paths[i], texts[i]);
            if (!moduleSources.ContainsKey(parsed[i].Name))
                moduleSources[parsed[i].Name] = (paths[i], texts[i]);
        }
        foreach (var md in analysis.ModuleDiagnostics)
        {
            // A referenced project's findings are its own build's to report.
            if (md.ModuleName is not null && ownership?.ReferenceNames.Contains(md.ModuleName) == true)
                continue;
            if (md.ModuleName is not null && moduleSources.TryGetValue(md.ModuleName, out var source))
                Report(md.Diagnostic, source.Path, source.Text);
            else
                Report(md.Diagnostic, null, null);
        }
        if (projects is not null && ownership is not null)
        {
            foreach (var clash in ownership.Clashes)
                Report(clash, null, null);
            var sources = files.Select(path => (path, byPath[path].Module, byPath[path].Diagnostics));
            foreach (var failure in ReferenceAnalysis.Failures(projects, sources, hostChecks: null, cancellationToken))
                Report(failure.Diagnostic, null, null);
        }
        if (hasErrors)
            return;

        var emitConfig = projects?.WithReferencePrefixes(config, resolved, paths) ?? config;
        var emitOnly = ownership is null
            ? null
            : new HashSet<string>(resolved.Select(m => m.Name).Where(name => !ownership.ReferenceModules.Contains(name)), StringComparer.Ordinal);
        foreach (var (hintName, sourceText) in CodeGenPipeline.EmitProject(
            resolved, paths, emitConfig, options.ProductionEmit ? EmitMode.Production : EmitMode.Verification, emitOnly))
        {
            report.Context.AddSource(hintName, sourceText);
        }
    }

    /// <summary>Where <c>references</c> and the .csproj's <c>&lt;ProjectReference&gt;</c> items disagree. A
    /// <c>&lt;ProjectReference&gt;</c> to a project with no <c>trulic.json</c> in its folder is not a Trulic
    /// reference, so it may stay out of <c>references</c>.</summary>
    private static IEnumerable<CompilerDiagnostic> Mismatches(
        TrulicRoot root, ImmutableArray<ConfigEntry> configs, List<string>? direct)
    {
        if (direct is null)
            yield break;
        var listed = root.Config.References
            .Select(folder => (Folder: folder, Path: ProjectFolders.Resolve(root.Directory, folder)))
            .Where(reference => reference.Path is not null)
            .ToList();

        foreach (var (folder, path) in listed)
        {
            if (!direct.Any(d => ProjectFolders.SamePath(d, path!)))
            {
                yield return Mismatch(
                    $"The reference '{folder}' in '{root.ConfigPath}' has no <ProjectReference> in the .csproj. The build reads the modules of a referenced project through its <ProjectReference>.",
                    $"add a <ProjectReference> to the .csproj in '{folder}'");
            }
        }
        foreach (var folder in direct)
        {
            var trulic = configs.Any(c => System.IO.Path.GetDirectoryName(c.Path) is { Length: > 0 } dir && ProjectFolders.SamePath(dir, folder));
            if (trulic && !listed.Any(reference => ProjectFolders.SamePath(reference.Path!, folder)))
            {
                yield return Mismatch(
                    $"The .csproj has a <ProjectReference> to the Trulic project in '{folder}', which 'references' in '{root.ConfigPath}' does not list.",
                    "add the folder to 'references', or remove the <ProjectReference>");
            }
        }
    }

    private static CompilerDiagnostic Mismatch(string message, string help) =>
        new(DiagnosticCodes.ProjectReferenceMismatch, message, CompilerSeverity.Error, new SourceLocation(0, 0)) { Help = help };

    /// <summary>A workspace owns no module (ADR-0050). Its scan leaves its members' folders and the projects its
    /// <c>exclude</c> globs give away alone, and reports each other source the build gives.</summary>
    public static void ReportStrays(Reporter report, string configPath, TrulicRoot workspace)
    {
        foreach (var diag in TrulicProjectConfigLoader.ApplyOverrides(
            workspace.Diagnostics.Where(d => d.Code == DiagnosticCodes.SourceOutsideWorkspaceMember).ToList(), workspace.Config))
        {
            report.Report(diag, configPath, null);
        }
    }
}
