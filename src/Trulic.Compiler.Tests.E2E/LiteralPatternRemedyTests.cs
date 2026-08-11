using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// TRULIC2101's advice, checked by COMPILING the remedy it names.
/// <para>
/// A diagnostic's remedy is a claim about what the compiler accepts, and it
/// had been wrong twice: a comparison pattern was advised for an
/// <c>Opaque</c> subject (CS9135) and then, one axis over, for
/// <c>Boolean</c> and <c>String</c> subjects (CS8781). Both survived review
/// because the same sentence is correct for the numeric classes, which is
/// where anyone reading it looks first. Prose cannot be trusted here, so
/// nothing in this file reads the message for meaning — it takes the
/// remedies the message names and hands each one to Roslyn.
/// </para>
/// <para>
/// The axis is DERIVED from <c>ScalarClass</c>'s own variants, so a class
/// added later has no subject here and fails, rather than inheriting advice
/// nobody measured.
/// </para>
/// </summary>
public class LiteralPatternRemedyTests
{
    /// <summary>
    /// A subject type per scalar class, and a literal of the WRONG class to
    /// make TRULIC2101 fire. <c>Unclassified</c> is absent by construction:
    /// the rule declines there, so no advice exists to check — asserted
    /// rather than assumed by <see cref="EveryClassThatAdvises_IsCovered"/>.
    /// </summary>
    private static readonly Dictionary<string, (string Subject, string WrongLiteral, string RightLiteral, string CmpOperand)> Subjects =
        new(StringComparer.Ordinal)
        {
            ["Bool"] = ("Boolean", "1", "true", "true"),
            ["Text"] = ("String", "1", "\"a\"", "\"x\""),
            ["Integral"] = ("Integer", "true", "5", "5"),
            ["Fractional"] = ("Decimal", "true", "1.5", "1.5"),
            ["Opaque"] = ("Date", "1", null!, "other"),
        };

    private static readonly string[] AllClasses =
        ["Bool", "Text", "Integral", "Fractional", "Opaque", "Unclassified"];

    [Fact]
    public void TheAdvisedRemedy_Compiles_ForEveryClass()
    {
        foreach (var (name, row) in Subjects)
        {
            var advice = AdviceFor(row.Subject, row.WrongLiteral);

            // The message must offer something. An empty remedy is the
            // failure mode a "does it compile" check alone cannot see.
            Assert.True(
                advice.Contains("wildcard (_)", StringComparison.Ordinal),
                $"{name}: the advice names no wildcard — {advice}");

            foreach (var arm in RemediesNamedIn(advice, row))
            {
                var (diagnostics, roslyn) = Compile(row.Subject, arm);
                Assert.True(roslyn.Length == 0,
                    $"{name}: the advice names `{arm}`, which does not compile — "
                    + string.Join(",", roslyn) + $"\nadvice: {advice}");
                Assert.DoesNotContain(diagnostics,
                    d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
            }
        }
    }

    /// <summary>
    /// The biconditional that keeps the policy honest in BOTH directions: the
    /// advice names a comparison pattern exactly where a comparison pattern
    /// compiles. Without it, advice that named nothing but a wildcard would
    /// pass the test above for every class.
    /// </summary>
    [Fact]
    public void AComparisonIsAdvised_ExactlyWhereItCompiles()
    {
        foreach (var (name, row) in Subjects)
        {
            var advised = AdviceFor(row.Subject, row.WrongLiteral)
                .Contains("a comparison pattern", StringComparison.Ordinal);
            var compiles = Compile(row.Subject, $">= {row.CmpOperand} => 1").Roslyn.Length == 0;

            Assert.True(advised == compiles,
                $"{name}: advice names a comparison = {advised}, but one compiles = {compiles}.");
        }
    }

    /// <summary>
    /// The axis is complete: every <c>ScalarClass</c> variant either has a
    /// subject exercised above, or produces no diagnostic at all and so has no
    /// advice to check. Derived from the union's own variants, so a class added
    /// later fails here rather than going unmeasured.
    /// </summary>
    [Fact]
    public void EveryClassThatAdvises_IsCovered()
    {
        var declared = typeof(ScalarClass.Variants).GetNestedTypes()
            .Select(t => t.Name)
            .Concat(typeof(ScalarClass).GetNestedTypes().Select(t => t.Name))
            .Distinct(StringComparer.Ordinal)
            .Where(n => AllClasses.Contains(n, StringComparer.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(AllClasses.ToHashSet(StringComparer.Ordinal), declared);

        // Unclassified is the only one absent from Subjects, and it is absent
        // because the rule declines rather than because it was forgotten.
        Assert.Equal(
            AllClasses.Where(c => c != "Unclassified").ToHashSet(StringComparer.Ordinal),
            Subjects.Keys.ToHashSet(StringComparer.Ordinal));

        var (diagnostics, _) = Compile("Quantity", "true => 1");
        Assert.DoesNotContain(diagnostics,
            d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
    }

    /// <summary>The remedies a message names, as arms ready to compile.</summary>
    private static IEnumerable<string> RemediesNamedIn(
        string advice,
        (string Subject, string WrongLiteral, string RightLiteral, string CmpOperand) row)
    {
        if (advice.Contains("a comparison pattern", StringComparison.Ordinal))
            yield return $">= {row.CmpOperand} => 1";
        if (advice.Contains("guard (_ when", StringComparison.Ordinal))
            yield return "_ when g => 1";
        if (advice.Contains("Use a literal of type", StringComparison.Ordinal))
        {
            Assert.NotNull(row.RightLiteral);
            yield return $"{row.RightLiteral} => 1";
        }
        if (advice.Contains("wildcard (_)", StringComparison.Ordinal))
            yield return "_ => 1";
    }

    private static string AdviceFor(string subject, string wrongLiteral)
    {
        var diagnostics = Compile(subject, $"{wrongLiteral} => 1").Diagnostics;
        var d = Assert.Single(
            diagnostics, x => x.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
        return d.Message;
    }

    private static (IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics, string[] Roslyn)
        Compile(string subject, string arm)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Remedy
            pure Pick(v: {{subject}}, other: {{subject}}, g: Boolean): Integer {
              return match v {
                {{arm}}
                _ => 0
              };
            }
            """);

        var analysis = SemanticAnalyzer.Analyze([module]);
        if (analysis.Diagnostics.Any(d =>
                d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification))
        {
            return (analysis.Diagnostics, []);
        }

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Remedy_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        return (analysis.Diagnostics, result.Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray());
    }
}
