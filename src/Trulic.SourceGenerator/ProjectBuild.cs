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
using Trulic.Compiler.Docs;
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
        string? intermediateOutputPath = null,
        string? netCoreRoot = null,
        ImmutableArray<string> sdkFiles = default,
        ImmutableArray<string> analyzers = default,
        ExampleFolders? examples = null)
    {
        ProjectDir = projectDir;
        ProductionEmit = productionEmit;
        ProjectReferences = projectReferences;
        DefaultItems = defaultItems;
        SentinelPath = sentinelPath;
        IntermediateOutputPath = intermediateOutputPath;
        NetCoreRoot = netCoreRoot;
        SdkFiles = sdkFiles.IsDefault ? ImmutableArray<string>.Empty : sdkFiles;
        Analyzers = analyzers.IsDefault ? ImmutableArray<string>.Empty : analyzers;
        Examples = examples ?? ExampleFolders.None;
    }

    public string? ProjectDir { get; }

    public bool ProductionEmit { get; }

    public string? ProjectReferences { get; }

    public bool DefaultItems { get; }

    public string? SentinelPath { get; }

    public string? IntermediateOutputPath { get; }

    public string? NetCoreRoot { get; }

    public ImmutableArray<string> SdkFiles { get; }

    public ImmutableArray<string> Analyzers { get; }

    public ExampleFolders Examples { get; }

    public bool RequireSentinel => !string.IsNullOrEmpty(SentinelPath);

    public string? ResolvedIntermediateOutputDir()
    {
        if (!string.IsNullOrWhiteSpace(IntermediateOutputPath))
        {
            if (System.IO.Path.IsPathRooted(IntermediateOutputPath))
                return System.IO.Path.GetFullPath(IntermediateOutputPath);
            if (!string.IsNullOrWhiteSpace(ProjectDir))
                return System.IO.Path.GetFullPath(System.IO.Path.Combine(ProjectDir!, IntermediateOutputPath!));
        }
        return !string.IsNullOrEmpty(SentinelPath)
            ? System.IO.Path.GetDirectoryName(SentinelPath)
            : null;
    }

    public bool Equals(BuildOptions other) =>
        string.Equals(ProjectDir, other.ProjectDir, StringComparison.Ordinal)
        && ProductionEmit == other.ProductionEmit
        && string.Equals(ProjectReferences, other.ProjectReferences, StringComparison.Ordinal)
        && DefaultItems == other.DefaultItems
        && string.Equals(SentinelPath, other.SentinelPath, StringComparison.Ordinal)
        && string.Equals(IntermediateOutputPath, other.IntermediateOutputPath, StringComparison.Ordinal)
        && string.Equals(NetCoreRoot, other.NetCoreRoot, StringComparison.Ordinal)
        && SequenceEqualOrdinal(SdkFiles, other.SdkFiles)
        && SequenceEqualOrdinal(Analyzers, other.Analyzers)
        && Examples.Equals(other.Examples);

    public override bool Equals(object? obj) => obj is BuildOptions other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = ProjectDir is null ? 0 : StringComparer.Ordinal.GetHashCode(ProjectDir);
            hash = hash * 397 ^ (ProductionEmit ? 1 : 0);
            hash = hash * 397 ^ (ProjectReferences is null ? 0 : StringComparer.Ordinal.GetHashCode(ProjectReferences));
            hash = hash * 397 ^ (DefaultItems ? 2 : 0);
            hash = hash * 397 ^ (SentinelPath is null ? 0 : StringComparer.Ordinal.GetHashCode(SentinelPath));
            hash = hash * 397 ^ (IntermediateOutputPath is null ? 0 : StringComparer.Ordinal.GetHashCode(IntermediateOutputPath));
            hash = hash * 397 ^ (NetCoreRoot is null ? 0 : StringComparer.Ordinal.GetHashCode(NetCoreRoot));
            hash = hash * 397 ^ SdkFiles.Length;
            hash = hash * 397 ^ Analyzers.Length;
            hash = hash * 397 ^ Examples.GetHashCode();
            return hash;
        }
    }

    private static bool SequenceEqualOrdinal(ImmutableArray<string> a, ImmutableArray<string> b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                return false;
        return true;
    }
}

internal sealed class ParsedBuildContext : IEquatable<ParsedBuildContext>
{
    public static readonly ParsedBuildContext Empty = new(
        null, null, null, null, null, null, null,
        ImmutableArray<string>.Empty,
        ImmutableArray<string>.Empty,
        ExampleFolders.None);

