using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// <c>o.Value</c> needs a guard that proves <c>o</c> holds a value, and under
/// that guard a bare <c>o</c> reads as its payload (#1360). The guarded forms
/// emit and run; the unguarded form is refused before any tier runs; and a
/// false claim over a guarded read is not proven.
/// </summary>
public sealed class OptionGuardTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-option-guard-" + Guid.NewGuid().ToString("N"));

    public OptionGuardTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>The module of #1360: Z3 proved the claim over <c>o.Value</c>
    /// though <c>Unwrap(None)</c> threw. No guard covers either read.</summary>
    [Fact]
    public void TheIssuesModule_IsRefusedBeforeAnyTierRuns()
    {
        Write("A.trulic", """
            module V.A

            pure Unwrap(o: Option<Integer>): Integer
              verify "unwrap" {
                (Some(3)) == 3
              }
              verify "law" forall (o: Option<Integer>) {
                (o) == o.Value
              }
            {
              return o.Value;
            }
            """);

        var run = VerifyRunner.Run(_root);

        Assert.Equal(
            ["TRULIC2185 8:14", "TRULIC2185 11:12"],
            run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .OrderBy(d => d.Location.Line)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}"));
        Assert.Empty(run.Results);
    }

    /// <summary>Each guard form emits a read of the payload, and each row,
    /// the <c>None</c> rows included, runs and passes.</summary>
    [Fact]
    public void AGuardedRead_EmitsThePayloadAndRuns()
    {
        Write("N.trulic", """
            module V.N

            shape Box {
              Items: List<Integer>
            }

            pure Early(o: Option<Integer>): Integer
              verify "rows" {
                (Some(3)) == 3
                (None) == 0
              }
            {
              if (o == None) {
                return 0;
              }
              return o;
            }

            pure Plus(o: Option<Integer>): Integer
              verify "rows" {
                (Some(3)) == 4
                (None) == 0
              }
            {
              return if (o != None) { o + 1 } else { 0 };
            }

            pure Positive(o: Option<Integer>): Boolean
              verify "rows" {
                (Some(3)) == true
                (Some(-1)) == false
                (None) == false
              }
            {
              return o != None && o.Value > 0;
            }

            pure Bound(o: Option<Integer>): Integer
              verify "rows" {
                (Some(3)) == 6
                (None) == 0
              }
            {
              if (o == None) {
                return 0;
              }
              let n = o;
              return n * 2;
            }

            pure Kept(o: Option<Integer>): Option<Integer>
              verify "rows" {
                (Some(5)) == Some(5)
                (None) == None
              }
            {
              if (o == None) {
                return None;
              }
              return o;
            }

            pure First(b: Box): Integer
              verify "rows" {
                (Box { Items: [4, 5] }) == 4
                (Box { Items: [] }) == 0
              }
            {
              if (b.Items.Head == None) {
                return 0;
              }
              return b.Items.Head.Value;
            }
            """);

        var run = VerifyRunner.Run(_root);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(13, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    /// <summary>A false claim over a guarded read is not proven: Z3 encodes
    /// neither <c>None</c> nor <c>Some(…)</c>, and the sampler draws no
    /// <c>Option</c>, so each claim stays undischarged.</summary>
    [Fact]
    public void AFalseClaimOverAGuardedRead_IsNotProven()
    {
        Write("F.trulic", """
            module V.F

            pure Get(o: Option<Integer>): Integer
              verify "rows" {
                (Some(5)) == 5
                (None) == 0
              }
              verify "some" forall (o: Option<Integer>) where o == Some(3) {
                (o) == o.Value + 1
              }
              verify "none" forall (o: Option<Integer>) where o != None {
                (o) == o + 1
              }
            {
              if (o == None) {
                return 0;
              }
              return o;
            }
            """);

        var run = VerifyRunner.Run(_root);

        Assert.Equal(
            ["TRULIC3007 8:3", "TRULIC3007 11:3"],
            run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}"));
        Assert.Equal(
            [VerificationState.Unverified, VerificationState.Unverified],
            run.Results.Where(row => row.State != VerificationState.Verified).Select(row => row.State));
        Assert.Equal(2, run.Results.Count(row => row.State == VerificationState.Verified));
    }

    /// <summary><c>.Value</c> on an alias reads its base: over an alias of an
    /// <c>Option</c> it is the <c>Option</c>, with no guard, and its rows
    /// run.</summary>
    [Fact]
    public void ValueOnAnAliasOfAnOption_RunsAsTheOption()
    {
        Write("M.trulic", """
            module V.M

            type Maybe: Option<Integer>

            pure Read(m: Maybe): Integer
              verify "both cases" {
                (Some(3)) == 3
                (None) == 0
              }
            {
              let o: Option<Integer> = m.Value;
              return match o {
                Some(x) => x
                None => 0
              };
            }
            """);

        var run = VerifyRunner.Run(_root);

        Assert.Empty(run.Diagnostics);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private void Write(string file, string source) =>
        File.WriteAllText(Path.Combine(_root, file), source.ReplaceLineEndings("\n"));
}
