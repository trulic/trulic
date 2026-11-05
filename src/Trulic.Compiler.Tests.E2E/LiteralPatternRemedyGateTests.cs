using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Ast;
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

    private static readonly Dictionary<LiteralKind, string> LiteralSpellings = new()
    {
        [LiteralKind.Boolean] = "true",
        [LiteralKind.Integer] = "1",
        [LiteralKind.Decimal] = "1.5",
        [LiteralKind.String] = "\"2026-01-31\"",
        [LiteralKind.HexByte] = "0xFF",
    };

    private enum RemedyForm { Literal, Comparison }

    private abstract record CompileResult(IReadOnlyList<TrulicDiagnostic> AnalysisDiagnostics)
    {
        internal sealed record NotEmitted(IReadOnlyList<TrulicDiagnostic> Diagnostics)
            : CompileResult(Diagnostics);

        internal sealed record Compiled(
            IReadOnlyList<TrulicDiagnostic> ReportedDiagnostics,
            IReadOnlyList<Microsoft.CodeAnalysis.Diagnostic> Diagnostics,
            byte[]? Assembly)
            : CompileResult(ReportedDiagnostics);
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
    public void EveryScalarClass_IsCoveredOrExplicitlyDeclined() =>
        AssertEveryClassCoveredOrDeclined();

    [Fact]
    public void EveryWildcardOwnershipDecision_AgreesWithAnalysisEmissionAndExecution()
    {
        AssertEveryClassCoveredOrDeclined();
        var subjects = CoveredSubjects().Values.SelectMany(names => names)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(subjects, MatchCoverageAgreementGridTests.ScalarSamples.Keys
            .OrderBy(name => name, StringComparer.Ordinal));

        foreach (var (scalarClass, names) in CoveredSubjects())
        foreach (var subject in names)
        {
            var closable = MatchPatternPolicyFunctions.ClosableByWildcard(scalarClass);
            Assert.Contains("Text", ScalarMemberPatterns.MembersOf(subject));
            var constrained = $"{subject} {{ Text: \"__remedy_gate_no_match__\" }}";

            var withoutWildcard = AssertCompiles(
                CompilePattern(subject, constrained, false,
                    MatchCoverageAgreementGridTests.ScalarSamples[subject]),
                $"{subject} without wildcard");
            Assert.True(
                withoutWildcard.AnalysisDiagnostics.Any(diagnostic =>
                    diagnostic.Code == DiagnosticCodes.NonExhaustiveValueMatch) == closable,
                $"{subject} ({scalarClass}): TRULIC2102 disagrees with ClosableByWildcard");
            Assert.True(RunThrows(withoutWildcard) == closable,
                $"{subject} ({scalarClass}): runtime fallback disagrees with ClosableByWildcard");

            var withWildcard = AssertCompiles(
                CompilePattern(subject, constrained, true,
                    MatchCoverageAgreementGridTests.ScalarSamples[subject]),
                $"{subject} with wildcard");
            Assert.DoesNotContain(withWildcard.AnalysisDiagnostics, diagnostic =>
                diagnostic.Code == DiagnosticCodes.NonExhaustiveValueMatch);
            Assert.False(RunThrows(withWildcard), $"{subject}: wildcard did not close the match");
        }
    }

    [Fact]
    public void EveryAdvisedAndUnadvisedRemedy_AgreesWithAnalysisAndEmission()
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

    [Fact]
    public void EveryLiteralKind_IsRefusedForEveryNoLiteralSubject()
    {
        Assert.Equal(
            Enum.GetValues<LiteralKind>().Where(kind => kind != LiteralKind.None).Order(),
            LiteralSpellings.Keys.Order());
        Assert.DoesNotContain(LiteralSpellings.Keys, kind =>
            MatchPatternPolicyFunctions.ClassOfLiteral(kind.ToString())
                is ScalarClass.Variants.Unclassified);

        foreach (var (scalarClass, subjects) in CoveredSubjects())
        {
            if (MatchPatternPolicyFunctions.RemediesFor(scalarClass)
                is not LiteralRemedy.Variants.NoLiteral)
                continue;

            foreach (var subject in subjects)
            foreach (var (kind, spelling) in LiteralSpellings)
                AssertRefusedWith2101(CompilePattern(subject, spelling),
                    $"{subject} ({scalarClass}) {kind}");
        }
    }

    [Fact]
    public void EveryBuiltInName_IsRefusedOrCompilesCleanly()
    {
        var allNames = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var covered = CoveredSubjects().Values.SelectMany(names => names)
            .ToHashSet(StringComparer.Ordinal);
        var declined = allNames.Where(name => !covered.Contains(name)).ToArray();
        Assert.Equal(allNames.Length, covered.Count + declined.Length);

        foreach (var subject in declined)
        foreach (var pattern in new[] { "> 1", "> \"UTC\"" })
        {
            var result = CompilePattern(subject, pattern);
            if (result is CompileResult.NotEmitted refused)
            {
                Assert.NotEmpty(refused.Diagnostics);
                Assert.All(refused.Diagnostics, diagnostic =>
                    Assert.True(diagnostic.Location.Line > 0,
                        $"{subject} {pattern}: {diagnostic.Code} has no source location"));
                continue;
            }

            AssertCompiles(result, $"{subject} {pattern}");
        }
    }

    [Theory]
    [InlineData("> 1")]
    [InlineData("> \"UTC\"")]
    public void ZoneComparison_IsRefusedBeforeEmission(string pattern) =>
        AssertRefusedWith2101(CompilePattern("Zone", pattern), $"Zone {pattern}");

    private static void AssertEveryClassCoveredOrDeclined()
    {
        var covered = CoveredSubjects();
        Assert.All(covered, entry => Assert.NotEmpty(entry.Value));
        Assert.Empty(covered.Keys.Intersect(ExplicitlyDeclined));
        var judged = covered.Keys.Concat(ExplicitlyDeclined)
            .Select(value => value.GetType().Name)
            .OrderBy(name => name, StringComparer.Ordinal);
        Assert.Equal(ScalarClassAxis().Select(value => value.GetType().Name)
            .OrderBy(name => name, StringComparer.Ordinal), judged);
    }

    private static void AssertRemedy(
        string subject, ScalarClass scalarClass, RemedyForm form, bool advised)
    {
        var result = CompilePattern(subject, Pattern(scalarClass, form));
        var cell = $"{subject} ({scalarClass}) {form}";
        if (advised)
            AssertCompiles(result, cell);
        else
            AssertRefusedWith2101(result, cell);
    }

    private static CompileResult.Compiled AssertCompiles(CompileResult result, string cell)
    {
        var compiled = Assert.IsType<CompileResult.Compiled>(result);
        var errors = compiled.Diagnostics.Where(diagnostic =>
            diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0,
            $"{cell}: Roslyn errors: {string.Join(", ", errors.Select(error => error.Id))}");
        Assert.NotNull(compiled.Assembly);
        return compiled;
    }

    private static void AssertRefusedWith2101(CompileResult result, string cell)
    {
        var refused = Assert.IsType<CompileResult.NotEmitted>(result);
        Assert.NotEmpty(refused.Diagnostics);
        Assert.All(refused.Diagnostics, diagnostic => Assert.True(
            diagnostic.Code == DiagnosticCodes.LiteralPatternTypeMismatch,
            $"{cell}: unexpected analysis error {diagnostic.Code}"));
    }

    private static CompileResult CompilePattern(
        string subject, string pattern, bool includeWildcard = true, string? sample = null)
    {
        var arms = includeWildcard
            ? $"    {pattern} => 1\n    _ => 0"
            : $"    {pattern} => 1";
        var runner = sample is null ? string.Empty : $$"""

            pure Run(): Integer {
              return Pick({{sample}});
            }
            """;
        return Compile($$"""
            module Test.LiteralRemedy

            pure Pick(value: {{subject}}): Integer {
              return match value {
            {{arms}}
              };
            }
            {{runner}}
            """.ReplaceLineEndings("\n"));
    }

    private static CompileResult Compile(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var diagnostics = analysis.Diagnostics
            .Where(diagnostic => diagnostic.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToArray();
        var errors = diagnostics.Where(diagnostic => diagnostic.Severity == TrulicSeverity.Error)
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
        return new CompileResult.Compiled(
            diagnostics, result.Diagnostics, result.Success ? stream.ToArray() : null);
    }

    private static bool RunThrows(CompileResult.Compiled program)
    {
        try
        {
            var assembly = System.Reflection.Assembly.Load(program.Assembly!);
            var functions = assembly.GetType(
                "Test.LiteralRemedy.LiteralRemedyFunctions", throwOnError: true)!;
            _ = functions.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, null);
            return false;
        }
        catch (TargetInvocationException exception)
            when (exception.InnerException is InvalidOperationException
                  { Message: "Non-exhaustive match" })
        {
            return true;
        }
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
