using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class MemberSurfaceE2ETests
{
    [Fact]
    public void DeclaredFields_Intrinsics_AndUfcs_AnalyzeEmitAndExecute()
    {
        var module = TrulicParser.Parse("""
            module Test.MemberSurfaceLegal

            shape Item { Name: String }

            pure Normalize(s: String): String
              verify "normalizes" { ("ada") == "ADA" }
            { return s.toUpper(Locale.Invariant); }
            pure Read(item: Item): String
              verify "reads field" { (Item { Name: "ada" }) == "ADA" }
            { return item.Name.Normalize(); }
            pure Total(s: String): String
              verify "calls UFCS" { ("ada") == "ADA" }
            {
              return Read(Item { Name: s });
            }
            """);

        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(error => $"  {error.Code}: {error.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);
        var compilation = CSharpCompilation.Create(
            "MemberSurface_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(diagnostic => $"  {diagnostic.Location}: {diagnostic.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType(
            "Test.MemberSurfaceLegal.MemberSurfaceLegalFunctions");
        var total = functions?.GetMethod("Total", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(total);
        Assert.Equal("ADA", total!.Invoke(null, ["ada"]));
    }
}
