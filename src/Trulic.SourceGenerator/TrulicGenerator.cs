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
    private static readonly DiagnosticDescriptor SemanticError = new(
        id: "TRULIC0002",
        title: "Trulic semantic error",
        messageFormat: "{0}",
        category: "Trulic",
        defaultSeverity: Microsoft.CodeAnalysis.DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SemanticWarning = new(
        id: "TRULIC0003",
        title: "Trulic semantic warning",
        messageFormat: "{0}",
        category: "Trulic",
        defaultSeverity: Microsoft.CodeAnalysis.DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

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
                            Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)System.Array.Empty<CompilerDiagnostic>());

                var (config, diagnostics) = Trulic.Compiler.Config.TrulicProjectConfigLoader.Parse(text.ToString(), file.Path);
                return (Config: (Trulic.Compiler.Config.TrulicProjectConfig?)config,
                        Diagnostics: (System.Collections.Generic.IReadOnlyList<CompilerDiagnostic>)diagnostics);
            })
            .Collect();

        context.RegisterSourceOutput(collected.Combine(configs), static (spc, pair) =>
        {
            var modules = pair.Left;
            var configEntries = pair.Right;

            var allDiagnostics = new System.Collections.Generic.List<CompilerDiagnostic>();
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
                allDiagnostics.AddRange(entry.Diagnostics);
                if (config == null && entry.Config != null)
                    config = entry.Config;
            }

            foreach (var entry in modules)
            {
                allDiagnostics.AddRange(entry.Diagnostics);
                if (entry.Module != null)
                {
                    parsedModules.Add(entry.Module);
                    modulePaths.Add(entry.Path);
                }
            }

            // Run semantic analysis
            if (parsedModules.Count > 0)
            {
                var result = SemanticAnalyzer.Analyze(parsedModules, config);
                allDiagnostics.AddRange(result.Diagnostics);
            }

            // Report diagnostics
            var hasErrors = false;
            foreach (var diag in allDiagnostics)
            {
                var descriptor = diag.Severity == CompilerSeverity.Error
                    ? SemanticError
                    : SemanticWarning;

                spc.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
                    descriptor, Location.None, diag.Message));

                if (diag.Severity == CompilerSeverity.Error)
                    hasErrors = true;
            }

            if (hasErrors)
                return;

            // Emit domain C# code. Precompute the module lookup and the
            // event-union name set once so the per-module Emit calls don't
            // rebuild them (avoids O(N²) cost).
            var moduleLookup = CSharpEmitter.BuildModuleLookup(parsedModules);
            var eventUnionNames = CSharpEmitter.BuildEventUnionNames(parsedModules);
            for (int i = 0; i < parsedModules.Count; i++)
            {
                // modulePaths[i] stamps the originating .trulic path so emitted
                // function bodies carry #line directives back to source (#344).
                foreach (var (hintName, sourceText) in CSharpEmitter.Emit(
                    parsedModules[i], parsedModules, moduleLookup, eventUnionNames, config, modulePaths[i]))
                {
                    spc.AddSource(hintName, sourceText);
                }
            }

            // Emit verification manifest (unified runtime, ADR-0002 #264).
            // Each module emits one __TrulicVerificationManifest.g.cs the
            // runtime walks. parsedModules is passed so projection-event
            // resolution can walk imported event unions; modulePaths[i]
            // stamps the originating .trulic path onto every VerifyEntry.
            for (int i = 0; i < parsedModules.Count; i++)
            {
                foreach (var (hintName, sourceText) in
                    ManifestEmitter.Emit(parsedModules[i], parsedModules, modulePaths[i], config))
                {
                    spc.AddSource(hintName, sourceText);
                }
            }
        });
    }
}
