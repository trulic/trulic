using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using TrulicDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using TrulicSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Measures every remedy that <c>MatchPatternPolicy.RemediesFor</c> can name
/// against the emitted C# for every built-in subject in its scalar class.
/// </summary>
public class LiteralPatternRemedyGateTests
{
    private static readonly ScalarClass[] ExplicitlyDeclined = [ScalarClass.Unclassified];

    private enum RemedyForm
    {
        Literal,
        Comparison,
    }

    private abstract record CompileResult
    {
        internal sealed record NotEmitted(IReadOnlyList<TrulicDiagnostic> Diagnostics) : CompileResult;

        internal sealed record Compiled(
            IReadOnlyList<Microsoft.CodeAnalysis.Diagnostic> Diagnostics) : CompileResult;
    }

    private static ScalarClass[] ScalarClassAxis()
    {
        var variants = typeof(ScalarClass)
            .GetNestedType("Variants", BindingFlags.Public)!
            .GetNestedTypes(BindingFlags.Public)
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var singletons = typeof(ScalarClass)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(ScalarClass))
            .ToDictionary(
                field => field.Name,
                field => (ScalarClass)field.GetValue(null)!,
                StringComparer.Ordinal);

        Assert.Equal(variants, singletons.Keys.OrderBy(name => name, StringComparer.Ordinal));
        Assert.NotEmpty(variants);
        return variants.Select(name => singletons[name]).ToArray();
    }

    private static Dictionary<ScalarClass, string[]> CoveredSubjects() =>
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Select(name => (Name: name, Class: MatchPatternPolicyFunctions.ClassOfType(name)))
            .Where(entry => !ExplicitlyDeclined.Contains(entry.Class))
            .GroupBy(entry => entry.Class)
            .ToDictionary(
                group => group.Key,
                group => group.Select(entry => entry.Name)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray());

    [Fact]
    public void EveryScalarClass_IsCoveredOrExplicitlyDeclined()
    {
        var covered = CoveredSubjects();
        Assert.All(covered, entry => Assert.NotEmpty(entry.Value));
        Assert.Empty(covered.Keys.Intersect(ExplicitlyDeclined));

        var judged = covered.Keys.Concat(ExplicitlyDeclined)
            .Select(value => value.GetType().Name)
            .OrderBy(name => name, StringComparer.Ordinal);
        Assert.Equal(
            ScalarClassAxis().Select(value => value.GetType().Name)
                .OrderBy(name => name, StringComparer.Ordinal),
            judged);
    }

    [Fact]
    public void EveryScalarClass_HasAnExplicitWildcardOwnershipDecision()
    {
        var covered = CoveredSubjects().Keys.ToHashSet();
        foreach (var scalarClass in ScalarClassAxis())
        {
            var expected = covered.Contains(scalarClass);
            Assert.True(
                MatchPatternPolicyFunctions.ClosableByWildcard(scalarClass) == expected,
                $"{scalarClass}: expected ClosableByWildcard={expected}");
        }
    }

    [Fact]
    public void EveryAdvisedAndUnadvisedRemedy_AgreesWithEmission()
    {
        foreach (var (scalarClass, subjects) in CoveredSubjects()
                     .OrderBy(entry => entry.Key.GetType().Name, StringComparer.Ordinal))
        {
            var advice = MatchPatternPolicyFunctions.RemediesFor(scalarClass);
            foreach (var subject in subjects)
            {
                AssertRemedy(subject, scalarClass, RemedyForm.Literal,
                    advice is LiteralRemedy.Variants.LiteralOnly
                        or LiteralRemedy.Variants.LiteralOrComparison);
                AssertRemedy(subject, scalarClass, RemedyForm.Comparison,
                    advice is LiteralRemedy.Variants.LiteralOrComparison);
            }
        }
    }

    private static void AssertRemedy(
        string subject, ScalarClass scalarClass, RemedyForm form, bool advised)
    {
        var result = Compile(subject, scalarClass, form);
        var compiles = result is CompileResult.Compiled { Diagnostics: var diagnostics }
                       && diagnostics.All(diagnostic =>
                           diagnostic.Severity != Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        var detail = result switch
        {
            CompileResult.NotEmitted notEmitted =>
                "analysis refused: " + string.Join(", ",
                    notEmitted.Diagnostics.Select(diagnostic => diagnostic.Code)),
            CompileResult.Compiled compiled =>
                "Roslyn: " + string.Join(", ", compiled.Diagnostics
                    .Where(diagnostic => diagnostic.Severity
                        == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(diagnostic => diagnostic.Id)),
            _ => throw new InvalidOperationException(),
        };

        Assert.True(
            advised == compiles,
            $"{subject} ({scalarClass}) {form}: advised={advised}, compiles={compiles}; {detail}");
        if (advised)
            Assert.IsType<CompileResult.Compiled>(result);
        if (result is CompileResult.NotEmitted refused)
        {
            Assert.False(advised, $"{subject} ({scalarClass}) {form}: {detail}");
            Assert.All(refused.Diagnostics, diagnostic => Assert.True(
                diagnostic.Code == DiagnosticCodes.LiteralPatternTypeMismatch,
                $"{subject} ({scalarClass}) {form}: unexpected analysis error {diagnostic.Code}"));
        }
    }

    private static CompileResult Compile(
        string subject, ScalarClass scalarClass, RemedyForm form)
    {
        var pattern = Pattern(scalarClass, form);
        var module = TrulicParser.Parse($$"""
            module Test.LiteralRemedy

            pure Pick(value: {{subject}}): Integer {
              return match value {
                {{pattern}} => 1
                _ => 0
              };
            }
            """.ReplaceLineEndings("\n"));
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(diagnostic => diagnostic.Severity == TrulicSeverity.Error
                && diagnostic.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToArray();
        if (errors.Length > 0)
            return new CompileResult.NotEmitted(errors);

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);
        var compilation = CSharpCompilation.Create(
            "LiteralRemedy_" + Guid.NewGuid().ToString("N"),
            emitted.Select(output => CSharpSyntaxTree.ParseText(
                output.SourceText, path: output.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        return new CompileResult.Compiled(result.Diagnostics);
    }

    private static string Pattern(ScalarClass scalarClass, RemedyForm form)
    {
        var literal = scalarClass switch
        {
            ScalarClass.Variants.Bool => "true",
            ScalarClass.Variants.Integral => "1",
            ScalarClass.Variants.Fractional => "1.0",
            ScalarClass.Variants.Text => "\"x\"",
            ScalarClass.Variants.Opaque => "1",
            _ => throw new ArgumentOutOfRangeException(nameof(scalarClass), scalarClass, null),
        };
        return form == RemedyForm.Literal ? literal : "> " + literal;
    }
}
