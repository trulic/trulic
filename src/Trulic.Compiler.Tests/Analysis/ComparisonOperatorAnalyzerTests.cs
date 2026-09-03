using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="ComparisonOperatorAnalyzer"/> (#404, #908): an ordering
/// operator (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>) in a verify /
/// proof / conjecture ROW over a type the language leaves unordered.
/// <para>
/// The rule raises no code of its own. It lowers the row to the comparison it
/// states and hands that to the two rules that own the operator tables, so the
/// row reports what its `where` twin reports — TRULIC2117 for a governed scalar
/// pair, TRULIC2107 for a temporal one — and the emitter's defensive
/// <c>InvalidOperationException</c> on a <c>Bytes</c> ordering stays
/// unreachable.
/// </para>
/// </summary>
public class ComparisonOperatorAnalyzerTests
{
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Analyze(string src)
    {
        var module = TrulicParser.Parse(src);
        return ComparisonOperatorAnalyzer.Analyze(module, [module]);
    }

    [Theory]
    [InlineData("<")]
    [InlineData("<=")]
    [InlineData(">")]
    [InlineData(">=")]
    public void Flags_OrderingOperator_OnBytesSuccessType(string op)
    {
        var d = Analyze($$"""
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "ordering" {
                (Bytes.Empty) {{op}} Bytes.FromHex("0102")
              }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.UndefinedScalarArithmetic, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("Bytes", hit.Message);
        Assert.Contains(op, hit.Message);
        // Location points at the offending row, not (0,0).
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void Allows_Equality_OnBytesSuccessType()
    {
        // == / != are the meaningful comparisons on Bytes (structural).
        var d = Analyze("""
            extern module Test.Ext impl "M.impl.cs"

            public extern Sha256(data: Bytes): Bytes
              verify "vector" {
                (Bytes.Empty) == Bytes.FromHex("00ff")
              }
            """);

        Assert.Empty(d);
    }

    [Fact]
    public void Allows_OrderingOperator_OnIntegerSuccessType()
    {
        // Integer has a defined ordering — ordering rows are fine there.
        var d = Analyze("""
            module T

            pure Double(n: Integer): Integer
              verify "monotone" {
                (3) > 5
              }
            {
              return n * 2;
            }
            """);

        Assert.Empty(d);
    }

    [Fact]
    public void Flags_OrderingOperator_OnAliasOverBytes()
    {
        // An alias over Bytes inherits Bytes's lack of ordering.
        var d = Analyze("""
            extern module Test.Ext impl "M.impl.cs"

            type Digest: Bytes

            public extern Hash(data: Bytes): Digest
              verify "ordering" {
                (Bytes.Empty) < Bytes.FromHex("0102")
              }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.UndefinedScalarArithmetic, hit.Code);
    }

    [Fact]
    public void CrossModuleAliasCollision_ResolvesInDeclaringModuleScope()
    {
        // Two unrelated modules declare a same-named alias `Digest` over
        // different bases. Each resolves through its own symbol table, so the
        // Integer alias can never (depending on processing order) mask the Bytes
        // one — the foreign alias is not even visible.
        var bytesMod = TrulicParser.Parse("""
            module Hashing
            type Digest: Bytes
            pure Hash(data: Bytes): Digest
              verify "ordering" {
                (Bytes.Empty) < Bytes.FromHex("0102")
              }
            { return data; }
            """);
        var intMod = TrulicParser.Parse("""
            module Counting
            type Digest: Integer
            pure Count(n: Integer): Digest
              verify "monotone" { (3) > 5 }
            { return n; }
            """);

        // The Bytes-aliased module is flagged for the ordering row.
        var bytesDiags = ComparisonOperatorAnalyzer.Analyze(bytesMod, [bytesMod, intMod]);
        Assert.Single(bytesDiags, d => d.Code == DiagnosticCodes.UndefinedScalarArithmetic);

        // The Integer-aliased module is orderable — the foreign Bytes alias
        // must not bleed in and produce a false positive.
        var intDiags = ComparisonOperatorAnalyzer.Analyze(intMod, [bytesMod, intMod]);
        Assert.Empty(intDiags);
    }

    [Fact]
    public void Flags_OrderingOperator_OnImportedAliasOverBytes_UsedBare()
    {
        // An alias over Bytes imported from another module and referenced *bare*
        // must still resolve to Bytes — the regression: the prior segment-keyed
        // map looked the bare name up in the local module's scope only, missed
        // it, and let the emitter crash on the ordering row instead.
        var lib = TrulicParser.Parse("""
            module Lib.Hashing
            type Digest: Bytes
            """);
        var app = TrulicParser.Parse("""
            module App
            import Lib.Hashing { Digest }
            pure MakeDigest(data: Bytes): Digest
              verify "ordering" {
                (Bytes.Empty) < Bytes.FromHex("0102")
              }
            { return data; }
            """);

        var diags = ComparisonOperatorAnalyzer.Analyze(app, [lib, app]);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedScalarArithmetic);
    }

    /// <summary>
    /// A `proof` row carries the same ordering the rule already refuses in a
    /// `verify` row. The rule read two block kinds and the language reads three,
    /// so the same program was an error written one way and legal written the
    /// other (#908).
    /// </summary>
    [Theory]
    [InlineData("Boolean", "true")]
    [InlineData("Uuid", "\"0195b7a0-0000-7000-8000-000000000000\"")]
    [InlineData("Bytes", "Bytes.Empty")]
    public void Flags_OrderingOperator_InAProofRow(string type, string literal)
    {
        var d = Analyze($$"""
            module T

            pure Keep(v: {{type}}): {{type}}
              proof "ordering" forall (v: {{type}}) {
                ({{literal}}) >= v
              }
            {
              return v;
            }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(DiagnosticCodes.UndefinedScalarArithmetic, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        // The OWNER's message, not one this rule writes: a row states the
        // comparison its `where` twin states, so it reads back the same way.
        Assert.StartsWith(
            $"`{type} >= {type}` is not an operation this language defines.",
            hit.Message,
            System.StringComparison.Ordinal);
        Assert.True(hit.Location.Line > 0);
    }

    /// <summary>
    /// The same widening on the two block kinds the rule already read. A
    /// `Boolean` ordering was refused for a `Bytes` result and silent for a
    /// `Boolean` one, because the orderless set was a hard-coded name.
    /// </summary>
    [Theory]
    [InlineData("verify \"ordering\" {\n    (true) >= false\n  }")]
    [InlineData("conjecture \"ordering\" forall (v: Boolean) {\n    (true) >= v\n  }")]
    public void Flags_OrderingOperator_OnAScalarTheLanguageDoesNotOrder(string block)
    {
        var d = Analyze($$"""
            module T

            pure Keep(v: Boolean): Boolean
              {{block}}
            {
              return v;
            }
            """);

        Assert.Single(d, x => x.Code == DiagnosticCodes.UndefinedScalarArithmetic);
    }

    /// <summary>
    /// The language answers an ordering from TWO tables, and a row must ask
    /// both. `ClassifyScalarArithmetic` declines every temporal name so that one
    /// fault keeps one cause, so a rule that asks it alone is silent on a
    /// `CalendarDuration` — which carries no operator at all, a month being no
    /// count of ticks (#798).
    /// <para>
    /// `TemporalArithmeticAnalyzer` owns this for an expression and cannot read
    /// a row, so before this the same claim was an error written as a `where`
    /// clause and a tier warning written as a row.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("CalendarDuration", "TRULIC2107")]
    [InlineData("Zone", "TRULIC2117")]
    public void Flags_OrderingOperator_OnATemporalNameThatCarriesNoOrdering(string type, string code)
    {
        var d = Analyze($$"""
            module T

            pure Keep(v: {{type}}): {{type}}
              proof "ordering" forall (v: {{type}}) {
                (v) >= v
              }
            {
              return v;
            }
            """);

        var hit = Assert.Single(d);
        Assert.Equal(code, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains(type, hit.Message, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// A row and its `where` twin state ONE claim, so the language answers them
    /// identically — the same code, the same message (#908).
    /// <para>
    /// This is an IDENTITY, not an agreement. Earlier the row carried a rule of
    /// its own, and the twins were only asserted to agree on WHETHER they
    /// errored, which let the row's answer drift a coordinate at a time. The row
    /// is lowered to the comparison it states now, so there is one answer being
    /// compared against itself.
    /// </para>
    /// <para>
    /// The comparand is the axis that moved last. A LITERAL target-types against
    /// the result (#794), so `"180.00:00:00"` IS a `Duration` here; a BINDING
    /// does not, and reading only literals is what left `(v, n) >= n` silent
    /// while its twin errored.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("String", "\"a\"", "5")]
    [InlineData("Duration", "\"PT1H\"", "\"180.00:00:00\"")]
    [InlineData("Integer", "1", "5")]
    [InlineData("Decimal", "1.5", "5")]
    [InlineData("CalendarDuration", "CalendarDuration.Months(1)", "\"P1M\"")]
    [InlineData("String", "\"a\"", "n")]
    [InlineData("Integer", "1", "n")]
    [InlineData("Duration", "\"PT1H\"", "n")]
    // A member-access comparand. `Bytes.Empty` is a value spelling, not a call,
    // and it was the shape no cell had: every `Bytes` cell wrote
    // `Bytes.FromHex("…")`, which types because it is a call (#404, #908).
    [InlineData("Bytes", "Bytes.FromHex(\"00ff\")", "Bytes.Empty")]
    // A `Uuid` value spelling. `Uuid.Empty` typed to nothing and the pair went
    // unread, so this ordering COMPILED into the host's `Guid` order — an order
    // the language never defined — and the tier reported it `Verified`.
    [InlineData("Uuid", "Uuid.Empty", "Uuid.Empty")]
    public void ARowAndItsWhereTwin_ReportTheSameDiagnostics(
        string type, string literal, string expected)
    {
        var row = Diagnose(Module(type, literal, Row(type, expected)));
        var where = Diagnose(Module(type, literal, Where(type, expected)));

        Assert.Equal(
            row.Select(d => (d.Code, d.Message, d.Severity)).ToList(),
            where.Select(d => (d.Code, d.Message, d.Severity)).ToList());
    }

    /// <summary>
    /// Which cells the identity above is an identity ON. Without this, a change
    /// that silenced BOTH routes would pass as agreement.
    /// </summary>
    [Theory]
    [InlineData("String", "\"a\"", "5", "TRULIC2117")]
    [InlineData("String", "\"a\"", "n", "TRULIC2117")]
    [InlineData("CalendarDuration", "CalendarDuration.Months(1)", "\"P1M\"", "TRULIC2107")]
    [InlineData("Duration", "\"PT1H\"", "\"180.00:00:00\"", null)]
    [InlineData("Integer", "1", "5", null)]
    [InlineData("Integer", "1", "n", null)]
    [InlineData("Bytes", "Bytes.FromHex(\"00ff\")", "Bytes.Empty", "TRULIC2117")]
    [InlineData("Uuid", "Uuid.Empty", "Uuid.Empty", "TRULIC2117")]
    public void ARowReportsTheCodeItsOwnerRaises(
        string type, string literal, string expected, string? code)
    {
        var row = Diagnose(Module(type, literal, Row(type, expected)));

        if (code is null)
        {
            Assert.DoesNotContain(row, d => d.Severity == DiagnosticSeverity.Error);
            return;
        }

        Assert.Contains(row, d => d.Code == code && d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// A `proof` sees its function's parameters whether or not the `forall`
    /// quantifies them, so a row whose comparand is an unquantified parameter
    /// states the same claim its `where` twin does. The rule kept its own copy
    /// of that scope and seeded only the bindings, so the row went silent
    /// (probe 839's failure mode, #908).
    /// </summary>
    [Fact]
    public void ARowWhoseComparandIsAnUnquantifiedParameter_ReadsLikeItsTwin()
    {
        const string module = """
            module T

            pure Keep(v: String, n: Integer): String
              verify "keeps its input" {
                ("a", 1) == "a"
              }
              proof "ordering" forall (v: String) {
                (v, n) >= n
              }
            {
              return v;
            }
            """;

        var row = Diagnose(module);
        var where = Diagnose(module.Replace(
            "proof \"ordering\" forall (v: String) {\n    (v, n) >= n\n  }",
            "proof \"ordering\" forall (v: String) where (Keep(v, n) >= n) {\n    (v, n) == v\n  }",
            System.StringComparison.Ordinal));

        Assert.Contains(row, d => d.Code == "TRULIC2117" && d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            where.Select(d => (d.Code, d.Message, d.Severity)).ToList(),
            row.Select(d => (d.Code, d.Message, d.Severity)).ToList());
    }

    /// <summary>
    /// A comparand the binder cannot type at all. The pair rule needs both
    /// operands, and that is right for a question about a pair — but an
    /// ORDERING over a name that carries none is refused against every partner,
    /// so an untyped one withholds nothing (#908).
    /// <para>
    /// A <c>rejects</c>-bearing callee is the case that got through: its call is
    /// Result-shaped at a handling <c>match</c>, so the binder declines to type
    /// it, and the row reached the emitter's own refusal — the throw whose
    /// comment calls itself unreachable. An <c>extern</c> callee declines for
    /// the same reason, and it is what #404 was filed for.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Bytes", "Bytes.Empty", "TRULIC2117")]
    [InlineData("Uuid", "Uuid.Empty", "TRULIC2117")]
    [InlineData("CalendarDuration", "CalendarDuration.Months(1)", "TRULIC2107")]
    public void AnOrderingOverAnUnorderableName_IsRefusedWhateverTheOtherSideIs(
        string type, string literal, string code)
    {
        // `Undecodable` rejects, so its call is Result-shaped at a handling
        // `match` and the binder declines it. The left operand still types.
        var row = Diagnose($$"""
            module T

            error DecodeError { Bad }

            pure Undecodable(hex: String): {{type}}
              rejects DecodeError
              verify "decodes" {
                ("00ff") == {{literal}}
              }
            {
              return {{literal}};
            }

            pure Keep(v: {{type}}): {{type}}
              verify "ordering" {
                ({{literal}}) >= Undecodable("00ff")
              }
            {
              return v;
            }
            """);

        Assert.Contains(row, d => d.Code == code && d.Severity == DiagnosticSeverity.Error);
    }

    private static string Row(string type, string expected) =>
        $"proof \"ordering\" forall (v: {type}, n: Integer) {{\n    (v, n) >= {expected}\n  }}";

    // A `where` clause is an ordinary expression, so the subject application has
    // to be written out: `(v, n)` there is a parenthesized expression, not a row.
    private static string Where(string type, string expected) =>
        $"proof \"ordering\" forall (v: {type}, n: Integer) where (Keep(v, n) >= {expected}) {{\n    (v, n) == v\n  }}";

    private static string Module(string type, string literal, string block) => $$"""
        module T

        pure Keep(v: {{type}}, n: Integer): {{type}}
          verify "keeps its input" {
            ({{literal}}, 1) == {{literal}}
          }
          {{block}}
        {
          return v;
        }
        """;

    /// <summary>Every analysis diagnostic, so the two routes are compared
    /// through the same pipeline a build runs.</summary>
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Diagnose(string src) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(src)]).Diagnostics;

    /// <summary>
    /// Silence corpus. Each of these orders in this language or belongs to
    /// another rule, so this one must stay quiet on all of them.
    /// <para>
    /// A `String` orders by §3.1.2. A `DateTime` and the timeline names are
    /// <c>TemporalArithmeticAnalyzer</c>'s, and the table declines them so one
    /// fault keeps one cause. A shape is not a governed scalar and no rule
    /// answers for it yet, so the proof tier refuses it with a reason
    /// (<c>UnorderableSortRefusalTests</c>).
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("String", "\"a\"", "")]
    [InlineData("Integer", "5", "")]
    [InlineData("Decimal", "1.5", "")]
    [InlineData("DateTime", "\"2026-01-01T09:30\"", "")]
    [InlineData("Instant", "\"2026-01-01T00:00:00Z\"", "")]
    [InlineData("Date", "\"2026-01-01\"", "")]
    [InlineData("Time", "\"09:30\"", "")]
    [InlineData("Duration", "\"PT1H\"", "")]
    [InlineData("Box", "Box { N: 1 }", "shape Box { N: Integer }")]
    public void Allows_OrderingOperator_WhereThisRuleIsNotTheOwner(
        string type, string literal, string extra)
    {
        var d = Analyze($$"""
            module T

            {{extra}}

            pure Keep(v: {{type}}): {{type}}
              proof "ordering" forall (v: {{type}}) {
                ({{literal}}) >= v
              }
            {
              return v;
            }
            """);

        Assert.Empty(d);
    }

    [Fact]
    public void Flags_OrderingOperator_OnAliasImportedUnderModuleAlias()
    {
        // `import … as Crypto` registers the alias under the custom import-alias
        // segment, not the source module's last segment. The prior segment-keyed
        // map would look `Digest` up under the local module and miss it;
        // resolving through the symbol table finds the imported entry regardless
        // of which import-alias brought it in.
        var lib = TrulicParser.Parse("""
            module Lib.Hashing
            type Digest: Bytes
            """);
        var app = TrulicParser.Parse("""
            module App
            import Lib.Hashing as Crypto { Digest }
            pure MakeDigest(data: Bytes): Digest
              verify "ordering" {
                (Bytes.Empty) > Bytes.FromHex("0102")
              }
            { return data; }
            """);

        var diags = ComparisonOperatorAnalyzer.Analyze(app, [lib, app]);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedScalarArithmetic);
    }
}
