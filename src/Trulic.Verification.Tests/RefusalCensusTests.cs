using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.SmtEncodingPolicy;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The refusal census (#897): which refusals the tracked corpus reaches, how
/// often, and over how many modules.
/// </summary>
/// <remarks>
/// <para>The engine reports <see cref="VerificationState.Refused"/> as one of
/// four states and then discards it, so the census takes the same production
/// run — <see cref="VerifyRunner.RunFiles"/>, the path <c>trulic compile</c>
/// takes — over every <c>.trulic</c> file git tracks, and keeps the refusals.
/// Running this class re-takes the measurement, and the ranking below is the
/// assertion, so a corpus change that moves a count fails here rather than
/// leaving a stale table in prose.</para>
/// <para><b>Two demand channels, because an encoder gap reaches the two tiers
/// differently.</b> A module VC whose encoding fails is <c>Refused</c>. A
/// <c>verify … forall</c> claim whose encoding fails is <c>Unverified</c> with
/// <see cref="VerificationFailureReason.EncoderError"/>, and it carries
/// TRULIC3007 at <c>Error</c> severity. Counting only the first channel hid the
/// tier a universal claim over a collection lives on. Both channels are counted, both are
/// classified from the same vocabulary, and every other
/// <c>Unverified</c> reason is tallied so none of them grows unseen.</para>
/// <para><b>The population is git's, not this class's.</b> The file list comes
/// from <c>git ls-files</c>, and a tracked path missing from disk throws rather
/// than leaving the population. Every file is MEASURED or EXCLUDED with the
/// blocker that stopped it. An empty population throws: a census over no files
/// reports no refusals and reads as a corpus the encoder never refuses.</para>
/// <para><b>A unit is excluded when it produced no verdict, not when it
/// produced an error.</b> TRULIC3006, 3007, 3010, 3013, 3015, 3016 and 3018 are
/// verification OUTCOMES, emitted after discharge from the results themselves,
/// so a unit that carries one has verdicts to count. Reading every
/// <c>Error</c> as a blocker dropped those verdicts.</para>
/// <para><b>A refusal no cause places fails the census.</b>
/// <see cref="CausesMatching"/> maps a row onto the
/// <see cref="RefusalCause"/> set declared in
/// <c>src/Trulic.Verification/SmtEncodingPolicy.trulic</c>. Exactly one cause
/// must match: <see cref="EveryDemandRow_NamesExactlyOneCause"/> holds both
/// halves, so a row is neither unplaced nor placed twice.</para>
/// <para><b>A count of zero is a measurement.</b> Every declared cause carries
/// a pinned count, zeros included, and
/// <see cref="AFixtureDrivesEachCause_FromTheRealEngine"/> drives each cause
/// from a fixture module through the real engine. So a zero says the corpus
/// reaches nothing of that kind, rather than that the census cannot see
/// it.</para>
/// <para><b>Module-VC outcomes are tallied by state as well.</b> A whole-module
/// VC raises no diagnostic at any outcome, so a row that moved <c>Refused</c> to
/// <c>Failed</c> would change no refusal count and fail nothing.
/// <see cref="EveryModuleVcOutcome_CarriesAPinnedCount"/> is the half of the
/// sweep that sees such a move.</para>
/// <para><b>The pinned counts couple this suite to the whole repository.</b> A
/// probe or example added anywhere that refuses reddens
/// <c>Trulic.Verification.Tests</c>; that is the census working, and the
/// failure message names the cause whose count moved.</para>
/// <para><b>The instrument lives in this class on purpose.</b>
/// <c>HarnessAltitudeAuditTests.NoHelperStandsBetweenAClassAndAnEntryPoint</c>
/// bounds the audited project so no type but a test class reaches
/// <see cref="VerifyRunner"/>; a helper class holding the run would leave that
/// audit's per-class census reading this class as running nothing.</para>
/// <para>Running the class writes the rendered ranking to the directory named
/// by the <c>CENSUS_OUT</c> environment variable when one is set. The render is
/// a side effect of taking the census rather than a test of its own, so the
/// report and the assertions cannot disagree about which run they describe.</para>
/// </remarks>
public class RefusalCensusTests
{
    private static readonly Lazy<CorpusCensus> Taken = new(() =>
    {
        var root = RecordedProjectMetadata.RepositoryRoot;
        var census = Take(TrackedModules(root), root);
        var destination = Environment.GetEnvironmentVariable("CENSUS_OUT");
        if (!string.IsNullOrEmpty(destination) && Directory.Exists(destination))
        {
            File.WriteAllText(Path.Combine(destination, "refusal-census.md"), Render(census));
        }
        return census;
    });

    // ---- R3: the population ------------------------------------------------

    /// <summary>
    /// The population is git's answer, and every file in it is accounted for.
    /// </summary>
    /// <remarks>
    /// The two halves are derived independently: the left from
    /// <c>git ls-files</c>, the right from what the run did with each file. A
    /// file the census could not reach leaves the sum short instead of leaving
    /// the ranking quietly thinner.
    /// </remarks>
    [Fact]
    public void EveryTrackedModule_IsMeasuredOrExcludedWithItsBlocker()
    {
        var census = Taken.Value;

        Assert.Equal(census.Population.Count, census.Units.Count);
        Assert.Equal(census.Population.Count, census.Measured + census.Excluded);
        Assert.Equal(
            census.Population.OrderBy(m => m, StringComparer.Ordinal).ToList(),
            census.Units.Select(u => u.Module).OrderBy(m => m, StringComparer.Ordinal).ToList());
        Assert.All(
            census.Units.Where(u => !u.Measured),
            unit =>
            {
                Assert.False(string.IsNullOrWhiteSpace(unit.ExcludedBecause!.Label));
                Assert.DoesNotContain(" ", unit.ExcludedBecause.Label, StringComparison.Ordinal);
            });
    }

    /// <summary>
    /// The corpus is large, and a large part of it is measurable. Floors rather
    /// than exact counts: a fixture added to the repository moves both numbers,
    /// while the defect these catch — a census that stopped reaching the corpus,
    /// or an instrument that stopped measuring it — moves them to the floor.
    /// </summary>
    [Fact]
    public void ThePopulationAndTheMeasuredPart_AreBothSubstantial()
    {
        var census = Taken.Value;

        Assert.True(census.Population.Count >= 600,
            $"the tracked corpus answered {census.Population.Count} files; `git ls-files -- *.trulic` "
            + "held 682 when the census was written, so a number near zero means the population is no "
            + "longer git's.");
        Assert.True(census.Measured >= 200,
            $"only {census.Measured} of {census.Population.Count} tracked files belong to a unit "
            + "that produced a verdict; "
            + "the census was written with 258, so a collapse means the instrument stopped running the "
            + "corpus rather than that the corpus stopped verifying.");
    }

    /// <summary>
    /// An empty population fails rather than reporting a corpus that refuses
    /// nothing.
    /// </summary>
    [Fact]
    public void AnEmptyPopulation_FailsTheCensus()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Take(Array.Empty<string>(), RecordedProjectMetadata.RepositoryRoot));

        Assert.Contains("EMPTY population", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The guard is reachable through the real path too: a pattern the
    /// repository matches with nothing produces the empty list the guard
    /// refuses, so the guard is not an unreachable branch.
    /// </summary>
    [Fact]
    public void APatternTheRepositoryDoesNotMatch_ProducesTheEmptyPopulation()
    {
        var empty = TrackedModules(RecordedProjectMetadata.RepositoryRoot, "*.no-such-extension");

        Assert.Empty(empty);
    }

    /// <summary>
    /// A tracked path with no file behind it throws. Filtering it out would let
    /// a module leave the population without saying so, and the floor above
    /// bounds a mass loss rather than a handful.
    /// </summary>
    [Fact]
    public void ATrackedPathWithNoFile_FailsTheCensus()
    {
        var root = RecordedProjectMetadata.RepositoryRoot;
        var failure = Assert.Throws<InvalidOperationException>(
            () => Take(["examples/Core.trulic", "examples/NoSuchModule.trulic"], root));

        Assert.Contains("NoSuchModule.trulic", failure.Message, StringComparison.Ordinal);
    }

    // ---- R4: the classification --------------------------------------------

    /// <summary>
    /// Every demand row names exactly one cause.
    /// </summary>
    /// <remarks>
    /// Both directions in one assertion. A row no variant names is the census's
    /// own blind spot. A row two variants name is worse: the answer then depends
    /// on the order the arms are written in, which is how a non-exact `/` in a
    /// `check` clause read as an encoder gap.
    /// </remarks>
    [Fact]
    public void EveryDemandRow_NamesExactlyOneCause()
    {
        var census = Taken.Value;

        var wrong = census.AllRows
            .Select(row => (Row: row, Matches: CausesMatching(row.Reason, row.Message)))
            .Where(pair => pair.Matches.Count != 1)
            .Select(pair =>
                $"{pair.Row.Module} [{pair.Row.Channel}/{pair.Row.Reason?.ToString() ?? "no reason"}] "
                + $"{pair.Row.Entry}: {pair.Matches.Count} cause(s) "
                + $"[{string.Join(", ", pair.Matches.Select(NameOf))}] for: {pair.Row.Message}")
            .ToList();

        Assert.True(wrong.Count == 0,
            "a demand row must name exactly one `RefusalCause`:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>
    /// A message no site writes names no cause, so the null answer the census
    /// treats as a failure is one the classifier can give.
    /// </summary>
    [Fact]
    public void AMessageNoRefusalSiteWrites_NamesNoCause()
    {
        Assert.Empty(CausesMatching(
            VerificationFailureReason.RefusedOperator,
            "refused by a site this census has never read"));
    }

    /// <summary>
    /// A call the encoder could not resolve is an <c>UnencodedCall</c>, whatever
    /// the callee is named.
    /// </summary>
    /// <remarks>
    /// The member table answers for a RECEIVER's intrinsic, and a declaration
    /// the module's index resolved has no receiver. Reading the name alone would
    /// file it as a collection gap and inflate the demand #891 and #893 are read
    /// from.
    /// </remarks>
    [Theory]
    [InlineData("filter")]
    [InlineData("contains")]
    [InlineData("map")]
    [InlineData("Helper")]
    public void AnUnresolvedCallee_IsACallAndNeverAnIntrinsicMember(string callee)
    {
        var bodyless = Assert.Single(CausesMatching(
            VerificationFailureReason.RefusedOperator,
            $"refused by check-satisfiability encoder: call to `{callee}` is not encoded by the "
            + "SMT expression encoder: it has no body to inline"));
        Assert.Equal("UnencodedCall", NameOf(bodyless));

        var recursive = Assert.Single(CausesMatching(
            VerificationFailureReason.RefusedOperator,
            $"refused by check-satisfiability encoder: call to `{callee}` is recursive, and this "
            + "tier inlines a callee rather than reasoning about a fixed point, so it is not encoded"));
        Assert.Equal("UnencodedCall", NameOf(recursive));
    }

    /// <summary>
    /// The other side of the same line: a name no function of the module
    /// answers reads as its RECEIVER's gap, not as a call.
    /// </summary>
    /// <remarks>
    /// <para>The message is the one the check-satisfiability tier really
    /// writes, suffix and all — `SmtEncoder`'s module-VC fallback, reached
    /// after the module index answers no function of that name. An earlier
    /// spelling of this test dropped the suffix and called the call
    /// "resolved"; nothing resolved it, and no production site wrote that
    /// sentence.</para>
    /// <para>Routing it to the member table is exact rather than a guess:
    /// a function name is a capitalised identifier (anything else is
    /// TRULIC1001 where the function is declared) and every intrinsic member
    /// name is lower case, so a bare name the member table answers cannot also
    /// be a function this module failed to find.</para>
    /// </remarks>
    [Fact]
    public void ANameNoFunctionAnswers_ReadsAsItsReceiversGap()
    {
        var cause = Assert.Single(CausesMatching(
            VerificationFailureReason.RefusedOperator,
            "refused by check-satisfiability encoder: call to `containsKey` is not encoded by the "
            + "SMT expression encoder: no function of this module answers that name"));

        Assert.Equal("UnencodedMapMember", NameOf(cause));
    }

    /// <summary>
    /// A row two arms name is reachable, so the two-match half of
    /// <see cref="EveryDemandRow_NamesExactlyOneCause"/> can fire.
    /// </summary>
    /// <remarks>
    /// The reason arm and the civil-conversion phrase arm read different
    /// fields, so a row carrying both answers twice. No refusal site writes
    /// that pair today, and the guard exists because an overlap is exactly
    /// what let a non-exact `/` in a `check` clause read as an encoder gap.
    /// </remarks>
    [Fact]
    public void ARowTwoArmsName_MatchesTwice()
    {
        Assert.Equal(2, CausesMatching(
            VerificationFailureReason.DefectFreedomUnproven,
            "civil conversion is not linear integer arithmetic").Count);
    }

    /// <summary>
    /// Every declared cause carries an ownership, and the two sides are the ones
    /// the recommendation ranks over.
    /// </summary>
    /// <remarks>
    /// The population is read off the generated union rather than listed here,
    /// so a variant added to <c>SmtEncodingPolicy.trulic</c> without an
    /// ownership arm fails this instead of defaulting to one.
    /// </remarks>
    [Fact]
    public void EveryDeclaredCause_CarriesAnOwnership()
    {
        var owned = new[]
        {
            "OpaqueEquality",
            "StringRefinementBeyondEquality",
            "UnencodableTableColumn",
            "UnencodedCall",
            "UnencodedCapabilityInput",
            "UnencodedCollectionMember",
            "UnencodedExpressionForm",
            "UnencodedListMember",
            "UnencodedMapMember",
            "UnencodedMatchExpression",
            "UnencodedStoredElementProof",
            "UnencodedStringMember",
            "UnresolvedRejectionProducibility",
        };
        var intended = new[]
        {
            "CivilConversion",
            "DefectFreedomUnproven",
        };

        var byOwnership = DeclaredCauses()
            .GroupBy(c => NameOf(SmtEncodingPolicyFunctions.RefusalOwnershipOf(c)), StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(NameOf).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);

        Assert.Equal(2, byOwnership.Count);
        Assert.Equal(owned, byOwnership["EncoderOwned"]);
        Assert.Equal(intended, byOwnership["LanguageIntended"]);
    }

    [Theory]
    [InlineData("unknown", VerificationState.Refused, VerificationFailureReason.RejectionProducibilityUnknown)]
    [InlineData("sat", VerificationState.Verified, null)]
    [InlineData("dead", VerificationState.Failed, VerificationFailureReason.RejectionVariantDead)]
    public void RejectionProducibilityCause_DoesNotAbsorbLiveOrDeadSites(
        string site, VerificationState state, VerificationFailureReason? reason)
    {
        var source = "module CensusFixture.Rejections\nerror E { Bad }\nshape Box { Err: E }\n"
            + "private pure F(n: Integer, b: Box): Integer rejects E\n"
            + (site == "unknown" ? "" : "check " + (site == "sat" ? "n != 1" : "n == n") + " rejects E.Bad\n")
            + "{ " + (site == "dead" ? "" : "if (n == 2) { reject b.Err; } ") + "return n; }";
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(source)]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var result = Assert.Single(RunFixtureResults("Rejection" + site, source));
        Assert.Equal(("vc.reject.F.Bad", ModuleVcClaim.RejectionCompleteness, state, reason),
            (result.EntryName, result.Claim, result.State, result.Reason));
        Assert.Equal(site == "unknown" ? new[] { "UnresolvedRejectionProducibility" } : Array.Empty<string>(),
            CausesMatching(result.Reason, result.Message ?? string.Empty).Select(NameOf));
    }

    /// <summary>
    /// Each cause a fixture module drives, and what the real engine answers for
    /// it. This is what makes a corpus count of zero a measurement: the arm
    /// fires here, so a zero elsewhere says the corpus reaches nothing of that
    /// kind.
    /// </summary>
    /// <remarks>
    /// The fixtures are written to a temporary directory, never to the
    /// repository, so they stay outside the population <c>git ls-files</c>
    /// answers and move no pinned count.
    /// </remarks>
    public static TheoryData<string, string, string, string, string> CauseFixtures() => new()
    {
        {
            "ExpressionForm",
            "module CensusFixture.ExpressionForm\nshape Basket {\n  Items: List<Integer>\n  check Items[0] > 0 rejects Bad(\"bad\")\n}\n",
            "UnencodedExpressionForm", "EncoderOwned", "Refused"
        },
        {
            "StoredElement",
            "module CensusFixture.StoredElement\ntype Pos: Integer\n  check value > 0 rejects Low(\"low\")\nprivate pure F(xs: List<Integer>): List<Pos> { return xs; }\n",
            "UnencodedStoredElementProof", "EncoderOwned", "Refused"
        },
        {
            "RejectionValue",
            """
            module V.S2
            error E { Bad }
            shape Box { Err: E }
            private pure F(n: Integer, b: Box): Integer
              rejects E
            {
              if (n == 2) { reject b.Err; }
              return n;
            }
            pure G(n: Integer): Integer
              rejects E
              verify "g" {
                (0) == 0
                (2) rejects E.Bad
              }
            {
              return F(n, Box { Err: E.Bad });
            }
            """,
            "UnresolvedRejectionProducibility", "EncoderOwned", "Refused"
        },
        {
            "MapMember",
            "module CensusFixture.MapMember\n\nshape Registry {\n  Codes: Map<String, Integer>\n"
            + "  Key: String\n  check Codes.containsKey(Key) rejects \"missing\"\n}\n",
            "UnencodedMapMember", "EncoderOwned", "Refused"
        },
        {
            "ListMember",
            "module CensusFixture.ListMember\n\nshape Basket {\n  Items: List<Integer>\n"
            + "  Total: Integer\n  check Items.add(1).Length <= Total rejects \"too many\"\n}\n",
            "UnencodedListMember", "EncoderOwned", "Refused"
        },
        {
            "CollectionMember",
            "module CensusFixture.CollectionMember\n\nshape Cart {\n  Items: List<Integer>\n"
            + "  Total: Integer\n  check Items.filter(x => x > 0).Length <= Total rejects \"too many\"\n}\n",
            "UnencodedCollectionMember", "EncoderOwned", "Refused"
        },
        {
            "CapabilityInput",
            "module CensusFixture.CapabilityInput\n\ncontextual Identity(n: Integer): Integer using [Moment]\n"
            + "  verify \"concrete\" { (n: 0, Moment: \"2026-01-01T00:00:00Z\") == 0 }\n"
            + "  verify \"claim\" forall (n: Integer, at: Instant) { (n: n, Moment: at) == n }\n"
            + "{ return n; }\n",
            "UnencodedCapabilityInput", "EncoderOwned", "Refused"
        },
        {
            "StringMember",
            "module CensusFixture.StringMember\n\nshape Label {\n  Text: String\n"
            + "  check Text.startsWith(\"a\") rejects \"wrong prefix\"\n}\n",
            "UnencodedStringMember", "EncoderOwned", "Refused"
        },
        {
            "MatchNested",
            "module CensusFixture.MatchNested\n\nunion Cell {\n  One(Value: Integer)\n  Empty\n}\n\n"
            + "union Wrapper {\n  Holds(Slot: Cell)\n  Nothing\n}\n\nshape Holder {\n  W: Wrapper\n"
            + "  check match W {\n    Holds(One(v)) => v > 0\n    _ => true\n  } rejects \"nested\"\n}\n",
            "UnencodedMatchExpression", "EncoderOwned", "Refused"
        },
        {
            "Division",
            "module CensusFixture.Division\n\nshape Rate {\n  Num: Decimal\n"
            + "  check Num / 3.0 > 0.0 rejects \"not positive\"\n}\n",
            "", "", "Verified"
        },
        {
            "Product",
            "module CensusFixture.Product\n\npure Scale(x: Decimal): Boolean\n"
            + "  verify \"concrete\" { (1.5) == true }\n"
            + "  verify \"scaled\" forall (x) where x == 1.5 {\n"
            + "    (x) == true\n  }\n"
            + "  verify \"false rounding\" forall (x) where x == 1.5 {\n    (x) == false\n  }\n{\n  return x * 0.6666666666666666666666666667 > 1.0;\n}\n",
            "", "", "Verified"
        },
        {
            "LandingRounding",
            "module CensusFixture.LandingRounding\n\ntype Above: Rational\n"
            + "  check value > 1.0 rejects Low(\"too low\")\n\npure Scale(x: Decimal): Above\n"
            + "  verify \"two\" { (2.0) == 2.0 }\n{\n  if (x == 1.5) {\n"
            + "    return x * 0.6666666666666666666666666667;\n  }\n  return 2.0;\n}\n",
            "", "", "Verified"
        },
        {
            "ArrowRounding",
            // And at an arrow's update, which the record's check judges.
            "module CensusFixture.ArrowRounding\n\nunion Phase {\n  Open\n  Done\n}\n\n"
            + "error MeterError {\n  Bad\n}\n\nshape Meter {\n  State: Phase\n  N: Rational\n\n"
            + "  check N > 1.0 rejects Low(\"too low\")\n\n  transitions on State {\n"
            + "    Scale(x: Decimal): Open => Done\n      check x == 1.5 rejects MeterError.Bad\n"
            + "      with { N: x * 0.6666666666666666666666666667 }\n  }\n}\n",
            "", "", "Verified"
        },
        {
            "OpaqueEquality",
            "module CensusFixture.OpaqueEquality\n\nshape S {\n  Left: List<Integer>\n"
            + "  Right: List<Integer>\n  check Left == Right rejects \"different\"\n}\n",
            "OpaqueEquality", "EncoderOwned", "Refused"
        },
    };

    [Theory]
    [MemberData(nameof(CauseFixtures))]
    public void AFixtureDrivesEachCause_FromTheRealEngine(
        string name, string source, string expectedCause, string expectedOwnership, string expectedChannel)
    {
        if (expectedCause.Length == 0)
        {
            var results = RunFixtureResults(name, source);
            Assert.All(results, result => Assert.Null(ChannelOf(result)));
            if (name == "Product")
            {
                Assert.Equal(new[] { VerificationState.Failed, VerificationState.Verified }, results
                    .Where(VerificationStatePolicy.IsForall).Select(result => result.State).OrderBy(state => state.ToString()));
                Assert.Equal(VerificationState.Verified, Assert.Single(results, result => !VerificationStatePolicy.IsForall(result)).State);
                Assert.Equal(3, results.Count);
            }
            else if (name is "LandingRounding" or "ArrowRounding")
            {
                var claims = name == "LandingRounding"
                    ? new[] { "AliasLanding", "CheckSatisfiability", "None" }
                    : new[] { "CheckSatisfiability", "InvariantPreservation" };
                Assert.Equal(claims, results.Select(result => result.Claim.ToString()).OrderBy(claim => claim, StringComparer.Ordinal));
                Assert.Equal(claims.Length, results.Count);
                Assert.All(results, result => Assert.Equal(VerificationState.Verified, result.State));
            }
            else
            {
                Assert.Equal(VerificationState.Verified, Assert.Single(results).State);
            }
            return;
        }
        var rows = RunFixture(name, source);

        var row = Assert.Single(rows);
        var cause = Assert.Single(CausesMatching(row.Reason, row.Message));
        Assert.Equal(expectedCause, NameOf(cause));
        Assert.Equal(
            expectedOwnership,
            NameOf(SmtEncodingPolicyFunctions.RefusalOwnershipOf(cause)));
        Assert.Equal(expectedChannel, row.Channel.ToString());
    }

    /// <summary>
    /// The narrowed string cause, from a fixture: a String constraint the
    /// hybrid still cannot state Refuses, so the corpus count of zero is a
    /// measurement rather than an arm that stopped firing.
    /// </summary>
    /// <remarks>
    /// <para>The constraint is a GUARD rather than an alias refinement, and
    /// deliberately. The census reads one cause for both — the decision-table
    /// encoder writes the same sentence at each site — but a String alias also
    /// raises its own check-satisfiability VC, which refuses for a reason of
    /// its own (a bare `String` is an uninterpreted sort). A fixture that drags
    /// that row in would measure two things at once.</para>
    /// <para>What remains unmodellable is named in the message the arm reads:
    /// format and `matches`, prefix and suffix tests, ordering, cross-column
    /// comparisons. Equality, membership and `.Length` against an integer
    /// literal are modelled, which is why `examples/Core.trulic` left this
    /// cause.</para>
    /// </remarks>
    [Fact]
    public void AStringConstraintBeyondLength_IsStillRefused()
    {
        const string source =
            "module CensusFixture.StringBeyondLength\n\n"
            + "pure Route(z: String): Boolean\n"
            + "  verify \"routes\" { (\"x\") == true }\n"
            + "{\n"
            + "  if (z.startsWith(\"x\")) {\n"
            + "    return table (z) {\n"
            + "      (\"x\") => true\n"
            + "    };\n"
            + "  }\n"
            + "  return false;\n"
            + "}\n";

        var rows = RunFixture("StringBeyondLength", source);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(DemandChannel.Refused, row.Channel);
            Assert.Equal(
                "StringRefinementBeyondEquality",
                NameOf(Assert.Single(CausesMatching(row.Reason, row.Message))));
        });
    }

    /// <summary>
    /// The second channel, end to end: a <c>verify … forall</c> claim over a collection member
    /// is <c>Unverified</c> with <see cref="VerificationFailureReason.EncoderError"/>
    /// and carries TRULIC3007 at <c>Error</c>. The unit stays measured and the
    /// row is classified, so the tier #891, #893 and #894 are written for is
    /// visible to the census.
    /// </summary>
    [Fact]
    public void AForallClaimOverACollectionMember_IsCountedAsEncoderDemand()
    {
        const string source =
            "module CensusFixture.FoldProof\n\n"
            + "pure Total(xs: List<Integer>, k: Integer): Integer\n"
            + "  verify \"sums\" { ([1, 2], 0) == 3 }\n"
            + "  verify \"adding zero changes nothing\" forall (xs) { (xs, 0) == Total(xs, 0) }\n"
            + "{ return xs.fold(k, acc => x => acc + x); }\n";

        var rows = RunFixture("FoldProof", source);

        var row = Assert.Single(rows);
        Assert.Equal(DemandChannel.EncoderGapUnverified, row.Channel);
        Assert.Equal(VerificationFailureReason.EncoderError, row.Reason);
        Assert.Equal("UnencodedCollectionMember", NameOf(Assert.Single(CausesMatching(row.Reason, row.Message))));
    }

    /// <summary>
    /// A claim Z3 refuses and the sampler answers is still Z3's refusal. The
    /// row is <c>Verified</c> with a case count, and it keeps Z3's reason
    /// (#922), so the census counts it on the refused channel: the encoder
    /// work it names is the same whether or not a sample later held.
    /// </summary>
    [Fact]
    public void ASampledClaim_StillCountsZ3sRefusal_OnTheRefusedChannel()
    {
        const string source =
            "module CensusFixture.SampledHalve\n\n"
            + "pure Halve(n: Decimal): Rational\n"
            + "  verify \"concrete\" { (4.0) == 2.0 }\n"
            + "  verify \"halve identity\" forall (n, scope: SampleScope) where scope.Values == scope.Values { (n) == n / 2.0 }\n"
            + "{ return n / 2.0; }\nshape SampleScope { Values: List<Integer> }\n";

        var rows = RunFixture("SampledHalve", source);

        var row = Assert.Single(rows);
        Assert.Equal(DemandChannel.Refused, row.Channel);
        Assert.Equal("forall_Halve_halve_identity", row.Entry);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, row.Reason);
        Assert.Equal("OpaqueEquality", NameOf(Assert.Single(CausesMatching(row.Reason, row.Message))));
    }

    /// <summary>
    /// The census's known blind spot, recorded rather than hidden: a claim Z3
    /// refuses and the sampler DISPROVES reports the sampler's reason,
    /// <see cref="VerificationFailureReason.ProofDisproven"/>, so Z3's reason is
    /// lost and the row is no demand. Its message is the counterexample alone.
    /// </summary>
    [Fact]
    public void ASampledFailedClaim_LosesZ3sReason_AndIsNotCounted()
    {
        const string source =
            "module CensusFixture.SampledThird\n\n"
            + "pure Halve(n: Decimal): Rational\n"
            + "  verify \"concrete\" { (4.0) == 2.0 }\n"
            + "  verify \"a third\" forall (n, scope: SampleScope) where n > 1.0 && scope.Values == scope.Values { (n) == n / 3.0 }\n"
            + "{ return n / 2.0; }\nshape SampleScope { Values: List<Integer> }\n";

        var results = RunFixtureResults("SampledThird", source);

        var failed = Assert.Single(results, r => r.EntryName == "forall_Halve_a_third");
        Assert.Equal(VerificationState.Failed, failed.State);
        Assert.NotNull(failed.SampledCases);
        Assert.Equal(VerificationFailureReason.ProofDisproven, failed.Reason);
        Assert.DoesNotContain("Z3 refused", failed.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.Null(ChannelOf(failed));
    }

    /// <summary>
    /// A <c>verify … forall</c> claim over the handling form (a <c>match</c> over a rejecting
    /// call) refuses with the form named, on the match cause. Read as an
    /// ordinary match, a kind arm would test the success value and the binding
    /// arm would refuse as an unknown pattern.
    /// </summary>
    [Fact]
    public void AForallClaimOverTheHandlingForm_RefusesWithTheFormNamed()
    {
        const string source =
            "module CensusFixture.HandlingForm\n\n"
            + "error MathError {\n  DivideByZero\n}\n\n"
            + "pure Predecessor(n: Integer): Integer\n"
            + "  rejects MathError\n"
            + "  check n > 0 rejects MathError.DivideByZero\n"
            + "  verify \"counts down\" {\n    (4) == 3\n    (0) rejects MathError.DivideByZero\n  }\n"
            + "{\n  return n - 1;\n}\n\n"
            + "pure PredecessorOr(n: Integer): Integer\n"
            + "  verify \"handles\" {\n    (4) == 3\n    (0) == -1\n  }\n"
            + "  verify \"never below minus one\" forall (n) {\n    (n) >= -1\n  }\n"
            + "{\n  return match Predecessor(n) {\n    DivideByZero => -1\n    previous => previous\n  };\n}\n";

        var rows = RunFixture("HandlingForm", source);

        var row = Assert.Single(rows);
        Assert.Equal(DemandChannel.EncoderGapUnverified, row.Channel);
        Assert.Equal(VerificationFailureReason.EncoderError, row.Reason);
        Assert.Equal("UnencodedMatchExpression", NameOf(Assert.Single(CausesMatching(row.Reason, row.Message))));
        Assert.Contains(
            "match over `MathError` kinds and a success value of type `Integer` (a match over a "
            + "rejecting call) is not encoded by the SMT expression encoder",
            row.Message,
            StringComparison.Ordinal);
    }

    // ---- R2: the ranking ---------------------------------------------------

    /// <summary>
    /// The census itself: refusal cause, count, and distinct reaching modules,
    /// ranked by frequency. Every declared cause carries a count, so a zero is
    /// an assertion rather than an absence.
    /// </summary>
    /// <remarks>
    /// Exact counts, per AGENTS.md § Testing guidelines: an existence assertion
    /// passes while a refusal moves between causes. A corpus change that moves a
    /// count is meant to fail here — the census is a measurement the repository
    /// re-takes, not a floor.
    /// </remarks>
    [Fact]
    public void TheCensus_RanksTheCorpusDemand_ByFrequency()
    {
        var census = Taken.Value;

        var expected = new (string Cause, int Refused, int EncoderGap, int Modules)[]
        {
            ("UnencodedExpressionForm", 25, 0, 17),
            ("UnencodedStoredElementProof", 10, 0, 9),
            ("UnencodedCollectionMember", 5, 0, 5),
            ("UnencodedListMember", 4, 0, 4),
            ("UnresolvedRejectionProducibility", 3, 0, 3),
            ("UnencodedMatchExpression", 0, 2, 1),
            ("CivilConversion", 1, 0, 1),
            ("DefectFreedomUnproven", 1, 0, 1),
            ("OpaqueEquality", 1, 0, 1),
            ("UnencodableTableColumn", 1, 0, 1),
            ("UnencodedCapabilityInput", 1, 0, 1),
            // ApplyDiscount's product and Sum's sum left it: the solver reads
            // each as exact Rational arithmetic, and both prove.
            ("StringRefinementBeyondEquality", 0, 0, 0),
            ("UnencodedCall", 0, 0, 0),
            ("UnencodedMapMember", 0, 0, 0),
            ("UnencodedStringMember", 0, 0, 0),
        };

        Assert.Equal(
            expected,
            census.Ranking()
                .Select(r => (NameOf(r.Cause), r.RefusedCount, r.EncoderGapCount, r.Modules.Count))
                .ToArray());
        Assert.Equal(
            DeclaredCauses().Select(NameOf).OrderBy(n => n, StringComparer.Ordinal).ToList(),
            census.Ranking().Select(r => NameOf(r.Cause)).OrderBy(n => n, StringComparer.Ordinal).ToList());
        Assert.Equal(expected.Sum(e => e.Refused + e.EncoderGap), census.AllRows.Count);
    }

    /// <summary>
    /// The top cause, and the modules the top LANGUAGE-INTENDED cause reaches,
    /// by name. A count alone holds while a refusal migrates from one module to
    /// another, and the module list is what R2 asks for.
    /// </summary>
    [Fact]
    public void TheTopCause_ReachesTheseModules()
    {
        var census = Taken.Value;
        var top = census.Ranking()[0];

        Assert.Equal("UnencodedExpressionForm", NameOf(top.Cause));
        Assert.Equal(new[]
        {
            "src/Trulic.Compiler.Tests.E2E/probes/1517-q1-chained-elements/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-q1-mixed-receiver/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-q1-repeat/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-list-literal-box/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-list-literal-holder/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-list-stored-box/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-qualified-literal/App.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r2-exact-builder/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r2-written-empty-list/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r2-written-empty-map/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r2-written-map-branch/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r2-written-map-nested/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r2-written-map/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r3-map-set-carried/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r3-map-set-chain-carried/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r3-map-set-if/Main.trulic",
            "src/Trulic.Compiler.Tests.E2E/probes/1517-r3-map-set-mixed/Main.trulic",
        }, top.Modules.ToArray());
        var intended = census.Ranking().Single(r => NameOf(r.Cause) == "DefectFreedomUnproven");
        Assert.Equal(
            new[]
            {
                "src/Trulic.Compiler.Tests.E2E/probes/796-instant-shift-past-the-host-range/Probe.trulic",
            },
            intended.Modules.ToArray());
    }

    /// <summary>
    /// The four modules the ambiguous collection cause reaches, by name.
    /// </summary>
    /// <remarks>
    /// The #893 reading rests on WHICH three rows these are: a `contains` on a
    /// `String` and two `Reverse` on `Bytes`, none of them a `List` map or
    /// fold. The count alone holds while one of them is replaced by a genuine
    /// `List.fold` refusal, which would make the #893 decline wrong and leave
    /// every other assertion green.
    /// </remarks>
    [Fact]
    public void TheAmbiguousCollectionCause_ReachesTheseModules()
    {
        var census = Taken.Value;
        var ambiguous = census.Ranking()
            .Single(r => NameOf(r.Cause) == "UnencodedCollectionMember");

        Assert.Equal(
            new[]
            {
                "examples/Shared.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/1517-r3-map-set-both/Main.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/1517-r3-map-set-single/Main.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/961-bytes-member-in-a-shape-check/Probe.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/961-parenless-hop-in-a-check-chain/Probe.trulic",
            },
            ambiguous.Modules.ToArray());
    }

    /// <summary>
    /// The split the recommendation ranks over: only an encoder-owned refusal is
    /// a candidate for encoder work.
    /// </summary>
    [Fact]
    public void TheCorpusDemand_SplitsIntoOwnedAndIntended()
    {
        var census = Taken.Value;

        var byOwnership = census.Ranking()
            .GroupBy(r => NameOf(r.Ownership), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.RefusedCount + r.EncoderGapCount), StringComparer.Ordinal);

        Assert.Equal(2, byOwnership.Count);
        Assert.Equal(52, byOwnership["EncoderOwned"]);
        Assert.Equal(2, byOwnership["LanguageIntended"]);
        Assert.Equal(census.AllRows.Count, byOwnership.Values.Sum());
    }

    /// <summary>
    /// Every <c>Unverified</c> outcome the corpus reaches, by reason, so a
    /// second channel cannot grow unseen. `EncoderError` is the one the census
    /// counts as demand; the rest are named here so their appearance is a
    /// decision rather than an accident.
    /// </summary>
    [Fact]
    public void EveryUnverifiedOutcome_CarriesAPinnedCount()
    {
        var census = Taken.Value;

        // The population is the enum, so a reason added there joins this map
        // instead of vanishing from it.
        Assert.Equal(
            Enum.GetNames<VerificationFailureReason>().Append(NoReason)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            census.UnverifiedByReason.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray());

        Assert.Equal(
            new (string Reason, int Count)[] { (NoReason, 8), ("EncoderError", 2) },
            census.UnverifiedByReason
                .Where(kv => kv.Value > 0)
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => (kv.Key, kv.Value))
                .ToArray());

        // PatternEdge's two numeric claims now reach the existing unsupported
        // match encoder instead of an obsolete Decimal arithmetic refusal.
        Assert.Equal(2, census.UnverifiedByReason[nameof(VerificationFailureReason.EncoderError)]);
    }

    /// <summary>
    /// The schema's promise, measured: a result whose state is not
    /// <c>Verified</c> carries a <see cref="VerificationFailureReason"/> —
    /// except an executed <c>verify</c> row, which reports through
    /// <c>Actual</c> / <c>Expected</c> instead.
    /// </summary>
    /// <remarks>
    /// <para>The promise used to have three more exceptions. A claim the
    /// refusal predicate declined carried no reason at all, and neither did any
    /// claim the sampler did not verify (#897, deferred finding 1). Both
    /// paths now name one, and this is the sweep that says so over the whole
    /// tracked corpus rather than over a fixture.</para>
    /// <para>The `verify` exception is named rather than closed. A failed
    /// verify row is an EXECUTED assertion: its report is the value it got
    /// beside the value it stated, which is a different shape from a reason,
    /// and inventing one would tell a consumer that a claim the runtime
    /// answered was a claim a tier declined. The count is pinned so the
    /// exception stays a decision.</para>
    /// </remarks>
    [Fact]
    public void EveryNonVerifiedResult_CarriesAReason_ExceptAnExecutedVerifyRow()
    {
        var census = Taken.Value;

        Assert.Equal(
            new[] { "Verify" },
            census.ReasonlessByClaim.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        // 10 -> 9 in #744: probe 989's row asserting the injected transition
        // member failed when it ran; nothing is injected now, so the probe is
        // refused at analysis (TRULIC3004) and its rows no longer run.
        // +2 in #1241 (D16): probe 994 is analysis-clean now that its
        // parameter is lowercase, so its two verify rows run, and each fails
        // as written (a pattern that names `St.Cancelled` without its payload,
        // and a rejection the field guard never makes).
        Assert.Equal(21, census.ReasonlessByClaim["Verify"]);
    }

    [Fact]
    public void IntegerRangePolicy_AddsThreeVerifiedModuleObligations()
    {
        var policy = Path.Combine(RecordedProjectMetadata.RepositoryRoot,
            "src", "Trulic.Compiler", "Analysis", "IntegerRangePolicy.trulic");
        var run = VerifyRunner.RunFiles([policy]);
        Assert.DoesNotContain(run.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var obligations = run.Results.Where(result => result.Claim != ModuleVcClaim.None).ToArray();
        Assert.Equal(
            new (string State, int Count)[]
            {
                ("Failed", 0),
                ("Refused", 0),
                ("Unverified", 0),
                ("Verified", 3),
            },
            Enum.GetNames<VerificationState>().OrderBy(state => state, StringComparer.Ordinal)
                .Select(state => (state, obligations.Count(result => result.State.ToString() == state)))
                .ToArray());
    }

    [Fact]
    public void CopilotChannelFixtures_AddThreeVerifiedCheckObligations()
    {
        var count = 0;
        foreach (var kind in new[] { "error", "alias", "shape", "entity" })
        {
            var path = Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src", "Trulic.Compiler.Tests.E2E",
                "probes", $"1304-private-foreign-{kind}-channel", "Lib.trulic");
            var run = VerifyRunner.RunFiles([path]);
            Assert.NotNull(run.Analysis);
            Assert.DoesNotContain(run.Analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            var actual = run.Results.Where(result => result.Claim != ModuleVcClaim.None)
                .Select(result => (result.EntryName, result.Claim, result.State)).ToArray();
            Assert.Equal(kind == "error" ? []
                : new[] { ("vc.check.Fault", ModuleVcClaim.CheckSatisfiability, VerificationState.Verified) }, actual);
            count += actual.Length;
        }
        Assert.Equal(3, count);
    }

    [Fact]
    public void PrivateModifierFixtures_AddThreeVerifiedCheckObligations()
    {
        string[] fixtures =
        [
            "src/Trulic.Compiler.Tests/Formatting/Snapshots/private-modifier/every-kind.expected.trulic",
            "src/Trulic.Compiler.Tests/Formatting/Snapshots/private-modifier/every-kind.input.trulic",
            "src/Trulic.Compiler.Tests/Syntax/Snapshots/private-modifier.trulic",
        ];
        foreach (var fixture in fixtures)
        {
            var run = VerifyRunner.RunFiles([Path.Combine(RecordedProjectMetadata.RepositoryRoot, fixture)]);
            Assert.NotNull(run.Analysis);
            Assert.DoesNotContain(run.Analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            Assert.Equal(
                new[] { ("vc.check.Cents", ModuleVcClaim.CheckSatisfiability, VerificationState.Verified) },
                run.Results.Where(result => result.Claim != ModuleVcClaim.None)
                    .Select(result => (result.EntryName, result.Claim, result.State)).ToArray());
        }
    }

    [Fact]
    public void TransitionOutcomeFixtures_AddNineVerifiedModuleObligations()
    {
        var count = 0;
        {
            var run = VerifyRunner.RunFiles([Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src/Trulic.Compiler.Tests.E2E/probes/1277-decorator-delegated-entry-domain/Module.trulic")]);
            Assert.Equal(new[]
            {
                ("vc.arrow.Status.Go.Open.0", ModuleVcClaim.TransitionArrowReachability, VerificationState.Verified),
                ("vc.fallthrough.Status.Go.Open", ModuleVcClaim.TransitionFallthrough, VerificationState.Verified),
            }, run.Results.Where(r => r.Claim != ModuleVcClaim.None).Select(r => (r.EntryName, r.Claim, r.State)).ToArray());
            count += run.Results.Count(r => r.Claim != ModuleVcClaim.None);
        }
        {
            var run = VerifyRunner.RunFiles([Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src/Trulic.Compiler.Tests/Formatting/Snapshots/transitions-handles/facts.expected.trulic")]);
            Assert.Equal(new[]
            {
                ("vc.arrow.Order.OrderEvent.Settled.Draft.0", ModuleVcClaim.TransitionArrowReachability, VerificationState.Verified),
                ("vc.arrow.Order.OrderEvent.Settled.Draft.1", ModuleVcClaim.TransitionArrowReachability, VerificationState.Verified),
            }, run.Results.Where(r => r.Claim != ModuleVcClaim.None).Select(r => (r.EntryName, r.Claim, r.State)).ToArray());
            count += run.Results.Count(r => r.Claim != ModuleVcClaim.None);
        }
        {
            var run = VerifyRunner.RunFiles([Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src/Trulic.Compiler.Tests/Formatting/Snapshots/transitions-handles/facts.input.trulic")]);
            Assert.Equal(new[]
            {
                ("vc.arrow.Order.OrderEvent.Settled.Draft.0", ModuleVcClaim.TransitionArrowReachability, VerificationState.Verified),
                ("vc.arrow.Order.OrderEvent.Settled.Draft.1", ModuleVcClaim.TransitionArrowReachability, VerificationState.Verified),
            }, run.Results.Where(r => r.Claim != ModuleVcClaim.None).Select(r => (r.EntryName, r.Claim, r.State)).ToArray());
            count += run.Results.Count(r => r.Claim != ModuleVcClaim.None);
        }
        {
            var run = VerifyRunner.RunFiles([Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src/Trulic.Compiler.Tests/Syntax/Snapshots/union-transitions.trulic")]);
            Assert.Equal(new[]
            {
                ("vc.arrow.PostStatus.Recheck.Review.0", ModuleVcClaim.TransitionArrowReachability, VerificationState.Verified),
                ("vc.arrow.PostStatus.Recheck.Review.1", ModuleVcClaim.TransitionArrowReachability, VerificationState.Verified),
                ("vc.fallthrough.PostStatus.Recheck.Review", ModuleVcClaim.TransitionFallthrough, VerificationState.Verified),
            }, run.Results.Where(r => r.Claim != ModuleVcClaim.None).Select(r => (r.EntryName, r.Claim, r.State)).ToArray());
            count += run.Results.Count(r => r.Claim != ModuleVcClaim.None);
        }
        Assert.Equal(9, count);
    }

    /// <summary>
    /// Every whole-module VC the corpus produces, by state.
    /// </summary>
    /// <remarks>
    /// The refusal counts alone cannot see a row that moved <c>Refused</c> to
    /// <c>Failed</c>: a module VC raises no diagnostic at any outcome —
    /// `VerificationPolicy.DiagnosticFor` maps every `ModuleVc` row to
    /// `NoDiagnostic` — so such a move would change no cause count and fail
    /// nothing. This is the sweep that sees it, and it is what lets a later
    /// change say "no outcome moved" from the instrument rather than by hand.
    /// <para>The population is the four-state model read by reflection, so a
    /// state the corpus does not reach is a pinned zero rather than a missing
    /// key.</para>
    /// </remarks>
    [Fact]
    public void EveryModuleVcOutcome_CarriesAPinnedCount()
    {
        var census = Taken.Value;

        Assert.Equal(
            Enum.GetNames<VerificationState>().OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            census.ModuleVcStates.Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray());

        Assert.Equal(
            new (string State, int Count)[]
            {
                ("Verified", 416),
                ("Refused", 49),
                ("Failed", 13),
                ("Unverified", 0),
            },
            census.ModuleVcStates
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => (kv.Key, kv.Value))
                .ToArray());

        // Which ones, not just how many. A count alone holds while one failing
        // module is replaced by another, and the names are what a later
        // change reads to say no module-VC outcome moved.
        Assert.Equal(
            new[]
            {
                "src/Trulic.Compiler.Tests.E2E/RejectionRound2/r9-ctrl-dead-explicit-only/M.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-inferred-outer/Main.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-qualified-if/App.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-qualified-match/App.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/1517-r1-self-qualified-if/Main.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/1517-r3-map-set-if/Main.trulic",
                "src/Trulic.Compiler.Tests.E2E/probes/704-bare-call-foreign-rejecting-namesake/App2.trulic",
                // `Bump` rejects the imported `E`, and its callee raises `Bad`, so
                // `Bad` is live but handed on, and no row witnesses it. In probe
                // 704 the member is dead: its callee rejects nothing.
                "src/Trulic.Compiler.Tests.E2E/probes/718-namespace-using-ignores-import-list/Z.Consumer.trulic",
                // Its two error variants are each declared and never produced by
                // one of the two functions; the qualified spelling fails the same
                // two rejection VCs.
                "src/Trulic.Compiler.Tests.E2E/probes/989-bare-head-in-a-generic-payload/Probe.trulic",
            },
            census.FailedModuleVcs.ToArray());
    }

    /// <summary>
    /// Every claim the corpus reaches that Z3 refused and the sampler then ran
    /// (#922), with where it ended. A sampled <c>Verified</c> row keeps Z3's
    /// reason and counts on the refused channel; a sampled <c>Failed</c> row
    /// reports the sampler's <c>ProofDisproven</c>, loses Z3's reason, and is
    /// on no channel. The corpus holds none of that second kind: probe 716's
    /// overflow, which the sampler used to find, is Z3's counterexample now,
    /// confirmed by the run (#1261), so the claim is not sampled.
    /// </summary>
    [Fact]
    public void EverySampledClaim_IsListedWithItsChannel()
    {
        var census = Taken.Value;

        // The corpus held two sampled Verified rows, ApplyDiscount's product
        // (#910) and Sum's commuted sum (#751); both prove now that the
        // solver reads exact Rational arithmetic.
        // `ASampledClaim_StillCountsZ3sRefusal_OnTheRefusedChannel` drives the
        // sampled Verified arm from a fixture.
        Assert.Equal(
            new[]
            {
                "src/Trulic.Compiler.Tests.E2E/probes/748-capability-input-overflow-not-silently-proved/Probe.trulic forall_Identity_overflow_must_not_disappear Refused RefusedOperator Refused",
                "src/Trulic.Compiler.Tests.E2E/probes/796-instant-shift-past-the-host-range/Probe.trulic forall_Shift_shifting_by_a_non_negative_window_never_moves_back Refused DefectFreedomUnproven Refused",
                "src/Trulic.Compiler.Tests.E2E/probes/827-civil-component-of-a-date/Probe.trulic forall_YearOf_a_year_is_positive Refused RefusedOperator Refused",
            },
            census.SampledRows
                .Select(r => $"{r.Module} {r.Entry} {r.State} {r.Reason?.ToString() ?? NoReason} "
                    + (r.Channel?.ToString() ?? "none"))
                .ToArray());
    }

    /// <summary>
    /// The finding about the example corpus, not about the engine (#897): the
    /// shipped examples reach one refusal, a whole-module VC, and it is the
    /// reason the render did not move when the examples' decision tables
    /// started discharging: the file records documented claims, and a module
    /// VC is not one.
    /// <para>Two <c>forall</c> claims were refused and sampled here:
    /// ApplyDiscount's <c>amount * (1.0 - rate)</c>, which can need more
    /// places than the host holds (#910), and Sum's <c>a + b</c>, more digits
    /// (#751). The solver reads each as exact Rational arithmetic, and both prove.</para>
    /// </summary>
    [Fact]
    public void TheExampleCorpus_RefusesOneModuleVc()
    {
        var census = Taken.Value;
        var fromExamples = census.AllRows
            .Where(r => r.Module.StartsWith("examples/", StringComparison.Ordinal))
            .ToList();

        var refused = Assert.Single(fromExamples);
        Assert.StartsWith("vc.", refused.Entry, StringComparison.Ordinal);
    }

    // ---- the instrument ----------------------------------------------------

    /// <summary>The tracked <c>.trulic</c> files, as repository-relative paths.</summary>
    /// <remarks>
    /// Asked of git rather than of a directory walk. A walk answers "what is on
    /// this disk", which includes build output and excludes nothing, and it
    /// cannot certify that the set it returns is the repository's.
    /// </remarks>
    internal static IReadOnlyList<string> TrackedModules(string repositoryRoot, string pattern = "*.trulic")
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        var invocation = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        invocation.ArgumentList.Add("-C");
        invocation.ArgumentList.Add(repositoryRoot);
        invocation.ArgumentList.Add("ls-files");
        invocation.ArgumentList.Add("-z");
        invocation.ArgumentList.Add("--");
        invocation.ArgumentList.Add(pattern);

        Process started;
        try
        {
            started = Process.Start(invocation)
                ?? throw new InvalidOperationException("no process was started");
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception
                                            or InvalidOperationException
                                            or PlatformNotSupportedException)
        {
            throw new InvalidOperationException(
                "`git ls-files` could not be run, so the census population cannot be taken from the "
                + "repository: " + failure.Message);
        }

        var listing = started.StandardOutput.ReadToEnd();
        started.StandardError.ReadToEnd();
        started.WaitForExit();
        if (started.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"`git ls-files` exited {started.ExitCode}, so the census population cannot be taken "
                + "from the repository.");
        }

        return listing
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(relative => relative.Replace('\\', '/'))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Run the corpus and keep every demand row.
    /// </summary>
    /// <remarks>
    /// The unit of a run is a DIRECTORY, because that is the unit whose
    /// cross-file imports resolve. A directory whose run produces no verdict is re-run one file at
    /// a time, so a fixture that only shares a folder with a deliberately-broken
    /// one is still measured. A file is measured at most once: the per-file pass
    /// runs only where the directory pass kept nothing.
    /// </remarks>
    internal static CorpusCensus Take(IReadOnlyList<string> population, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(population);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        if (population.Count == 0)
        {
            throw new InvalidOperationException(
                "the refusal census was asked for an EMPTY population. A census over no files reports "
                + "no refusals, which reads as a corpus the encoder never refuses. "
                + "`git ls-files -- *.trulic` must answer the tracked corpus.");
        }

        foreach (var tracked in population)
        {
            if (!File.Exists(Path.Combine(repositoryRoot, tracked)))
            {
                throw new InvalidOperationException(
                    $"git tracks `{tracked}` and no file is there. Dropping it would take a module out "
                    + "of the census population without saying so.");
            }
        }

        var units = new List<CensusUnit>();
        var rows = new List<DemandRow>();
        // Seeded with every reason the enum declares, so a reason the corpus does not
        // reach is a pinned zero rather than a missing key.
        var unverified = Enum.GetNames<VerificationFailureReason>()
            .Append(NoReason)
            .ToDictionary(name => name, _ => 0, StringComparer.Ordinal);
        var moduleVcStates = Enum.GetNames<VerificationState>()
            .ToDictionary(name => name, _ => 0, StringComparer.Ordinal);
        // Every non-Verified result carrying NO reason, by the claim kind that
        // produced it. The schema promises a reason on each of these, so an
        // entry here is an exception to a published contract and the census is
        // where it is counted rather than assumed away (#897).
        var reasonless = new Dictionary<string, int>(StringComparer.Ordinal);
        // The modules whose module VCs FAILED. A count alone says two rows moved
        // nowhere; the names say which two, so a substitution that keeps the
        // count is visible (#897 recheck, N8).
        var failedModuleVcs = new SortedSet<string>(StringComparer.Ordinal);
        // Every claim Z3 refused and the sampler then ran (#922), with the state
        // and reason it ended in. Only a sampled Verified row keeps Z3's reason;
        // the list is what shows which rows the refused channel cannot see.
        var sampled = new List<SampledRow>();

        void Keep(VerifyRun run)
        {
            foreach (var result in run.Results)
            {
                // A whole-module VC raises no diagnostic at any outcome
                // (`VerificationPolicy.DiagnosticFor` maps every ModuleVc row to
                // NoDiagnostic), so a row that moved `Refused` to `Failed` would
                // change no refusal count and fail no test. Tallying the module-VC
                // rows by state is what lets the census see such a move.
                if (result.Claim != ModuleVcClaim.None)
                {
                    var state = result.State.ToString();
                    moduleVcStates[state] = moduleVcStates.GetValueOrDefault(state) + 1;
                    if (result.State == VerificationState.Failed)
                    {
                        failedModuleVcs.Add(Relative(repositoryRoot, result.SourceFile));
                    }
                }

                if (result.State == VerificationState.Unverified)
                {
                    var key = result.Reason?.ToString() ?? NoReason;
                    unverified[key] = unverified.GetValueOrDefault(key) + 1;
                }

                if (result.State != VerificationState.Verified && result.Reason is null)
                {
                    var claim = NameOf(VerificationStatePolicy.ClaimKindOf(result));
                    reasonless[claim] = reasonless.GetValueOrDefault(claim) + 1;
                }

                if (result.SampledCases is not null)
                {
                    sampled.Add(new SampledRow(
                        Relative(repositoryRoot, result.SourceFile), result.EntryName,
                        result.State, result.Reason, ChannelOf(result)));
                }

                var channel = ChannelOf(result);
                if (channel is null) continue;

                rows.Add(new DemandRow(
                    channel.Value, Relative(repositoryRoot, result.SourceFile), result.EntryName,
                    result.Reason, result.Message ?? string.Empty));
            }
        }

        foreach (var directory in population
            .GroupBy(DirectoryOf, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var members = directory.OrderBy(m => m, StringComparer.Ordinal).ToList();
            var (run, blocker) = Attempt(
                members.Select(m => Path.Combine(repositoryRoot, m)).ToList());

            if (blocker is null)
            {
                foreach (var member in members) units.Add(new CensusUnit(member, null));
                Keep(run!);
                continue;
            }

            if (members.Count == 1)
            {
                units.Add(new CensusUnit(members[0], blocker));
                continue;
            }

            foreach (var member in members)
            {
                var (single, singleBlocker) = Attempt(new[] { Path.Combine(repositoryRoot, member) });
                units.Add(new CensusUnit(member, singleBlocker));
                if (singleBlocker is null) Keep(single!);
            }
        }

        return new CorpusCensus(
            population, units, rows, unverified, reasonless, moduleVcStates, failedModuleVcs.ToList(),
            sampled.OrderBy(r => r.Module, StringComparer.Ordinal).ThenBy(r => r.Entry, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Run one unit, returning either its results or the blocker that left it
    /// with none.
    /// </summary>
    /// <remarks>
    /// A unit is excluded when it produced NO verdict, which is the state the
    /// census cannot count. That is not the same as "reported an error": the
    /// verification-outcome diagnostics are emitted after discharge from the
    /// results, so a unit carrying TRULIC3007 has verdicts. Reading every
    /// <c>Error</c> as a blocker discarded them. A throw is recorded the same
    /// way: the census must not turn a crashed unit into a silent zero.
    /// </remarks>
    private static (VerifyRun? Run, Blocker? Blocker) Attempt(IReadOnlyList<string> paths)
    {
        try
        {
            var run = VerifyRunner.RunFiles(paths);
            if (run.Results.Count > 0) return (run, null);

            var error = run.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            return (null, error is null
                ? new Blocker("NoVerdict", "the run produced no verification result")
                : new Blocker(error.Code, Flatten(error.Message)));
        }
#pragma warning disable CA1031 // A unit that throws is recorded, not rethrown: one broken fixture cannot end the census.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return (null, new Blocker(failure.GetType().Name, Flatten(failure.Message)));
        }
    }

    [Theory]
    [InlineData("implicit stored-container landing into `Pos` requires an element proof the encoder cannot express\nconstruct each checked element explicitly, proving its checks or handling its rejection before storing the container", VerificationFailureReason.RefusedOperator, true)]
    [InlineData("implicit stored-container landing into `Pos` requires an element proof the encoder cannot express\nconstruct each checked element explicitly, proving its checks or handling its rejection before storing the container", VerificationFailureReason.EncoderError, false)]
    [InlineData("implicit stored-container landing into `` requires an element proof the encoder cannot express\nconstruct each checked element explicitly, proving its checks or handling its rejection before storing the container", VerificationFailureReason.RefusedOperator, false)]
    [InlineData("implicit stored-container landing into `Pos` requires an element proof the encoder cannot express extra", VerificationFailureReason.RefusedOperator, false)]
    [InlineData("stored-container landing into `Pos` requires an element proof the encoder cannot express\nconstruct each checked element explicitly, proving its checks or handling its rejection before storing the container", VerificationFailureReason.RefusedOperator, false)]
    public void StoredElementCause_RequiresCanonicalMessageAndReason(string message, VerificationFailureReason reason, bool matches)
    {
        Assert.Equal(matches ? new[] { "UnencodedStoredElementProof" } : Array.Empty<string>(),
            CausesMatching(reason, message).Select(NameOf));
    }

    /// <summary>
    /// Every declared cause a row matches. Exactly one is the contract, and
    /// <see cref="EveryDemandRow_NamesExactlyOneCause"/> holds it, so the answer
    /// never depends on the order these arms are written in.
    /// </summary>
    /// <remarks>
    /// Each arm reads what the refusing SITE owns, so the classification follows
    /// the engine rather than restating it. The member arms go further and ask
    /// <see cref="IntrinsicReceivers.CarriersOf"/> which receiver kinds carry
    /// the member, so the split between a map gap, a list gap and a string gap
    /// is the compiler's own table rather than a list kept here. A member more
    /// than one kind carries names no receiver, and the census says so rather
    /// than picking one: the encoder's message names the member, not the type it
    /// was called on.
    /// </remarks>
    internal static IReadOnlyList<RefusalCause> CausesMatching(
        VerificationFailureReason? reason, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var matched = new List<RefusalCause>();

        const string storedPrefix = "implicit stored-container landing into `";
        const string storedSuffix = "` requires an element proof the encoder cannot express\nconstruct each checked element explicitly, proving its checks or handling its rejection before storing the container";
        if (reason == VerificationFailureReason.RefusedOperator
            && message.StartsWith(storedPrefix, StringComparison.Ordinal)
            && message.EndsWith(storedSuffix, StringComparison.Ordinal)
            && message.Length > storedPrefix.Length + storedSuffix.Length
            && !message[storedPrefix.Length..^storedSuffix.Length].Contains('`'))
            matched.Add(RefusalCause.UnencodedStoredElementProof);

        if (reason == VerificationFailureReason.RejectionProducibilityUnknown)
            matched.Add(RefusalCause.UnresolvedRejectionProducibility);

        if (reason == VerificationFailureReason.DefectFreedomUnproven)
            matched.Add(RefusalCause.DefectFreedomUnproven);

        if (reason == VerificationFailureReason.EqualityInexpressible
            && message.Contains("has no declared equality the SMT encoder can expand", StringComparison.Ordinal))
        {
            matched.Add(RefusalCause.OpaqueEquality);
        }

        if (message.Contains("civil conversion is not linear integer arithmetic", StringComparison.Ordinal))
            matched.Add(RefusalCause.CivilConversion);

        if (message.Contains("table columns could not be resolved to encodable types", StringComparison.Ordinal))
            matched.Add(RefusalCause.UnencodableTableColumn);

        if (message.Contains("capability-bearing verify rows are not encoded", StringComparison.Ordinal))
            matched.Add(RefusalCause.UnencodedCapabilityInput);

        if (message.Contains("cannot be modeled by the string-hybrid solver", StringComparison.Ordinal))
            matched.Add(RefusalCause.StringRefinementBeyondEquality);

        // A call the encoder could not RESOLVE is never an intrinsic member, so
        // the member table is not asked about it. Without this an imported pure
        // function named `map`, `filter` or `contains` would read as a
        // collection gap, and the census's own note about an unnamed receiver
        // would silently widen to out-of-module functions.
        if (CalleeNamedIn(message) is { } callee)
        {
            matched.Add(UnresolvedCallee(message) ? RefusalCause.UnencodedCall : CalleeCause(callee));
        }

        // A member the encoder refuses BY NAME, whichever way it is reached
        // (#729): `xs.Reverse` is a value since #1249, so it arrives here as
        // a projection rather than as a member call. The table is the
        // encoder's own, so a name it gains is classified with no edit here.
        foreach (var (member, refusal) in global::Trulic.Verification.Smt.SmtExprEncoder.NameKeyedRefusals)
        {
            if (message.Contains($"`{member}` is refused: {refusal}", StringComparison.Ordinal))
                matched.Add(CalleeCause(member));
        }

        // Every `match` form the encoder still declines opens with the construct
        // and the position — "match arm …" or "match over `U` …" — so two
        // markers cover the pattern, payload, body, domain and variant-list
        // refusals without listing each sentence here. Narrower than the bare
        // word: a refusal that merely MENTIONS a match must redden
        // `EveryDemandRow_NamesExactlyOneCause` rather than land here.
        if ((message.Contains("match arm", StringComparison.Ordinal)
                || message.Contains("match over `", StringComparison.Ordinal))
            && message.Contains("is not encoded by the SMT expression encoder", StringComparison.Ordinal))
        {
            matched.Add(RefusalCause.UnencodedMatchExpression);
        }

        if (message.Contains("expression form `", StringComparison.Ordinal)
            && message.Contains(" is not encoded", StringComparison.Ordinal))
        {
            matched.Add(RefusalCause.UnencodedExpressionForm);
        }

        return matched;
    }

    /// <summary>
    /// The callee an unencodable-call message names, or null. The two tiers
    /// write two sentences for the one construct — the module-VC tier
    /// "call to `x` is not encoded" from <c>SmtExprEncoder</c>'s default arm,
    /// the Z3 claim tier "member call `x` is not encoded" from
    /// <c>SmtEncoder</c>'s — so both are read here.
    /// </summary>
    private static string? CalleeNamedIn(string message)
    {
        foreach (var prefix in new[] { "call to `", "member call `" })
        {
            var start = message.IndexOf(prefix, StringComparison.Ordinal);
            if (start < 0) continue;
            var from = start + prefix.Length;
            var end = message.IndexOf('`', from);
            if (end < 0) continue;
            if (message.AsSpan(end).Contains(" is not encoded", StringComparison.Ordinal))
            {
                return message[from..end];
            }
        }
        return null;
    }

    /// <summary>
    /// Whether the encoder named a callee it could not RESOLVE, rather than one
    /// it resolved and could not state.
    /// </summary>
    /// <remarks>
    /// <para>Two of the inliner's three reasons: a callee the module's own index
    /// RESOLVED and could not inline — no body, or recursion. Each is a property
    /// of that declaration, so the intrinsic member table has nothing to say
    /// about it.</para>
    /// <para>The third reason, a name no function of the module answers, is NOT
    /// here. A collection intrinsic and an imported function both arrive at it
    /// as a bare call, so the member table stays the best available reading and
    /// its documented ambiguity is where that limit is stated.</para>
    /// </remarks>
    private static bool UnresolvedCallee(string message) =>
        message.Contains("it has no body to inline", StringComparison.Ordinal)
        || message.Contains("is recursive, and this tier inlines a callee", StringComparison.Ordinal);

    /// <summary>
    /// The cause an unencodable call names, from the receiver kinds the
    /// compiler's own table says carry the callee as an intrinsic member.
    /// </summary>
    private static RefusalCause CalleeCause(string member)
    {
        var carriers = IntrinsicReceivers.CarriersOf(member)
            .Where(kind => kind is "String" or "List" or "Map")
            .ToList();

        return carriers switch
        {
            ["Map"] => RefusalCause.UnencodedMapMember,
            ["List"] => RefusalCause.UnencodedListMember,
            ["String"] => RefusalCause.UnencodedStringMember,
            { Count: > 1 } => RefusalCause.UnencodedCollectionMember,
            _ => RefusalCause.UnencodedCall,
        };
    }

    /// <summary>
    /// The one cause a row names, or null when no arm matches.
    /// <see cref="EveryDemandRow_NamesExactlyOneCause"/> holds that the answer
    /// is never a choice between two.
    /// </summary>
    private static RefusalCause? SoleCauseOf(DemandRow row)
    {
        var matched = CausesMatching(row.Reason, row.Message);
        return matched.Count == 0 ? null : matched[0];
    }

    /// <summary>What the tally calls an outcome that names no reason.</summary>
    private const string NoReason = "(no reason)";

    /// <summary>The variant name a union value carries.</summary>
    internal static string NameOf(object variant)
    {
        ArgumentNullException.ThrowIfNull(variant);
        return variant.GetType().Name;
    }

    /// <summary>
    /// Every variant <see cref="RefusalCause"/> declares, read off the generated
    /// type rather than listed here.
    /// </summary>
    internal static IReadOnlyList<RefusalCause> DeclaredCauses() =>
        typeof(RefusalCause.Variants)
            .GetNestedTypes()
            .Select(variant => (RefusalCause)Activator.CreateInstance(variant)!)
            .OrderBy(NameOf, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The demand channel a result belongs to, or null when it is no demand.
    /// The corpus run and the fixtures read this one switch, so a fixture
    /// measures the census's own classification.
    /// </summary>
    /// <remarks>
    /// A sampled <c>Verified</c> row is Z3's refusal answered by the sampler
    /// (#922): it keeps Z3's reason, and it counts on the refused channel. A
    /// sampled <c>Failed</c> row reports the sampler's
    /// <see cref="VerificationFailureReason.ProofDisproven"/> instead, so Z3's
    /// reason is lost and it is not counted;
    /// <see cref="ASampledFailedClaim_LosesZ3sReason_AndIsNotCounted"/> pins
    /// that gap.
    /// </remarks>
    internal static DemandChannel? ChannelOf(VerificationResult result) => result switch
    {
        { State: VerificationState.Refused } => DemandChannel.Refused,
        { State: VerificationState.Verified, SampledCases: not null, Reason: not null } => DemandChannel.Refused,
        { State: VerificationState.Unverified, Reason: VerificationFailureReason.EncoderError }
            => DemandChannel.EncoderGapUnverified,
        _ => null,
    };

    /// <summary>
    /// Run one fixture module through the real engine, outside the tracked
    /// population, and return its demand rows.
    /// </summary>
    private static List<DemandRow> RunFixture(string name, string source) =>
        RunFixtureResults(name, source)
            .Select(r => (Result: r, Channel: ChannelOf(r)))
            .Where(pair => pair.Channel is not null)
            .Select(pair => new DemandRow(
                pair.Channel!.Value, name, pair.Result.EntryName, pair.Result.Reason,
                pair.Result.Message ?? string.Empty))
            .ToList();

    /// <summary>
    /// Run one fixture module through the real engine, outside the tracked
    /// population, and return every result row.
    /// </summary>
    private static IReadOnlyList<VerificationResult> RunFixtureResults(string name, string source)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "trulic-census-fixture-" + name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, name + ".trulic");
            File.WriteAllText(file, source.ReplaceLineEndings("\n"));

            var run = VerifyRunner.RunFiles([file]);
            Assert.True(run.Results.Count > 0,
                $"the {name} fixture produced no verdict, so it pins nothing:\n  "
                + string.Join("\n  ", run.Diagnostics.Select(d => d.Code + " " + d.Message)));

            return run.Results;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>The ranking, its population, and its exclusions, as Markdown.</summary>
    private static string Render(CorpusCensus census)
    {
        var text = new StringBuilder(census.RenderMarkdown());

        text.Append("\n## Reaching modules\n\n");
        foreach (var rank in census.Ranking().Where(r => r.Modules.Count > 0))
        {
            text.Append(CultureInfo.InvariantCulture,
                $"### {NameOf(rank.Cause)} — {rank.RefusedCount} refused, {rank.EncoderGapCount} encoder gap\n\n");
            foreach (var module in rank.Modules) text.Append(CultureInfo.InvariantCulture, $"- `{module}`\n");
            text.Append('\n');
        }

        text.Append("## Module-VC outcomes, by state\n\n");
        foreach (var entry in census.ModuleVcStates
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"- `{entry.Key}` — {entry.Value}\n");
        }

        text.Append('\n');
        foreach (var module in census.FailedModuleVcs)
        {
            text.Append(CultureInfo.InvariantCulture, $"- failed in `{module}`\n");
        }

        text.Append("\n## Unverified outcomes, by reason\n\n");
        foreach (var entry in census.UnverifiedByReason
            .Where(kv => kv.Value > 0)
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"- `{entry.Key}` — {entry.Value}\n");
        }

        text.Append("\n## Excluded units, by blocker\n\n");
        foreach (var group in census.Units
            .Where(u => !u.Measured)
            .GroupBy(u => u.ExcludedBecause!.Label, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"- `{group.Key}` — {group.Count()} file(s)\n");
        }

        return text.ToString();
    }

    private static string DirectoryOf(string relative)
    {
        var cut = relative.LastIndexOf('/');
        return cut < 0 ? string.Empty : relative[..cut];
    }

    private static string Relative(string repositoryRoot, string sourceFile)
    {
        if (string.IsNullOrEmpty(sourceFile)) return "(unattributed)";
        return Path.IsPathRooted(sourceFile)
            ? Path.GetRelativePath(repositoryRoot, sourceFile).Replace('\\', '/')
            : sourceFile.Replace('\\', '/');
    }

    private static string Flatten(string text) =>
        text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

    /// <summary>Which tier a demand row came from.</summary>
    internal enum DemandChannel
    {
        /// <summary>A module VC the encoder refused.</summary>
        Refused,

        /// <summary>
        /// A <c>verify … forall</c> claim the encoder could not translate, reported
        /// <c>Unverified</c> with <see cref="VerificationFailureReason.EncoderError"/>.
        /// </summary>
        EncoderGapUnverified,
    }

    /// <summary>What left a unit with no verdict.</summary>
    /// <param name="Label">
    /// The diagnostic code, or the exception type, or <c>NoVerdict</c>. One
    /// token, so the histogram groups on it without splitting the detail text.
    /// </param>
    /// <param name="Detail">The message behind the label.</param>
    internal sealed record Blocker(string Label, string Detail);

    /// <summary>One tracked file and what the census did with it.</summary>
    internal sealed record CensusUnit(string Module, Blocker? ExcludedBecause)
    {
        public bool Measured => ExcludedBecause is null;
    }

    /// <summary>One obligation the encoder could not close.</summary>
    internal sealed record DemandRow(
        DemandChannel Channel, string Module, string Entry,
        VerificationFailureReason? Reason, string Message);

    /// <summary>One line of the ranking.</summary>
    internal sealed record CensusRank(
        RefusalCause Cause,
        RefusalOwnership Ownership,
        int RefusedCount,
        int EncoderGapCount,
        IReadOnlyList<string> Modules);

    /// <summary>A claim the sampler ran after Z3 refused it (#922).</summary>
    internal sealed record SampledRow(
        string Module, string Entry, VerificationState State, VerificationFailureReason? Reason,
        DemandChannel? Channel);

    /// <summary>What the corpus was refused, and over which population.</summary>
    internal sealed record CorpusCensus(
        IReadOnlyList<string> Population,
        IReadOnlyList<CensusUnit> Units,
        IReadOnlyList<DemandRow> AllRows,
        IReadOnlyDictionary<string, int> UnverifiedByReason,
        IReadOnlyDictionary<string, int> ReasonlessByClaim,
        IReadOnlyDictionary<string, int> ModuleVcStates,
        IReadOnlyList<string> FailedModuleVcs,
        IReadOnlyList<SampledRow> SampledRows)
    {
        public int Measured => Units.Count(u => u.Measured);

        public int Excluded => Units.Count(u => !u.Measured);

        /// <summary>
        /// Every declared cause with the rows it holds, most frequent first.
        /// Ties break on the cause name so the ranking is an order, not a set.
        /// A cause the corpus does not reach stays in the table at zero, because
        /// the zero is what the recommendation reads.
        /// </summary>
        public IReadOnlyList<CensusRank> Ranking()
        {
            var byCause = AllRows
                .Select(row => (Row: row, Cause: SoleCauseOf(row)))
                .Where(pair => pair.Cause is not null)
                .GroupBy(pair => NameOf(pair.Cause!), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(pair => pair.Row).ToList(), StringComparer.Ordinal);

            return DeclaredCauses()
                .Select(cause =>
                {
                    var held = byCause.GetValueOrDefault(NameOf(cause)) ?? [];
                    return new CensusRank(
                        cause,
                        SmtEncodingPolicyFunctions.RefusalOwnershipOf(cause),
                        held.Count(r => r.Channel == DemandChannel.Refused),
                        held.Count(r => r.Channel == DemandChannel.EncoderGapUnverified),
                        held.Select(r => r.Module).Distinct(StringComparer.Ordinal)
                            .OrderBy(m => m, StringComparer.Ordinal).ToList());
                })
                .OrderByDescending(r => r.RefusedCount + r.EncoderGapCount)
                .ThenBy(r => NameOf(r.Cause), StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The ranking and the population it was taken over, as Markdown.</summary>
        public string RenderMarkdown()
        {
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture,
                $"Population: {Population.Count} tracked `.trulic` files — {Measured} measured, {Excluded} excluded.\n\n");
            text.Append("| Rank | Refusal cause | Ownership | Refused | Encoder gap | Reaching modules |\n");
            text.Append("|---|---|---|---|---|---|\n");
            var rank = 0;
            foreach (var line in Ranking())
            {
                rank++;
                text.Append(CultureInfo.InvariantCulture,
                    $"| {rank} | `{NameOf(line.Cause)}` | {NameOf(line.Ownership)} | {line.RefusedCount} "
                    + $"| {line.EncoderGapCount} | {line.Modules.Count} |\n");
            }
            text.Append(CultureInfo.InvariantCulture,
                $"\nTotal demand rows: {AllRows.Count}.\n\n");
            return text.ToString();
        }
    }
}
