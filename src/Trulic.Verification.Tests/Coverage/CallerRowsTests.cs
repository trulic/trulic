using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Coverage;
using Xunit;

namespace Trulic.Verification.Tests.Coverage;

/// <summary>
/// A row counts wherever it runs (#1278 D): a verify row credits every
/// outcome its path takes in every function it runs, and that credit is a
/// labelled sub-count of by example. A function with a body records its
/// branches and its calls whether it declares rows or not, so a helper's
/// outcomes are visible to the rows of the functions that call it.
/// </summary>
public sealed class CallerRowsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-caller-rows-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(string source)
    {
        File.WriteAllText(Path.Combine(_dir, "Through.trulic"), source.ReplaceLineEndings("\n"));
        return VerifyRunner.Run(_dir);
    }

    private static string[] Errors(VerifyRun run) =>
    [
        .. run.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"),
    ];

    private static string[] Outcomes(FunctionCoverage fn) =>
    [
        .. fn.Outcomes
            .OrderBy(o => o.Key.Line).ThenBy(o => o.Key.Column).ThenBy(o => o.Key.OutcomeId)
            .Select(o => $"{o.Key.Line}:{o.Key.Kind}#{o.Key.OutcomeId} {o.Evidence}"
                + (o.ThroughCallers.Count == 0 ? "" : " via " + string.Join(", ", o.ThroughCallers.Select(r => r.EntryName)))),
    ];

    // Line numbers are load-bearing. Clamp's own rows take the then side of
    // line 15 and its check's rejection; only Price's row takes the other side.
    private const string ThroughSource = """
        module Test.Through

        error GateError {
          TooBig
        }

        pure Clamp(n: Integer): Integer
          rejects GateError
          check n <= 100 rejects GateError.TooBig
          verify "below zero" {
            (-5) == 0
            (500) rejects GateError.TooBig
          }
        {
          if (n < 0) {
            return 0;
          }
          return n;
        }

        pure Price(n: Integer): Integer
          rejects GateError
          verify "Price" {
            (3) == 30
            (300) rejects GateError.TooBig
          }
        {
          let clamped = Clamp(n);
          return clamped * 10;
        }
        """;

    [Fact]
    public void ACallersRow_TakesTheCalleesOtherSide_AndTheObligationIsMet()
    {
        var run = Run(ThroughSource);

        Assert.Empty(Errors(run));
        var clamp = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Through.Clamp");
        Assert.Equal(
            [
                "15:If#0 ByExample via Price_Price_Case1",
                "15:If#1 ByExample",
            ],
            Outcomes(clamp));
        // Clamp's own row and both of Price's ran Clamp; the rejected call
        // never began the body.
        Assert.Equal(2, clamp.RowsThatRanBody);
    }

    [Fact]
    public void TheMix_NamesTheCallerCredit_AsASubCountOfByExample()
    {
        var run = Run(ThroughSource);
        var coverage = TrulicCoverage.Compute(run);

        Assert.Equal(
            "2 outcomes · 2 by example (1 through callers: Price \"Price\")",
            CallerRows.Summary(coverage.Single(f => f.Target == "Test.Through.Clamp"), run.Modules));
        Assert.Equal(
            "0 outcomes",
            CallerRows.Summary(coverage.Single(f => f.Target == "Test.Through.Price"), run.Modules));
    }

    /// <summary>
    /// The page quotes the call each crediting row made, what it gave, and
    /// the row. A row that took no outcome Clamp's own row did not take is
    /// not quoted: Price's rejected row ended in the check, before any
    /// decision.
    /// </summary>
    [Fact]
    public void TheQuotes_AreTheCallsOfTheCreditingRows()
    {
        var run = Run(ThroughSource);
        var clamp = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Through.Clamp");

        Assert.Equal(
            ["Clamp(3) → 3 (via Price \"Price\": (3) == 30)"],
            CallerRows.Quotes(clamp, run.Modules));
    }

    // `Mask`'s first parameter and `Login`'s first parameter are @Secret:
    // Login's row passes its secret on, as the argument Mask's quote shows.
    // `Vault`'s row passes a public input to Mask's secret parameter.
    private const string SecretSource = """
        module Test.Through

        tag Secret propagates blocks [Logging]

        pure Mask(pin: @Secret Integer, n: Integer): Integer
          verify "mask" {
            (1234, 5) == 5
          }
        {
          if (n > 10) {
            return 10;
          }
          return n;
        }

        pure Login(code: @Secret Integer, n: Integer): Integer
          verify "login" {
            (9876, 20) == 10
          }
        {
          return Mask(code, n);
        }

        pure Vault(n: Integer): Integer
          verify "vault" {
            (30) == 10
          }
        {
          return Mask(4321, n);
        }
        """;

    /// <summary>
    /// A quote on the callee's page redacts as each page redacts its own rows
    /// (review r4438976623, ADR-0017): the argument bound to the callee's
    /// @Secret parameter, and the input of the caller's row bound to the
    /// caller's @Secret parameter, read `[redacted]`. Both were quoted as
    /// written.
    /// </summary>
    [Fact]
    public void TheQuotes_RedactASecretArgument_AndASecretInputOfTheCallersRow()
    {
        var run = Run(SecretSource);
        var mask = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Through.Mask");

        Assert.Empty(Errors(run));
        Assert.Equal(
            [
                "Mask([redacted], 20) → 10 (via Login \"login\": ([redacted], 20) == 10)",
                "Mask([redacted], 30) → 10 (via Vault \"vault\": (30) == 10)",
            ],
            CallerRows.Quotes(mask, run.Modules));
    }

    // `Login`'s secret reaches `Hash` through `Relay`, whose parameters
    // carry no tag, and through a let: by the argument at each call site, not
    // by the callee's declared tags (review B5).
    private const string LeakSource = """
        module Test.Leak

        tag Secret propagates blocks [Logging]

        pure Hash(s: Integer, n: Integer): Integer
          verify "hash" {
            (1, 5) == 5
          }
        {
          if (n > 10) {
            return 10;
          }
          return n;
        }

        pure Relay(v: Integer, n: Integer): Integer
          verify "relay" {
            (1, 5) == 5
          }
        {
          return Hash(v, n);
        }

        pure Login(code: @Secret Integer, n: Integer): Integer
          verify "login" {
            (987654, 20) == 10
          }
        {
          let k = code + 1;
          return Relay(k, n);
        }
        """;

    /// <summary>
    /// A secret row input never reaches a quote (review B5): the argument
    /// `Relay` passes to `Hash` holds `Login`'s secret, so it reads
    /// `[redacted]`; the public `n` stays, and what the call gave reads as on
    /// Hash's own page, whose return carries no tag. It was quoted as
    /// `Hash(987655, 20) → 10`.
    /// </summary>
    [Fact]
    public void TheQuotes_RedactAnArgumentThatHoldsASecret_ByItsCallSite()
    {
        var run = Run(LeakSource);
        var hash = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Leak.Hash");

        Assert.Empty(Errors(run));
        Assert.Equal(
            ["Hash([redacted], 20) → 10 (via Login \"login\": ([redacted], 20) == 10)"],
            CallerRows.Quotes(hash, run.Modules));
    }

    // A helper that branches on a public argument: a caller's row takes
    // its then side.
    private const string HashSource = """
        pure Hash(s: Integer, n: Integer): Integer
          verify "hash" {
            (1, 5) == 5
          }
        {
          if (n > 10) {
            return 10;
          }
          return n;
        }

        """;

    // A helper whose return carries @Secret.
    private const string TokenSource = """
        module Probe

        tag Secret propagates blocks [Logging]

        pure Token(n: Integer): @Secret Integer
          verify "token" {
            (1) == 7919
          }
        {
          return n * 7919;
        }

        """;

    /// <summary>
    /// A tagged return reaches no quote through a call written by its
    /// qualified name or receiver-style (review B7): `Token(20)` is the
    /// secret, and the argument that holds it reads `[redacted]`. Only a bare
    /// `Token(n)` was read as a tagged return, so these quoted
    /// `Hash(158380, 20)`.
    /// </summary>
    [Theory]
    [InlineData("let t = Probe.Token(n);\n  return Hash(t, n);")]
    [InlineData("return Hash(n.Token(), n);")]
    public void TheQuotes_RedactATaggedReturn_HoweverTheCallIsWritten(string body)
    {
        var run = Run(TokenSource + HashSource + $$"""
            pure Login(n: Integer): Integer
              verify "login" {
                (20) == 10
              }
            {
              {{body}}
            }
            """);
        var hash = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Hash");

        Assert.Empty(Errors(run));
        Assert.Equal(
            ["Hash([redacted], 20) → 10 (via Login \"login\": (20) == 10)"],
            CallerRows.Quotes(hash, run.Modules));
    }

    /// <summary>
    /// A call in a <c>check</c> clause is a call site too (review B7):
    /// `Valid(Token(n))` passes the secret to Valid. The clauses were not
    /// read, so the site could not be found, and with no secret parameter in
    /// Login nothing was redacted: `Valid(158380) → True`.
    /// </summary>
    [Fact]
    public void TheQuotes_RedactATaggedReturn_PassedInACheckClause()
    {
        var run = Run(TokenSource + """
            error GateError {
              Bad
            }

            pure Valid(v: Integer): Boolean
              verify "valid" {
                (1) == true
                (-1) == false
              }
            {
              if (v > 1000) {
                return true;
              }
              return v > 0;
            }

            pure Login(n: Integer): Integer
              rejects GateError
              check Valid(Token(n)) rejects GateError.Bad
              verify "login" {
                (20) == 20
                (-1) rejects GateError.Bad
              }
            {
              return n;
            }
            """);
        var valid = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Valid");

        Assert.Empty(Errors(run));
        Assert.Equal(
            ["Valid([redacted]) → True (via Login \"login\": (20) == 20)"],
            CallerRows.Quotes(valid, run.Modules));
    }

    // A shape with a @Secret field.
    private const string UserSource = """
        module Probe

        tag Secret propagates blocks [Logging]

        shape User {
          @Secret
          Pin: Integer
          N: Integer
        }

        """;

    /// <summary>
    /// A value bound from a tagged field by a pattern holds the secret
    /// (review N20): `p` is bound at `Pin`, so the argument reads
    /// `[redacted]`, and the caller's row reads its tagged field as its own
    /// page does. A pattern's names were bound from the subject only, so the
    /// quote read `Hash(987654, 20)`, and the row its literal whole.
    /// </summary>
    [Fact]
    public void TheQuotes_RedactAValueAPatternBindsFromATaggedField()
    {
        var run = Run(UserSource + HashSource + """
            pure Login(u: User): Integer
              verify "login" {
                (User { Pin: 987654, N: 20 }) == 10
              }
            {
              return match u {
                User { Pin: p, N: n } => Hash(p, n)
              };
            }
            """);
        var hash = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Hash");

        Assert.Empty(Errors(run));
        Assert.Equal(
            ["Hash([redacted], 20) → 10 (via Login \"login\": (User { Pin: [redacted], N: 20 }) == 10)"],
            CallerRows.Quotes(hash, run.Modules));
    }

    /// <summary>
    /// A record passed whole reaches no quote with its tagged field (review
    /// N20): the run renders the record as text, where a field's value has
    /// no delimiter a string value cannot also hold, so an argument whose
    /// rendering holds a tagged field reads `[redacted]` whole. It was quoted
    /// as `Check(User { Pin = 987654, N = 20 })`.
    /// </summary>
    [Fact]
    public void TheQuotes_RedactARecordPassedWhole_ThatHoldsATaggedField()
    {
        var run = Run(UserSource + """
            pure Check(u: User): Integer
              verify "check" {
                (User { Pin: 1, N: 5 }) == 5
              }
            {
              if (u.N > 10) {
                return 10;
              }
              return u.N;
            }

            pure Login(u: User): Integer
              verify "login" {
                (User { Pin: 987654, N: 20 }) == 10
              }
            {
              return Check(u);
            }
            """);
        var check = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Check");

        Assert.Empty(Errors(run));
        Assert.Equal(
            ["Check([redacted]) → 10 (via Login \"login\": (User { Pin: [redacted], N: 20 }) == 10)"],
            CallerRows.Quotes(check, run.Modules));
    }

    [Fact]
    public void TheOriginalQuote_RedactsATaggedLiteralUnderMemberAccess()
    {
        var run = Run(UserSource + """
            pure Check(n: Integer): Integer
              verify "check" { (5) == 5 }
            {
              if (n > 10) { return 10; }
              return n;
            }
            pure Login(n: Integer): Integer
              verify "login" { (User { Pin: 987654, N: 20 }.N) == 10 }
            { return Check(n); }
            """);
        Assert.Empty(Errors(run));
        var check = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Check");
        Assert.Equal(["Check(20) → 10 (via Login \"login\": (User { Pin: [redacted], N: 20 }.N) == 10)"], CallerRows.Quotes(check, run.Modules));
    }

    // A rejection a caller's row produced inside the callee's body, from the
    // callee's own callee: the quote reads by the qualified kind.
    private const string RejectSource = """
        module Test.Through

        error GateError {
          TooBig
        }

        pure Cap(n: Integer): Integer
          rejects GateError
          check n <= 1000 rejects GateError.TooBig
          verify "cap" {
            (5) == 5
            (5000) rejects GateError.TooBig
          }
        {
          return n;
        }

        pure Gate(n: Integer): Integer
          rejects GateError
          verify "small" {
            (5) == 5
          }
        {
          if (n > 100) {
            let capped = Cap(n);
            return capped;
          }
          return n;
        }

        pure Total(n: Integer): Integer
          rejects GateError
          verify "Total" {
            (5) == 6
            (3000) rejects GateError.TooBig
          }
        {
          let gated = Gate(n);
          return gated + 1;
        }
        """;

    [Fact]
    public void ARejectionThroughACaller_IsQuotedByItsQualifiedKind()
    {
        var run = Run(RejectSource);

        Assert.Empty(Errors(run));
        var gate = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Through.Gate");
        Assert.Equal(
            ["Gate(3000) → rejects GateError.TooBig (via Total \"Total\": (3000) rejects GateError.TooBig)"],
            CallerRows.Quotes(gate, run.Modules));
    }

    /// <summary>
    /// Only the calls that took an outcome no row of the function's own took
    /// are quoted (review N13): Price's row calls Clamp twice, and the call
    /// with -1 takes the side Clamp's own row takes.
    /// </summary>
    [Fact]
    public void TheQuotes_LeaveOutACallThatTookOnlyWhatTheFunctionsOwnRowsTook()
    {
        var run = Run("""
            module Test.Through

            pure Clamp(n: Integer): Integer
              verify "below zero" {
                (-5) == 0
              }
            {
              if (n < 0) {
                return 0;
              }
              return n;
            }

            pure Price(n: Integer): Integer
              verify "Price" {
                (3) == 3
              }
            {
              let low = Clamp(n - 4);
              let high = Clamp(n);
              return low + high;
            }
            """);

        Assert.Empty(Errors(run));
        var clamp = TrulicCoverage.Compute(run).Single(f => f.Target == "Test.Through.Clamp");
        Assert.Equal(
            ["Clamp(3) → 3 (via Price \"Price\": (3) == 3)"],
            CallerRows.Quotes(clamp, run.Modules));
    }

    /// <summary>
    /// An outcome some input reaches, and no caller's row takes, stays owed:
    /// the callee's own analysis says it is live, and no row ran it. Here
    /// Price passes only non-negative values, and the side stays owed by a
    /// row of Clamp's own.
    /// </summary>
    [Fact]
    public void AnOutcomeNoCallerTakes_StaysOwed()
    {
        var run = Run("""
            module Test.Through

            pure Clamp(n: Integer): Integer
              verify "positive" {
                (5) == 5
              }
            {
              if (n < 0) {
                return 0;
              }
              return n;
            }

            pure Price(n: Integer): Integer
              verify "Price" {
                (3) == 30
              }
            {
              let clamped = Clamp(n * n);
              return clamped * 10;
            }
            """);

        Assert.Equal(
            ["TRULIC3005 8:14 Clamp: then branch of `if (n < 0)` (line 8) is reached by no verify row. The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state"],
            Errors(run));
    }

    /// <summary>
    /// A call to an `extern` ends the recorded path there: the host's body is
    /// C#, so it records no outcome and the report has no function for it,
    /// while the caller's own outcomes after the call are still taken by its
    /// rows.
    /// </summary>
    [Fact]
    public void AnExternCall_EndsThePath_AndTheCallersOutcomesAreStillTaken()
    {
        File.WriteAllText(Path.Combine(_dir, "Ext.trulic"), """
            extern module Lib.Ext impl "Ext.impl.cs"

            public extern Twice(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(_dir, "Ext.impl.cs"), """
            namespace Lib.Ext;

            public static partial class ExtFunctions
            {
                private static partial long Twice__Impl(long n) =>
                    n == 7 ? throw new System.InvalidOperationException("seven") : n * 2;
            }
            """);
        var run = Run("""
            module Test.Through
            import Lib.Ext

            pure Price(n: Integer): Integer
              rejects ExternFault
              verify "Price" {
                (3) == 6
                (-3) == 0
                (7) rejects ExternFault.Unexpected
              }
            {
              let doubled = Twice(n);
              if (doubled < 0) {
                return 0;
              }
              return doubled;
            }
            """);

        Assert.Empty(Errors(run));
        var coverage = TrulicCoverage.Compute(run);
        Assert.Equal(["Test.Through.Price"], coverage.Select(f => f.Target));
        Assert.Equal(
            ["13:If#0 ByExample", "13:If#1 ByExample"],
            Outcomes(coverage.Single()));
    }
}
