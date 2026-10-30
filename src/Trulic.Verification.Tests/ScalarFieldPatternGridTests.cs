using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A field pattern over a built-in scalar reads each member as the member
/// access does (#1249). The grid crosses every scalar a pattern destructures
/// (<see cref="ScalarMemberPatterns.Scalars"/>) with every member it reads
/// (<see cref="ScalarMemberPatterns.MembersOf"/>) and two forms: a binder,
/// whose value must equal <c>s.Member</c>, and a wildcard. Each cell is one
/// arm, so the arm must close the <c>match</c> on its own, and each runs its
/// row and its <c>forall</c> claim through the whole pipeline.
/// </summary>
public sealed class ScalarFieldPatternGridTests : IDisposable
{
    private readonly List<string> _dirs = [];

    /// <summary>A value of each scalar as a verify row writes it.</summary>
    private static readonly IReadOnlyDictionary<string, string> Sample =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Boolean"] = "true",
            ["Bytes"] = "Bytes.FromHex(\"0102\")",
            ["CalendarDuration"] = "CalendarDuration.Months(1)",
            ["Date"] = "\"2026-01-31\"",
            ["Decimal"] = "1.5",
            ["Duration"] = "\"PT1H\"",
            ["Instant"] = "\"2026-01-01T00:00:00Z\"",
            ["Integer"] = "42",
            ["LocalDateTime"] = "\"2026-01-31T09:30:00\"",
            // A code point outside the BMP: two UTF-16 units, one `Length`.
            ["String"] = "\"b\U0001D11Ea\"",
            ["Time"] = "\"12:34:56\"",
            ["Uuid"] = "\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\"",
            ["Zone"] = "Zone.Utc",
        };

    [Fact]
    public void EveryScalar_HasASample_AndReadsAMember()
    {
        Assert.Equal(
            ScalarMemberPatterns.Scalars.Order(StringComparer.Ordinal),
            Sample.Keys.Order(StringComparer.Ordinal));
        Assert.All(ScalarMemberPatterns.Scalars, scalar => Assert.NotEmpty(ScalarMemberPatterns.MembersOf(scalar)));
    }

    public static TheoryData<string> Scalars()
    {
        var data = new TheoryData<string>();
        foreach (var scalar in ScalarMemberPatterns.Scalars.Order(StringComparer.Ordinal))
            data.Add(scalar);
        return data;
    }

    [Theory]
    [MemberData(nameof(Scalars))]
    public void EveryMember_ReadsAsItsMemberAccess_InEveryForm(string scalar)
    {
        var functions = new List<string>();
        foreach (var member in ScalarMemberPatterns.MembersOf(scalar))
        {
            functions.Add($$"""
                pure Bind{{member}}(s: {{scalar}}): Boolean
                  verify "the binder is the member" { ({{Sample[scalar]}}) == true }
                  verify "the binder is the member everywhere" forall (s: {{scalar}}) { (s) == true }
                {
                  return match s {
                    {{scalar}} { {{member}}: v } => v == s.{{member}}
                  };
                }

                pure Wild{{member}}(s: {{scalar}}): Boolean
                  verify "the wildcard matches" { ({{Sample[scalar]}}) == true }
                {
                  return match s {
                    {{scalar}} { {{member}}: _ } => true
                  };
                }
                """);
        }
        var run = Run($"module Probe.ScalarPattern\n\n{string.Join("\n\n", functions)}\n");

        var reported = run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.ProofUndischarged
                || d.Code is "TRULIC2102" or "TRULIC2049")
            .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}")
            .ToList();
        Assert.True(reported.Count == 0, string.Join("\n", reported));

        var rows = run.Results.Where(r => !r.EntryName.Contains("everywhere", StringComparison.Ordinal)).ToList();
        Assert.Equal(2 * ScalarMemberPatterns.MembersOf(scalar).Count, rows.Count);
        Assert.All(rows, row => Assert.True(row.State == VerificationState.Verified, $"{row.EntryName}: {row.State} {row.Message}"));
        // The claim is true on every value, so a solver or a sample may decline
        // it, and neither may refute it.
        Assert.All(run.Results, result => Assert.True(result.State != VerificationState.Failed,
            $"{result.EntryName}: {result.Message}"));
    }

    /// <summary>A string's <c>Length</c> in a pattern counts code points, as
    /// <c>s.Length</c> does, not the host's UTF-16 units.</summary>
    [Fact]
    public void AStringsLength_CountsCodePoints_InAPattern()
    {
        var run = Run("""
            module Probe.ScalarPattern

            pure Size(s: String): Integer
              verify "a code point outside the BMP is one" {
                ("b𝄞a") == 3
                ("👍") == 1
                ("") == 0
              }
            {
              return match s {
                String { Length: 1 } => 1
                String { Length: 3 } => 3
                String { Length: n } => n
              };
            }
            """);

        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.NotEmpty(run.Results);
    }

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-scalar-pattern-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup.
            }
        }
    }
}
