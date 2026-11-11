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
            ["Rational"] = "1.5",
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

    /// <summary>A subject typed by an alias over a scalar reads the base's
    /// members: the pattern's head names the base, and the binder holds the
    /// alias value, a plain alias and a checked one alike.</summary>
    [Fact]
    public void AnAliasTypedSubject_ReadsItsBasesMembers()
    {
        var run = Run("""
            module Probe.ScalarPattern

            type Label: String

            type Code: String
              check value.Length > 0 rejects EmptyCode("a code is not empty")
              verify "empty and nonempty" {
                ("") rejects EmptyCode
                ("a") == "a"
              }

            type Day: Date

            pure LabelSize(n: Label): Integer
              verify "rows" { ("abc") == 3 }
            {
              return match n {
                String { Length: k } => k
              };
            }

            pure CodeSize(c: Code): Integer
              verify "rows" {
                ("ab") == 2
                ("a") == 0
              }
            {
              return match c {
                String { Length: 1 } => 0
                String { Length: k } => k
              };
            }

            pure Days(d: Day): Integer
              verify "rows" { ("2024-02-10") == 29 }
            {
              return match d {
                Date { DaysInMonth: k } => k
              };
            }
            """);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(4, run.Results.Count(r => r.EntryName.Contains("_rows", StringComparison.Ordinal)));
        Assert.All(run.Results.Where(r => r.EntryName.Contains("_rows", StringComparison.Ordinal)),
            row => Assert.Equal(VerificationState.Verified, row.State));
    }

    /// <summary>A scalar pattern nested in a field of another reads the
    /// member of the value the outer field binds.</summary>
    [Fact]
    public void ANestedScalarPattern_ReadsTheOuterFieldsValue()
    {
        var run = Run("""
            module Probe.ScalarPattern

            pure Empty(s: String): Integer
              verify "rows" {
                ("") == 1
                ("a") == 0
              }
            {
              return match s {
                String { Text: String { Length: 0 } } => 1
                _ => 0
              };
            }

            pure Leap(d: Date): Boolean
              verify "rows" {
                ("2024-02-10") == true
                ("2023-02-10") == false
              }
            {
              return match d {
                Date { StartOfMonth: Date { DaysInMonth: 29 } } => true
                _ => false
              };
            }
            """);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(r => r.EntryName.Contains("_rows", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.True(row.State == VerificationState.Verified, $"{row.EntryName}: {row.State} {row.Message}"));
    }

    /// <summary>A pattern with no head over a scalar subject, or over an alias
    /// of one, reads the subject's members, in a row and in a <c>forall</c>
    /// claim. A <c>Date</c> member is civil conversion, which the solver
    /// refuses (ADR-0029), so the claims read a <c>String</c>'s
    /// <c>Length</c>.</summary>
    [Fact]
    public void AHeadlessPattern_ReadsTheSubjectsScalar()
    {
        var run = Run("""
            module Probe.ScalarPattern

            type Day: Date
            type Label: String

            pure IsSaturday(d: Date): Boolean
              verify "rows" {
                ("2026-02-07") == true
                ("2026-02-08") == false
              }
            { return match d { { DayOfWeek: Saturday } => true, _ => false }; }

            pure IsSaturdayOnAnAlias(d: Day): Boolean
              verify "rows" {
                ("2026-02-07") == true
                ("2026-02-08") == false
              }
            { return match d { { DayOfWeek: Saturday } => true, _ => false }; }

            pure Empty(s: String): Boolean
              verify "rows" {
                ("") == true
                ("a") == true
              }
              verify "everywhere" forall (s: String) { (s) == true }
            {
              let picked: Boolean = match s { { Length: 0 } => true, _ => false };
              return picked == (s.Length == 0);
            }

            pure EmptyLabel(s: Label): Boolean
              verify "rows" {
                ("") == true
                ("a") == true
              }
              verify "everywhere" forall (s: Label) { (s) == true }
            {
              let picked: Boolean = match s { { Length: 0 } => true, _ => false };
              return picked == (s.Length == 0);
            }
            """);

        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}").ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        string[] expected =
        [
            "Empty_rows_Case1", "Empty_rows_Case2", "EmptyLabel_rows_Case1", "EmptyLabel_rows_Case2",
            "IsSaturday_rows_Case1", "IsSaturday_rows_Case2",
            "IsSaturdayOnAnAlias_rows_Case1", "IsSaturdayOnAnAlias_rows_Case2",
            "forall_EmptyLabel_everywhere", "forall_Empty_everywhere",
        ];
        Assert.Equal(
            expected.Order(StringComparer.Ordinal).Select(name => $"{name}: Verified"),
            run.Results.Select(r => $"{r.EntryName}: {r.State}").Order(StringComparer.Ordinal));
    }

    /// <summary>A declared field named like a value member is read as the
    /// field when the row runs, in an expression and in a pattern.</summary>
    [Fact]
    public void ADeclaredField_NamedLikeAValueMember_IsReadAsTheField()
    {
        var run = Run("""
            module Probe.ScalarPattern

            shape Bag {
              Text: String
              Length: Integer
              Head: Integer
            }

            pure Read(b: Bag): Integer
              verify "rows" { (Bag { Text: "abc", Length: 7, Head: 20 }) == 30 }
            {
              return b.Text.Length + b.Length + b.Head;
            }

            pure Size(b: Bag): Integer
              verify "rows" {
                (Bag { Text: "abc", Length: 7, Head: 0 }) == 7
                (Bag { Text: "abc", Length: 3, Head: 0 }) == 0
              }
            {
              return match b {
                Bag { Length: 3 } => 0
                Bag { Length: n } => n
              };
            }
            """);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var rows = run.Results.Where(r => r.EntryName.Contains("_rows", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.True(row.State == VerificationState.Verified, $"{row.EntryName}: {row.State} {row.Message}"));
    }

    /// <summary>
    /// A scalar pattern in an alias check is read by the module that declares
    /// the check, so the proof assumes an imported alias's check as it assumes
    /// a local one: the claim passes with a constrained pattern and with a
    /// total one that closes the check's match alone.
    /// </summary>
    [Theory]
    [InlineData(false, "String { Length: 0 } => false\n    _ => true")]
    [InlineData(true, "String { Length: 0 } => false\n    _ => true")]
    [InlineData(false, "String { Length: n } => n > 0")]
    [InlineData(true, "String { Length: n } => n > 0")]
    public void AScalarPatternInAnAliasCheck_IsAssumedWhereverTheAliasIsDeclared(bool imported, string arms)
    {
        var alias = $$"""
            type NonEmpty: String
              check (match value {
                {{arms}}
              }) rejects Empty("empty")
            """;
        var use = """
            pure Len(s: NonEmpty): Integer
              verify "one" { ("a") == 1 }
              verify "positive" forall (s) {
                (s) > 0
              }
            {
              return s.Length;
            }
            """;
        var dir = Path.Combine(Path.GetTempPath(), "trulic-scalar-pattern-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        if (imported)
        {
            File.WriteAllText(Path.Combine(dir, "Lib.trulic"), $"module Probe.Lib\n\n{alias}\n");
            File.WriteAllText(Path.Combine(dir, "Use.trulic"), $"module Probe.Use\n\nimport Probe.Lib\n\n{use}\n");
        }
        else
            File.WriteAllText(Path.Combine(dir, "Use.trulic"), $"module Probe.Use\n\n{alias}\n\n{use}\n");

        var run = VerifyRunner.Run(dir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ProofUndischarged);
        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_Len", StringComparison.Ordinal)
                                                    && !r.EntryName.EndsWith("_sampled", StringComparison.Ordinal));
        Assert.True(claim.State == VerificationState.Verified, $"{claim.EntryName}: {claim.State} {claim.Message}");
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
