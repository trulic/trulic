using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The executing twin of
/// <c>TaintAnalyzerTests.WithUpdate_IntoUntaggedField_DrawsTRULIC2023_LikeTheConstruction</c>
/// (#979). A <c>with</c> update and the construction of the same value are one
/// flow, so the pipeline must answer them the same way: the same diagnostic
/// from analysis, and the same value out of the emitted code.
/// </summary>
public class TaintWithUpdateE2ETests
{
    private const string Module = """
        module Test.WithTaint

        tag PII propagates

        shape User {
          @PII
          Email: String
          Note: String
        }

        pure ViaWith(u: User): User
          verify "the update copies the email into the note" {
            (User { Email: "a@b", Note: "" }) is { Note: "a@b" }
          }
        {
          return u with { Note: u.Email };
        }

        pure ViaConstruction(u: User): User
          verify "the construction copies the email into the note" {
            (User { Email: "a@b", Note: "" }) is { Note: "a@b" }
          }
        {
          return User { Email: u.Email, Note: u.Email };
        }
        """;

    [Fact]
    public void WithUpdate_AndConstruction_DrawTheSameTRULIC2023()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(Module)]);

        var violations = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TagPropagationViolation)
            .ToList();

        Assert.Equal(2, violations.Count);
        Assert.All(violations, d => Assert.Equal(
            "Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'",
            d.Message));
        Assert.All(violations, d => Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Warning, d.Severity));
        Assert.Equal([16, 24], violations.Select(d => d.Location.Line).OrderBy(l => l).ToList());
    }

    /// <summary>
    /// The rule reports a warning, so the program still emits and runs, and
    /// the two spellings produce one value. That is what makes the paired
    /// diagnostic above a statement about one flow rather than two rules.
    /// </summary>
    [Fact]
    public void WithUpdate_AndConstruction_ProduceTheSameValue()
    {
        var module = TrulicParser.Parse(Module);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "WithTaintExec_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType("Test.WithTaint.WithTaintFunctions");
        Assert.NotNull(functions);

        var userType = assembly.GetType("Test.WithTaint.User");
        Assert.NotNull(userType);
        var input = Activator.CreateInstance(userType!, "alice@example.com", "");

        var viaWith = functions!.GetMethod("ViaWith", BindingFlags.Public | BindingFlags.Static);
        var viaConstruction = functions.GetMethod("ViaConstruction", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(viaWith);
        Assert.NotNull(viaConstruction);

        var updated = viaWith!.Invoke(null, [input]);
        var constructed = viaConstruction!.Invoke(null, [input]);

        Assert.Equal(constructed, updated);
        Assert.Equal("alice@example.com", userType!.GetProperty("Note")!.GetValue(updated));
    }
}
