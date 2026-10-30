using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The landing gate (#751, ADR-0042) over what #744 builds: a record
/// literal, a case with a payload, and a fact arrow's <c>with</c> each land
/// a value at an alias-typed field, so each owes a proof. A guard on the
/// arrow is a fact in scope, and a later fact member reads an earlier
/// member's guard through its own names (Codex 4397704914): <c>a</c> is
/// <c>Second</c> in the later member, so the earlier guard over
/// <c>First</c> proves nothing about it, and proves the member's <c>b</c>.
/// </summary>
public class TransitionLandingGateTests
{
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunModule);

    private readonly VerifyRun _run = SharedRun.Value;

    private static VerifyRun RunModule()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-transition-landing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Gate.trulic"), Module);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Module = """
        module Gate.Transitions

        error MoneyError {
          Negative
        }

        type Money: Integer
          check value >= 0 rejects MoneyError.Negative

        shape Account {
          Balance: Money
        }

        pure Open(n: Integer): Account
          verify "o" { (1) == Account { Balance: 1 } }
        {
          return Account { Balance: n };
        }

        pure OpenSafe(n: Integer): Account
          verify "o" { (1) == Account { Balance: 1 } }
          verify "z" { (-1) == Account { Balance: 0 } }
        {
          if (n >= 0) {
            return Account { Balance: n };
          }
          return Account { Balance: 0 };
        }

        union Room {
          Free
          Hold(Until: Money)

          transitions {
            init Free
            Park(n: Integer): Free => Hold(n)
            ParkSafe(n: Integer) {
              Free => Hold(n) when n >= 0
              Free => Free
            }

            verify "p" {
              Park(Free, 1) == Hold(1)
              ParkSafe(Free, 1) == Hold(1)
              ParkSafe(Free, -1) == Free
            }
          }
        }

        union Ev {
          Tick
          Reading(First: Integer, Second: Integer)
        }

        shape Meter {
          Count: Money
          Last: Money

          transitions {
            init { Count: 5, Last: 0 }
            Ev {
              Tick: _ => with { Count: Count - 1 }
              Reading { First: a, Second: b }: _ => unchanged when a < 1
              Reading { First: b, Second: a }: _ => with { Last: a - 1 }
            }

            verify "m" {
              [Ev.Reading { First: 5, Second: 7 }] is { Count: 5, Last: 6 }
              [Ev.Tick] is { Count: 4, Last: 0 }
            }
          }
        }

        shape Meter2 {
          Count: Money
          Last: Money

          transitions {
            init { Count: 0, Last: 0 }
            Ev {
              Tick: _ => with { Count: Count - 1 } when Count > 0
              Tick: _ => unchanged
              Reading { First: a, Second: b }: _ => unchanged when a < 1
              Reading { First: b, Second: a }: _ => with { Last: b - 1 }
            }

            verify "m" {
              [Ev.Reading { First: 5, Second: 7 }] is { Count: 0, Last: 4 }
              [Ev.Tick] is { Count: 0, Last: 0 }
            }
          }
        }
        """;

    [Fact]
    public void AnUnguardedLanding_InARecordACaseOrAWith_IsUnproven()
    {
        var unproven = _run.Diagnostics.Where(d => d.Code == Unproven).Select(d => d.Message).ToList();
        Assert.Equal(4, unproven.Count);
        Assert.Equal(2, unproven.Count(m => m.StartsWith("`n` may not be a valid Money", StringComparison.Ordinal)));
        Assert.Single(unproven, m => m.StartsWith("`self.Count - 1` may not be a valid Money", StringComparison.Ordinal));
        Assert.Single(unproven, m => m.StartsWith("`a - 1` may not be a valid Money: Z3 found that for a = 0", StringComparison.Ordinal));
    }

    [Fact]
    public void AGuardedLanding_IsProven_AndAnEarlierMembersGuardIsReadThroughTheLaterNames()
    {
        var landings = _run.Results.Where(r => r.Claim == ModuleVcClaim.AliasLanding).ToList();
        foreach (var guarded in new[] { "vc.landing.OpenSafe.", "vc.landing.Meter2." })
        {
            var mine = landings.Where(r => r.EntryName.StartsWith(guarded, StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(mine);
            Assert.All(mine, r => Assert.True(r.State == VerificationState.Verified, $"{r.EntryName}: {r.State} {r.Message}"));
        }
        var room = landings.Where(r => r.EntryName.StartsWith("vc.landing.Room.", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            new[] { VerificationState.Verified, VerificationState.Failed },
            room.Select(r => r.State).OrderBy(s => s).ToArray());
    }
}
