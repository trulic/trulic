using Xunit;
using Trulic.Compiler;
using Trulic.CodeAnalysis.Parser;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis;
using Pidgin;
using System.Linq;
using System.Collections.Generic;

namespace Trulic.Tests
{
    public class IntegrationTests
    {
        [Fact]
        public void EndToEnd_ParseAndEmitSimpleModule()
        {
            // Arrange - a simple Trulic module
            var trulicCode = @"
module Test.Calculator

type Price: Decimal

pure Add(x: Integer, y: Integer): Integer {
    return x
}

pure GetMessage(): String {
    return hello
}
";

            // Act - Parse the code
            var module = TrulicParsers.ModuleParser.ParseOrThrow(trulicCode);
            
            // Assert - Module was parsed correctly
            Assert.Equal("Test.Calculator", module.Name);
            Assert.Equal(3, module.Members.Length); // 1 type alias + 2 functions
            
            // Act - Emit C# code
            var emitter = new CSharpEmitter();
            var generatedCode = emitter.EmitModule(module);
            
            // Assert - Generated code contains expected elements
            Assert.Contains("namespace Test", generatedCode);
            Assert.Contains("public interface ICalculator", generatedCode);
            Assert.Contains("public static partial class Calculator", generatedCode);
            Assert.Contains("public readonly record struct Price(TrulicDecimal Value);", generatedCode);
            Assert.Contains("TrulicInteger Add(TrulicInteger x, TrulicInteger y);", generatedCode);
            // Pure functions don't have context parameter
            Assert.Contains("public static TrulicInteger Add(TrulicInteger x, TrulicInteger y)", generatedCode);
            Assert.Contains("TrulicString GetMessage();", generatedCode);
            Assert.Contains("public static TrulicString GetMessage()", generatedCode);
        }

