using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// Golden structural pinning of the mutation generator, per operator class:
/// every variant a fixture yields is dumped — subject FQN, source span, edit
/// operator, and the before/after fragment — and compared against a committed
/// golden, so a variant that appears, disappears, moves, or changes shape is a
/// visible diff, never a silent drift. Regenerate intentionally with
/// <c>UPDATE_GOLDENS=1</c>.
/// <para>
/// Each fixture is asserted ANALYSIS-CLEAN first: mutation runs on programs
/// the pipeline would verify, so a fixture the analyzer rejects would pin
/// behavior over an input production never reaches.
/// </para>
/// </summary>
public class MutationVariantGoldenTests
{
    private static readonly string SnapshotsDir = Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Analysis", "Mutation", "Snapshots");

    // ---- Fixtures, one per operator-class emphasis ----------------------------

    private const string OperatorsFixture = """
        module Probe.MutationOperators

        pure Classify(a: Integer, b: Integer): Boolean
          verify "classified" {
            (20, 3) == true
            (7, 7) == false
          }
        {
          return a + b > 10 && a * b < 100 || a - b == 0;
        }

        pure Cap(flag: Boolean, n: Decimal): Rational
          verify "capped" {
            (false, 4.0) == 0.0
            (true, 4.0) == 6.0
          }
        {
          if (!flag) {
            return 0.0;
          }
          return n * 3.0 / 2.0;
        }
        """;

    private const string RoundingFixture = """
        module Probe.MutationRounding

        error RoundError {
          BadParts(Reason: String)
          TooManyParts(Reason: String)
          Weird
        }

        pure Split(total: Decimal, parts: Integer): Rational
          rejects RoundError.BadParts
          check parts > 0 rejects RoundError.BadParts("parts must be positive")
          verify "splits" {
            (10.00, 4) == 2.50
            (10.00, 0) rejects RoundError.BadParts
          }
        {
          return total / parts rounded HalfUp to 2;
        }

        pure Capped(amount: Decimal): Rational
          verify "capped" {
            (2.345) == 2.35
          }
        {
          return amount rounded HalfUp to 2;
        }
        """;

    private const string RejectsFixture = """
        module Probe.MutationRejects

        error PayError {
          Empty
          Late
          Bad(Amount: Decimal)
          Wrong(Amount: Decimal)
        }

        pure Take(amount: Decimal): Rational
          rejects PayError.Empty | PayError.Bad
          verify "taken" {
            (50.0) == 50.0
            (0.0) rejects PayError.Empty
            (200.0) rejects PayError.Bad
          }
        {
          if (amount <= 0.0) {
            reject PayError.Empty;
          }
          if (amount > 100.0) {
            reject PayError.Bad(amount);
          }
          return amount;
        }
        """;

    private const string TableFixture = """
        module Probe.MutationTable

        union Tier {
          Basic
          Silver
          Gold
          Custom(Label: String)
        }

        pure PickTier(n: Integer): Tier
          verify "tiers" {
            (150) == Tier.Gold
            (50) == Tier.Silver
            (5) == Tier.Basic
          }
        {
          return table (n) {
            (>= 100) => Tier.Gold
            (>= 10) => Tier.Silver
            (_) => Tier.Basic
          };
        }

        pure IsBig(n: Integer): Boolean
          verify "sized" {
            (20) == true
            (5) == false
          }
        {
          return table (n) {
            (> 10) => true
            (_) => false
          };
        }
        """;

    private const string TransitionsFixture = """
        module Probe.MutationTransitions

        union DoorState {
          Open
          Closed
          Locked
        }

        error DoorError {
          TooHeavy(Kg: Integer)
          TooWide(Kg: Integer)
        }

        shape Door {
          State: DoorState
          Weight: Integer

          example Openish {
            State: DoorState.Open
            Weight: 1
          }

          transitions on State {
            Close(kg: Integer) {
              Open => Closed
                check kg <= 50 rejects DoorError.TooHeavy(kg)
                with { Weight: kg + 1 }
            }

            verify "closes" {
              Close(Door.Openish, 10) is { State: DoorState.Closed }
              Close(Door.Openish, 60) rejects DoorError.TooHeavy
            }
          }
        }
        """;

    /// <summary>A guarded chain (#744): each arrow's target steps, each
    /// guard is dropped and negated, and each arrow swaps with the next arrow
    /// that shares a source with it.</summary>
    private const string GuardedFixture = """
        module Probe.MutationGuarded

        error JobError {
          GaveUp
        }

        union Job {
          Candidate
          Failed
          Manual

          transitions {
            Submit(priority: Integer) {
              init => Candidate when priority > 5
              init => Failed
            }
            Fail(attempts: Integer) {
              Candidate => Manual when attempts >= 3
              Candidate => Failed when attempts >= 1
              otherwise rejects JobError.GaveUp
            }

            verify "chains" {
              Submit(9) == Candidate
              Submit(1) == Failed
              Fail(Candidate, 3) == Manual
              Fail(Candidate, 1) == Failed
              Fail(Candidate, 0) rejects JobError.GaveUp
            }
          }
        }
        """;

