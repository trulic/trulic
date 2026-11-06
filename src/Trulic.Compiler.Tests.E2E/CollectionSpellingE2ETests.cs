using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence side of the #745 collection suggestions (TRULIC6007,
/// TRULIC6008): each program here analyzes with no diagnostic at any
/// severity, and its emitted C# compiles and runs. The fire side, with its
/// receiver grid, is <c>CollectionSpellingAnalyzerTests</c>.
/// </summary>
public sealed class CollectionSpellingE2ETests
{
    private static Assembly AnalyzeCleanAndCompile(string source)
    {
        var modules = new[] { TrulicParser.Parse(source) };
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        Assert.True(diagnostics.Count == 0,
            "Expected no diagnostic at any severity:\n" + string.Join(
                Environment.NewLine,
                diagnostics.Select(d => $"  {d.Severity} {d.Code} {d.Location.Line}:{d.Location.Column}: {d.Message}")));

        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "CollectionSpelling_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(peStream.ToArray());
    }

    private static object? Run(string body, long expected)
    {
        var assembly = AnalyzeCleanAndCompile($$"""
            module Probe.Spelling

            pure F(xs: List<Integer>): Integer
              verify "the row" { ([5, -1, 7]) == {{expected}} }
            {
            {{body}}
            }
            """);
        var method = assembly.GetTypes()
            .Select(type => type.GetMethod("F", BindingFlags.Public | BindingFlags.Static))
            .Single(found => found is not null)!;
        return method.Invoke(null, [Trulic.Runtime.TrulicList.Of(5L, -1L, 7L)]);
    }

    /// <summary>The spellings that already say what they mean, or that no
    /// suggestion improves: silent, and each runs to the value it names.</summary>
    [Theory]
    [InlineData("  return xs[0];", 5L)]
    [InlineData("  return xs.filter(x => x > 0)[1];", 7L)]
    [InlineData("  return match xs.filter(x => x > 0).Head {\n    Some(x) => x\n    None => 0\n  };", 5L)]
    [InlineData("  return xs.count(x => x > 0);", 2L)]
    [InlineData("  return xs.filter(x => x > 0).map(x => x + 1).Length;", 2L)]
    [InlineData("  return xs.Length;", 3L)]
    public void ASpellingThatSaysWhatItMeans_IsSilentAndRuns(string body, long expected) =>
        Assert.Equal(expected, Run(body, expected));

    /// <summary>
    /// Known limitation: the match is over one expression's shape, so a
    /// filtered list named by a <c>let</c> and read later, or one that passes
    /// through another member before the index, is not followed. Each is the
    /// same spelling in effect and stays silent.
    /// </summary>
    [Theory]
    [InlineData("  let positives = xs.filter(x => x > 0);\n  return positives.Length;", 2L)]
    [InlineData("  let positives = xs.filter(x => x > 0);\n  return positives[0];", 5L)]
    [InlineData("  return xs.filter(x => x > 0).sort(x => x)[0];", 5L)]
    public void KnownLimitation_AShapeSplitByALetOrAnotherMember_IsNotFollowed(string body, long expected) =>
        Assert.Equal(expected, Run(body, expected));

    /// <summary>
    /// A <c>verify</c> row and a <c>forall</c> row are fixtures, not rule code:
    /// following the suggestion there would put an <c>Option</c> where the row
    /// compares an element, so both shapes stay silent in a row's input, its
    /// expected value and a <c>where</c> filter.
    /// </summary>
    [Fact]
    public void AVerifyOrForallRow_IsSilent()
    {
        var assembly = AnalyzeCleanAndCompile("""
            module Probe.Spelling

            pure F(xs: List<Integer>): Integer
              verify "the first positive" {
                ([-1, 3, 4]) == [-1, 3, 4].filter(x => x > 0)[0]
              }
              verify "a count is a length" {
                ([[1, 2].filter(x => x > 1).Length]) == 1
              }
              verify "any list with a positive" forall (xs) where xs.filter(x => x > 0).Length > 0 {
                (xs) == xs.filter(x => x > 0)[0]
              }
            {
              return match xs.filter(x => x > 0).Head {
                Some(x) => x
                None => 0
              };
            }
            """);
        Assert.NotNull(assembly);
    }
}
