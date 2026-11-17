using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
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
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void PatternPathQuotes_UseTheSanitizedPatternInTheActualRowHost(bool dotted, bool hidden, bool transition)
    {
        var pattern = dotted ? "Box { In.Pin: 9137, In.N: 2718 }" : "Box { In: { Pin: 9137, N: 2718 } }";
        var expression = $"match Box {{ In: Leaf {{ Pin: 9137, N: 2718 }} }} {{\n    {pattern} => 1\n    _ => 0\n}}";
        var host = transition
            ? "union Seat {\n Open\n Shut(N: Integer)\n transitions {\n init Open\n Move(n: Integer): Open => Shut(Helper(n))\n"
                + $" verify \"path\" {{ Move(Open, {expression}) == Shut(1) }}\n }}\n}}"
            : $"pure Caller(n: Integer): Integer\n verify \"path\" {{ ({expression}) == 1 }}\n{{ return Helper(n); }}";
        var source = "module Probe.PatternQuote\ntag Secret propagates blocks [Logging]\nshape Leaf {\n"
            + (hidden ? " @Secret" : "") + " Pin: Integer\n N: Integer\n}\nshape Box { In: Leaf }\n"
            + "private pure Helper(n: Integer): Integer\n verify \"own\" { (0) == 0 }\n{ return if (n > 0) { n } else { 0 }; }\n" + host;
        var run = Run(source);
        Assert.Empty(run.Diagnostics);
        var rows = run.Results.Where(row => row.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows.Select(row => (row.TargetFunction, row.EntryName)).Distinct().Count());
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.PatternQuote.Helper");
        var pin = hidden ? "[redacted]" : "9137";
        var shownPattern = dotted && !hidden ? pattern : $"Box {{ In: {{ Pin: {pin}, N: 2718 }} }}";
        var shownExpression = $"match Box {{ In: Leaf {{ Pin: {pin}, N: 2718 }} }} {{ {shownPattern} => 1 _ => 0 }}";
        var shownRow = transition ? $"Move(Open, {shownExpression}) == Shut(1)" : $"({shownExpression}) == 1";
        var expected = new[] { $"Helper(1) → 1 (via {(transition ? "Seat" : "Caller")} \"path\": {shownRow})" };
        static string Compact(string value) => string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var quotes = CallerRows.Quotes(helper, run.Modules);
        Assert.Equal(expected, quotes.Select(Compact));
        var credit = CallerRows.DocCredit(run);
        Assert.Equal(quotes, credit[helper.Target].Quotes);
        var system = DocSystemBuilder.Build(run.Modules, run.Analysis!, null, new DocRunFacts { CallerCredit = credit }).System;
        var markdown = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        var html = DocumentationHtmlEmitter.Emit(system,
            [new HtmlDocPage("m-Probe.PatternQuote", "Probe.PatternQuote", markdown, "Probe.PatternQuote")], "");
        foreach (var output in new[] { DocumentationJsonEmitter.Emit(system), markdown, html })
        {
            Assert.Equal(!hidden, output.Contains("9137", StringComparison.Ordinal));
            Assert.Contains("2718", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TransitionQuotes_UseEntryMetadata_InsteadOfASameNamedFunction()
    {
        var source = """
            module Probe.Entry

            tag Secret propagates blocks [Logging]
            pure Take(a: Integer, n: @Secret Integer): Integer
              verify "own" { (a: 0, n: 1) == 1 }
            { return 1; }
            pure Helper(n: Integer): Integer
             verify "own" { (0) == 0 }
            { return if (n > 0) { n } else { 0 }; }
            union Seat {
              Open
              Shut(N: Integer)
              transitions {
                init Open
                Take(n: Integer): Open => Shut(Helper(n))
                verify "rows" { Take(Open, 9137) == Shut(9137) }
              }
            }
            """;
        var run = Run(source);
        Assert.Empty(Errors(run));
        Assert.All(run.Results.Where(row => row.Claim == ModuleVcClaim.None),
            row => Assert.Equal(VerificationState.Verified, row.State));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Entry.Helper");
        var expected = new[] { "Helper(9137) → 9137 (via Seat \"rows\": Take(Open, 9137) == Shut(9137))" };
        Assert.Equal(expected, CallerRows.Quotes(helper, run.Modules));
        Assert.Equal(expected, CallerRows.DocCredit(run)[helper.Target].Quotes);
    }

    [Fact]
    public void AliasQuoteOwnership_DoesNotExemptARealFunctionCall()
    {
        var run = Run("""
            module Probe.Alias
            tag Secret propagates blocks [Logging]
            pure Take(pin: @Secret Integer): Integer
              verify "own" { (1) == 1 }
            { return 1; }
            private pure Helper(n: Integer): Integer
              verify "own" { (0) == 0 }
            { return if (n > 0) { n } else { 0 }; }
            type Count: Integer
              check Helper(value) > 0 rejects Low("low")
              verify "alias" { (Take(9151)) == 1
                (0) rejects Low }
            """);
        Assert.Empty(Errors(run));
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Alias.Helper");
        var expected = new[] { "Helper(1) → 1 (via Count \"alias\": Take([redacted]) == 1)" };
        Assert.Equal(expected, CallerRows.Quotes(helper, run.Modules));
        Assert.Equal(expected, CallerRows.DocCredit(run)[helper.Target].Quotes);
    }

    [Theory]
    [InlineData("private ", true)]
    [InlineData("", false)]
    public void StraightLineCallerExamples_QuoteOnlyPrivateHelpers(string modifier, bool quote)
    {
        var source = "module Probe.Straight\n\n" + modifier + "pure Helper(n: Integer): Integer\n"
            + (quote ? "" : "  verify \"own\" { (3) == 4 }\n")
            + "{ return n + 1; }\n\npure Caller(n: Integer): Integer\n  verify \"caller\" { (3) == 4 }\n{ return Helper(n); }\n";
        var run = Run(source);
        Assert.Empty(Errors(run));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Straight.Helper");
        Assert.Empty(helper.Outcomes);
        Assert.Equal(quote ? new[] { "Helper(3) → 4 (via Caller \"caller\": (3) == 4)" } : [], CallerRows.Quotes(helper, run.Modules));
    }

    [Fact]
    public void StraightLineQuotes_RequireVerifiedSubjectIdentityAndAnExit_AndRespectOwnRows()
    {
        var count = 0;
        var quoted = 0;
        foreach (var own in new[] { false, true })
        {
            var source = "module Probe.Boundaries\nerror Fault { Bad }\nprivate pure Leaf(n: Integer): Integer rejects Fault\n check n > 0 rejects Fault.Bad\n{ return n + 1; }\nprivate pure Helper(n: Integer): Integer\n  rejects Fault\n"
                + (own ? "  verify \"own\" { (1) == 2\n    (0) rejects Fault.Bad }\n" : "")
                + "{ return Leaf(n); }\npure Caller(n: Integer): Integer\n  rejects Fault\n  verify \"caller\" { (1) == 2\n    (0) rejects Fault.Bad }\n{ return Helper(n); }\n";
            var run = Run(source);
            Assert.Empty(Errors(run));
            var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Boundaries.Helper");
            Assert.Empty(helper.Outcomes);
            foreach (var state in Enum.GetValues<VerificationState>())
            foreach (var position in new[] { 0, 2, 3 })
            foreach (var exit in new Trulic.Runtime.Verification.CallExit?[] { null, Trulic.Runtime.Verification.CallExit.Returned, Trulic.Runtime.Verification.CallExit.Rejected, Trulic.Runtime.Verification.CallExit.Threw })
            foreach (var identity in new[] { true, false })
            {
                var rejected = exit == Trulic.Runtime.Verification.CallExit.Rejected;
                var row = run.Results.Single(r => r.TargetFunction == "Probe.Boundaries.Caller" && r.State == VerificationState.Verified
                    && r.Calls is not null && r.Calls.Any(c => c.Function == helper.Target && c.Exit == (rejected ? Trulic.Runtime.Verification.CallExit.Rejected : Trulic.Runtime.Verification.CallExit.Returned)));
                var original = row.Calls!.Single(c => c.Function == helper.Target);
                var root = row.Calls!.Single(c => c.Function == row.TargetFunction) with { Parent = -1 };
                var records = new[] { original with { Parent = -1 }, root, original with { Parent = 1 }, original with { Parent = -1 } };
                records[position] = records[position] with { Exit = exit };
                row = row with { State = state, Calls = records, Subject = new CallSpan(1, 3) };
                var call = identity ? records[position] : records[position] with { };
                var covered = helper with { Runs = [(row, [(call, new System.Collections.Generic.HashSet<OutcomeKey>())])] };
                var expected = !own && state == VerificationState.Verified && position == 2 && identity
                    && exit is Trulic.Runtime.Verification.CallExit.Returned or Trulic.Runtime.Verification.CallExit.Rejected;
                var quotes = CallerRows.Quotes(covered, run.Modules);
                Assert.Equal(expected ? new[] { rejected
                    ? "Helper(0) → rejects Fault.Bad (via Caller \"caller\": (0) rejects Fault.Bad)"
                    : "Helper(1) → 2 (via Caller \"caller\": (1) == 2)" } : [], quotes);
                count++;
                quoted += quotes.Count;
            }
        }
        Assert.Equal(192, count);
        Assert.Equal(2, quoted);
    }

    [Theory]
    [InlineData("", "", "5", "5")]
    [InlineData("@Secret ", "", "[redacted]", "1")]
    [InlineData("", "@Secret ", "5", "[redacted]")]
    public void StraightLineQuotes_RedactPrivateArgumentsAndReturns(string parameterTag, string returnTag, string argument, string result)
    {
        var value = parameterTag.Length == 0 ? "n" : "1";
        var expected = parameterTag.Length == 0 ? "5" : "1";
        var source = "module Probe.Redacted\ntag Secret propagates blocks [Logging]\nprivate pure Helper(n: " + parameterTag + "Integer): " + returnTag
            + $"Integer {{ return {value}; }}\npure Caller(n: " + parameterTag + $"Integer): Integer\n  verify \"caller\" {{ (5) == {expected} }}\n{{ return Helper(n); }}\n";
        var run = Run(source);
        Assert.Empty(Errors(run));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Redacted.Helper");
        Assert.Empty(helper.Outcomes);
        Assert.Equal(new[] { $"Helper({argument}) → {result} (via Caller \"caller\": ({argument}) == {expected})" }, CallerRows.Quotes(helper, run.Modules));
    }

    public static TheoryData<string, bool, string> RejectionQuoteOwners()
    {
        var data = new TheoryData<string, bool, string>();
        foreach (var kind in new[] { "error", "alias", "shape", "entity" })
        foreach (var member in new[] { false, true })
        foreach (var prefix in new[] { "", "Host" })
            data.Add(kind, member, prefix);
        return data;
    }

    [Theory]
    [MemberData(nameof(RejectionQuoteOwners))]
    public void StraightLineQuotes_KeepTheSemanticRejectionOwner(string kind, bool member, string prefix)
    {
        var declaration = kind switch
        {
            "error" => "error Fault { Bad }",
            "alias" => "type Fault: Integer\n  check value > 0 rejects Bad(\"bad\")",
            "shape" => "shape Fault {\n  N: Integer\n  check N > 0 rejects Bad(\"bad\")\n}",
            _ => "entity Fault {\n  Id: Uuid\n  N: Integer\n  check N > 0 rejects Bad(\"bad\")\n}",
        };
        var channel = member ? "Fault.Bad" : kind == "error" ? "Fault" : "Bad";
        var source = "module Probe.Qualified\n" + declaration
            + "\nprivate pure Helper(n: Integer): Integer rejects " + channel + "\n  check n > 0 rejects Fault.Bad\n{ return n; }\n"
            + "pure Caller(n: Integer): Integer rejects " + channel
            + "\n  verify \"caller\" {\n    (1) == 1\n    (0) rejects Fault.Bad\n  }\n{ return Helper(n); }\n";
        if (kind != "error")
        {
            var construction = kind == "alias" ? "Fault(n)" : "Fault { "
                + (kind == "entity" ? "Id: \"00000000-0000-0000-0000-000000000001\", " : "") + "N: n }";
            source += "\npure ConstructFault(n: Integer): Integer rejects Fault.Bad\n"
                + "verify \"fault boundary\" {\n (0) rejects Fault.Bad\n (1) == 1\n}\n"
                + "{ let value = " + construction + "; return n; }\n";
        }
        var run = Run(source, Trulic.Compiler.Config.TrulicProjectConfig.Empty with { NamespacePrefix = prefix });
        Assert.Empty(Errors(run));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Qualified.Helper");
        Assert.Equal(Enumerable.Repeat("Check", 2), helper.Outcomes.Select(o => o.Key.Kind.ToString()));
        var expected = new[]
        {
            "Helper(1) → 1 (via Caller \"caller\": (1) == 1)",
            "Helper(0) → rejects Fault.Bad (via Caller \"caller\": (0) rejects Fault.Bad)",
        };
        Assert.Equal(expected, CallerRows.Quotes(helper, run.Modules, run.Config));
        Assert.Equal(expected, CallerRows.DocCredit(run)[helper.Target].Quotes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Host")]
    public void StraightLineQuotes_DistinguishSameNamedKindsByRuntimeIdentity(string prefix)
    {
        var run = Run("""
            module Probe.Colliding
            error Low { Bad }
            error High { Bad }
            private pure Helper(n: Integer): Integer
              rejects Low.Bad | High.Bad
              check n != 0 rejects Low.Bad
              check n != 1 rejects High.Bad
            { return n; }
            pure Caller(n: Integer): Integer
              rejects Low.Bad | High.Bad
              verify "caller" {
                (2) == 2
                (0) rejects Low.Bad
                (1) rejects High.Bad
              }
            { return Helper(n); }
            """, Trulic.Compiler.Config.TrulicProjectConfig.Empty with { NamespacePrefix = prefix });
        Assert.Empty(Errors(run));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Colliding.Helper");
        Assert.Equal(Enumerable.Repeat("Check", 4), helper.Outcomes.Select(o => o.Key.Kind.ToString()));
        var expected = new[]
        {
            "Helper(2) → 2 (via Caller \"caller\": (2) == 2)",
            "Helper(0) → rejects Low.Bad (via Caller \"caller\": (0) rejects Low.Bad)",
            "Helper(1) → rejects High.Bad (via Caller \"caller\": (1) rejects High.Bad)",
        };
        Assert.Equal(expected, CallerRows.Quotes(helper, run.Modules, run.Config));
        Assert.Equal(expected, CallerRows.DocCredit(run)[helper.Target].Quotes);
    }

    [Fact]
    public void StraightLineQuotes_KeepADeclaredRejectionPayload()
    {
        var run = Run("""
            module Probe.Payload
            error Fault { Bad(N: Integer) }
            private pure Helper(n: Integer): Integer
              rejects Fault.Bad
              check n > 0 rejects Fault.Bad { N: n }
            { return n; }
            pure Caller(n: Integer): Integer
              rejects Fault.Bad
              verify "caller" {
                (3) == 3
                (0) rejects Fault.Bad { N: 0 }
              }
            { return Helper(n); }
            """);
        Assert.Empty(Errors(run));
        var helper = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Payload.Helper");
        Assert.Equal(Enumerable.Repeat("Check", 2), helper.Outcomes.Select(o => o.Key.Kind.ToString()));
        Assert.Equal(new[]
        {
            "Helper(3) → 3 (via Caller \"caller\": (3) == 3)",
            "Helper(0) → rejects Fault.Bad(0) (via Caller \"caller\": (0) rejects Fault.Bad { N: 0 })",
        }, CallerRows.Quotes(helper, run.Modules));
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-caller-rows-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(string source, Trulic.Compiler.Config.TrulicProjectConfig? config = null)
    {
        File.WriteAllText(Path.Combine(_dir, "Through.trulic"), source.ReplaceLineEndings("\n"));
        return VerifyRunner.Run(_dir, config: config);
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
                "9:Check#0 ByExample",
                "9:Check#1 ByExample",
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
            "4 outcomes · 4 by example (1 through callers: Price \"Price\")",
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

    /// <summary>
    /// The caller's row in a quote hides a literal it passes to another
    /// function's @Secret parameter (#1384, C2), as the caller's own page
    /// hides it: by position, as a receiver written first, and after a
    /// receiver, one slot over.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheQuotes_RedactAnArgumentTheCallersRowPassesToASecretParameter(bool transition)
    {
        var source = """
            module Test.SlotQuote

            tag Secret propagates blocks [Logging]

            pure Check(pin: @Secret Integer): Integer
              verify "check" {
                (2) == 1
              }
            { return 1; }

            pure Pin(n: Integer, pin: @Secret Integer): Integer
              verify "pin" {
                (n: 1, pin: 2) == 1
              }
            { return 1; }

            pure Helper(n: Integer): Integer
              verify "own" {
                (0) == 0
              }
            { return if (n > 0) { n } else { 0 }; }

            pure Caller(x: Integer): Integer
              verify "row" {
                (Check(9150)) == 1
                ((9151).Check()) == 1
                ((1).Pin(9152)) == 1
              }
            { return Helper(x); }
            """;
        if (transition)
            source = source[..source.IndexOf("pure Caller", StringComparison.Ordinal)] + """
                union Gate {
                  Open
                  Shut
                  transitions {
                    init Open
                    Close(n: Integer) {
                      Open => Shut when Helper(n) > 0
                      Open => Open
                    }
                    verify "row" {
                      Close(Open, Check(9150)) == Shut
                      Close(Open, (9151).Check()) == Shut
                      Close(Open, (1).Pin(9152)) == Shut
                      Close(Open, 0) == Open
                    }
                  }
                }
                """;
        var run = Run(source);
        var helper = TrulicCoverage.Compute(run).Single(function => function.Target == "Test.SlotQuote.Helper");
        var expected = new[]
        {
            "Helper(1) → 1 (via Caller \"row\": (Check([redacted])) == 1)",
            "Helper(1) → 1 (via Caller \"row\": ([redacted].Check()) == 1)",
            "Helper(1) → 1 (via Caller \"row\": (1.Pin([redacted])) == 1)",
        };

        if (transition)
            expected =
            [
                "Helper(1) → 1 (via Gate \"row\": Close(Open, Check([redacted])) == Shut)",
                "Helper(1) → 1 (via Gate \"row\": Close(Open, [redacted].Check()) == Shut)",
                "Helper(1) → 1 (via Gate \"row\": Close(Open, 1.Pin([redacted])) == Shut)",
            ];
        Assert.Empty(Errors(run));
        Assert.Equal(expected, CallerRows.Quotes(helper, run.Modules));
        Assert.Equal(expected, CallerRows.DocCredit(run)[helper.Target].Quotes);
    }


    /// <summary>Quoted source uses the row host's imports, even when the credited helper belongs to another module.</summary>
    public static TheoryData<bool, bool, string, bool> ForeignParameterQuotes()
    {
        var cells = new TheoryData<bool, bool, string, bool>();
        foreach (var transition in new[] { false, true })
        foreach (var shadow in new[] { false, true })
        foreach (var (tag, hides) in new[] { ("@Secret ", true), ("@Credential ", true), ("@PII ", false), ("", false) })
            cells.Add(transition, shadow, tag, hides);
        return cells;
    }

    [Theory]
    [MemberData(nameof(ForeignParameterQuotes))]
    public void TheQuotes_KeepForeignParameterProtectionWhenItsAliasIsNotImported(bool transition, bool shadow, string tag, bool hides)
    {
        File.WriteAllText(Path.Combine(_dir, "Library.trulic"), $$"""
            module Test.Library
            tag Secret propagates blocks [Logging]
            tag Credential propagates blocks [Docs]
            tag PII propagates
            type Base: Integer
            type Count: Base
            pure Check(pin: {{tag}}Count): Integer
              verify "own" { (2) == 1 }
            { return 1; }
            pure Make(n: Integer): Count
              verify "own" { (1) == Count(1) }
            { return Count(n); }
            pure Pin(n: Integer, pin: {{tag}}Count): Integer
              verify "own" { (n: 1, pin: 2) == 1 }
            { return 1; }
            """);
        File.WriteAllText(Path.Combine(_dir, "Credited.trulic"), """
            module Test.Credited
            pure Helper(n: Integer): Integer
              verify "own" { (0) == 0 }
            { return if (n > 0) { n } else { 0 }; }
            """);
        var head = $$"""
            module Test.ForeignQuote
            import Test.Library { Check, Pin, Make }
            import Test.Credited { Helper }
            {{(shadow ? "type Count: Decimal" : "")}}
            """;
        var source = head + "\n" + (transition ? """
            union Gate {
              Open
              Shut
              transitions {
                init Open
                Close(n: Integer) {
                  Open => Shut when Helper(n) > 0
                  Open => Open
                }
                verify "row" {
                  Close(Open, Check(9150)) == Shut
                  Close(Open, Make(9151).Check()) == Shut
                  Close(Open, (1).Pin(9152)) == Shut
                  Close(Open, 0) == Open
                }
              }
            }
            """ : """
            pure Caller(x: Integer): Integer
              verify "row" {
                (Check(9150)) == 1
                (Make(9151).Check()) == 1
                ((1).Pin(9152)) == 1
              }
            { return Helper(x); }
            """);
        var run = Run(source);
        Assert.Empty(Errors(run));
        var helper = TrulicCoverage.Compute(run).Single(function => function.Target == "Test.Credited.Helper");
        string Value(string value) => hides ? "[redacted]" : value;
        var calls = new[] { $"Check({Value("9150")})", hides ? "[redacted].Check()" : "Make(9151).Check()", $"1.Pin({Value("9152")})" };
        var expected = calls.Select(call => transition
            ? $"Helper(1) → 1 (via Gate \"row\": Close(Open, {call}) == Shut)"
            : $"Helper(1) → 1 (via Caller \"row\": ({call}) == 1)").ToArray();
        Assert.Equal(expected, CallerRows.Quotes(helper, run.Modules));
        Assert.Equal(expected, CallerRows.DocCredit(run)[helper.Target].Quotes);
    }

    [Fact]
    public void TheQuotes_PreserveReorderedNamedBindings_WhenARowInputIsRedacted()
    {
        var run = Run("""
            module Test.NamedSecret

            tag Secret propagates blocks [Logging]

            private pure Mask(secret: Integer, plain: Integer): Integer
            { return plain; }

            pure Login(secret: @Secret Integer, plain: Integer): Integer
              verify "login" {
                (plain: 20, secret: 9876) == 20
              }
            { return Mask(secret, plain); }
            """);
        var mask = TrulicCoverage.Compute(run).Single(function =>
            function.Target == "Test.NamedSecret.Mask");
        var expected = new[]
        {
            "Mask([redacted], 20) → 20 (via Login \"login\": (plain: 20, secret: [redacted]) == 20)",
        };

        Assert.Empty(Errors(run));
        Assert.Equal(expected, CallerRows.Quotes(mask, run.Modules));
        Assert.Equal(expected, CallerRows.DocCredit(run)[mask.Target].Quotes);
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
    private const string TaggedPayloads = """
        module Probe

        tag Secret propagates blocks [Logging]

        union Credential { Card(@Secret Pin: Integer) }

        union Pair { Both(@Secret Pin: Integer, N: Integer) }

        error AuthError { Denied(@Secret Pin: Integer) }

        shape User {
          @Secret
          Pin: Integer
          N: Integer
        }

        """;

    /// <summary>
    /// A caller's quote redacts a rendered value that may show a tagged field
    /// (ADR-0017), whatever spelling renders it: a variant by position
    /// (<c>Card(987651)</c>), a variant by name, an error kind a call
    /// rejected with, a variant inside a list, and a shape
    /// (<c>User { Pin = … }</c>). The rendering is redacted whole.
    /// </summary>
    [Theory]
    [InlineData("positional variant", "c: Credential", "Credential.Card(1)", "Credential.Card(987651)", "987651",
        "Check([redacted], 20) → 10 (via Login \"login\": (Credential.Card([redacted]), 20) == 10)")]
    [InlineData("named variant", "c: Pair", "Pair.Both { Pin: 1, N: 2 }", "Pair.Both { Pin: 987652, N: 2 }", "987652",
        "Check([redacted], 20) → 10 (via Login \"login\": (Pair.Both { Pin: [redacted], N: 2 }, 20) == 10)")]
    [InlineData("variant in a list", "c: List<Credential>", "[Credential.Card(1)]", "[Credential.Card(987654)]", "987654",
        "Check([redacted], 20) → 10 (via Login \"login\": ([Credential.Card([redacted])], 20) == 10)")]
    [InlineData("shape", "c: User", "User { Pin: 1, N: 2 }", "User { Pin: 987655, N: 2 }", "987655",
        "Check([redacted], 20) → 10 (via Login \"login\": (User { Pin: [redacted], N: 2 }, 20) == 10)")]
    public void TheQuotes_RedactAnArgumentWhoseRenderingMayShowATaggedField(
        string shape, string parameter, string own, string callers, string secret, string expected)
    {
        _ = shape;
        var run = Run(TaggedPayloads + $$"""
            pure Check({{parameter}}, n: Integer): Integer
              verify "check" { ({{own}}, 5) == 5 }
            {
              if (n > 10) {
                return 10;
              }
              return n;
            }

            pure Login({{parameter}}, n: Integer): Integer
              verify "login" { ({{callers}}, 20) == 10 }
            {
              return Check(c, n);
            }
            """);
        var check = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Check");

        Assert.Empty(Errors(run));
        var quotes = CallerRows.Quotes(check, run.Modules);
        Assert.Equal([expected], quotes);
        Assert.DoesNotContain(quotes, quote => quote.Contains(secret, StringComparison.Ordinal));
    }

    /// <summary>An error kind a call gave renders by position
    /// (<c>Denied(987653)</c>); its tagged field redacts the result. A call
    /// that rejects with the kind is read through the same check
    /// (<c>CallerRows</c> redacts <c>call.Result</c> before it qualifies a
    /// rejection).</summary>
    [Fact]
    public void TheQuotes_RedactAnErrorKindWhoseFieldIsTagged()
    {
        var run = Run(TaggedPayloads + """
            pure Deny(pin: Integer, n: Integer): AuthError
              verify "deny" { (1, 5) == AuthError.Denied(0) }
            {
              if (n > 10) {
                return AuthError.Denied(pin);
              }
              return AuthError.Denied(0);
            }

            pure Login(pin: @Secret Integer, n: Integer): AuthError
              verify "login" { (987653, 20) == AuthError.Denied(987653) }
            {
              return Deny(pin, n);
            }
            """);
        var deny = TrulicCoverage.Compute(run).Single(f => f.Target == "Probe.Deny");

        Assert.Empty(Errors(run));
        var quotes = CallerRows.Quotes(deny, run.Modules);
        Assert.Equal(["Deny([redacted], 20) → [redacted] (via Login \"login\": ([redacted], 20) == AuthError.Denied([redacted]))"], quotes);
        Assert.DoesNotContain(quotes, quote => quote.Contains("987653", StringComparison.Ordinal));
    }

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
