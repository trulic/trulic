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
/// One grid for the ways match exhaustiveness can be wrong (#696, #688, and the
/// audit pin under #979). Each cell takes an arm set all the way — analysis,
/// emission, Roslyn, execution — and asserts the invariant the whole corpus
/// rests on: <b>the check and the emitted code agree</b>. A cell where
/// <c>compile check</c> is silent and the emitted <c>switch</c> throws is one
/// direction; a cell where the check warns and no input can reach the throw is
/// the other; a cell that returns the wrong arm's answer is a third the
/// agreement invariant alone cannot see, which is why every cell that executes
/// asserts VALUES rather than only "did it throw".
/// <para>
/// FALLTHROUGH IS AGREEMENT, and <see cref="KnownDisagreements"/> names every
/// cell that disagrees, with the issue that explains it as DATA. The language
/// owns this question — it decides what covers a variant — so a rule that stops
/// firing surfaces as a disagreeing cell rather than as a silent pass
/// (AGENTS.md, "A derived grid may carry its baseline as RULES"). Retirement
/// edits that table and the counts, not a baseline file.
/// </para>
/// <para>
/// Three families, one measurement and one assertion: the SHAPE family varies
/// one arm's shape over a union subject; the CLOSURE family varies what a SET
/// of arms does to one payload field; the SCALAR family carries the shapes no
/// union subject can spell, where #688's cells live.
/// </para>
/// </summary>
public class MatchCoverageAgreementGridTests
{
    /// <summary>How the check side and the run-time side line up for one cell.</summary>
    public enum Verdict
    {
        /// <summary>The emitted code compiles, answers correctly, and the check warns exactly when an input throws.</summary>
        Agree,

        /// <summary>Analysis refused the program, so nothing was emitted and nothing runs.</summary>
        Refused,

        /// <summary>The check is silent and an input reaches the synthesised throw.</summary>
        SilentButThrows,

        /// <summary>The check warns and no input reaches the throw.</summary>
        WarnsButTotal,

        /// <summary>An input takes an arm the language does not select for it.</summary>
        WrongAnswer,

        /// <summary>Roslyn refused the emitted code.</summary>
        EmitRefused,
    }

    /// <summary>
    /// The codes this grid reads as "the check reports this match non-exhaustive
    /// or unreachable". A diagnostic outside this set on a grid fixture fails by
    /// NAME rather than flipping a cell, so an unrelated rule added later is a
    /// legible failure instead of a quiet reclassification.
    /// </summary>
    private static readonly string[] CoverageCodes =
    [
        DiagnosticCodes.NonExhaustiveMatch,
        DiagnosticCodes.NonExhaustiveVariantMatch,
        DiagnosticCodes.GuardedArmCannotCloseMatch,
        DiagnosticCodes.NonExhaustiveValueMatch,
        DiagnosticCodes.RedundantVariantMatchArm,
        DiagnosticCodes.UnreachableMatchArm,
    ];

    /// <summary>
    /// What a disagreement COSTS. The verdicts are not peers: some are the
    /// compiler saying too much, and some are the compiler blessing an answer
    /// the language does not give — a wrong <c>Verified</c>.
    /// </summary>
    public enum Cost
    {
        /// <summary>The compiler reports a defect that is not there, or refuses a program.</summary>
        OverReports,

        /// <summary>The compiler is silent, or agrees, over a program that is wrong.</summary>
        Unsound,
    }

    /// <summary>
    /// The cost is a FUNCTION of the verdict, not a column beside it. Carried as
    /// data it would need a biconditional to bite: a row written
    /// <c>(WrongAnswer, OverReports)</c> satisfies an implication in either
    /// direction and still vanishes from the unsound set, which is the state
    /// this axis exists to name.
    /// </summary>
    public static Cost CostOf(Verdict verdict) => verdict switch
    {
        Verdict.WrongAnswer or Verdict.SilentButThrows => Cost.Unsound,
        Verdict.Agree or Verdict.Refused or Verdict.WarnsButTotal or Verdict.EmitRefused =>
            Cost.OverReports,
        _ => throw new ArgumentOutOfRangeException(
            nameof(verdict), verdict, "A verdict with no cost cannot grade itself harmless."),
    };