        [Fact]
        public void EndToEnd_GeneratedCodeCompiles()
        {
            // Arrange - a simple Trulic module
            var trulicCode = @"
module MyModule

pure IsPositive(x: Integer): Boolean {
    return true
}
";

            // Act - Parse and emit
            var module = TrulicParsers.ModuleParser.ParseOrThrow(trulicCode);
            var emitter = new CSharpEmitter();
            var generatedCode = emitter.EmitModule(module);
            
            // Assert - Generated code compiles successfully
            var syntaxTree = CSharpSyntaxTree.ParseText(generatedCode);
            var compilation = CSharpCompilation.Create(
                "TestAssembly",
                new[] { syntaxTree },
                GetReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            var diagnostics = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();

            // If there are errors, include them in the assertion message for debugging
            if (diagnostics.Any())
            {
                var errors = string.Join("\n", diagnostics.Select(d => d.ToString()));
                Assert.Fail($"Generated code has compilation errors:\n{errors}\n\nGenerated Code:\n{generatedCode}");
            }
        }

        [Fact]
        public void WalkingSkeleton_HelloTrulic()
        {
            // Arrange - The walking skeleton example from the issue
            var trulicCode = @"
module Demo
pure GetMessage(): String {
   return ""Hello Trulic""
}
";

            // Act - Parse and emit
            var module = TrulicParsers.ModuleParser.ParseOrThrow(trulicCode);
            var emitter = new CSharpEmitter();
            var generatedCode = emitter.EmitModule(module);
            
            // Assert - Module structure
            Assert.Equal("Demo", module.Name);
            Assert.Single(module.Members);
            
            // Assert - Generated code structure
            Assert.Contains("public interface IDemo", generatedCode);
            Assert.Contains("public static partial class Demo", generatedCode);
            Assert.Contains("TrulicString GetMessage();", generatedCode);
            // Pure functions don't have context parameter
            Assert.Contains("public static TrulicString GetMessage()", generatedCode);
            Assert.Contains("Hello Trulic", generatedCode);
            
            // Assert - Generated code compiles successfully
            var syntaxTree = CSharpSyntaxTree.ParseText(generatedCode);
            var compilation = CSharpCompilation.Create(
                "TestAssembly",
                new[] { syntaxTree },
                GetReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            var diagnostics = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();

            Assert.Empty(diagnostics);
        }

        [Fact]
        public void EndToEnd_ContextualFunctionWithCapabilities()
        {
            // Arrange - A contextual function with capabilities
            var trulicCode = @"
module TimeAware

contextual RecordEvent(eventName: String): Boolean using [Moment, CauseId] {
    return true
}
";

            // Act - Parse and emit
            var module = TrulicParsers.ModuleParser.ParseOrThrow(trulicCode);
            var emitter = new CSharpEmitter();
            var generatedCode = emitter.EmitModule(module);
            
            // Assert - Module structure
            Assert.Equal("TimeAware", module.Name);
            Assert.Single(module.Members);
            
            var func = module.Members[0] as Trulic.CodeAnalysis.Syntax.FunctionDecl;
            Assert.NotNull(func);
            Assert.Equal(Trulic.CodeAnalysis.Syntax.FunctionKind.Contextual, func.Kind);
            Assert.Equal(2, func.Capabilities.Length);
            
            // Assert - Generated code structure
            Assert.Contains("public interface ITimeAware", generatedCode);
            Assert.Contains("public static partial class TimeAware", generatedCode);
            
            // Interface method should not have capabilities
            Assert.Contains("TrulicBoolean RecordEvent(TrulicString eventName);", generatedCode);
            
            // Static method should have capability parameters
            Assert.Contains("public static TrulicBoolean RecordEvent(DateTimeOffset moment, Guid causeId, TrulicString eventName)", generatedCode);
            
            // Assert - Generated code compiles successfully
            var syntaxTree = CSharpSyntaxTree.ParseText(generatedCode);
            var compilation = CSharpCompilation.Create(
                "TestAssembly",
                new[] { syntaxTree },
                GetReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            var diagnostics = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();

            if (diagnostics.Any())
            {
                var errors = string.Join("\n", diagnostics.Select(d => d.ToString()));
                Assert.Fail($"Generated code has compilation errors:\n{errors}\n\nGenerated Code:\n{generatedCode}");
            }
        }

        [Fact]
        public void EndToEnd_MixedPureAndContextual()
        {
            // Arrange - Mix of pure and contextual functions
            var trulicCode = @"
module Hybrid

pure CalculateTotal(price: Decimal, quantity: Integer): Decimal {
    return price
}

contextual LogCalculation(result: Decimal): Boolean using [Moment] {
    return true
}
";

            // Act - Parse and emit
            var module = TrulicParsers.ModuleParser.ParseOrThrow(trulicCode);
            var emitter = new CSharpEmitter();
            var generatedCode = emitter.EmitModule(module);
            
            // Assert - Pure function has no capabilities
            Assert.Contains("public static TrulicDecimal CalculateTotal(TrulicDecimal price, TrulicInteger quantity)", generatedCode);
            
            // Assert - Contextual function has capabilities
            Assert.Contains("public static TrulicBoolean LogCalculation(DateTimeOffset moment, TrulicDecimal result)", generatedCode);
            
            // Assert - Generated code compiles successfully
            var syntaxTree = CSharpSyntaxTree.ParseText(generatedCode);
            var compilation = CSharpCompilation.Create(
                "TestAssembly",
                new[] { syntaxTree },
                GetReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            var diagnostics = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();

            Assert.Empty(diagnostics);
        }

        [Fact]
        public void EndToEnd_ContextualExampleFileCompiles()
        {
            // Arrange - The full contextual example demonstrating all capability types
            var trulicCode = @"
module Examples.ContextualDemo

// Pure function - no system capabilities needed
pure CalculateDiscount(price: Decimal, percentage: Decimal): Decimal {
    return price
}

// Contextual function - uses Moment capability to access current time
contextual LogTransaction(amount: Decimal, userId: String): Boolean using [Moment] {
    return true
}

// Contextual function - uses CauseId capability for deterministic ID derivation
contextual GenerateOrderId(customerId: String): String using [CauseId] {
    return customerId
}

// Contextual function - uses Seed capability for deterministic randomness
contextual SelectRandomPromotion(): Boolean using [Seed] {
    return true
}

// Contextual function - uses multiple capabilities
contextual ProcessOrder(orderId: String, amount: Decimal): Boolean using [Moment, CauseId, Seed] {
    return true
}
";

            // Act - Parse and emit
            var module = TrulicParsers.ModuleParser.ParseOrThrow(trulicCode);
            var emitter = new CSharpEmitter();
            var generatedCode = emitter.EmitModule(module);
            
            // Assert - Parse succeeded
            Assert.Equal("Examples.ContextualDemo", module.Name);
            Assert.Equal(5, module.Members.Length); // 5 functions
            
            // Assert - Generated code structure
            Assert.Contains("namespace Examples", generatedCode);
            Assert.Contains("public interface IContextualDemo", generatedCode);
            Assert.Contains("public static partial class ContextualDemo", generatedCode);
            
            // Assert - Pure function has no capabilities
            Assert.Contains("public static TrulicDecimal CalculateDiscount(TrulicDecimal price, TrulicDecimal percentage)", generatedCode);
            
            // Assert - Contextual functions have their declared capabilities
            Assert.Contains("public static TrulicBoolean LogTransaction(DateTimeOffset moment, TrulicDecimal amount, TrulicString userId)", generatedCode);
            Assert.Contains("public static TrulicString GenerateOrderId(Guid causeId, TrulicString customerId)", generatedCode);
            Assert.Contains("public static TrulicBoolean SelectRandomPromotion(TrulicSeed seed)", generatedCode);
            Assert.Contains("public static TrulicBoolean ProcessOrder(DateTimeOffset moment, Guid causeId, TrulicSeed seed, TrulicString orderId, TrulicDecimal amount)", generatedCode);
            
            // Assert - Generated code compiles successfully
            var syntaxTree = CSharpSyntaxTree.ParseText(generatedCode);
            var compilation = CSharpCompilation.Create(
                "TestAssembly",
                new[] { syntaxTree },
                GetReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            var diagnostics = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();

            if (diagnostics.Any())
            {
                var errors = string.Join("\n", diagnostics.Select(d => d.ToString()));
                Assert.Fail($"Generated code has compilation errors:\n{errors}\n\nGenerated Code:\n{generatedCode}");
            }
        }

        private static IEnumerable<MetadataReference> GetReferences()
        {
            // Get basic .NET references
            var assemblies = new[]
            {
                typeof(object).Assembly,  // System.Private.CoreLib
                typeof(System.Linq.Enumerable).Assembly,  // System.Linq
                typeof(System.Runtime.CompilerServices.IsExternalInit).Assembly,  // System.Runtime for ValueType
            };

            foreach (var assembly in assemblies.Where(a => !string.IsNullOrEmpty(a.Location)))
            {
                yield return MetadataReference.CreateFromFile(assembly.Location);
            }

            // Add reference path for net10.0 assemblies
            var assemblyPath = typeof(object).Assembly.Location;
            var assemblyDir = System.IO.Path.GetDirectoryName(assemblyPath);
            if (assemblyDir != null)
            {
                var systemRuntimePath = System.IO.Path.Combine(assemblyDir, "System.Runtime.dll");
                if (System.IO.File.Exists(systemRuntimePath))
                {
                    yield return MetadataReference.CreateFromFile(systemRuntimePath);
                }
            }

            // Add Trulic.Runtime reference which includes the global usings for TrulicInteger, etc.
            var runtimeAssemblyPath = typeof(Trulic.Runtime.TrulicContext).Assembly.Location;
            yield return MetadataReference.CreateFromFile(runtimeAssemblyPath);
        }
    }
}
