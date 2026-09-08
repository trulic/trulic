using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One grid for the two directions match exhaustiveness can be wrong in
/// (#696, #688, and the audit pin under #979). Each cell takes ONE arm shape
/// all the way — analysis, emission, Roslyn, execution — and asserts the
/// invariant the whole corpus rests on: <b>the check and the emitted code
/// agree</b>. A cell where <c>compile check</c> is silent and the emitted
/// <c>switch</c> throws is one direction; a cell where the check warns and no
/// input can reach the throw is the other.
/// <para>
/// FALLTHROUGH IS AGREEMENT, and the table below names every cell that
/// disagrees, with the issue that explains it as DATA. The language owns this
/// question — it decides what covers a variant — so a rule that stops firing
/// surfaces as an agreeing cell rather than as a silent pass
/// (AGENTS.md, "A derived grid may carry its baseline as RULES"). Retirement
/// edits <see cref="KnownDisagreements"/> and the counts, not a baseline file.
/// </para>
/// <para>
/// Two populations, one measurement and one assertion: a union subject, where
/// coverage is a variant question (<see cref="MatchCoverageGrid"/>), and a
/// scalar subject, where it is a value question and where #688's cells live.
/// </para>
/// </summary>
public class MatchCoverageAgreementGridTests
{
    /// <summary>How the check side and the run-time side line up for one cell.</summary>
    public enum Verdict
    {
        /// <summary>The emitted code compiles, and the check warns exactly when an input throws.</summary>
        Agree,

        /// <summary>Analysis refused the program, so nothing was emitted and nothing runs.</summary>
        Refused,

        /// <summary>The check is silent and an input reaches the synthesised throw.</summary>
        SilentButThrows,

        /// <summary>The check warns and no input reaches the throw.</summary>
        WarnsButTotal,

        /// <summary>Roslyn refused the emitted code.</summary>
        EmitRefused,
    }

    /// <summary>
    /// The totality codes this grid reads. A diagnostic outside this set on a
    /// grid fixture fails by NAME rather than flipping a cell, so an unrelated
    /// rule added later is a legible failure instead of a quiet reclassification.
    /// </summary>
    private static readonly string[] TotalityCodes =
    [
        DiagnosticCodes.NonExhaustiveMatch,
        DiagnosticCodes.NonExhaustiveVariantMatch,
        DiagnosticCodes.GuardedArmCannotCloseMatch,
        DiagnosticCodes.NonExhaustiveValueMatch,
    ];

    /// <summary>
    /// Every cell whose verdict is not <see cref="Verdict.Agree"/> or
    /// <see cref="Verdict.Refused"/>, with the issue that explains it. A cell
    /// absent from here must agree.
    /// </summary>
    private static readonly Dictionary<string, (Verdict Verdict, int Issue)> KnownDisagreements =
        new(StringComparer.Ordinal)
        {
            // A property pattern with no constraining sub-pattern matches every
            // value of a non-nullable value type, so the fallback the emitter
            // synthesises is unreachable and Roslyn refuses it. TRULIC2102's
            // claim — an uncovered value reaches the throw — is false there.
            ["scalar/Uuid/total-member"] = (Verdict.EmitRefused, 688),

            // The same claim reached from the other route: unguarded literal
            // arms that cover a finite domain completely. Roslyn treats 256
            // constant `byte` patterns as exhaustive, so the fallback is
            // unreachable and the program does not compile.
            ["scalar/Byte/complete-cover"] = (Verdict.EmitRefused, 688),

            // The same total member pattern over a REFERENCE host. A property
            // pattern does not match null, so Roslyn keeps the fallback and the
            // emitted code compiles — but no Trulic value is null, so nothing
            // the language can express reaches the throw TRULIC2102 promises.
            // The advised `_` arm is dead code for every Trulic caller.
            ["scalar/String/total-member"] = (Verdict.WarnsButTotal, 688),
        };

    // -----------------------------------------------------------------------
    // The population, and what bounds it
    // -----------------------------------------------------------------------

    /// <summary>
    /// The union population's exact size, per arity. A computed baseline
    /// absorbs a new cell into an existing rule and passes, so the count is
    /// the only thing that can report the population moved.
    /// </summary>
    [Fact]
    public void TheUnionPopulation_HasTheSizeTheLanguageAdmits()
    {
        var byArity = MatchCoverageGrid.Cells
            .GroupBy(c => c.Variant.Arity)
            .ToDictionary(g => g.Key, g => g.Count());

        // Arity 0: two heads that name the variant, one field value, three guards.
        Assert.Equal(2 * 1 * 3, byArity[0]);
        // Arity 1: the same two heads plus positional and braced, each with
        // three field patterns, over three guards.
        Assert.Equal((2 * 1 + 2 * 3) * 3, byArity[1]);
        // Arity 2: ADR-0013 drops the positional head.
        Assert.Equal((2 * 1 + 1 * 3) * 3, byArity[2]);
        Assert.Equal(45, MatchCoverageGrid.Cells.Count);
    }