    private const string IntrinsicsFixture = """
        module Probe.MutationIntrinsics

        pure HasPrefix(value: String, prefix: String): Boolean
          verify "prefix" { ("trulic", "tru") == true }
        {
          return value.startsWith(prefix);
        }

        pure HasSuffix(value: String, suffix: String): Boolean
          verify "suffix" { ("trulic", "lic") == true }
        {
          return value.endsWith(suffix);
        }

        pure Window(value: String, start: Integer, count: Integer): String
          verify "window" { ("trulic", 0, 3) == "tru" }
        {
          return value.slice(start, count);
        }

        pure Final(values: List<String>): Option<String>
          verify "final" { (["a", "b"]) == Some("b") }
        {
          return values.Last;
        }

        pure Unique(values: List<String>): List<String>
          verify "unique" { (["a", "a"]) == ["a"] }
        {
          return values.Distinct;
        }

        pure Joined(values: List<List<String>>): List<String>
          verify "joined" { ([["a"], ["b"]]) == ["a", "b"] }
        {
          return values.Flatten;
        }

        pure Without(values: Map<String, Integer>, key: String): Map<String, Integer>
          verify "removed" { (Map<String, Integer> { "a": 1 }, "a") == Map<String, Integer> { } }
        {
          return values.remove(key);
        }

        pure Trimmed(value: String): String
          verify "trimmed" { (" a ") == "a" }
        {
          return value.Trim;
        }

        pure Replaced(value: String, old: String): String
          verify "replaced" { ("a-b", "-") == "a+b" }
        {
          return value.replace(old, "+");
        }

        pure Glued(values: List<String>): String
          verify "glued" { (["a", "b"]) == "a,b" }
        {
          return values.join(",");
        }

        pure Same(value: String, other: String): Boolean
          verify "same" { ("a", "A") == true }
        {
          return value.equalsIgnoringCase(other);
        }

        pure SameLabel(value: String, other: Label): Boolean
          verify "same label" { (value: "a", other: "A") == true }
        {
          return value.equalsIgnoringCase(other);
        }

        pure GluedNothing(): String
          verify "nothing" { () == "" }
        {
          return [].join(",");
        }

        type Label: String
        """;

    /// <summary>
    /// The golden fixtures, each named by its snapshot file under
    /// <c>Snapshots/</c>, with the number of intrinsic replacements it derives.
    /// The count is checked before the golden, so a golden regenerated to
    /// fewer replacements cannot pass.
    /// </summary>
    public static TheoryData<string, string, int> GoldenFixtures => new()
    {
        { "operators", OperatorsFixture, 0 },
        { "rounding", RoundingFixture, 0 },
        { "rejects", RejectsFixture, 0 },
        { "table", TableFixture, 0 },
        { "transitions", TransitionsFixture, 0 },
        { "guarded", GuardedFixture, 0 },
        { "intrinsics", IntrinsicsFixture, 12 },
    };

