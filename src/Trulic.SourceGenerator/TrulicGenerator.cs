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
    // generator and the `compile verify` CLI surface the *same* code, severity,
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

    // Trulic's SourceLocation carries a 1-based line/column but no character
    // offset, so we project it onto an external Location with a zero-width span.
    // <paramref name="filePath"/> is the originating .trulic file when known
    // (parse diagnostics), so MSBuild/IDE consumers can navigate to the right
    // file; semantic diagnostics span the whole module set and pass null. The
    // CLI renders the same line/column, keeping the two paths in parity on
    // position (the file is extra navigation the CLI's text output doesn't show).
    // A diagnostic with no usable position (line/column < 1) reports at
    // Location.None.
    private static Location LocationFor(CompilerDiagnostic diag, string? filePath)
    {
        var line = diag.Location.Line;
        var column = diag.Location.Column;
        if (line < 1 || column < 1)
            return Location.None;

        var pos = new Microsoft.CodeAnalysis.Text.LinePosition(line - 1, column - 1);
        return Location.Create(
            filePath: filePath ?? string.Empty,
            textSpan: new Microsoft.CodeAnalysis.Text.TextSpan(0, 0),
            lineSpan: new Microsoft.CodeAnalysis.Text.LinePositionSpan(pos, pos));
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var trulicFiles = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".trulic", System.StringComparison.OrdinalIgnoreCase));

        var parsed = trulicFiles.Select(static (file, ct) =>
        {
            var sourceText = file.GetText(ct);
            if (sourceText == null)
                return (Module: (ModuleDecl?)null, Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)System.Array.Empty<CompilerDiagnostic>(), Path: file.Path);

            var source = sourceText.ToString();
            var (module, diagnostics) = TrulicParser.TryParse(source);
            return (Module: module, Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)diagnostics, Path: file.Path);
        });

        var collected = parsed.Collect();

        // trulic.json rides along as an AdditionalFile (the generator cannot
        // touch the filesystem). It supplies project-wide settings — today the
        // namespace_prefix (#306) that codegen folds into emit namespaces.
        var configs = context.AdditionalTextsProvider
            .Where(static file => System.IO.Path.GetFileName(file.Path)
                .Equals(Trulic.Compiler.Config.TrulicProjectConfigLoader.FileName, System.StringComparison.OrdinalIgnoreCase))
            .Select(static (file, ct) =>
            {
                var text = file.GetText(ct);
                if (text == null)
                    return (Config: (Trulic.Compiler.Config.TrulicProjectConfig?)null,
                            Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)System.Array.Empty<CompilerDiagnostic>(),
                            Path: file.Path);

                var (config, diagnostics) = Trulic.Compiler.Config.TrulicProjectConfigLoader.Parse(text.ToString(), file.Path);
                return (Config: (Trulic.Compiler.Config.TrulicProjectConfig?)config,
                        Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)diagnostics,
                        Path: file.Path);
            })
            .Collect();

        context.RegisterSourceOutput(collected.Combine(configs), static (spc, pair) =>
        {
            var modules = pair.Left;
            var configEntries = pair.Right;

            // Each diagnostic is paired with the file it came from (null when it
            // spans the whole module set) so it can be reported against the right
            // source — parse diagnostics carry their originating .trulic path.
            var allDiagnostics = new System.Collections.Generic.List<(CompilerDiagnostic Diag, string? Path)>();
            var parsedModules = new System.Collections.Generic.List<ModuleDecl>();
            // Parallel list of source-file paths so ManifestEmitter can
            // stamp every VerifyEntry with the originating .trulic path.
            var modulePaths = new System.Collections.Generic.List<string>();

            // A project has at most one trulic.json; if several are passed as
            // AdditionalFiles the first wins (matching the loader's
            // walk-up-and-stop-at-the-first discovery semantics).
            Trulic.Compiler.Config.TrulicProjectConfig? config = null;
            foreach (var entry in configEntries)
            {
                foreach (var diag in entry.Diagnostics)
                    allDiagnostics.Add((diag, entry.Path));
                if (config == null && entry.Config != null)
                    config = entry.Config;
            }

            foreach (var entry in modules)
            {
                foreach (var diag in entry.Diagnostics)
                    allDiagnostics.Add((diag, entry.Path));
                if (entry.Module != null)
                {
                    parsedModules.Add(entry.Module);
                    modulePaths.Add(entry.Path);
                }
            }

            // Run semantic analysis. These diagnostics span the analysed module
            // set rather than one file, so they carry no path.
            if (parsedModules.Count > 0)
            {
                var result = SemanticAnalyzer.Analyze(parsedModules, config);
                foreach (var diag in result.Diagnostics)
                    allDiagnostics.Add((diag, null));
            }

            // Report diagnostics under their real Trulic codes + positions.
            var hasErrors = false;
            foreach (var (diag, path) in allDiagnostics)
            {
                spc.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
                    DescriptorFor(diag), LocationFor(diag, path), diag.Message));

                if (diag.Severity == CompilerSeverity.Error)
                    hasErrors = true;
            }

            if (hasErrors)
                return;

            // Emit domain C# + verification manifests through the shared
            // orchestration (#234) so this generator and the `compile verify`
            // CLI path produce byte-identical output for the same input.
            foreach (var (hintName, sourceText) in
                CodeGenPipeline.EmitProject(parsedModules, modulePaths, config))
            {
                spc.AddSource(hintName, sourceText);
            }
        });
    }
}
