using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="ComparisonOperatorAnalyzer"/> (#404): an ordering
/// operator (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>) in a verify /
/// conjecture row whose verified function's success type has no defined
/// ordering (e.g. <c>Bytes</c>) is rejected with a located TRULIC2055
/// diagnostic instead of crashing the manifest emitter with an
/// <c>InvalidOperationException</c>.
/// </summary>
public class ComparisonOperatorAnalyzerTests
{
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Analyze(string src)
    {
        var module = TrulicParser.Parse(src);
        return ComparisonOperatorAnalyzer.Analyze(module, BuildTable(module, module), [module]);
    }

    /// <summary>Build the symbol table for <paramref name="target"/> exactly as
    /// <see cref="SemanticAnalyzer"/> does — register every module, then resolve
    /// imports — so imported and import-aliased type references resolve in the
    /// analyzer under test.</summary>
    private static SymbolTable BuildTable(ModuleDecl target, params ModuleDecl[] all)
    {
        var tables = new System.Collections.Generic.Dictionary<string, SymbolTable>();
        foreach (var m in all)
        {
            var t = new SymbolTable(m.Name);
            t.Register(m);
            tables[m.Name] = t;
        }
        foreach (var m in all)
            foreach (var import in m.Imports)
                if (tables.TryGetValue(import.ModulePath, out var source))
                    tables[m.Name].ImportFrom(source, import);
        return tables[target.Name];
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
        Assert.Equal(DiagnosticCodes.UnsupportedComparisonOperator, hit.Code);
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
        Assert.Equal(DiagnosticCodes.UnsupportedComparisonOperator, hit.Code);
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
        var bytesDiags = ComparisonOperatorAnalyzer.Analyze(bytesMod, BuildTable(bytesMod, bytesMod, intMod), [bytesMod, intMod]);
        Assert.Single(bytesDiags, d => d.Code == DiagnosticCodes.UnsupportedComparisonOperator);

        // The Integer-aliased module is orderable — the foreign Bytes alias
        // must not bleed in and produce a false positive.
        var intDiags = ComparisonOperatorAnalyzer.Analyze(intMod, BuildTable(intMod, bytesMod, intMod), [bytesMod, intMod]);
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

        var diags = ComparisonOperatorAnalyzer.Analyze(app, BuildTable(app, lib, app), [lib, app]);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.UnsupportedComparisonOperator);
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
        Assert.Equal(DiagnosticCodes.UnsupportedComparisonOperator, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal(
            $"operator `>=` is not defined on type `{type}` — it has no ordering, "
            + "so only `==` and `!=` are allowed in a verify, proof or conjecture row",
            hit.Message);
        Assert.True(hit.Location.Line > 0);
    }

    /// <summary>
    /// The same widening on the two block kinds the rule already read. A
    /// `Boolean` ordering was refused for a `Bytes` result and silent for a
    /// `Boolean` one, because the orderless set was a hard-coded name.
    /// </summary>
    [Theory]
    [InlineData("verify \"ordering\" {\n    (true) >= v\n  }")]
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

        Assert.Single(d, x => x.Code == DiagnosticCodes.UnsupportedComparisonOperator);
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
    [InlineData("CalendarDuration")]
    [InlineData("Zone")]
    public void Flags_OrderingOperator_OnATemporalNameThatCarriesNoOrdering(string type)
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
        Assert.Equal(DiagnosticCodes.UnsupportedComparisonOperator, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains(type, hit.Message, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// A row and its `where` twin state ONE claim, so the language answers them
    /// the same way. The rule keyed on the verified function's result alone, so
    /// a row asked the tables about `(String, String)` while the claim compared
    /// a `String` with an `Integer` (#908).
    /// <para>
    /// The two routes raise different codes — TRULIC2055 reads a row and
    /// TRULIC2117 reads an expression, from one table (§6.9.2) — so the property
    /// is that each route errors, not that they print the same code.
    /// </para>
    /// <para>
    /// The legal pair is the one that makes this dangerous. A row's literal
    /// TARGET-TYPES against the result (#794): `"180.00:00:00"` IS a `Duration`
    /// in a `Duration` row, and reading it as a `String` would refuse a correct
    /// program with a non-overridable error. The row rule asks the binder's
    /// target-typing owner rather than re-deriving the rule, so both cells below
    /// answer identically on both routes.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("String", "\"a\"", "5", true)]
    [InlineData("Duration", "\"PT1H\"", "\"180.00:00:00\"", false)]
    [InlineData("Integer", "1", "5", false)]
    [InlineData("Decimal", "1.5", "5", false)]
    public void ARowAndItsWhereTwin_AgreeOnWhetherTheLanguageRefusesTheOrdering(
        string type, string literal, string expected, bool refused)
    {
        var row = Diagnose($$"""
            module T

            pure Keep(v: {{type}}): {{type}}
              verify "keeps its input" {
                ({{literal}}) == {{literal}}
              }
              proof "ordering" forall (v: {{type}}) {
                (v) >= {{expected}}
              }
            {
              return v;
            }
            """);

        var where = Diagnose($$"""
            module T

            pure Keep(v: {{type}}): {{type}}
              verify "keeps its input" {
                ({{literal}}) == {{literal}}
              }
              proof "ordering" forall (v: {{type}}) where ((v) >= {{expected}}) {
                (v) == v
              }
            {
              return v;
            }
            """);

        Assert.Equal(refused, row.Any(d => d.Code == DiagnosticCodes.UnsupportedComparisonOperator));
        Assert.Equal(refused, where.Any(d => d.Code == DiagnosticCodes.UndefinedScalarArithmetic));

        // Neither route invents a SECOND fault, and neither stays silent on the
        // refused pair: one error each, on both sides, or none on both.
        Assert.Equal(refused, row.Any(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Equal(refused, where.Any(d => d.Severity == DiagnosticSeverity.Error));
    }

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

        var diags = ComparisonOperatorAnalyzer.Analyze(app, BuildTable(app, lib, app), [lib, app]);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.UnsupportedComparisonOperator);
    }
}