    /// <summary>
    /// A fixture's variants match its golden, and every intrinsic replacement
    /// among them analyzes clean. The runner counts a replacement that does not
    /// as distinguished by analysis and runs no row against it, so an invalid
    /// one hides the check it was derived for (#792 review R10, R11).
    /// </summary>
    [Theory]
    [MemberData(nameof(GoldenFixtures))]
    public void Variants_MatchGolden(string fixture, string source, int intrinsicReplacements)
    {
        var module = ParseAnalysisClean(source);
        var variants = MutationVariantGenerator.Generate(module);

        var replacements = variants.Where(variant => variant.Op == MutationOp.IntrinsicCallReplacement).ToList();
        Assert.Equal(intrinsicReplacements, replacements.Count);
        foreach (var variant in replacements)
        {
            var errors = SemanticAnalyzer.Analyze([variant.Module]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            Assert.True(errors.Count == 0,
                $"`{variant.Original}` -> `{variant.Replacement}` does not analyze clean:\n  " + string.Join("\n  ", errors));
        }

        GoldenFile.AssertMatches(
            Path.Combine(SnapshotsDir, fixture + ".variants.txt"),
            Render(variants),
            $"Mutation variant drift for fixture '{fixture}'.");
    }

    /// <summary>
    /// The golden fixtures are exactly the snapshot files on disk, so a fixture
    /// dropped from <see cref="GoldenFixtures"/> fails here rather than leaving
    /// its golden and its replacement checks unread.
    /// </summary>
    [Fact]
    public void GoldenFixtures_AreTheSnapshotFilesOnDisk()
    {
        const string suffix = ".variants.txt";
        var onDisk = Directory.GetFiles(SnapshotsDir, "*" + suffix)
            .Select(path => Path.GetFileName(path)[..^suffix.Length])
            .Order(StringComparer.Ordinal)
            .ToList();
        var selected = GoldenFixtures.Select(row => (string)row[0]).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(onDisk, selected);
    }

    /// <summary>
    /// Every variant's module must actually DIFFER from the original — an
    /// identity "variant" (the <c>_ =&gt; op</c> fall-through failure class) is
    /// a program no oracle could ever distinguish, reported as a finding about
    /// the user's rows when the defect is ours.
    /// </summary>
    [Theory]
    [InlineData(OperatorsFixture)]
    [InlineData(RoundingFixture)]
    [InlineData(RejectsFixture)]
    [InlineData(TableFixture)]
    [InlineData(TransitionsFixture)]
    [InlineData(GuardedFixture)]
    [InlineData(IntrinsicsFixture)]
    public void EveryVariantModule_DiffersFromTheOriginal(string source)
    {
        var module = ParseAnalysisClean(source);
        var originalDump = AstDump.Render(module);

        var variants = MutationVariantGenerator.Generate(module);
        Assert.NotEmpty(variants);
        foreach (var variant in variants)
        {
            Assert.NotSame(module, variant.Module);
            Assert.NotEqual(originalDump, AstDump.Render(variant.Module));
        }
        // And generation itself never mutated the input: the original module
        // still dumps identically.
        Assert.Equal(originalDump, AstDump.Render(module));
    }


    [Theory]
    [InlineData(OperatorsFixture)]
    [InlineData(RoundingFixture)]
    [InlineData(RejectsFixture)]
    [InlineData(TableFixture)]
    [InlineData(TransitionsFixture)]
    [InlineData(GuardedFixture)]
    [InlineData(IntrinsicsFixture)]
    public void Generation_IsDeterministic(string source)
    {
        var module = ParseAnalysisClean(source);
        var first = Render(MutationVariantGenerator.Generate(module));
        var second = Render(MutationVariantGenerator.Generate(module));
        Assert.Equal(first, second);
    }

    [Fact]
    public void EveryVariant_CarriesAPopulatedSourceLocation()
    {
        var module = ParseAnalysisClean(OperatorsFixture);
        var variants = MutationVariantGenerator.Generate(module);
        Assert.NotEmpty(variants);
        foreach (var variant in variants)
        {
            Assert.True(variant.Location.Line >= 1, $"unpopulated line for {variant.Op}");
            Assert.True(variant.Location.Column >= 1, $"unpopulated column for {variant.Op}");
            Assert.StartsWith("Probe.MutationOperators.", variant.TargetFqn, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryCodeRootOwner_MapsToTheCompleteMutationSubjectKindPopulation()
    {
        var module = ParseAnalysisClean("""
            module Probe.MutationSubjectKinds

            error KindError { Invalid }

            type Positive: Integer
              check value > 0 rejects KindError.Invalid

            shape CheckedShape {
              Count: Integer
              check Count > 0 rejects KindError.Invalid
            }

            entity CheckedEntity {
              Id: String
              Count: Integer
              check Count > 0 rejects KindError.Invalid
            }

            pure IsPositive(value: Integer): Boolean
              verify "positive" { (1) == true }
            {
              return value > 0;
            }

            union KindState {
              Idle
              Busy

              transitions {
                Start(amount: Integer) {
                  Idle => Busy
                    check amount > 0 rejects KindError.Invalid
                }

                verify "starts" {
                  Start(Idle, 1) == KindState.Busy
                  Start(Idle, 0) rejects KindError.Invalid
                }
              }
            }
            """);
        Assert.Equal(
            new[]
            {
                MutationSubjectKind.Unknown,
                MutationSubjectKind.Function,
                MutationSubjectKind.TypeAlias,
                MutationSubjectKind.Shape,
                MutationSubjectKind.Entity,
                MutationSubjectKind.Union,
            },
            Enum.GetValues<MutationSubjectKind>());

        var byTarget = MutationVariantGenerator.Generate(module)
            .GroupBy(variant => variant.TargetFqn)
            .Select(group => (
                TargetFqn: group.Key,
                Kind: Assert.Single(group.Select(variant => variant.SubjectKind).Distinct()),
                Count: group.Count()))
            .OrderBy(entry => entry.TargetFqn, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new (string TargetFqn, MutationSubjectKind Kind, int Count)[]
            {
                ("Probe.MutationSubjectKinds.CheckedEntity", MutationSubjectKind.Entity, 2),
                ("Probe.MutationSubjectKinds.CheckedShape", MutationSubjectKind.Shape, 2),
                ("Probe.MutationSubjectKinds.IsPositive", MutationSubjectKind.Function, 1),
                ("Probe.MutationSubjectKinds.KindState", MutationSubjectKind.Union, 3),
                ("Probe.MutationSubjectKinds.Positive", MutationSubjectKind.TypeAlias, 2),
            },
            byTarget);
    }

    // ---- Harness --------------------------------------------------------------

    internal static ModuleDecl ParseAnalysisClean(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            "Mutation fixture must be analysis-clean; got:\n" + string.Join("\n", errors));
        return module;
    }

    internal static string Render(IReadOnlyList<MutationVariant> variants)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"variants: {variants.Count}");
        foreach (var v in variants)
        {
            var span = v.End is { } end
                ? $"{v.Location.Line}:{v.Location.Column}-{end.Line}:{end.Column}"
                : $"{v.Location.Line}:{v.Location.Column}-?";
            sb.AppendLine($"{v.TargetFqn} @{span} {v.Op} `{v.Original}` -> `{v.Replacement}`");
        }
        return sb.ToString();
    }
}
