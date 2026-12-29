using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Trulic.Boundary;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.SourceGenerator;

[Generator]
public sealed class TrulicGenerator : IIncrementalGenerator
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Code, CompilerSeverity Severity), DiagnosticDescriptor> Descriptors = new();

    internal static DiagnosticDescriptor DescriptorFor(CompilerDiagnostic diag) =>
        Descriptors.GetOrAdd((diag.Code, diag.Severity), static key => new DiagnosticDescriptor(
            id: key.Code,
            title: "Trulic diagnostic",
            messageFormat: "{0}",
            category: "Trulic",
            defaultSeverity: key.Severity switch
            {
                CompilerSeverity.Error => Microsoft.CodeAnalysis.DiagnosticSeverity.Error,
                CompilerSeverity.Warning => Microsoft.CodeAnalysis.DiagnosticSeverity.Warning,
                _ => Microsoft.CodeAnalysis.DiagnosticSeverity.Info,
            },
            isEnabledByDefault: true,
            // A code trulic.json cannot lower, NoWarn and .editorconfig cannot lower either.
            customTags: Trulic.Compiler.Config.TrulicProjectConfigLoader.IsOverridable(key.Code)
                ? System.Array.Empty<string>()
                : [WellKnownDiagnosticTags.NotConfigurable]));

    internal static CompilerDiagnostic? ApplyOverride(
        CompilerDiagnostic diag, Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        if (config is null)
            return diag;
        return Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(diag, config, out var adjusted)
            ? adjusted
            : null;
    }

    internal static Location LocationFor(
        CompilerDiagnostic diag, string? filePath, Microsoft.CodeAnalysis.Text.SourceText? sourceText)
    {
        var line = diag.Location.Line;
        var column = diag.Location.Column;
        if (line < 1 || column < 1)
            return Location.None;

        var start = 0;
        var length = 0;
        if (sourceText != null && line - 1 < sourceText.Lines.Count)
        {
            var textLine = sourceText.Lines[line - 1];
            var colOffset = System.Math.Min(column - 1, textLine.Span.Length);
            start = textLine.Start + colOffset;
            if (diag.Length > 0)
                length = System.Math.Min(diag.Length, textLine.Span.Length - colOffset);
        }

        var startPos = new Microsoft.CodeAnalysis.Text.LinePosition(line - 1, column - 1);
        var endPos = new Microsoft.CodeAnalysis.Text.LinePosition(line - 1, column - 1 + length);
        return Location.Create(
            filePath: filePath ?? string.Empty,
            textSpan: new Microsoft.CodeAnalysis.Text.TextSpan(start, length),
            lineSpan: new Microsoft.CodeAnalysis.Text.LinePositionSpan(startPos, endPos));
    }

    internal static bool IsAtOrAboveProject(string configPath, string? projectDirectory)
    {
        if (projectDirectory is null)
            return true;
        var configDirectory = System.IO.Path.GetDirectoryName(configPath);
        if (string.IsNullOrEmpty(configDirectory))
            return true;
        var project = projectDirectory.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            + System.IO.Path.DirectorySeparatorChar;
        return Trulic.Compiler.Config.TrulicSources.RelativeToRoot(configDirectory!, project) is not null;
    }

    // Raised through DescriptorFor like every other Trulic diagnostic.
    private static readonly CompilerDiagnostic NoProjectConfig =
        Trulic.Compiler.Config.TrulicProjectConfigLoader.NoProjectConfigForGenerator();

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var trulicFiles = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".trulic", System.StringComparison.OrdinalIgnoreCase))
            .Select(static (file, ct) => AdditionalFileSnapshot.Read(file, ct))
            .WithComparer(AdditionalFileSnapshotComparer.Instance);

        var parsed = trulicFiles.Select(static (file, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var sourceText = file.Text;
            if (sourceText == null)
                return (Module: (ParsedModule?)null, Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)System.Array.Empty<CompilerDiagnostic>(), Path: file.Path, Text: (Microsoft.CodeAnalysis.Text.SourceText?)null);

            var (module, diagnostics) = TrulicParser.TryParse(file.Content!);
            return (Module: module, Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)diagnostics, Path: file.Path, Text: (Microsoft.CodeAnalysis.Text.SourceText?)sourceText);
        });

        parsed = parsed.WithTrackingName("TrulicParse");

        var parsedConfigs = context.AdditionalTextsProvider
            .Where(static file => System.IO.Path.GetFileName(file.Path)
                .Equals(Trulic.Compiler.Config.TrulicProjectConfigLoader.FileName, System.StringComparison.OrdinalIgnoreCase))
            .Select(static (file, ct) => AdditionalFileSnapshot.Read(file, ct))
            .WithComparer(AdditionalFileSnapshotComparer.Instance)
            .Select(static (file, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var text = file.Text;
                if (text == null)
                    return (Config: (Trulic.Compiler.Config.TrulicProjectConfig?)null,
                            Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)System.Array.Empty<CompilerDiagnostic>(),
                            Path: file.Path,
                            Text: (Microsoft.CodeAnalysis.Text.SourceText?)null);

                var (config, diagnostics) = Trulic.Compiler.Config.TrulicProjectConfigLoader.Parse(file.Content!, file.Path);
                return (Config: (Trulic.Compiler.Config.TrulicProjectConfig?)config,
                        Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)diagnostics,
                        Path: file.Path,
                        Text: (Microsoft.CodeAnalysis.Text.SourceText?)text);
            })
            .WithTrackingName("TrulicConfigParse");

        var sentinelPaths = context.AdditionalTextsProvider
            .Where(static file => System.IO.Path.GetFileName(file.Path)
                .Equals(LibraryBoundary.SentinelFileName, System.StringComparison.OrdinalIgnoreCase))
            .Select(static (file, _) => file.Path)
            .Collect();

        var buildContexts = context.AdditionalTextsProvider
            .Where(static file => System.IO.Path.GetFileName(file.Path)
                .Equals(LibraryBoundary.BuildContextFileName, System.StringComparison.OrdinalIgnoreCase))
            .Select(static (file, ct) => AdditionalFileSnapshot.Read(file, ct))
            .WithComparer(AdditionalFileSnapshotComparer.Instance)
            .Select(static (file, _) => ParsedBuildContext.Parse(file.Path, file.Content))
            .Collect();

        var buildOptions = context.AnalyzerConfigOptionsProvider
            .Combine(sentinelPaths.Combine(buildContexts))
            .Select(static (pair, _) =>
            {
                var (options, (sentinels, ctxList)) = pair;
                var editorProjectDir = options.GlobalOptions.TryGetValue("build_property.ProjectDir", out var directory)
                    && !string.IsNullOrWhiteSpace(directory)
                    ? directory
                    : null;
                var editorIntermediate = options.GlobalOptions.TryGetValue("build_property.IntermediateOutputPath", out var intermediate)
                    && !string.IsNullOrWhiteSpace(intermediate)
                    ? intermediate
                    : null;

                var ctx = SelectBuildContext(ctxList, editorProjectDir, editorIntermediate);
                var projectDir = editorProjectDir ?? ctx.ProjectDir;
                var intermediatePath = editorIntermediate ?? ctx.IntermediateOutputPath;
                var sentinel = SelectSentinelPath(sentinels, projectDir, intermediatePath, ctx);

                var productionEmit = options.GlobalOptions.TryGetValue("build_property.TrulicProductionEmit", out var prod)
                    && !string.IsNullOrWhiteSpace(prod)
                    ? string.Equals(prod, "true", System.StringComparison.OrdinalIgnoreCase)
                    : ctx.ProductionEmit ?? false;

                var projectReferences = options.GlobalOptions.TryGetValue("build_property.TrulicProjectReferences", out var references)
                    ? references
                    : ctx.ProjectReferences;

                var defaultItems = options.GlobalOptions.TryGetValue("build_property.EnableDefaultTrulicItems", out var defaults)
                    && !string.IsNullOrWhiteSpace(defaults)
                    ? !string.Equals(defaults.Trim(), "false", System.StringComparison.OrdinalIgnoreCase)
                    : ctx.DefaultItems ?? true;

                return new BuildOptions(
                    projectDir,
                    productionEmit,
                    projectReferences,
                    defaultItems,
                    sentinel,
                    intermediatePath,
                    ctx.NetCoreRoot,
                    ctx.SdkFiles,
                    ctx.Analyzers,
                    ctx.Examples);
            });

        var projectDirectory = buildOptions.Select(static (options, _) => options.ProjectDir);
        var collected = parsed.Collect().Combine(projectDirectory).Select(static (pair, _) =>
        {
            var spelling = new FolderSpelling(pair.Right);
            if (spelling.IsIdentity || pair.Left.IsDefaultOrEmpty)
                return pair.Left;
            return pair.Left.Select(entry => entry with { Path = spelling.Of(entry.Path) }).ToImmutableArray();
        });
        var configs = parsedConfigs.Collect().Combine(projectDirectory).Select(static (pair, _) =>
        {
            var spelling = new FolderSpelling(pair.Right);
            if (spelling.IsIdentity || pair.Left.IsDefaultOrEmpty)
                return pair.Left;
            return pair.Left.Select(entry => entry with { Path = spelling.Of(entry.Path) }).ToImmutableArray();
        });

        var needsCSharpInspection = collected.Combine(configs).Combine(buildOptions).Select(static (triple, _) =>
        {
            var ((moduleEntries, configEntries), options) = triple;
            var declaresImpls = moduleEntries.Any(static m => m.Module is { IsExtern: true, ImplPaths.Count: > 0 });
            var (config, diagnostics) = ProjectBuild.OwnConfig(configEntries, options.ProjectDir) is { } ownEntry
                ? (ownEntry.Config, ownEntry.Diagnostics)
                : SelectFallbackRootConfig(configEntries, options.ProjectDir) is { Path: not null } rootEntry
                    ? (rootEntry.Config, rootEntry.Diagnostics)
                    : (null, []);
            var library = config is { IsWorkspace: false, Layout: ProjectLayout.Library }
                && !diagnostics.Any(static d => d.Severity == CompilerSeverity.Error);
            return (Inspect: declaresImpls || library, Digests: declaresImpls && library && options.ProductionEmit);
        });

        var csharpInputs = context.CompilationProvider
            .Combine(needsCSharpInspection)
            .Select(static (pair, ct) => pair.Right.Inspect
                ? LibraryBoundary.Capture(pair.Left, pair.Right.Digests, ct)
                : CSharpInputSnapshot.Empty);

        context.RegisterSourceOutput(
            collected.Combine(configs).Combine(buildOptions.Combine(csharpInputs)).WithTrackingName("TrulicProject"),
            static (spc, input) =>
        {
            var ((modules, configEntries), (options, hostCSharp)) = input;
            if (options.RequireSentinel)
            {
                spc.AddSource(
                    "__TrulicGeneratorMarker.g.cs",
                    "// <auto-generated/>\nnamespace Trulic.Generated { internal static partial class __TrulicGeneratorSentinel { internal static partial int __RequireGenerator() => 0; } }\n");
            }
            var (projectDir, productionEmit) = (options.ProjectDir, options.ProductionEmit);
            var report = new Reporter(spc);
            if (ProjectBuild.OwnConfig(configEntries, projectDir) is { } ownConfig)
            {
                ProjectBuild.Run(report, ownConfig, modules, configEntries, options, hostCSharp, spc.CancellationToken);
                return;
            }

            var allDiagnostics = new System.Collections.Generic.List<(CompilerDiagnostic Diag, string? Path, Microsoft.CodeAnalysis.Text.SourceText? Text)>();
            var parsedModules = new System.Collections.Generic.List<ParsedModule>();
            var modulePaths = new System.Collections.Generic.List<string>();
            var moduleTexts = new System.Collections.Generic.List<Microsoft.CodeAnalysis.Text.SourceText?>();

            TrulicProjectConfig? config = null;
            string? configDirectory = null;
            string? sourceRoot = null;
            modules = options.Examples.Without(modules, projectDir);
            var rootEntry = SelectFallbackRootConfig(configEntries, projectDir);
            var nestedConfigs = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            if (rootEntry.Path is not null)
            {
                foreach (var diag in rootEntry.Diagnostics)
                {
                    spc.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
                        DescriptorFor(diag), LocationFor(diag, rootEntry.Path, rootEntry.Text), diag.Message));
                }
                config = rootEntry.Config;
                configDirectory = System.IO.Path.GetDirectoryName(rootEntry.Path);
                // A member's settings over its workspace's (ADR-0050), as the CLI reads them.
                if (config is not null && !string.IsNullOrEmpty(configDirectory) && System.IO.Path.IsPathRooted(rootEntry.Path)
                    && !rootEntry.Diagnostics.Any(static d => d.Severity == CompilerSeverity.Error))
                {
                    var opened = Trulic.Compiler.Config.TrulicRoot.Open(rootEntry.Path, ProjectBuild.FilesOf(modules, configEntries));
                    config = opened.Config;
                    if (config.IsWorkspace)
                    {
                        ProjectBuild.ReportStrays(report, rootEntry.Path, opened);
                        return;
                    }
                }
                // A bare file name has no folder to read the files against.
                if (!string.IsNullOrEmpty(configDirectory))
                    sourceRoot = configDirectory;
                foreach (var entry in configEntries)
                {
                    if (sourceRoot is not null
                        && entry.Path != rootEntry.Path
                        && Trulic.Compiler.Config.TrulicSources.RelativeToRoot(sourceRoot, entry.Path) is { } nested)
                    {
                        nestedConfigs.Add(nested);
                    }
                }
            }

            if (rootEntry.Path is null && !modules.IsEmpty)
            {
                spc.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
                    DescriptorFor(NoProjectConfig), Location.None, NoProjectConfig.Message));
            }

            var unparsedSources = new System.Collections.Generic.List<(string Path, string? Content)>();
            foreach (var entry in modules)
            {
                if (sourceRoot is not null
                    && config is not null
                    && Trulic.Compiler.Config.TrulicSources.RelativeToRoot(sourceRoot, entry.Path) is { } relative
                    && !Trulic.Compiler.Config.TrulicSources.IsSource(relative, config.Exclude, nestedConfigs.Contains))
                {
                    continue;
                }

                foreach (var diag in entry.Diagnostics)
                    allDiagnostics.Add((diag, entry.Path, entry.Text));
                if (entry.Module != null)
                {
                    parsedModules.Add(entry.Module);
                    modulePaths.Add(entry.Path);
                    moduleTexts.Add(entry.Text);
                }
                else
                {
                    unparsedSources.Add((entry.Path, entry.Text?.ToString()));
                }
            }

            var modulesToEmit = (System.Collections.Generic.IReadOnlyList<ParsedModule>)parsedModules;
            IncrementalProjectPipeline.Plan? emitPlan = null;
            var emitMode = productionEmit ? EmitMode.Production : EmitMode.Verification;
            if (parsedModules.Count > 0)
            {
                emitPlan = IncrementalProjectPipeline.Analyze(parsedModules, modulePaths, config, configDirectory, emitMode);
                modulesToEmit = emitPlan.ModulesToEmit;
                var moduleSources = new System.Collections.Generic.Dictionary<string, (string Path, Microsoft.CodeAnalysis.Text.SourceText? Text)>(
                    System.StringComparer.Ordinal);
                for (var i = 0; i < parsedModules.Count; i++)
                {
                    var source = (modulePaths[i], moduleTexts[i]);
                    if (i < modulesToEmit.Count && !moduleSources.ContainsKey(modulesToEmit[i].Name))
                        moduleSources[modulesToEmit[i].Name] = source;
                    if (!moduleSources.ContainsKey(parsedModules[i].Name))
                        moduleSources[parsedModules[i].Name] = source;
                }
                foreach (var modDiag in emitPlan.ModuleDiagnostics)
                {
                    var index = modDiag.Diagnostic.SourceFile is { } file ? modulePaths.IndexOf(file) : -1;
                    if (index >= 0)
                        allDiagnostics.Add((modDiag.Diagnostic, modulePaths[index], moduleTexts[index]));
                    else if (modDiag.ModuleName is not null && moduleSources.TryGetValue(modDiag.ModuleName, out var source))
                        allDiagnostics.Add((modDiag.Diagnostic, source.Path, source.Text));
                    else
                        allDiagnostics.Add((modDiag.Diagnostic, null, null));
                }
            }

            var hasErrors = rootEntry.Diagnostics?.Any(static d => d.Severity == CompilerSeverity.Error) == true;
            var enforceLibrary = !hasErrors && config is { Layout: ProjectLayout.Library };
            var declaredImpls = ExternImplPaths.CollectDeclaredTargets(modulesToEmit, modulePaths);
            foreach (var implFailure in ExternImplPaths.ResolutionFailures(modulesToEmit, modulePaths))
            {
                var index = modulePaths.IndexOf(implFailure.SourceFile!);
                allDiagnostics.Add((implFailure, implFailure.SourceFile, index >= 0 ? moduleTexts[index] : null));
            }
            if (enforceLibrary || declaredImpls.Count > 0)
            {
                var unparsedHeaderImpls = unparsedSources.Count > 0
                    ? ExternImplPaths.CollectRawHeaderImplPaths(unparsedSources)
                    : null;
                foreach (var boundaryDiag in LibraryBoundary.ValidateInputs(
                    hostCSharp,
                    enforceLibraryBoundary: enforceLibrary,
                    options.SdkFiles,
                    options.ResolvedIntermediateOutputDir(),
                    declaredImpls,
                    unparsedHeaderImpls,
                    options.Analyzers,
                    options.NetCoreRoot,
                    projectDir ?? configDirectory))
                {
                    allDiagnostics.Add((boundaryDiag, boundaryDiag.SourceFile, null));
                }
            }
            foreach (var (diag, path, text) in allDiagnostics)
            {
                var reported = ApplyOverride(diag, config);
                if (diag.Severity == CompilerSeverity.Error
                    && reported is { Severity: CompilerSeverity.Error })
                    hasErrors = true;

                if (reported is null)
                    continue; // overridden to "none" — suppressed

                spc.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
                    DescriptorFor(reported), LocationFor(reported, path, text), reported.Message));
            }

            if (hasErrors)
                return;

            var generated = emitPlan is not null
                ? IncrementalProjectPipeline.Emit(emitPlan)
                : CodeGenPipeline.EmitProject(modulesToEmit, modulePaths, config, emitMode);
            foreach (var (hintName, sourceText) in generated)
            {
                spc.AddSource(hintName, sourceText);
            }
            if (productionEmit && config is not null)
                ProjectBuild.AddStamp(spc, modulesToEmit, modulePaths, config, hostCSharp);
        });

        context.RegisterSourceOutput(
            collected.Combine(configs).Combine(buildOptions.Select(static (options, _) => options.Examples)).WithTrackingName("TrulicExamples"),
            static (spc, input) =>
        {
            var ((modules, configEntries), examples) = input;
            examples.Emit(new Reporter(spc), modules, configEntries, spc.CancellationToken);
        });
    }

    private static ParsedBuildContext SelectBuildContext(
        System.Collections.Immutable.ImmutableArray<ParsedBuildContext> contexts,
        string? editorProjectDir,
        string? editorIntermediate)
    {
        if (contexts.IsDefaultOrEmpty)
            return ParsedBuildContext.Empty;
        if (contexts.Length == 1)
            return contexts[0];

        var expectedDir = ResolveIntermediateDir(editorProjectDir, editorIntermediate);
        if (expectedDir is not null)
        {
            foreach (var c in contexts)
            {
                if (c.FilePath is not null
                    && System.IO.Path.GetDirectoryName(c.FilePath) is { Length: > 0 } dir
                    && ProjectFolders.SamePath(dir, expectedDir))
                {
                    return c;
                }
            }
        }
        return contexts[0];
    }

    private static string? SelectSentinelPath(
        System.Collections.Immutable.ImmutableArray<string> sentinels,
        string? projectDir,
        string? intermediatePath,
        ParsedBuildContext ctx)
    {
        if (sentinels.IsDefaultOrEmpty)
            return null;
        if (sentinels.Length == 1)
            return sentinels[0];

        var expectedDir = ResolveIntermediateDir(projectDir, intermediatePath);
        if (expectedDir is not null)
        {
            foreach (var s in sentinels)
            {
                if (System.IO.Path.GetDirectoryName(s) is { Length: > 0 } dir
                    && ProjectFolders.SamePath(dir, expectedDir))
                {
                    return s;
                }
            }
        }
        foreach (var s in sentinels)
        {
            if (ctx.SdkFiles.Any(sdk => ProjectFolders.SamePath(sdk, s)))
                return s;
        }
        return sentinels[0];
    }

    private static string? ResolveIntermediateDir(string? projectDir, string? intermediatePath)
    {
        if (string.IsNullOrWhiteSpace(intermediatePath))
            return null;
        if (System.IO.Path.IsPathRooted(intermediatePath))
            return System.IO.Path.GetFullPath(intermediatePath);
        return string.IsNullOrWhiteSpace(projectDir)
            ? null
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(projectDir!, intermediatePath!));
    }

    private static (TrulicProjectConfig? Config, System.Collections.Generic.IReadOnlyList<CompilerDiagnostic> Diagnostics, string Path, Microsoft.CodeAnalysis.Text.SourceText? Text)
        SelectFallbackRootConfig(
            System.Collections.Immutable.ImmutableArray<(TrulicProjectConfig? Config, System.Collections.Generic.IReadOnlyList<CompilerDiagnostic> Diagnostics, string Path, Microsoft.CodeAnalysis.Text.SourceText? Text)> configEntries,
            string? projectDir)
    {
        var eligibleConfigs = configEntries.Where(entry => IsAtOrAboveProject(entry.Path, projectDir));
        return (projectDir is not null
                ? eligibleConfigs.OrderByDescending(static entry => System.IO.Path.GetDirectoryName(entry.Path)?.Length ?? 0)
                : eligibleConfigs.OrderBy(static entry => System.IO.Path.GetDirectoryName(entry.Path)?.Length ?? 0))
            .ThenBy(static entry => entry.Path, System.StringComparer.Ordinal)
            .FirstOrDefault();
    }
}
