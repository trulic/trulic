using System.ComponentModel;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Cli.Commands;

/// <summary>
/// Machine-friendly emit command for MSBuild integration.
/// Parses, analyzes, and emits C# source and test files without interactive output.
/// </summary>
public sealed class EmitCommand : Command<EmitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <DIR>")]
        [Description("Output directory for generated C# files")]
        public required string OutputDir { get; init; }

        [CommandOption("--tests <DIR>")]
        [Description("Output directory for generated test files (defaults to <output>/Tests)")]
        public string? TestsDir { get; init; }

        [CommandOption("--no-tests")]
        [Description("Skip test generation")]
        public bool NoTests { get; init; }

        [CommandArgument(0, "[files]")]
        [Description("Trulic source files to compile")]
        public string[] Files { get; init; } = [];
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var files = settings.Files;
        if (files.Length == 0)
        {
            Console.Error.WriteLine("error: no input files specified");
            return 1;
        }

        foreach (var file in files)
        {
            if (!File.Exists(file))
            {
                Console.Error.WriteLine($"error: file not found: {file}");
                return 1;
            }
        }

        var parsedModules = new List<ModuleDecl>();
        var hasErrors = false;

        // Parse
        foreach (var filePath in files)
        {
            var source = File.ReadAllText(filePath);
            var (module, diagnostics) = TrulicParser.TryParse(source);

            foreach (var diag in diagnostics)
            {
                WriteDiagnostic(diag, filePath);
                if (diag.Severity == DiagnosticSeverity.Error)
                    hasErrors = true;
            }

            if (module is not null)
                parsedModules.Add(module);
        }

        if (hasErrors)
            return 1;

        // Analyze
        if (parsedModules.Count > 0)
        {
            var result = SemanticAnalyzer.Analyze(parsedModules);
            foreach (var diag in result.Diagnostics)
            {
                WriteDiagnostic(diag);
                if (diag.Severity == DiagnosticSeverity.Error)
                    hasErrors = true;
            }
        }

        if (hasErrors)
            return 1;

        // Emit C#
        Directory.CreateDirectory(settings.OutputDir);
        var codeCount = 0;

        foreach (var module in parsedModules)
        {
            foreach (var (hintName, sourceText) in CSharpEmitter.Emit(module))
            {
                var path = Path.Combine(settings.OutputDir, hintName);
                File.WriteAllText(path, sourceText);
                codeCount++;
            }
        }

        // Emit tests
        var testCount = 0;
        if (!settings.NoTests)
        {
            var testsDir = settings.TestsDir ?? Path.Combine(settings.OutputDir, "Tests");
            Directory.CreateDirectory(testsDir);

            foreach (var module in parsedModules)
            {
                foreach (var (hintName, sourceText) in XUnitTestEmitter.Emit(module))
                {
                    var path = Path.Combine(testsDir, hintName);
                    File.WriteAllText(path, sourceText);
                    testCount++;
                }
            }
        }

        Console.WriteLine($"Emitted {codeCount} source file(s) and {testCount} test file(s).");
        return 0;
    }

    private static void WriteDiagnostic(Diagnostic diag, string? filePath = null)
    {
        var severity = diag.Severity switch
        {
            DiagnosticSeverity.Error => "error",
            DiagnosticSeverity.Warning => "warning",
            _ => "info"
        };

        var location = filePath is not null
            ? $"{filePath}({diag.Location.Line},{diag.Location.Column})"
            : $"({diag.Location.Line},{diag.Location.Column})";

        Console.Error.WriteLine($"{location}: {severity} {diag.Code}: {diag.Message}");
    }
}
