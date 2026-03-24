using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] != "compile")
        {
            PrintUsage();
            return 1;
        }

        string? inputDir = null;
        string? outputDir = null;
        string? testsDir = null;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--input" when i + 1 < args.Length:
                    inputDir = args[++i];
                    break;
                case "--output" when i + 1 < args.Length:
                    outputDir = args[++i];
                    break;
                case "--tests" when i + 1 < args.Length:
                    testsDir = args[++i];
                    break;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    PrintUsage();
                    return 1;
            }
        }

        if (inputDir is null || outputDir is null || testsDir is null)
        {
            Console.Error.WriteLine("Missing required arguments.");
            PrintUsage();
            return 1;
        }

        if (!Directory.Exists(inputDir))
        {
            Console.Error.WriteLine($"Input directory not found: {inputDir}");
            return 1;
        }

        Directory.CreateDirectory(outputDir);
        Directory.CreateDirectory(testsDir);

        var files = Directory.GetFiles(inputDir, "*.trulic", SearchOption.AllDirectories);
        if (files.Length == 0)
        {
            Console.WriteLine("No .trulic files found.");
            return 0;
        }

        Console.WriteLine($"Found {files.Length} .trulic file(s).");

        // Phase 1: Parse all files
        var parsedModules = new List<(string FilePath, ModuleDecl Module)>();
        var allDiagnostics = new List<Diagnostic>();
        var hasErrors = false;

        foreach (var filePath in files)
        {
            Console.WriteLine($"  Parsing {Path.GetFileName(filePath)}...");
            var source = File.ReadAllText(filePath);
            var tokens = Lexer.Tokenize(source);

            try
            {
                var module = TokenStream.Parse(
                    Compiler.Syntax.Parsers.ModuleParser.Module, tokens);
                parsedModules.Add((filePath, module));
            }
            catch (ParseException ex)
            {
                Console.Error.WriteLine($"  Parse error in {Path.GetFileName(filePath)}: {ex.Message}");
                hasErrors = true;
            }
        }

        if (hasErrors)
        {
            Console.Error.WriteLine("Compilation aborted due to parse errors.");
            return 1;
        }

        // Phase 2: Build symbol tables
        var symbolTables = new Dictionary<string, SymbolTable>();
        foreach (var (_, module) in parsedModules)
        {
            var symbols = new SymbolTable(module.Name);
            symbols.Register(module);
            allDiagnostics.AddRange(symbols.Diagnostics);
            symbolTables[module.Name] = symbols;
        }

        // Phase 3: Resolve imports
        foreach (var (_, module) in parsedModules)
        {
            var symbols = symbolTables[module.Name];
            foreach (var import in module.Imports)
            {
                if (symbolTables.TryGetValue(import.ModulePath, out var sourceSymbols))
                {
                    symbols.AddImportedTypes(
                        import.Alias ?? import.ModulePath,
                        import.TypeList,
                        sourceSymbols);
                }
                else
                {
                    allDiagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnresolvedImport,
                        $"Imported module '{import.ModulePath}' not found",
                        DiagnosticSeverity.Warning,
                        import.Location));
                }
            }
        }

        // Phase 4: Type check
        foreach (var (_, module) in parsedModules)
        {
            var checker = new TypeChecker(symbolTables[module.Name]);
            allDiagnostics.AddRange(checker.Check(module));
        }

        // Report diagnostics
        foreach (var diag in allDiagnostics)
        {
            var prefix = diag.Severity switch
            {
                DiagnosticSeverity.Error => "ERROR",
                DiagnosticSeverity.Warning => "WARN",
                _ => "INFO"
            };
            Console.WriteLine($"  [{prefix}] {diag}");

            if (diag.Severity == DiagnosticSeverity.Error)
                hasErrors = true;
        }

        if (hasErrors)
        {
            Console.Error.WriteLine("Compilation aborted due to semantic errors.");
            return 1;
        }

        // Phase 5: Emit test files
        var testCount = 0;
        foreach (var (_, module) in parsedModules)
        {
            foreach (var (hintName, sourceText) in XUnitTestEmitter.Emit(module))
            {
                var testPath = Path.Combine(testsDir, hintName);
                File.WriteAllText(testPath, sourceText);
                Console.WriteLine($"  Generated test: {hintName}");
                testCount++;
            }
        }

        Console.WriteLine($"Compilation complete. Generated {testCount} test file(s).");
        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: trulic compile --input <dir> --output <dir> --tests <dir>");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --input   Directory containing .trulic source files");
        Console.WriteLine("  --output  Directory for generated C# source files");
        Console.WriteLine("  --tests   Directory for generated xUnit test files");
    }
}
