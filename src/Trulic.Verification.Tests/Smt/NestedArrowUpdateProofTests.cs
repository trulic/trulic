using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// An arrow's restated guard discharges a record check only over fields the
/// arrow gives a value or leaves as they were (Codex P1 on #1286). A field a
/// nested path rebuilds (<c>with { Home.City: city }</c>) is neither, and nor
/// is the state an inherited arrow enters: read bare, the check reads the
/// field before the update, so a guard that spells it alike proves nothing of
/// the record after it. Such a check is left to Z3, which does not read the
/// update, and stays <c>TRULIC3020</c>; its remedies spell no guard over the
/// field before. This is the rule review N3 set for a function's <c>with</c>
/// (<see cref="RestatedGuardBindingTests"/>), which one helper now owns
/// (<c>RestatedGuards.RebuiltFields</c>).
/// </summary>
public sealed class NestedArrowUpdateProofTests
{
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-nested-arrow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Homes.trulic"), Homes);
            File.WriteAllText(Path.Combine(tempDir, "Phase.trulic"), Phase);
            File.WriteAllText(Path.Combine(tempDir, "Door.trulic"), Door);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    // `Move("")` from a valid Person passes the guard and builds a Person
    // whose `Home.City` is "", which the record's guard refuses.
    private const string Homes = """
        module Na.Homes

        shape Address {
          City: String
        }

        union Phase {
          Active
          Moved
        }

        shape Person {
          Home: Address
          Tag: String
          Phase: Phase

          check Home.City != "" rejects Homeless

          transitions on Phase {
            Move(city: String) {
              Active => Moved when Home.City != "" && Tag != ""
                with { Home.City: city }
              Active => Active
            }

            verify "move" {
              Move(Person { Home: Address { City: "A" }, Tag: "t", Phase: Phase.Active }, "B") is { Phase: Phase.Moved }
              Move(Person { Home: Address { City: "A" }, Tag: "", Phase: Phase.Active }, "B") is { Phase: Phase.Active }
            }
          }
        }
        """;

    private const string Phase = """
        module Na.Phase

        error DoorError {
          Bad
        }

        union Phase {
          Open
          Shut

          transitions {
            Go {
              Open => Shut
            }

            verify "go" {
              Go(Open) == Shut
            }
          }
        }
        """;

    // `Go` from `Door { State: Open, N: 0 }` passes the arrow's check and
    // enters `Shut` with `N` 0, which the record's check refuses.
    private const string Door = """
        module Na.Door

        import Na.Phase { DoorError, Phase }

        shape Door {
          State: Phase
          N: Integer
          M: Integer

          check N > 0 || State == Phase.Open rejects Closed

          transitions on State {
            Go(j: Integer)
              check N > 0 || State == Phase.Open rejects DoorError.Bad
              with { M: j }

            verify "go" {
              Go(Door { State: Phase.Open, N: 1, M: 0 }, 0) is { State: Phase.Shut, M: 0 }
              Go(Door { State: Phase.Shut, N: 0, M: 0 }, 0) rejects DoorError.Bad
            }
          }
        }
        """;

    private static int LineIn(string source, string text) =>
        Array.FindIndex(source.Replace("\r\n", "\n").Split('\n'), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    private static VerificationResult Invariant(string entry) =>
        Assert.Single(SharedRun.Value.Results, r => r.EntryName == entry);

    private static Diagnostic UnprovenIn(string module) =>
        Assert.Single(SharedRun.Value.ModuleDiagnostics, d => d.ModuleName == module && d.Diagnostic.Code == Unproven).Diagnostic;

    [Fact]
    public void AGuardOverAFieldANestedPathRebuilds_DischargesNothing()
    {
        var result = Invariant("vc.invariant.Person.Move.0.0");
        Assert.True(result.State != VerificationState.Verified, $"{result.State}: {result.Message}");
        var error = UnprovenIn("Na.Homes");
        Assert.Equal(LineIn(Homes, "with { Home.City: city }"), error.Location.Line);
        Assert.Contains("Home.City", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The remedy does not tell the author to guard with the check
    /// over the field before the update, the guard the arrow already has.</summary>
    [Fact]
    public void ItsRemedies_SpellNoGuardOverTheFieldBefore()
    {
        var error = UnprovenIn("Na.Homes");
        Assert.DoesNotContain("`when Home.City", error.Help, StringComparison.Ordinal);
        Assert.Contains("a `when` under which `Home.City != \"\"` holds after the update", error.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOverTheStateAnInheritedArrowEnters_IsNotRestatedByTheStateBefore()
    {
        var result = Invariant("vc.invariant.Door.Go.0.0");
        Assert.True(result.State != VerificationState.Verified, $"{result.State}: {result.Message}");
        var error = UnprovenIn("Na.Door");
        Assert.Contains("the state an inherited arrow enters", error.Message, StringComparison.Ordinal);
    }
}
