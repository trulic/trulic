using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// How much a <c>rejects</c> row asserts is decided by what it WRITES, and
/// every spelling has to decide something (#589).
///
/// <para>Naming a variant and nothing else is a deliberate any-payload
/// assertion. Supplying a value pins it. The spellings below are the ones that
/// used to fall through to an unconditional <c>ctx.Pass()</c> — a row that
/// could never fail, which is the defect this work exists to remove, wearing a
/// different spelling. They were found by enumerating what still declined after
/// the payload comparison moved into the emitted types.</para>
/// </summary>
public class RejectsSpellingTests : IDisposable
{
    private readonly string _tempDir;

    public RejectsSpellingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-rejects-spelling-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ABareQualifiedVariant_AcceptsAnyPayload()
    {
        // The deliberate half of the contract, pinned so the fixes below cannot
        // narrow it: `E.Bad` supplies no payload, so any payload satisfies it.
        WriteSource("bare.trulic", """
            module Test.BareVariant

            error E {
              Bad(Why: String)
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "the variant alone" {
                (-1) rejects E.Bad
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the variant alone").State);
    }

    [Fact]
    public void AnUnqualifiedVariantName_IsPlacedThroughItsOwner()
    {
        // Analysis accepts the bare spelling and raises a rejection obligation
        // for it. The emitter could not place a one-segment name, so the row
        // passed unconditionally and the obligation was discharged by a row
        // that checked nothing.
        WriteSource("unqualified.trulic", """
            module Test.Unqualified

            error E {
              Bad(Why: String)
              Wrong
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "a variant the code never produces" {
                (-1) rejects Wrong
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    [Fact]
    public void AZeroArgumentCall_ComparesTheValueItReturns()
    {
        // A zero-field variant emits as a static member, never a factory
        // method, so a zero-argument call is always a function producing a
        // rejection — a supplied VALUE, which the row asked to pin.
        WriteSource("call.trulic", """
            module Test.ZeroArgCall

            error E {
              Bad(Why: String)
            }

            pure MakeWrong(): E
              verify "builds a different error" {
                () == E.Bad("SOMETHING ELSE")
              }
            {
              return E.Bad("SOMETHING ELSE");
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "a value the code never produces" {
                (-1) rejects MakeWrong()
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    [Fact]
    public void AnUnplaceableSpelling_RefusesRatherThanPasses()
    {
        // The residual, and the whole reason a decline exists: two visible
        // errors declare `Wrong`, so the bare name has no single owner. Picking
        // one would bind the row to a variant the author did not write. The row
        // reports Refused — CI stays green on a documented decline, and the
        // author sees the row did not decide.
        WriteSource("ambiguous.trulic", """
            module Test.Ambiguous

            error E {
              Bad(Why: String)
              Wrong
            }

            error F2 {
              Wrong
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "an ambiguous bare name" {
                (-1) rejects Wrong
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var row = Row(run, "an ambiguous bare name");
        Assert.Equal(VerificationState.Refused, row.State);
        Assert.Contains("qualify it", row.Message ?? "", StringComparison.Ordinal);
    }

    private static void AssertAnalysisClean(VerifyRun run)
    {
        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static VerificationResult Row(VerifyRun run, string nameFragment) =>
        run.Results.Single(r =>
            r.EntryName.Contains(
                nameFragment.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
