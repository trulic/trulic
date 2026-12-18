using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Contract Rejection Obligations fail the build (#859). The severity flip in
/// <c>ContractValidator</c> is only half the claim — this is the half a user
/// experiences: <c>trulic compile</c> exits non-zero on a rule that declares a
/// rejection kind no <c>verify</c> row produces, and the undemonstrated
/// contract does not ship.
/// <para>
/// The obligation shipped as a warning for four releases behind tests that
/// asserted only that <c>TRULIC3002</c> appeared. An exit code is what those
/// tests could not see.
/// </para>
/// </summary>
[Collection("CliConsole")]
public sealed class RejectionObligationExitCodeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-3002-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// A converting rule declaring both daylight-saving rejection kinds and
    /// supplying neither row — the fixture #859 measured exiting 0 three times.
    /// </summary>
    internal const string Undemonstrated = """
        module Test.Billing

        pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant
          rejects DaylightSavingFault
        {
          return local.at(zone)

          verify "a label a zone names one instant for" {
            (LocalDateTime("2026-06-11T02:30:00"), Zone.Of("Europe/Stockholm")) == Instant("2026-06-11T00:30:00Z")
          }
        }
        """;

    /// <summary>The same rule with both rows supplied.</summary>
    private const string Demonstrated = """
        module Test.Billing

        pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant
          rejects DaylightSavingFault
        {
          return local.at(zone)

          verify "a label a zone names one instant for" {
            (LocalDateTime("2026-06-11T02:30:00"), Zone.Of("Europe/Stockholm")) == Instant("2026-06-11T00:30:00Z")
            (LocalDateTime("2026-03-29T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.SkippedByDaylightSaving
            (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.AmbiguousByDaylightSaving
          }
        }
        """;

    private string Workspace(string source)
    {
        var input = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), source);
        File.WriteAllText(Path.Combine(input, "trulic.json"), "{}");
        return input;
    }

    [Fact]
    public void Compile_ExitsNonZero_AndNamesTheKind()
    {
        var input = Workspace(Undemonstrated);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3002", output, StringComparison.Ordinal);
        Assert.Contains("SkippedByDaylightSaving", output, StringComparison.Ordinal);
        Assert.Contains("AmbiguousByDaylightSaving", output, StringComparison.Ordinal);
        Assert.Contains("Build aborted due to compilation errors.", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// The gate is the missing row, not the construct: the same rule with both
    /// rows supplied passes. Without this, the assertion above would also pass
    /// if `rejects DaylightSavingFault` had simply become illegal.
    /// </summary>
    [Fact]
    public void WithBothRows_TheBuildPasses()
    {
        var input = Workspace(Demonstrated);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.Equal(0, exit);
        Assert.DoesNotContain("TRULIC3002", output, StringComparison.Ordinal);
    }
}