    /// <summary>
    /// Every cell whose verdict is not <see cref="Verdict.Agree"/> or
    /// <see cref="Verdict.Refused"/>, with the issue that
    /// explains it. A cell absent from here must agree — see
    /// <see cref="EveryKnownDisagreement_NamesACellTheGridGenerates"/> for what
    /// bounds that claim, and <see cref="TheUnsoundCells_AreExactlyThese"/> for
    /// which of them is a wrong answer rather than a spurious one.
    /// </summary>
    private static readonly Dictionary<string, (Verdict Verdict, int Issue)> KnownDisagreements =
        new(StringComparer.Ordinal)
        {
            // A property pattern with no constraining sub-pattern matches every
            // value of a NON-NULLABLE VALUE TYPE, so the fallback the emitter
            // synthesises is unreachable and Roslyn refuses it. `Uuid` is one
            // representative of that class: `Date { Year: y }`, `Time`,
            // `DateTime`, `Integer`, `Decimal` and `Boolean` behave the same,
            // and #688's own table measures all nine names.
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

            // A nested union's variant set is declined, and the QUALIFIED
            // spelling says why: it lowers to a constant pattern Roslyn refuses
            // (CS9135), so crediting it would make check silent over a program
            // that does not build.
            ["closure/NestedUnionQualified/Direct/Closed"] = (Verdict.EmitRefused, 688),
            ["closure/NestedUnionQualified/Direct/OneValueMissing"] = (Verdict.EmitRefused, 688),

            // The BARE spelling lowers to `{ V: var X }`, which rebinds the
            // variant name as a C# local, so `Payload(Y)` takes the `X` arm and
            // `compile verify` reports Verified for the wrong answer. These are
            // the two UNSOUND cells, and the fork that owns them is this pull
            // request until an issue exists (probes/README.md's rule).
            ["closure/NestedUnionBare/Direct/Closed"] = (Verdict.WrongAnswer, 990),
            ["closure/NestedUnionBare/Direct/OneValueMissing"] = (Verdict.WrongAnswer, 990),

            // A relational pair partitions the field, but deciding that needs an
            // interval solver rather than a closure form, so the owner declines
            // and TRULIC2077 over-fires. The near-miss twin agrees, which shows
            // the decline is the whole of the gap.
            ["closure/Relational/Direct/Closed"] = (Verdict.WarnsButTotal, 696),

            // The CROSS of two closed fields. The owner credits ONE varying
            // field, because two need the product of their domains, and it
            // computes no product. Same cost as the relational decline.
            ["closure/Cross/Direct/Closed"] = (Verdict.WarnsButTotal, 696),

            // EVERY closure form over an ALIAS-typed field. A subject unwraps
            // its alias before the match and a sub-pattern does not, so the
            // emitter lowers the alias as a wrapper record struct and the
            // sub-pattern reaches Roslyn as CS9135 (or CS0117 for `Option`,
            // whose `IsSome` the wrapper does not carry). The owner therefore
            // credits nothing through an alias — the credit follows what
            // codegen lowers — and the whole route is one recorded gap that
            // flips when #679 unwraps an alias at sub-pattern position.
            ["closure/Boolean/ViaAlias/Closed"] = (Verdict.EmitRefused, 679),
            ["closure/Boolean/ViaAlias/OneValueMissing"] = (Verdict.EmitRefused, 679),
            ["closure/Option/ViaAlias/Closed"] = (Verdict.EmitRefused, 679),
            ["closure/Option/ViaAlias/OneValueMissing"] = (Verdict.EmitRefused, 679),
            ["closure/NestedUnionQualified/ViaAlias/Closed"] = (Verdict.EmitRefused, 679),
            ["closure/NestedUnionQualified/ViaAlias/OneValueMissing"] = (Verdict.EmitRefused, 679),
            // The BARE nested spelling is the one route an alias does NOT
            // refuse: `{ V: var X }` binds whatever the wrapper holds, so it
            // compiles and answers wrongly exactly as the direct spelling does.
            ["closure/NestedUnionBare/ViaAlias/Closed"] = (Verdict.WrongAnswer, 990),
            ["closure/NestedUnionBare/ViaAlias/OneValueMissing"] = (Verdict.WrongAnswer, 990),
            ["closure/Relational/ViaAlias/Closed"] = (Verdict.EmitRefused, 679),
            ["closure/Relational/ViaAlias/OneValueMissing"] = (Verdict.EmitRefused, 679),
            ["closure/Cross/ViaAlias/Closed"] = (Verdict.EmitRefused, 679),
            ["closure/Cross/ViaAlias/OneValueMissing"] = (Verdict.EmitRefused, 679),
        };

