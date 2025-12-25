using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Pidgin;
using Trulic.CodeAnalysis.Parser;
using Trulic.CodeAnalysis.Syntax;

namespace Trulic.Compiler
{
    /// <summary>
    /// Source generator that processes .trulic files and emits C# code.
    /// Implements IIncrementalGenerator for incremental compilation support.
    /// </summary>
    [Generator]
    public class TrulicSourceGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            // Debug hook: Uncomment to attach debugger
            // System.Diagnostics.Debugger.Launch();

            // Create a SyntaxProvider to find .trulic files
            var trulicFiles = context.AdditionalTextsProvider
                .Where(file => file.Path.EndsWith(".trulic", StringComparison.OrdinalIgnoreCase))
                .Select((file, cancellationToken) =>
                {
                    var sourceText = file.GetText(cancellationToken);
                    return (Path: file.Path, Content: sourceText?.ToString() ?? string.Empty);
                });

            // Register source output
            context.RegisterSourceOutput(trulicFiles, (sourceContext, file) =>
            {
                try
                {
                    // Parse the .trulic file
                    ModuleDecl module;
                    try
                    {
                        module = TrulicParsers.ModuleParser.ParseOrThrow(file.Content);
                    }
                    catch (Pidgin.ParseException ex)
                    {
                        // Report parsing error with relative path for better diagnostics
                        var diagnostic = Diagnostic.Create(
                            new DiagnosticDescriptor(
                                id: "TRULIC001",
                                title: "Trulic Parse Error",
                                messageFormat: "Failed to parse {0}: {1}",
                                category: "Trulic",
                                defaultSeverity: DiagnosticSeverity.Error,
                                isEnabledByDefault: true),
                            Location.None,
                            file.Path,
                            ex.Message);
                        
                        sourceContext.ReportDiagnostic(diagnostic);
                        return;
                    }

                    // Emit C# code
                    var emitter = new CSharpEmitter();
                    var generatedCode = emitter.EmitModule(module);

                    // Generate a safe file name from the module name
                    var fileName = module.Name.Replace('.', '_') + ".g.cs";

                    // Add the generated source
                    sourceContext.AddSource(fileName, SourceText.From(generatedCode, Encoding.UTF8));
                }
                catch (Exception ex)
                {
                    // Report any exceptions that occur during generation with relative path
                    var diagnostic = Diagnostic.Create(
                        new DiagnosticDescriptor(
                            id: "TRULIC002",
                            title: "Trulic Generation Error",
                            messageFormat: "Error generating code for {0}: {1}",
                            category: "Trulic",
                            defaultSeverity: DiagnosticSeverity.Error,
                            isEnabledByDefault: true),
                        Location.None,
                        file.Path,
                        ex.Message);
                    
                    sourceContext.ReportDiagnostic(diagnostic);
                }
            });
        }
    }
}
