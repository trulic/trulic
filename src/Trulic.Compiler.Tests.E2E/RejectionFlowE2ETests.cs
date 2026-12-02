using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

public class RejectionFlowE2ETests
{
    [Fact]
    public void ARejectingTemporalCallInACheckPredicate_ReportsThePreconditionDiagnostic()
    {
        var run = Run("""
            module Test.CheckPredicate

            error Fault { Invalid }

            pure Inspect(day: Date, span: CalendarDuration, limit: Date): Date
              rejects Fault | CalendarShiftFault
              check day.plus(span) <= limit rejects Fault.Invalid
              verify "prior to limit or invalid" {
                (Date("2024-01-30"), CalendarDuration.Days(1), Date("2024-01-31")) == Date("2024-01-30")
                (Date("2024-01-30"), CalendarDuration.Days(1), Date("2024-01-30")) rejects Fault.Invalid
                (Date("2024-01-31"), CalendarDuration.Months(1), Date("2024-12-31")) rejects CalendarShiftFault.NoSuchDayInMonth
              }
            { return day; }
            """);

        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(
            [DiagnosticCodes.EffectfulCallInCheckClause, DiagnosticCodes.DeadContractMember],
            errors.Select(d => d.Code).OrderBy(code => code, StringComparer.Ordinal));
        var call = Assert.Single(errors, d => d.Code == DiagnosticCodes.EffectfulCallInCheckClause);
        Assert.Equal(7, call.Location.Line);
        Assert.Contains("CalendarShiftFault", call.Message);
        Assert.Empty(run.Results);
    }

    [Fact]
    public void ARejectingTemporalCallInACheckPayload_ReturnsThroughItsChannel()
    {
        var run = Run("""
            module Test.CheckPayload

            error Fault { Bad(When: Instant) }

            pure FromCheck(local: LocalDateTime, zone: Zone, allow: Boolean): Boolean
              rejects Fault | DaylightSavingFault
              check allow rejects Fault.Bad(local.at(zone))
              verify "allow" {
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Utc, true) == true
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Utc, false) rejects Fault.Bad(Instant("2026-03-29T02:30:00Z"))
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Of("Europe/Stockholm"), false) rejects DaylightSavingFault.SkippedByDaylightSaving
                (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"), false) rejects DaylightSavingFault.AmbiguousByDaylightSaving
              }
            { return allow; }
            """);

        AssertRowsVerified(run, 4);
    }

    private static void AssertRowsVerified(VerifyRun run, int expectedRows)
    {
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(result => result.Claim == ModuleVcClaim.None).ToArray();
        Assert.Equal(expectedRows, rows.Length);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private static VerifyRun Run(string source)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, source);
            return VerifyRunner.RunFiles([path]);
        }
        finally { File.Delete(path); }
    }
}
