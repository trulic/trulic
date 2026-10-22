using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class ExampleDocXmlCompilationTests
{
    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void MultilineExampleDoc_IsXmlCommentedAndCompiles(string owner)
    {
        var declaration = owner == "shape"
            ? "shape Sample {\n  Name: String"
            : "entity Sample {\n  Id: Uuid\n  Name: String";
        var assignments = owner == "shape"
            ? "Name: \"Widget\""
            : "Id: \"11111111-1111-1111-1111-111111111111\"\n    Name: \"Widget\"";
        var source = $$"""
            module Test.ExampleDocs
            {{declaration}}

              /// First <line>.
              /// Second & line.
              example Standard {
                {{assignments}}
              }
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(analysisErrors);

        var emitted = CSharpEmitter.Emit(module).ToList();
        var code = emitted.Single(e => e.HintName == "Sample.g.cs").SourceText
            .Replace("\r\n", "\n");

        var compilation = CSharpCompilation.Create(
            $"{owner}ExampleDoc",
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);

        RoslynCompilationAssert.NoErrors(
            compilation, emitted,
            $"The {owner} multiline example documentation emitted invalid C#");

        // The type's own comment no longer lists its examples (#922); the
        // example member carries its doc.
        Assert.DoesNotContain("<remarks>", code, StringComparison.Ordinal);
        Assert.Contains(
            "    /// <summary>Example: Standard - First &lt;line&gt;.\n" +
            "    /// Second &amp; line.</summary>",
            code);
    }
}
