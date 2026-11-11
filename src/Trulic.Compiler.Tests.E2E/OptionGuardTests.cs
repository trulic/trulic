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
            ["TRULIC2186 8:14", "TRULIC2186 11:12"],
            run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .OrderBy(d => d.Location.Line)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}"));
        Assert.Empty(run.Results);
    }

    /// <summary>Each guard form emits a read of the payload, and each row,
    /// the <c>None</c> rows included, runs and passes; so does a read typed
    /// again in a later round, after a <c>let</c> a later use pins.</summary>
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

            pure Pinned(o: Option<Integer>): Integer
              verify "rows" {
                (Some(3)) == 4
                (None) == 0
              }
            {
              if (o == None) {
                return 0;
              }
              let xs = [];
              return o + xs.add(1).Length;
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
        Assert.Equal(15, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    /// <summary>A member of a guarded <c>Option</c> reads the payload's
    /// member, on a name and on a field path: <c>s.Length</c>,
    /// <c>b.O.Length</c>, <c>s.Trim</c>, <c>s.contains("a")</c>, a declared
    /// field <c>i.L</c>, and <c>I.L</c> in a shape's check. A function that
    /// takes the <c>Option</c> as its receiver still takes it whole.</summary>
    [Fact]
    public void AMemberOfAGuardedRead_ReadsThePayloadsMember()
    {
        Write("C.trulic", """
            module V.C

            pure Has(s: Option<String>): Boolean
              verify "rows" {
                (Some("ab")) == true
                (Some("b")) == false
                (None) == false
              }
            {
              if (s == None) {
                return false;
              }
              return s.contains("a");
            }

            pure Len(s: Option<String>): Integer
              verify "rows" {
                (Some("ab")) == 2
                (None) == 0
              }
            {
              if (s == None) {
                return 0;
              }
              return s.Length;
            }

            shape Box {
              O: Option<String>
            }

            pure Field(b: Box): Integer
              verify "rows" {
                (Box { O: Some("abc") }) == 3
                (Box { O: None }) == 0
              }
            {
              if (b.O == None) {
                return 0;
              }
              return b.O.Length;
            }

            pure Describe(o: Option<Integer>): Integer
              verify "rows" {
                (Some(1)) == 1
                (None) == 0
              }
            {
              return match o {
                Some(x) => x
                None => 0
              };
            }

            pure Ufcs(o: Option<Integer>): Integer
              verify "rows" {
                (Some(4)) == 4
                (None) == 0
              }
            {
              if (o == None) {
                return 0;
              }
              return o.Describe();
            }

            pure Status(o: Option<String>): String
              verify "rows" {
                (Some("x")) == "x!"
                (None) == ""
              }
            {
              if (o == None) {
                return "";
              }
              return o.Trim + "!";
            }

            error E { Bad }

            shape Inner {
              L: Integer
            }

            pure Deep(i: Option<Inner>): Integer
              verify "rows" {
                (Some(Inner { L: 4 })) == 8
                (None) == 0
              }
            {
              if (i == None) {
                return 0;
              }
              return i.L + i.Value.L;
            }

            shape Held {
              I: Option<Inner>
              check I == None || I.L > 0 rejects E.Bad
            }

            pure Hold(i: Option<Inner>): Integer
              rejects E
              verify "rows" {
                (Some(Inner { L: 1 })) == 1
                (Some(Inner { L: 0 })) rejects Bad
                (None) == 0
              }
            {
              let h = Held { I: i };
              return match h.I {
                Some(x) => x.L
                None => 0
              };
            }
            """);

        var run = VerifyRunner.Run(_root);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // 18 rows run and pass. Held's check adds three proof obligations;
        // the one that asks whether the check can pass reads `None`, which
        // Z3 does not encode, so it is refused in the background tier.
        var rows = run.Results.Where(row => row.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(18, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.Equal(
            VerificationState.Refused,
            Assert.Single(run.Results, row => row.Claim == ModuleVcClaim.CheckSatisfiability).State);
    }

    /// <summary>A guarded read that no slot types stays the <c>Option</c>: a
    /// list element and a <c>map</c> result in an unannotated <c>let</c>, a
    /// <c>Some(…)</c> payload, an <c>if</c> branch, a table input, a side of
    /// an equality with another <c>Option</c>, and the receiver of
    /// <c>Text</c>, which the <c>Option</c> declares. Each emits and runs as
    /// it did without the guard.</summary>
    [Fact]
    public void AGuardedReadNoSlotTypes_StaysTheOption()
    {
        Write("K.trulic", """
            module V.K

            pure Listed(o: Option<Integer>): List<Option<Integer>>
              verify "rows" {
                (Some(3)) == [Some(3), None]
                (None) == []
              }
            {
              if (o == None) {
                return [];
              }
              let xs = [o, None];
              return xs;
            }

            pure Mapped(o: Option<Integer>, xs: List<Integer>): List<Option<Integer>>
              verify "rows" {
                (Some(3), [1]) == [Some(3)]
                (None, [1]) == []
              }
            {
              if (o == None) {
                return [];
              }
              let ys = xs.map(x => o);
              return ys;
            }

            pure Wrapped(o: Option<Integer>): Option<Option<Integer>>
              verify "rows" {
                (Some(3)) == Some(Some(3))
                (None) == None
              }
            {
              if (o == None) {
                return None;
              }
              let s = Some(o);
              return s;
            }

            pure Either(o: Option<Integer>, c: Boolean): Option<Integer>
              verify "rows" {
                (Some(3), true) == Some(3)
                (Some(3), false) == Some(1)
                (None, true) == None
              }
            {
              if (o == None) {
                return None;
              }
              let n = if (c) { o } else { Some(1) };
              return n;
            }

            pure Tabled(o: Option<Integer>): Integer
              verify "rows" {
                (Some(1)) == 10
                (Some(2)) == 20
                (None) == 0
              }
            {
              if (o == None) {
                return 0;
              }
              return table (o) {
                (Some(1)) => 10
                (_) => 20
              };
            }

            pure Indexed(o: Option<Integer>, os: List<Option<Integer>>): Boolean
              verify "rows" {
                (Some(3), [Some(3)]) == true
                (Some(3), [None]) == false
                (None, [None]) == false
              }
            {
              if (o == None) {
                return false;
              }
              return o == os[0];
            }

            pure Rendered(o: Option<Integer>): String
              verify "rows" {
                (Some(2)) == "Some(2)"
                (None) == "none"
              }
            {
              if (o == None) {
                return "none";
              }
              return o.Text;
            }
            """);

        var run = VerifyRunner.Run(_root);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(17, run.Results.Count);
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
