using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.SourceGenerator;

/// <summary>
/// Incremental source generator that compiles .trulic files into C# source and xUnit tests.
/// </summary>
[Generator]
public sealed class TrulicGenerator : IIncrementalGenerator
{
    // Each Trulic diagnostic is reported under its own TRULICxxxx code so the
    // generator and the `trulic compile` CLI surface the *same* code, severity,
    // and source position for a given input (#234). Descriptors are cached by
    // (code, severity); the id is the real Trulic code rather than a fixed
    // catch-all, so consumers can target a specific diagnostic in editorconfig.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Code, CompilerSeverity Severity), DiagnosticDescriptor> Descriptors = new();

    private static DiagnosticDescriptor DescriptorFor(CompilerDiagnostic diag) =>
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
            isEnabledByDefault: true));

    // Apply the project's trulic.json severity overrides to a diagnostic for
    // *reporting*, through the same dogfooded ConfigSeverityPolicy decision
    // the CLI applies (TrulicProjectConfigLoader.TryApplyOverride, #234).
    // Returns null when the code is overridden to "none" (suppressed).
    // Emission stays gated on the intrinsic (pre-override) severity, matching
    // the CLI, which still compiles a project whose only "errors" are
    // escalated suggestions.
    private static CompilerDiagnostic? ApplyOverride(
        CompilerDiagnostic diag, Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        if (config is null)
            return diag;
        return Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(diag, config, out var adjusted)
            ? adjusted
            : null;
    }

    // Trulic's SourceLocation carries a 1-based line/column but no character
    // offset, so we project it onto an external Location. When the file's text
    // is available (parse diagnostics) we compute the absolute character offset
    // for the TextSpan so IDE consumers that use it place the squiggle at the
    // right spot rather than at char 0; <paramref name="filePath"/> makes it
    // navigable. Semantic diagnostics span the whole module set, carry no file,
    // and pass null text (the CLI shows the same line/column either way, keeping
    // the two paths in parity on position). A diagnostic with no usable position
    // (line/column < 1) reports at Location.None.
    private static Location LocationFor(
        CompilerDiagnostic diag, string? filePath, Microsoft.CodeAnalysis.Text.SourceText? sourceText)
    {
        var line = diag.Location.Line;
        var column = diag.Location.Column;
        if (line < 1 || column < 1)
            return Location.None;

        var start = 0;
        if (sourceText != null && line - 1 < sourceText.Lines.Count)
        {
            var textLine = sourceText.Lines[line - 1];
            start = textLine.Start + System.Math.Min(column - 1, textLine.Span.Length);
        }

        var pos = new Microsoft.CodeAnalysis.Text.LinePosition(line - 1, column - 1);
        return Location.Create(
            filePath: filePath ?? string.Empty,
            textSpan: new Microsoft.CodeAnalysis.Text.TextSpan(start, 0),
            lineSpan: new Microsoft.CodeAnalysis.Text.LinePositionSpan(pos, pos));
    }

    // A host that does not name the project folder leaves every
    // trulic.json a candidate for the root.
    private static bool IsAtOrAboveProject(string configPath, string? projectDirectory)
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

    /// <summary>
    /// The C# that compiles this project (#1241, D7): a closed record for a
    /// union with inline cases where the compilation's language version is 15
    /// or later and the compiler reading it knows <c>closed</c>, with the
    /// emitted attribute where the runtime library does not declare one the
    /// project can reach; and a union declaration for a union with type cases
    /// where the compiler also knows <c>union</c>, with the emitted attribute
    /// and interface each where the project cannot reach one.
    /// </summary>
    internal static CSharpHost HostOf(ParseOptions parseOptions, Compilation compilation)
    {
        // Each feature is asked of the compiler that runs this generator, at
        // the project's effective language version: a declaration that uses
        // it compiles there with no error the same declaration does not have
        // at `preview` (review N1). A compiler that knows a keyword but keeps
        // its feature in preview at this version reads as not having it.
        if (parseOptions is not Microsoft.CodeAnalysis.CSharp.CSharpParseOptions csharp)
            return CSharpHost.CSharp14;
        var closedTypes = HasFeature(csharp.LanguageVersion, ClosedProbe);
        var unionTypes = HasFeature(csharp.LanguageVersion, UnionProbe);
        if (!closedTypes && !unionTypes)
            return CSharpHost.CSharp14;
        bool Declares(string metadataName) =>
            compilation.GetTypeByMetadataName(metadataName) is { } type
            && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);
        return new CSharpHost(
            ClosedTypes: closedTypes,
            HasClosedTypeAttribute: closedTypes && Declares("System.Runtime.CompilerServices.IsClosedTypeAttribute"),
            UnionTypes: unionTypes,
            // Each looked up on its own (review P2 on #1268): a project that
            // declares one of them itself gets only the other.
            HasUnionAttribute: unionTypes && Declares("System.Runtime.CompilerServices.UnionAttribute"),
            HasUnionInterface: unionTypes && Declares("System.Runtime.CompilerServices.IUnion"));
    }

    private const string ClosedProbe = "public closed record R;";
    private const string UnionProbe = "public union U(int, string);";

    /// <summary>The answers of <see cref="HasFeature"/>: they depend on the
    /// version and the compiler that runs this generator only, so each is
    /// asked once per process.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        (Microsoft.CodeAnalysis.CSharp.LanguageVersion, string), bool> Features = new();

    /// <summary>
    /// Whether <paramref name="probe"/>'s feature is available at
    /// <paramref name="version"/> in the compiler that runs this generator.
    /// The probe must parse clean at <c>preview</c>, where every feature the
    /// compiler knows is on, and compile at <paramref name="version"/> with
    /// the errors it has at <c>preview</c> and no other: a feature the
    /// version lacks is a parse error (a token the grammar does not have
    /// there) or a binding error (the feature's language-version error), and
    /// a check of the parse alone would miss the second (<c>closed</c> on
    /// Roslyn 5.9 at C# 14). The probe compiles with no references, so both
    /// sides share the errors of a missing core library.
    /// </summary>
    private static bool HasFeature(Microsoft.CodeAnalysis.CSharp.LanguageVersion version, string probe) =>
        Features.GetOrAdd((version, probe), static key =>
        {
            var (atVersion, source) = key;
            var preview = Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview;
            if (Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
                    source, new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(preview))
                .GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                return false;
            }
            return ErrorsAt(atVersion, source) == ErrorsAt(preview, source);
        });

    private static string ErrorsAt(Microsoft.CodeAnalysis.CSharp.LanguageVersion version, string probe) =>
        string.Join(",", Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "TrulicFeatureProbe",
                [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
                    probe, new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(version))],
                options: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, System.StringComparer.Ordinal));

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
                return (Module: (ModuleDecl?)null, Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)System.Array.Empty<CompilerDiagnostic>(), Path: file.Path, Text: (Microsoft.CodeAnalysis.Text.SourceText?)null);

            var (module, diagnostics) = TrulicParser.TryParse(file.Content!);
            return (Module: module, Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)diagnostics, Path: file.Path, Text: (Microsoft.CodeAnalysis.Text.SourceText?)sourceText);
        });

        parsed = parsed.WithTrackingName("TrulicParse");

        var collected = parsed.Collect();

        // trulic.json rides along as an AdditionalFile (the generator cannot
        // touch the filesystem). It supplies project-wide settings — today the
        // namespace_prefix (#306) that codegen folds into emit namespaces.
        var configs = context.AdditionalTextsProvider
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
            .WithTrackingName("TrulicConfigParse")
            .Collect();

        // The .NET SDK makes ProjectDir visible to every C# compilation.
        var projectDirectory = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                options.GlobalOptions.TryGetValue("build_property.ProjectDir", out var directory)
                && !string.IsNullOrWhiteSpace(directory)
                    ? directory
                    : null);

        // The project's LangVersion comes with its parse options, which hold
        // even for a project with no C# file of its own.
        var host = context.ParseOptionsProvider.Combine(context.CompilationProvider)
            .Select(static (input, _) => HostOf(input.Left, input.Right));

        context.RegisterSourceOutput(collected.Combine(configs).Combine(projectDirectory).Combine(host).WithTrackingName("TrulicProject"), static (spc, input) =>
        {
            var (((modules, configEntries), projectDir), host) = input;

            // Each diagnostic is paired with the file it came from (null when it
            // spans the whole module set) so it can be reported against the right
            // source — parse diagnostics carry their originating .trulic path and
            // text (for an accurate location), semantic ones carry neither.
            var allDiagnostics = new System.Collections.Generic.List<(CompilerDiagnostic Diag, string? Path, Microsoft.CodeAnalysis.Text.SourceText? Text)>();
            var parsedModules = new System.Collections.Generic.List<ModuleDecl>();
            // Parallel list of source-file paths so ManifestEmitter can
            // stamp every VerifyEntry with the originating .trulic path.
            var modulePaths = new System.Collections.Generic.List<string>();

            // The props add the root trulic.json from the walk up, and each
            // trulic.json below the project folder so a nested root can claim
            // its directory. Only a file at or above the project folder can be
            // the root; with none, the project has no root. Only the root's
            // settings apply, and only its diagnostics are reported.
            Trulic.Compiler.Config.TrulicProjectConfig? config = null;
            string? configDirectory = null;
            string? sourceRoot = null;
            var rootEntry = configEntries
                .Where(entry => IsAtOrAboveProject(entry.Path, projectDir))
                .OrderBy(static entry => System.IO.Path.GetDirectoryName(entry.Path)?.Length ?? 0)
                .ThenBy(static entry => entry.Path, System.StringComparer.Ordinal)
                .FirstOrDefault();
            var nestedConfigs = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
            if (rootEntry.Path is not null)
            {
                foreach (var diag in rootEntry.Diagnostics)
                    allDiagnostics.Add((diag, rootEntry.Path, rootEntry.Text));
                config = rootEntry.Config;
                // The directory holding trulic.json anchors a relative
                // module_names root (ADR-0014).
                configDirectory = System.IO.Path.GetDirectoryName(rootEntry.Path);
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

            foreach (var entry in modules)
            {
                // Every .trulic file passes the CLI's own source rule (#922),
                // whether the props' glob added it or the project listed it.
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
                }
            }

            // Run semantic analysis. These diagnostics span the analysed module
            // set rather than one file, so they carry no path/text. Analysis
            // resolves module identities (ADR-0014); emit consumes the resolved
            // modules so the source generator and CLI agree byte-for-byte.
            var modulesToEmit = (System.Collections.Generic.IReadOnlyList<ModuleDecl>)parsedModules;
            if (parsedModules.Count > 0)
            {
                var result = SemanticAnalyzer.Analyze(parsedModules, config, modulePaths, configDirectory);
                modulesToEmit = result.Modules;
                foreach (var diag in result.Diagnostics)
                    allDiagnostics.Add((diag, null, null));
            }

            // Report diagnostics under their real Trulic codes + positions, with
            // trulic.json severity overrides applied so the generator surfaces
            // the same severities the CLI renders (#234). Emission is gated on
            // the *intrinsic* error severity (a suppressed/escalated suggestion
            // doesn't change whether the program is well-formed), matching the
            // CLI, which compiles regardless of overrides.
            var hasErrors = false;
            foreach (var (diag, path, text) in allDiagnostics)
            {
                if (diag.Severity == CompilerSeverity.Error)
                    hasErrors = true;

                var reported = ApplyOverride(diag, config);
                if (reported is null)
                    continue; // overridden to "none" — suppressed

                spc.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
                    DescriptorFor(reported), LocationFor(reported, path, text), reported.Message));
            }

            if (hasErrors)
                return;

            // Emit domain C# + verification manifests through the shared
            // orchestration (#234) so this generator and the `trulic compile`
            // CLI path produce byte-identical output for the same input. The
            // originating .trulic paths (for #344/#345 source mapping) flow in
            // via modulePaths.
            foreach (var (hintName, sourceText) in
                CodeGenPipeline.EmitProject(modulesToEmit, modulePaths, config, host))
            {
                spc.AddSource(hintName, sourceText);
            }
        });
    }
}
