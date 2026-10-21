using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// <c>Date.daysUntil(Date)</c> is total, exact and provable (#796, ADR-0029).
/// <para>
/// A <c>Date</c> encodes as a day number. So the count is a subtraction, and it
/// is linear integer arithmetic. The proof and the rows RUN in one pass. A day
/// count the encoder states and a day count the runtime computes cannot
/// disagree without this failing.
/// </para>
/// </summary>
public class DateDaysUntilTests : IDisposable
{
    private readonly string _tempDir;

    public DateDaysUntilTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-daysuntil-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The rows cross a leap day, a year boundary and a backwards count. 2024
    /// is a leap year and 2026 is not. A count that reads a fixed 28-day
    /// February answers wrongly on the first row.
    /// </summary>
    private const string Source = """
        module Test.Days

        pure DaysLeft(today: Date, due: Date): Integer
          verify "a leap day, a year boundary and a count backwards" {
            ("2024-02-28", "2024-03-01") == 2
            ("2026-02-28", "2026-03-01") == 1
            ("2025-12-31", "2026-01-01") == 1
            ("2026-03-01", "2026-02-01") == -28
            ("2026-03-01", "2026-03-01") == 0
          }
          verify "a due date in the past never counts forward" forall (today, due) where due <= today {
            (today, due) <= 0
          }
        {
          return today.daysUntil(due);
        }
        """;

    [Fact]
    public void TheRowsPass_AndTheProofDischarges()
    {
        File.WriteAllText(Path.Combine(_tempDir, "days.trulic"), Source);
        var run = VerifyRunner.Run(_tempDir);

        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "expected no error diagnostic:\n" + string.Join("\n", errors));

        // Five rows, one per case, and every one Verified. A count assertion
        // keeps a dropped row visible.
        var rows = run.Results
            .Where(r => r.EntryName.StartsWith("DaysLeft_a_leap_day", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(5, rows.Count);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "a_due_date_in_the_past_never_counts_forward").State);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }
}
