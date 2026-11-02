using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// #620 touches this tier because <c>UfcsRewriter</c> runs on the symbol-less
/// path VC generation and logic hashing share (<c>ModuleVcGenerator</c> does
/// its own rewrite): making an alias-typed <c>match</c> subject resolve to the
/// union it renames gives the subject one <c>.Value</c> unwrap per alias hop
/// and its arms the <c>Union.Variants.Variant</c> qualification a DIRECT union
/// subject already had. This suite pins both halves of the consequence, at the
/// only tier where the encoding, the emitted code and the answer are checked
/// against each other (parse → analyze → emit → Roslyn → execute, from source
/// on disk).
/// <list type="bullet">
///   <item>The verify rows of an alias-typed union match now EXECUTE and agree
///   — before #620 the module did not compile, so <c>VerifyRunner</c> aborted
///   before any row ran and this tier said nothing at all. Paired with a
///   differential twin whose expectation is wrong, so a green row means the arm
///   selected, not that the row was skipped.</item>
///   <item>The match-exhaustiveness-under-guards CLAIM SURFACE is unmoved: its
///   sort gate admits integer / decimal subjects only, so a union — aliased or
///   not — yields no obligation, while an alias over an INTEGER still does.
///   Asserted in both directions, because "the fix generated no new VCs" is
///   worth nothing without the control that the generator fires at all.</item>
/// </list>
/// </summary>
public class AliasSubjectMatchPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public AliasSubjectMatchPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-alias-subject-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    // -----------------------------------------------------------------------
    // The rows execute, and their answers are the arms' answers.
    // -----------------------------------------------------------------------

    /// <summary>
    /// The run's errors are exactly the untaken outcomes listed (TRULIC3005,
    /// #302): the fixture leaves them untaken on purpose.
    /// </summary>
    private static void AssertErrorsAreTheUntakenOutcomes(VerifyRun run, params string[] untaken) =>
        Assert.Equal(
            untaken,
            run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}"));

    [Fact]
    public void AliasTypedUnionMatch_RunsEveryRow_AndAllAgree()
    {
        WriteSource("total.trulic", """
            module Test.AliasTotal

            union Status {
              Draft
              Active(Level: Integer)
            }

            type StatusAlias: Status
            type StatusAlias2: Status

            pure Weigh(s: StatusAlias): Integer
              verify "draft" {
                (Status.Draft) == 0
              }
              verify "active carries its payload" {
                (Status.Active(4)) == 4
              }
            {
              return match s {
                Draft => 0
                Active(k) => k
              };
            }

            pure Qualified(s: StatusAlias2): Integer
              verify "qualified draft" {
                (Status.Draft) == 7
              }
              verify "qualified other" {
                (Status.Active(1)) == 8
              }
            {
              return match s {
                Status.Draft => 7
                _ => 8
              };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // Four rows, all executed, all green — counted, not merely "contains".
        Assert.Equal(4, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.Equal(4, run.Results.Count(r =>
            r.Claim == ModuleVcClaim.None && r.State == VerificationState.Verified));
        Assert.DoesNotContain(run.Results, r => r.State == VerificationState.Failed);
    }

    [Fact]
    public void AliasTypedUnionMatch_WithAWrongExpectation_ReportsFailed()
    {
        // The differential twin: identical module, one expectation changed to
        // the value the OTHER arm produces. A green here would mean the rows
        // were never really running the alias-typed match.
        WriteSource("wrong.trulic", """
            module Test.AliasWrong

            union Status {
              Draft
              Active(Level: Integer)
            }

            type StatusAlias: Status

            pure Weigh(s: StatusAlias): Integer
              verify "draft" {
                (Status.Draft) == 0
              }
              verify "active carries its payload" {
                (Status.Active(4)) == 0
              }
            {
              return match s {
                Draft => 0
                Active(k) => k
              };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (20,5): Weigh: arm `Active(k) => k` (line 20) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested");
        Assert.Equal(1, run.Results.Count(r =>
            r.Claim == ModuleVcClaim.None && r.State == VerificationState.Failed));
        Assert.Equal(1, run.Results.Count(r =>
            r.Claim == ModuleVcClaim.None && r.State == VerificationState.Verified));
    }

    // -----------------------------------------------------------------------
    // The claim surface is unmoved — asserted in both directions.
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasTypedUnionSubject_YieldsNoExhaustivenessObligation()
    {
        // The generator's sort gate admits Integer / Decimal subjects only, so
        // resolving the alias to a UNION adds no obligation. Without the
        // control below this assertion would also pass if the generator had
        // stopped working entirely.
        WriteSource("union.trulic", """
            module Test.AliasUnionGuarded

            union Status {
              Draft
              Active(Level: Integer)
            }

            type StatusAlias: Status

            pure Keep(xs: List<Integer>, s: StatusAlias): List<Integer>
              verify "keeps" {
                ([1, 2], Status.Draft) == [1, 2]
              }
            {
              return xs.filter(x => match s {
                Draft => true
                _ => false
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (17,5): Keep: arm `_ => false` (line 17) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested");
        Assert.Empty(run.Results
            .Where(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards)
            .ToList());
    }

    [Fact]
    public void AliasOverAnInteger_StillYieldsTheExhaustivenessObligation()
    {
        // The control for the assertion above: an alias resolves through its
        // chain to `Integer`, the sort gate admits it, and the guards leave
        // `n == 0` uncovered. TRULIC2097 leaves the match to the proof (#605),
        // in a lambda body as outside one (#610).
        WriteSource("integer.trulic", """
            module Test.AliasIntegerGuarded

            type Level: Integer

            pure Keep(xs: List<Integer>, n: Level): List<Integer>
              verify "keeps everything when n is positive" {
                ([1, 2], 3) == [1, 2]
              }
            {
              return xs.filter(x => match n {
                _ when n > 0 => true,
                _ when n < 0 => false,
              });
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        var matchVc = run.Results.Single(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Failed, matchVc.State);
        Assert.Equal(VerificationFailureReason.MatchInputUncovered, matchVc.Reason);
    }

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