    /// <summary>
    /// The population is bounded by the SUBJECT rather than by this file: every
    /// AST node kind the coverage owner discriminates must appear in a cell's
    /// pattern, or be declined here with a reason. A node kind added to
    /// <c>MatchArmSubsumption</c> that the generator cannot spell fails this,
    /// instead of disappearing from a grid that still looks complete.
    /// </summary>
    [Fact]
    public void EveryPatternKindTheCoverageOwnerReads_IsSpelledByACell()
    {
        var owner = typeof(MatchArmSubsumption);
        var read = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in new[] { "IsTotalVariantPattern", "VariantName" })
        {
            var method = owner.GetMethod(name, BindingFlags.Public | BindingFlags.Static)
                ?? throw new InvalidOperationException($"MatchArmSubsumption.{name} not found.");
            read.UnionWith(IlProbe.DispatchedAstTypes(method).Select(t => t.Name));
        }

        var spelled = MatchCoverageGrid.Cells
            .Select(c => TrulicParser.Parse(MatchCoverageGrid.Source(c)))
            .SelectMany(m => PatternsOf(m).Select(p => p.GetType().Name))
            .ToHashSet(StringComparer.Ordinal);

        // `ConstructExpr` reaches the owner through the emitter's rewritten AST
        // (`UfcsRewriter` lowers a braced pattern to it), and the parser
        // produces it directly for the same spelling — so the grid spells it.
        // Nothing here is declined.
        Assert.Empty(read.Except(spelled).OrderBy(n => n, StringComparer.Ordinal));
    }

    private static IEnumerable<AstNode> PatternsOf(ModuleDecl module) =>
        module.Declarations
            .OfType<FunctionDecl>()
            .SelectMany(f => Descend(f.Body))
            .OfType<MatchExpr>()
            .SelectMany(m => m.Arms.Select(a => a.Pattern));

    private static IEnumerable<AstNode> Descend(AstNode? node)
    {
        if (node is null) yield break;
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var deep in Descend(child))
                yield return deep;
    }

    // -----------------------------------------------------------------------
    // The measurement
    // -----------------------------------------------------------------------

    public static TheoryData<string> UnionCells()
    {
        var data = new TheoryData<string>();
        foreach (var cell in MatchCoverageGrid.Cells) data.Add(cell.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(UnionCells))]
    public void AUnionCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var cell = MatchCoverageGrid.Cells.Single(c => c.Id == id);
        var source = MatchCoverageGrid.Source(cell);
        var measured = Measure(source, "Test.CoverageGrid.CoverageGridFunctions", "Area", DriveUnion);

        AssertVerdict("union/" + id, measured, source);

        // The axis says what the arm covers; the compiler says what it
        // reported. Both sides are needed: a cell where the emitter dropped the
        // arm would agree with the run time and still be wrong.
        if (measured.Verdict is Verdict.Agree)
        {
            Assert.Equal(!cell.ArmCoversItsVariant, measured.CheckReportsNonExhaustive);
        }
        else if (measured.Verdict is Verdict.Refused)
        {
            // Only a guard makes the analyzer refuse a cell: TRULIC2097 is an
            // error, and a guarded arm with nothing unguarded behind it leaves
            // the match unclosed.
            Assert.Equal(MatchCoverageGrid.GuardForm.Guarded, cell.Guard);
        }
    }

    /// <summary>
    /// The scalar population. Each entry is a subject type, an arm set, and the
    /// host values the emitted function is driven with — the shapes #688
    /// measures, which no union cell can spell.
    /// </summary>
    public static TheoryData<string> ScalarCells()
    {
        var data = new TheoryData<string>();
        foreach (var id in ScalarSources.Keys.OrderBy(k => k, StringComparer.Ordinal)) data.Add(id);
        return data;
    }

    private static readonly Dictionary<string, (string Source, object[] Values)> ScalarSources =
        new(StringComparer.Ordinal)
        {
            ["Uuid/total-member"] = ("""
                module Test.ScalarCoverage

                pure Kind(u: Uuid): Integer {
                  return match u {
                    Uuid { Variant: v } => 1
                  };
                }
                """, [Guid.Empty, Guid.Parse("11111111-1111-1111-1111-111111111111")]),

            ["Uuid/constrained-member"] = ("""
                module Test.ScalarCoverage

                pure Kind(u: Uuid): Integer {
                  return match u {
                    Uuid { Variant: 1 } => 1
                  };
                }
                """, [Guid.Empty, Guid.Parse("11111111-1111-1111-1111-111111111111")]),

            ["String/total-member"] = ("""
                module Test.ScalarCoverage

                pure Kind(s: String): Integer {
                  return match s {
                    String { Length: n } => 1
                  };
                }
                """, ["", "abc"]),

            ["Byte/complete-cover"] = (ByteCover(256), ByteValues()),
            ["Byte/near-miss-cover"] = (ByteCover(255), ByteValues()),
        };

    private static string ByteCover(int count)
    {
        var arms = string.Concat(Enumerable.Range(0, count)
            .Select(i => $"    {i} => {i}\n"));
        return "module Test.ScalarCoverage\n\npure Kind(b: Byte): Integer {\n  return match b {\n"
            + arms + "  };\n}\n";
    }

    private static object[] ByteValues() => [(byte)0, (byte)128, (byte)255];

    [Theory]
    [MemberData(nameof(ScalarCells))]
    public void AScalarCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var (source, values) = ScalarSources[id];
        var measured = Measure(
            source,
            "Test.ScalarCoverage.ScalarCoverageFunctions",
            "Kind",
            method => DriveScalar(method, values));

        AssertVerdict("scalar/" + id, measured, source);
    }

    // -----------------------------------------------------------------------
    // The harness
    // -----------------------------------------------------------------------

    private sealed record Measurement(
        Verdict Verdict,
        bool CheckReportsNonExhaustive,
        bool RuntimeThrows,
        string Detail);

    private static void AssertVerdict(string key, Measurement measured, string source)
    {
        var expected = KnownDisagreements.TryGetValue(key, out var known)
            ? known.Verdict
            : measured.Verdict == Verdict.Refused ? Verdict.Refused : Verdict.Agree;

        Assert.True(
            expected == measured.Verdict,
            $"{key}: expected {expected}, measured {measured.Verdict}.\n{measured.Detail}\n{source}");
    }

    /// <summary>
    /// Every non-agreeing cell resolves to an issue, which is the linkage a
    /// hand-written baseline file would otherwise give by hand.
    /// </summary>
    [Fact]
    public void EveryKnownDisagreement_CitesAnIssue()
    {
        Assert.All(KnownDisagreements, entry => Assert.True(entry.Value.Issue > 0, entry.Key));
        Assert.Equal(3, KnownDisagreements.Count);
    }

    private static Measurement Measure(
        string source,
        string typeName,
        string methodName,
        Func<MethodInfo, bool> drive)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);

        // A grid fixture carries no `verify` block, so TRULIC3001 is
        // unavoidable and is the ONE code waived — named, not waived by severity.
        var reported = analysis.Diagnostics
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

        var unexpected = reported.Select(d => d.Code).Where(c => !TotalityCodes.Contains(c)).Distinct().ToList();
        Assert.True(unexpected.Count == 0,
            "A code outside the totality set reached a grid fixture: " + string.Join(", ", unexpected));

        var nonExhaustive = reported.Count > 0;

        if (reported.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new Measurement(Verdict.Refused, nonExhaustive, false,
                "analysis refused: " + string.Join(", ", reported.Select(d => d.Code)));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "CoverageGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        if (!result.Success)
        {
            var ids = result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id).Distinct().OrderBy(i => i, StringComparer.Ordinal);
            return new Measurement(Verdict.EmitRefused, nonExhaustive, false,
                "Roslyn refused: " + string.Join(" ", ids));
        }

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType(typeName)
            ?? throw new InvalidOperationException($"{typeName} was not emitted.");
        var method = functions.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{methodName} was not emitted.");

        var throws = drive(method);
        var verdict = (nonExhaustive, throws) switch
        {
            (true, true) or (false, false) => Verdict.Agree,
            (false, true) => Verdict.SilentButThrows,
            _ => Verdict.WarnsButTotal,
        };
        return new Measurement(verdict, nonExhaustive, throws,
            $"check={nonExhaustive} throws={throws}");
    }

    private static bool DriveUnion(MethodInfo method)
    {
        var assembly = method.DeclaringType!.Assembly;
        var threw = false;
        foreach (var (_, variantName, payload) in MatchCoverageGrid.ValuePopulation)
        {
            var variantType = assembly.GetTypes().Single(t => t.Name == variantName);
            var value = Activator.CreateInstance(variantType, payload.Cast<object>().ToArray());
            threw |= Throws(method, [value!, 1L]);
        }
        return threw;
    }

    private static bool DriveScalar(MethodInfo method, IReadOnlyList<object> values)
    {
        var threw = false;
        foreach (var value in values) threw |= Throws(method, [value]);
        return threw;
    }

    private static bool Throws(MethodInfo method, object[] args)
    {
        try
        {
            method.Invoke(null, args);
            return false;
        }
        catch (TargetInvocationException ex)
            when (ex.InnerException is InvalidOperationException { Message: "Non-exhaustive match" })
        {
            return true;
        }
    }
}