    public ParsedBuildContext(
        string? filePath,
        string? projectDir,
        string? intermediateOutputPath,
        bool? productionEmit,
        bool? defaultItems,
        string? projectReferences,
        string? netCoreRoot,
        ImmutableArray<string> sdkFiles,
        ImmutableArray<string> analyzers,
        ExampleFolders examples)
    {
        FilePath = filePath;
        ProjectDir = projectDir;
        IntermediateOutputPath = intermediateOutputPath;
        ProductionEmit = productionEmit;
        DefaultItems = defaultItems;
        ProjectReferences = projectReferences;
        NetCoreRoot = netCoreRoot;
        SdkFiles = sdkFiles;
        Analyzers = analyzers;
        Examples = examples;
    }

    public string? FilePath { get; }
    public string? ProjectDir { get; }
    public string? IntermediateOutputPath { get; }
    public bool? ProductionEmit { get; }
    public bool? DefaultItems { get; }
    public string? ProjectReferences { get; }
    public string? NetCoreRoot { get; }
    public ImmutableArray<string> SdkFiles { get; }
    public ImmutableArray<string> Analyzers { get; }
    public ExampleFolders Examples { get; }

    public static ParsedBuildContext Parse(string filePath, string? content)
    {
        if (string.IsNullOrEmpty(content))
            return Empty;

        string? projectDir = null;
        string? intermediate = null;
        bool? prodEmit = null;
        bool? defaultItems = null;
        string? references = null;
        string? netCoreRoot = null;
        var sdkFiles = ImmutableArray.CreateBuilder<string>();
        var analyzers = ImmutableArray.CreateBuilder<string>();
        var exampleProjects = ImmutableArray.CreateBuilder<string>();
        var exampleReach = ImmutableArray.CreateBuilder<string>();

        using var reader = new System.IO.StringReader(content!);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            var key = line.Substring(0, eq).Trim();
            var value = line.Substring(eq + 1).Trim();
            switch (key)
            {
                case "ProjectDir":
                    if (value.Length > 0) projectDir = value;
                    break;
                case "IntermediateOutputPath":
                    if (value.Length > 0) intermediate = value;
                    break;
                case "ProductionEmit":
                    if (value.Length > 0) prodEmit = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "EnableDefaultTrulicItems":
                    if (value.Length > 0) defaultItems = !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
                    break;
                case "ProjectReferences":
                    references = value;
                    break;
                case "NetCoreRoot":
                    if (value.Length > 0) netCoreRoot = value;
                    break;
                case "SdkFile":
                    if (value.Length > 0) sdkFiles.Add(value);
                    break;
                case "Analyzer":
                    if (value.Length > 0) analyzers.Add(value);
                    break;
                case "ExamplesOf":
                    if (value.Length > 0) exampleProjects.Add(value);
                    break;
                case "ExampleFolder":
                    if (value.Length > 0) exampleReach.Add(value);
                    break;
            }
        }