    /// <summary>
    /// The issues a disagreement may cite. Written down rather than reflected
    /// because no accessor in this tree lists open issues; what the gate can
    /// take is that a cell never cites a number nobody chose. #990 is the pull
    /// request that measured the nullary-variant fork and filed no issue for
    /// it, which is the citation `probes/README.md` prescribes until one exists.
    /// </summary>
    private static readonly int[] CitableIssues = [679, 688, 696, 990];

    // -----------------------------------------------------------------------
    // The population, and what bounds it
    // -----------------------------------------------------------------------

    /// <summary>
    /// Each family's exact size. A computed baseline absorbs a new cell into an
    /// existing rule and passes, so the count is the only thing that can report
    /// a population moved.
    /// </summary>
    [Fact]
    public void EveryFamily_HasTheSizeItsAxesAdmit()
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

        // Six closure forms, two declared-type routes, both directions.
        Assert.Equal(6 * 2 * 2, MatchCoverageGrid.ClosureCells.Count);

        // The scalar family is hand-listed, so its size is the only thing that
        // reports a cell deleted rather than fixed.
        Assert.Equal(5, ScalarSources.Count);
    }

    /// <summary>
    /// The shape population is bounded by the SUBJECT rather than by this file:
    /// every AST node kind the coverage owner discriminates must appear in a
    /// cell's pattern. A node kind added to <c>MatchArmSubsumption</c> that the
    /// generator cannot spell fails this, instead of disappearing from a grid
    /// that still looks complete.
    /// </summary>
    [Fact]
    public void EveryPatternKindTheCoverageOwnerReads_IsSpelledByACell()
    {
        var owner = typeof(MatchArmSubsumption);

        // TRANSITIVE from the three entry points, not a list of helpers: a gate
        // that names the methods it reads defines its own population.
        // `IlProbe.DispatchedAstTypeNamesFrom` walks every call edge that stays
        // inside the owner, nested types included.
        var read = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in new[] { "CoveredVariants", "ClosedByUnguardedArms", "LiveArms" })
        {
            foreach (var method in owner.GetMethods(BindingFlags.Public | BindingFlags.Static)
                         .Where(m => m.Name == entry))
            {
                read.UnionWith(IlProbe.DispatchedAstTypeNamesFrom(method, owner));
            }
        }

        var spelled = MatchCoverageGrid.Cells
            .Select(c => TrulicParser.Parse(MatchCoverageGrid.Source(c)))
            .Concat(MatchCoverageGrid.ClosureCells
                .Select(c => TrulicParser.Parse(MatchCoverageGrid.Source(c))))
            .SelectMany(m => PatternsOf(m).Select(p => p.GetType().Name))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(read.Except(spelled).OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>
    /// Every node under every arm pattern, SUB-PATTERNS INCLUDED. The closure
    /// rule discriminates one level down — a `true` literal, a `Some`, a `None`
    /// — so reading the arm's top node alone would leave those kinds outside
    /// the axis while the attribute claims to close it.
    /// </summary>
    private static IEnumerable<AstNode> PatternsOf(ModuleDecl module) =>
        module.Declarations
            .OfType<FunctionDecl>()
            .SelectMany(f => Descend(f.Body))
            .OfType<MatchExpr>()
            .SelectMany(m => m.Arms)
            .SelectMany(a => Descend(a.Pattern));

    private static IEnumerable<AstNode> Descend(AstNode? node)
    {
        if (node is null) yield break;
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var deep in Descend(child))
                yield return deep;
    }

    // -----------------------------------------------------------------------
    // The shape family
    // -----------------------------------------------------------------------

    public static TheoryData<string> ShapeCells()
    {
        var data = new TheoryData<string>();
        foreach (var cell in MatchCoverageGrid.Cells) data.Add(cell.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(ShapeCells))]
    public void AShapeCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var cell = MatchCoverageGrid.Cells.Single(c => c.Id == id);
        var source = MatchCoverageGrid.Source(cell);

        // The AXIS decides what to expect, never the measurement. Only a guard
        // with nothing unguarded behind it leaves the match unclosed, and
        // TRULIC2097 is an error, so that is the one shape cell analysis
        // refuses. A cell that stops being emitted therefore fails here rather
        // than passing as "refused, so nothing to compare".
        var expected = cell.Guard == MatchCoverageGrid.GuardForm.Guarded
            ? Verdict.Refused
            : Verdict.Agree;

        var measured = Measure(
            source, "Test.CoverageGrid.CoverageGridFunctions", "Area",
            method => DriveShape(cell, method));
        AssertVerdict("shape/" + id, expected, measured, source);

        // The axis says what the arm set covers; the compiler says what it
        // reported. Both sides are needed: a cell where the emitter dropped the
        // arm would agree with the run time and still be wrong.
        if (measured.Verdict == Verdict.Agree)
            Assert.Equal(!cell.ArmSetCoversTheVariant, measured.CheckReportsNonExhaustive);
    }

    // -----------------------------------------------------------------------
    // The closure family
    // -----------------------------------------------------------------------

    public static TheoryData<string> ClosureCells()
    {
        var data = new TheoryData<string>();
        foreach (var cell in MatchCoverageGrid.ClosureCells) data.Add(cell.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(ClosureCells))]
    public void AClosureCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var cell = MatchCoverageGrid.ClosureCells.Single(c => c.Id == id);
        var source = MatchCoverageGrid.Source(cell);
        var inputs = MatchCoverageGrid.InputsFor(cell);

        var measured = Measure(
            source, "Test.CoverageClosure.CoverageClosureFunctions", "Pick",
            method => DriveClosure(method, inputs));

        AssertVerdict("closure/" + id, Verdict.Agree, measured, source);

        // The axis says whether the set closes the field; the compiler says
        // whether it reported the variant uncovered.
        if (measured.Verdict == Verdict.Agree)
        {
            Assert.Equal(
                cell.Completeness == MatchCoverageGrid.Completeness.OneValueMissing,
                measured.CheckReportsNonExhaustive);
        }
    }

    // -----------------------------------------------------------------------
    // The scalar family
    // -----------------------------------------------------------------------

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

        // No scalar cell carries a guard, so none of them is refused at
        // analysis; the expectation comes from the family, not from the run.
        AssertVerdict("scalar/" + id, Verdict.Agree, measured, source);
    }

    // -----------------------------------------------------------------------
    // The baseline's own gates
    // -----------------------------------------------------------------------

    /// <summary>
    /// Every disagreement names a cell some family generates, and cites an
    /// issue. Without the first half a cell deleted from a family leaves its
    /// entry standing and the evidence silently stops being measured — the
    /// vacuous shape #688 part 1 itself indicts.
    /// </summary>
    [Fact]
    public void EveryKnownDisagreement_NamesACellTheGridGenerates()
    {
        var generated = MatchCoverageGrid.Cells.Select(c => "shape/" + c.Id)
            .Concat(MatchCoverageGrid.ClosureCells.Select(c => "closure/" + c.Id))
            .Concat(ScalarSources.Keys.Select(k => "scalar/" + k))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(KnownDisagreements.Keys.Where(k => !generated.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(KnownDisagreements,
            entry => Assert.Contains(entry.Value.Issue, CitableIssues));
        Assert.Equal(21, KnownDisagreements.Count);
    }

    /// <summary>
    /// Which cells are UNSOUND, named rather than counted. A wrong
    /// <c>Verified</c> is not the same kind of thing as a spurious warning, and
    /// a dictionary sorted by key cannot say so — this asserts the unsound set
    /// exactly, so a new one is a decision somebody makes on purpose.
    /// </summary>
    [Fact]
    public void TheUnsoundCells_AreExactlyThese()
    {
        Assert.Equal(
            ["closure/NestedUnionBare/Direct/Closed",
             "closure/NestedUnionBare/Direct/OneValueMissing",
             "closure/NestedUnionBare/ViaAlias/Closed",
             "closure/NestedUnionBare/ViaAlias/OneValueMissing"],
            KnownDisagreements.Where(e => CostOf(e.Value.Verdict) == Cost.Unsound)
                .Select(e => e.Key).OrderBy(k => k, StringComparer.Ordinal));

        // The WHOLE mapping, verdict by verdict, so the function cannot drift
        // under the set above. Written out rather than read from the enum's
        // member set: `Enum.GetValues<Verdict>()` would make this type an axis
        // site, and `EnumAxisOwnershipTests` groups sites by enum NAME, which
        // another test class in this assembly also uses for a `Verdict`.
        Assert.Equal(Cost.Unsound, CostOf(Verdict.WrongAnswer));
        Assert.Equal(Cost.Unsound, CostOf(Verdict.SilentButThrows));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.WarnsButTotal));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.EmitRefused));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.Agree));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.Refused));
    }

    /// <summary>
    /// The credited closure forms are exactly the domains the owner names, each
    /// with one decision predicate and cells in every direction. The grid's
    /// completeness claim is otherwise prose: a domain added to
    /// <c>MatchArmSubsumption.PayloadFieldDomain</c> would be credited by the
    /// compiler and measured by nothing.
    /// </summary>
    [Fact]
    public void EveryClosureFormThisTypeNames_HasAPredicateAndCells()
    {
        var domains = Enum.GetNames<MatchArmSubsumption.PayloadFieldDomain>()
            .Where(n => n != nameof(MatchArmSubsumption.PayloadFieldDomain.Undetermined))
            .ToHashSet(StringComparer.Ordinal);

        // One `ClosureEvidence.Closes*` predicate per domain, so the owner
        // cannot name a domain it has no way to decide.
        var predicates = typeof(MatchArmSubsumption)
            .GetNestedType("ClosureEvidence", BindingFlags.NonPublic)!
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(x => x.Name)
            .Where(n => n.StartsWith("Closes", StringComparison.Ordinal))
            .Select(n => n["Closes".Length..])
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(
            domains.OrderBy(n => n, StringComparer.Ordinal),
            predicates.OrderBy(n => n, StringComparer.Ordinal));

        // And one closure form per domain, crossed against both routes and both
        // directions.
        var forms = MatchCoverageGrid.ClosureCells
            .Select(c => c.Form.ToString()).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(domains.Except(forms));
        Assert.All(domains, d => Assert.Equal(
            Enum.GetValues<MatchCoverageGrid.FieldRoute>().Length
                * Enum.GetValues<MatchCoverageGrid.Completeness>().Length,
            MatchCoverageGrid.ClosureCells.Count(c => c.Form.ToString() == d)));
    }

    // -----------------------------------------------------------------------
    // The harness
    // -----------------------------------------------------------------------

    private sealed record Measurement(
        Verdict Verdict,
        bool CheckReportsNonExhaustive,
        string Detail);

    /// <summary>What driving the emitted function produced.</summary>
    private sealed record Drive(bool Throws, string? WrongAnswer);

    private static void AssertVerdict(string key, Verdict fromTheAxis, Measurement measured, string source)
    {
        var expected = KnownDisagreements.TryGetValue(key, out var known) ? known.Verdict : fromTheAxis;

        Assert.True(
            expected == measured.Verdict,
            $"{key}: expected {expected}, measured {measured.Verdict}.\n{measured.Detail}\n{source}");
    }

    private static Measurement Measure(
        string source,
        string typeName,
        string methodName,
        Func<MethodInfo, Drive> drive)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);

        // A grid fixture carries no `verify` block, so TRULIC3001 is
        // unavoidable and is the ONE code waived — named, not waived by severity.
        var reported = analysis.Diagnostics
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

        var unexpected = reported.Select(d => d.Code).Where(c => !CoverageCodes.Contains(c)).Distinct().ToList();
        Assert.True(unexpected.Count == 0,
            "A code outside the coverage set reached a grid fixture: " + string.Join(", ", unexpected)
            + "\n" + source);

        var nonExhaustive = reported.Count > 0;

        if (reported.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new Measurement(Verdict.Refused, nonExhaustive,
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
            return new Measurement(Verdict.EmitRefused, nonExhaustive,
                "Roslyn refused: " + string.Join(" ", ids));
        }

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType(typeName)
            ?? throw new InvalidOperationException($"{typeName} was not emitted.");
        var method = functions.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{methodName} was not emitted.");

        var driven = drive(method);

        // A wrong answer outranks the agreement reading: check and run time can
        // agree that nothing throws while the program computes the wrong thing.
        if (driven.WrongAnswer is not null)
            return new Measurement(Verdict.WrongAnswer, nonExhaustive, driven.WrongAnswer);

        var verdict = (nonExhaustive, driven.Throws) switch
        {
            (true, true) or (false, false) => Verdict.Agree,
            (false, true) => Verdict.SilentButThrows,
            _ => Verdict.WarnsButTotal,
        };
        return new Measurement(verdict, nonExhaustive,
            $"check={nonExhaustive} throws={driven.Throws}");
    }

    /// <summary>
    /// The shape family drives every value TWICE — with a guard input that
    /// makes the guard true and one that makes it false. Without the false
    /// drive no cell ever reaches "the guard did not fire and nothing else
    /// matched", which is the state TRULIC2097 exists to prevent, and the
    /// fifteen guard cells would read the same if the emitter dropped guards.
    /// </summary>
    private static Drive DriveShape(MatchCoverageGrid.Cell cell, MethodInfo method)
    {
        var assembly = method.DeclaringType!.Assembly;
        var threw = false;
        foreach (var (description, variantName, payload) in MatchCoverageGrid.ValuePopulation)
        {
            var variantType = assembly.GetTypes().Single(t => t.Name == variantName);
            var value = Activator.CreateInstance(variantType, payload.Cast<object>().ToArray());
            foreach (var guardInput in new[] { 1L, 0L })
            {
                var (caught, answer) = Throws(method, [value!, guardInput]);
                var expected = cell.Answer(variantName, payload, guardInput > 0);

                // "Did it throw" cannot express a head that binds to the wrong
                // variant, so the ANSWER is compared too — and a throw is right
                // only where the language leaves the value uncovered.
                if (caught)
                {
                    threw = true;
                    if (expected is { } covered)
                        return new Drive(threw, $"{description}/k={guardInput} threw, the language says {covered}");
                    continue;
                }

                if (expected is { } says && !Equals(answer, says))
                    return new Drive(threw, $"{description}/k={guardInput} answered {answer}, the language says {says}");
                if (expected is null)
                    return new Drive(threw, $"{description}/k={guardInput} answered {answer}, the language covers it with no arm");
            }
        }

        return new Drive(threw, null);
    }

    /// <summary>
    /// The closure family asserts the ANSWER, not only whether the program
    /// threw. A nested variant name lowered as a binder answers the wrong arm
    /// and never throws, so "did it throw" cannot express the state.
    /// </summary>
    private static Drive DriveClosure(MethodInfo method, IReadOnlyList<MatchCoverageGrid.ClosureInput> inputs)
    {
        var assembly = method.DeclaringType!.Assembly;
        var threw = false;
        foreach (var input in inputs)
        {
            var value = ClosurePayload(assembly, input);
            var (caught, answer) = Throws(method, [value]);
            if (caught)
            {
                threw = true;

                // Only the value the language leaves uncovered may throw. A
                // retained arm's own input reaching the synthesised fallback is
                // the regression this family exists to catch.
                if (input.Answer is { } covered)
                    return new Drive(threw, $"{input.Description} threw, the language says {covered}");
                continue;
            }
            if (input.Answer is { } expected && !Equals(answer, expected))
                return new Drive(threw, $"{input.Description} answered {answer}, the language says {expected}");
            if (input.Answer is null)
                return new Drive(threw, $"{input.Description} answered {answer}, the language covers it with no arm");
        }
        return new Drive(threw, null);
    }

    private static object ClosurePayload(Assembly assembly, MatchCoverageGrid.ClosureInput input)
    {
        var variantType = assembly.GetTypes().Single(t => t.Name == input.VariantName);
        if (input.First.Length == 0) return Singleton(variantType);
        var parameters = variantType.GetConstructors()[0].GetParameters();
        return Activator.CreateInstance(
            variantType,
            Fit(assembly, input.First, parameters[0].ParameterType),
            Fit(assembly, input.Second, parameters[1].ParameterType))!;
    }

    /// <summary>
    /// One payload value, wrapped when the declared field is an ALIAS. A refined
    /// alias lowers to its own record struct, so the value the field takes is
    /// not the value the closure form is about — which is the whole of why a
    /// sub-pattern over an alias does not compile.
    /// </summary>
    private static object Fit(Assembly assembly, string spelling, Type declared)
    {
        var raw = PayloadValue(assembly, spelling);
        return declared.IsInstanceOfType(raw) ? raw : Activator.CreateInstance(declared, raw)!;
    }

    private static object PayloadValue(Assembly assembly, string spelling) => spelling switch
    {
        "true" => true,
        "false" => false,
        "some" => Trulic.Runtime.Option.Some(5L),
        "none" => Trulic.Runtime.Option.None<long>(),
        "X" or "Y" => Singleton(assembly.GetTypes().Single(t => t.Name == spelling)),
        _ => long.Parse(spelling, System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>The instance of a payload-free variant: a singleton, never a
    /// constructor — the emitter gives such a variant no parameterless one.</summary>
    private static object Singleton(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => type.IsAssignableFrom(p.PropertyType)).Select(p => p.GetValue(null)).FirstOrDefault()
        ?? type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => type.IsAssignableFrom(f.FieldType)).Select(f => f.GetValue(null)).FirstOrDefault()
        ?? Activator.CreateInstance(type)!;

    private static Drive DriveScalar(MethodInfo method, IReadOnlyList<object> values)
    {
        var threw = false;
        foreach (var value in values) threw |= Throws(method, [value]).Threw;
        return new Drive(threw, null);
    }

    private static (bool Threw, object? Answer) Throws(MethodInfo method, object[] args)
    {
        try
        {
            return (false, method.Invoke(null, args));
        }
        catch (TargetInvocationException ex)
            when (ex.InnerException is InvalidOperationException { Message: "Non-exhaustive match" })
        {
            return (true, null);
        }
    }
}