        return new ParsedBuildContext(
            filePath,
            projectDir,
            intermediate,
            prodEmit,
            defaultItems,
            references,
            netCoreRoot,
            sdkFiles.ToImmutable(),
            analyzers.ToImmutable(),
            new ExampleFolders(exampleProjects.ToImmutable(), exampleReach.ToImmutable()));
    }

    public bool Equals(ParsedBuildContext? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (!string.Equals(FilePath, other.FilePath, StringComparison.Ordinal)
            || !string.Equals(ProjectDir, other.ProjectDir, StringComparison.Ordinal)
            || !string.Equals(IntermediateOutputPath, other.IntermediateOutputPath, StringComparison.Ordinal)
            || ProductionEmit != other.ProductionEmit
            || DefaultItems != other.DefaultItems
            || !string.Equals(ProjectReferences, other.ProjectReferences, StringComparison.Ordinal)
            || !string.Equals(NetCoreRoot, other.NetCoreRoot, StringComparison.Ordinal)
            || SdkFiles.Length != other.SdkFiles.Length
            || Analyzers.Length != other.Analyzers.Length
            || !Examples.Equals(other.Examples))
        {
            return false;
        }
        for (var i = 0; i < SdkFiles.Length; i++)
            if (!string.Equals(SdkFiles[i], other.SdkFiles[i], StringComparison.Ordinal))
                return false;
        for (var i = 0; i < Analyzers.Length; i++)
            if (!string.Equals(Analyzers[i], other.Analyzers[i], StringComparison.Ordinal))
                return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is ParsedBuildContext other && Equals(other);

    public override int GetHashCode() =>
        (FilePath is null ? 0 : StringComparer.Ordinal.GetHashCode(FilePath))
        ^ (ProjectDir is null ? 0 : StringComparer.Ordinal.GetHashCode(ProjectDir))
        ^ SdkFiles.Length
        ^ (Analyzers.Length << 8);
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
        var unparsedOwnSources = new List<(string Path, string? Content)>();
        foreach (var path in files)
        {
            var entry = byPath[path];
            if (ownFiles.Contains(path))
                foreach (var diag in entry.Diagnostics)
                    Report(diag, entry.Path, entry.Text);
            if (entry.Module is null)
            {
                if (ownFiles.Contains(path))
                    unparsedOwnSources.Add((entry.Path, entry.Text?.ToString()));
                continue;
            }
            parsed.Add(entry.Module);
            paths.Add(path);
            texts.Add(entry.Text);
        }

        var enforceLibrary = config.Layout == ProjectLayout.Library;
        var unparsedHeaderImpls = unparsedOwnSources.Count > 0
            ? ExternImplPaths.CollectRawHeaderImplPaths(unparsedOwnSources)
            : null;

        if (parsed.Count == 0)
        {
            if (enforceLibrary)
            {
                var emptyImpls = new Dictionary<string, IReadOnlyList<ExternImplTarget>>(ProjectFolders.Comparer);
                foreach (var boundaryDiag in LibraryBoundary.ValidateInputs(
                    csharpInputs,
                    enforceLibraryBoundary: true,
                    options.SdkFiles,
                    options.ResolvedIntermediateOutputDir(),
                    emptyImpls,
                    unparsedHeaderImpls,
                    options.Analyzers,
                    options.NetCoreRoot,
                    directory))
                {
                    Report(boundaryDiag, boundaryDiag.SourceFile, null);
                }
            }
            return;
        }

        var analysis = unparsedOwnSources.Count == 0
            ? SemanticAnalyzer.Analyze(parsed, config, paths, directory, projects)
            : SemanticAnalyzer.AnalyzeComponent(parsed, config, paths, directory, projects);
        var resolved = analysis.Modules;
        var ownership = projects is null ? null : ReferenceAnalysis.Own(projects, parsed, resolved, paths);

        var ownModules = new List<ParsedModule>();
        var ownModulePaths = new List<string>();
        for (var i = 0; i < parsed.Count; i++)
        {
            if (!ownFiles.Contains(paths[i]))
                continue;
            ownModules.Add(i < resolved.Count ? resolved[i] : parsed[i]);
            ownModulePaths.Add(paths[i]);
        }
        var declaredImpls = ExternImplPaths.CollectDeclaredTargets(ownModules, ownModulePaths);
        foreach (var implFailure in ExternImplPaths.ResolutionFailures(ownModules, ownModulePaths))
        {
            var index = paths.IndexOf(implFailure.SourceFile!);
            Report(implFailure, implFailure.SourceFile, index >= 0 ? texts[index] : null);
        }
        if (enforceLibrary || declaredImpls.Count > 0)
        {
            foreach (var boundaryDiag in LibraryBoundary.ValidateInputs(
                csharpInputs,
                enforceLibraryBoundary: enforceLibrary,
                options.SdkFiles,
                options.ResolvedIntermediateOutputDir(),
                declaredImpls,
                unparsedHeaderImpls,
                options.Analyzers,
                options.NetCoreRoot,
                directory))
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
            var index = md.Diagnostic.SourceFile is { } file ? paths.IndexOf(file) : -1;
            if (index >= 0)
                Report(md.Diagnostic, paths[index], texts[index]);
            else if (md.ModuleName is not null && moduleSources.TryGetValue(md.ModuleName, out var source))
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
        if (options.ProductionEmit)
            AddStamp(report.Context, resolved, paths, emitConfig, csharpInputs);
    }

    /// <summary>Writes the <see cref="BuildStamp"/> of a domain library. A host unit has none: its DLL also holds C# that
    /// <c>trulic compile</c> does not read.</summary>
    public static void AddStamp(
        SourceProductionContext context,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig config,
        CSharpInputSnapshot csharpInputs)
    {
        if (config.Layout != ProjectLayout.Library || modules.Count == 0)
            return;
        var implementations = ExternImplPaths.FilesOf(modules, modulePaths, (module, file, path) =>
            csharpInputs.TextDigestOf(path) ?? csharpInputs.ReferencedDigestOf(module, file));
        var stamp = new BuildStamp(
            DocSystemBuilder.SourceDigest(modules),
            EffectiveSetting.DigestOf(EffectiveSetting.Of(config)),
            ExternImplPaths.DigestOf(implementations),
            Toolchain)
        {
            Implementations = implementations,
        };
        context.AddSource(BuildStamp.HintName, stamp.ToCSharp());
    }

    private static readonly string Toolchain = ToolchainVersion.Of(typeof(ProjectBuild).Assembly);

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
