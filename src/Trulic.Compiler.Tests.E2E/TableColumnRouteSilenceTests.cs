using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// THE SILENCE CORPUS for TRULIC2101 over decision-table cells (#678). The code
/// is a non-overridable error, so a false positive cannot be suppressed: a
/// column route the rule mis-types refuses a legal program with no way out.
/// This corpus is therefore the evidence for the safe direction — every route a
/// column can bind through, asserted analysis-quiet AND emit-compiling through
/// Roslyn.
/// <para>
/// <b>The axis is derived, in two halves.</b> The SYNTACTIC half comes from
/// <c>Parser.ParseTableExpr</c>, which accepts one token shape for a column —
/// a lower-case <c>Identifier</c> — and is pinned by
/// <see cref="TheColumnGrammar_AdmitsOnlyABareLowerCaseName"/>. So the axis that
/// remains is the BINDING half: what can bind such a name at a table site,
/// which is <see cref="BoundSites"/>' set of binders, crossed with the types
/// <see cref="ExpressionTypes"/> can give one.
/// </para>
/// <para>
/// <b>Routes that cannot be expressed</b>, logged rather than dropped:
/// </para>
/// <list type="bullet">
///   <item>A FIELD PATH (<c>self.Limit</c>, <c>gate.Limit</c>). A field name
///   must start upper-case and a column must be lower-case, so neither spelling
///   parses. A member-path column exists only after a rewrite — the
///   <c>self.&lt;field&gt;</c> handle <c>SelfFieldNormalizer</c> puts back, and
///   the <c>.Value</c> unwrap a refined alias gets — and the refined-alias route
///   below covers the one the binder must see through.</item>
///   <item>A DECLARATION-LEVEL <c>check</c> clause on a shape or an entity. Its
///   scope holds field names only, and those cannot spell a column. A refined
///   alias's check is the one declaration-level position that can, because it
///   binds the lower-case <c>value</c>; it is a route below.</item>
/// </list>
/// <para>
/// A lowercase name at the top of a cell or an arm binds the whole value
/// (#1241, D16), so <c>(other) =&gt; other</c> and <c>m =&gt; …</c> are routes
/// below; before D16 the cell bound nothing and its body's reference was
/// TRULIC2002.
/// </para>
/// <para>
/// <b>The route list is kept by hand.</b> Nothing enumerates the binders
/// <see cref="BoundSites"/> threads, so a binder added later joins no list here.
/// What a missing route costs is a non-overridable false positive nobody
/// measured, which is why each route asserts BOTH directions: quiet on the legal
/// program, and refused once one cell is perturbed into an ill-typed one.
/// </para>
/// </summary>
public class TableColumnRouteSilenceTests
{
    /// <summary>
    /// One route per case, each a complete program. Split per route so a
    /// refusal in one cannot hide what another still lets through.
    /// </summary>
    public static TheoryData<string, string> Routes()
    {
        var data = new TheoryData<string, string>();
        foreach (var (route, source) in RouteSources)
            data.Add(route, source);
        return data;
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void EveryColumnRoute_IsQuietAndEmitsCompilingCode(string route, string source)
    {
        Assert.False(string.IsNullOrWhiteSpace(route));
        CodeGenCompilationTests.AssertEmittedCodeCompiles(source);
    }

    /// <summary>
    /// The rule is silent on these programs for the right reason — nothing in
    /// them is ill-typed — rather than because it never ran. Each route is
    /// perturbed into an ill-typed cell and must then be refused, so a route
    /// that quietly declines is distinguishable from one that is quiet.
    /// </summary>
    [Theory]
    [MemberData(nameof(PerturbedRoutes))]
    public void APerturbedCell_IsRefusedOnTheSameRoute(string route, string source)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        Assert.True(
            diagnostics.Any(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch),
            $"{route}: an ill-typed cell was NOT refused, so the quiet case above proves nothing. "
            + "Codes: " + string.Join(", ", diagnostics.Select(d => d.Code)));
    }

    public static TheoryData<string, string> PerturbedRoutes()
    {
        var data = new TheoryData<string, string>();
        foreach (var (route, source) in RouteSources)
        {
            if (Perturbation(route) is not { } perturbed)
                continue;
            data.Add(route, perturbed);
        }
        return data;
    }

    /// <summary>
    /// The perturbation is the SAME program with one cell's literal replaced by
    /// one of the wrong class. A route with no perturbation is named here, not
    /// omitted silently: a union column's cells are variant names rather than
    /// literals, and the payload position carries its own route.
    /// </summary>
    private static string? Perturbation(string route)
    {
        var source = RouteSources.First(r => r.Route == route).Source;
        return route switch
        {
            "parameter" => source.Replace("(255) => 1", "(true) => 1", StringComparison.Ordinal),
            "alias over Integer" => source.Replace("(7) => 1", "(true) => 1", StringComparison.Ordinal),
            "alias over Decimal" => source.Replace("(2.5) => 1", "(true) => 1", StringComparison.Ordinal),
            "alias over String" => source.Replace("(\"x\") => 1", "(1) => 1", StringComparison.Ordinal),
            "refined alias" => source.Replace("(200) => 1", "(9223372036854775808) => 1", StringComparison.Ordinal),
            "refined alias check binding" =>
                source.Replace("(0) => false", "(9223372036854775808) => false", StringComparison.Ordinal),
            "let binding" => source.Replace("(9) => 1", "(true) => 1", StringComparison.Ordinal),
            "lambda parameter" =>
                source.Replace("(3) => \"hit\"", "(9223372036854775808) => \"hit\"", StringComparison.Ordinal),
            "match arm payload" => source.Replace("(5) => 1", "(true) => 1", StringComparison.Ordinal),
            "match arm top binder" => source.Replace("(5) => 1", "(true) => 1", StringComparison.Ordinal),
            "table cell binder" => source.Replace("(4) => 1", "(true) => 1", StringComparison.Ordinal),
            "event payload through a let" =>
                source.Replace("(5) => 10", "(true) => 10", StringComparison.Ordinal),
            "variant cell payload" =>
                source.Replace("(Ready(level))", "(Ready(true))", StringComparison.Ordinal),
            // A union column's own cells are variant names, and a wildcard
            // column has no literal at all. Neither carries a literal to
            // perturb; the payload route above covers the literal inside one.
            "union column" or "wildcard column" => null,
            _ => throw new ArgumentOutOfRangeException(
                nameof(route), route, "Add a perturbation, or name why the route has none."),
        };
    }

    /// <summary>
    /// The binding half of the axis, derived from what <see cref="BoundSites"/>
    /// binds: every route below must be a name the binder threads into the
    /// table's scope. The claim is checked rather than asserted in prose — the
    /// test reads the binder's own answer at each table site.
    /// </summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public void EveryRoutesColumnName_IsBoundByTheBinderAtTheTableSite(string route, string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);

        var sites = ExpressionRootEnumerator.EmittedRoots(module)
            .SelectMany(root => BoundSites.Collect(root, analysis, static n => n is TableExpr))
            .ToList();
        Assert.NotEmpty(sites);

        foreach (var site in sites)
        {
            var table = (TableExpr)site.Node;
            foreach (var input in table.InputVars)
            {
                var name = Assert.IsType<IdentifierExpr>(
                    ExpressionTypes.PeelValueAccess(input, site.Scope, analysis)).Name;
                Assert.True(
                    ExpressionTypes.TypeNameOf(input, site.Scope, analysis) is not null,
                    $"{route}: the binder gives column '{name}' no type at its table site, so "
                    + "the rule would decline there and the quiet case proves nothing.");
            }
        }
    }

    /// <summary>
    /// The syntactic half of the axis. A column is exactly one lower-case
    /// <c>Identifier</c> token, so no field path, literal, call or nested
    /// expression can be a column in source. That is what leaves the binding
    /// half as the whole remaining axis.
    /// </summary>
    [Theory]
    [InlineData("x", true)]
    [InlineData("Limit", false)]
    [InlineData("x.Field", false)]
    [InlineData("1", false)]
    [InlineData("f(x)", false)]
    [InlineData("x + 1", false)]
    public void TheColumnGrammar_AdmitsOnlyABareLowerCaseName(string column, bool parses)
    {
        var source = $$"""
            module Test.Grammar
            pure Pick(x: Integer): Integer {
              return table ({{column}}) {
                (0) => 0
                (_) => 1
              };
            }
            """;

        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.Equal(parses, module is not null && diagnostics.Count == 0);
    }

    private static readonly (string Route, string Source)[] RouteSources =
    [
        ("parameter", """
            module Route.Parameter
            pure Pick(b: Integer): Integer
              verify "a whole-number cell" {
                (255) == 1
                (1) == 0
              }
            {
              return table (b) {
                (255) => 1
                (_) => 0
              };
            }
            """),

        ("alias over Integer", """
            module Route.AliasInteger
            type Count: Integer
            pure Pick(c: Count): Integer
              verify "an alias renaming Integer" {
                (7) == 1
                (1) == 0
              }
            {
              return table (c) {
                (7) => 1
                (_) => 0
              };
            }
            """),

        ("alias over Decimal", """
            module Route.AliasDecimal
            type Price: Decimal
            pure Pick(p: Price): Integer
              verify "an alias renaming Decimal" {
                (2.5) == 1
                (1.0) == 0
              }
            {
              return table (p) {
                (2.5) => 1
                (_) => 0
              };
            }
            """),

        ("alias over String", """
            module Route.AliasString
            type Name: String
            pure Pick(n: Name): Integer
              verify "an alias renaming String" {
                ("x") == 1
                ("y") == 0
              }
            {
              return table (n) {
                ("x") => 1
                (_) => 0
              };
            }
            """),

        // A refined alias is a wrapper the code-gen rewriter unwraps, so the
        // column arrives as `v.Value` and the rule must read through it.
        ("refined alias", """
            module Route.RefinedAlias
            type Bounded: Integer
              check value > 0 rejects InvalidBounded("must be positive")
            pure Pick(v: Bounded): Integer
              verify "a refined alias over Integer" {
                (200) == 1
                (1) == 0
              }
            {
              return table (v) {
                (200) => 1
                (_) => 0
              };
            }
            """),

        // The one declaration-level position whose scope can spell a column:
        // a refined alias's check binds the lower-case `value`.
        ("refined alias check binding", """
            module Route.CheckBinding
            type Bounded: Integer
              check table (value) {
                (0) => false
                (_) => true
              } rejects InvalidBounded("must be positive")
            pure Pick(v: Bounded): Integer
              verify "the alias check itself carries the table" {
                (200) == 200
              }
            {
              return v;
            }
            """),

        ("let binding", """
            module Route.LetBinding
            pure Pick(b: Integer): Integer
              verify "a let local" {
                (9) == 1
                (1) == 0
              }
            {
              let n = b;
              return table (n) {
                (9) => 1
                (_) => 0
              };
            }
            """),

        ("lambda parameter", """
            module Route.LambdaParameter
            pure Pick(xs: List<Integer>): List<String>
              verify "a collection lambda parameter" {
                ([3]) == ["hit"]
                ([4]) == ["miss"]
              }
            {
              return xs.map(x => table (x) {
                (3) => "hit"
                (_) => "miss"
              });
            }
            """),

        ("match arm payload", """
            module Route.ArmPayload
            union Signal { Ready(Level: Integer), Idle }
            pure Pick(s: Signal): Integer
              verify "a match arm's payload binding" {
                (Signal.Ready(5)) == 1
                (Signal.Idle) == 0
              }
            {
              return match s {
                Ready(level) => table (level) {
                  (5) => 1
                  (_) => 0
                }
                Idle => 0
              };
            }
            """),

        ("match arm top binder", """
            module Route.ArmBinder
            pure Pick(n: Integer): Integer
              verify "a match arm's top binder" {
                (5) == 1
                (6) == 0
              }
            {
              return match n {
                m => table (m) {
                  (5) => 1
                  (_) => 0
                }
              };
            }
            """),

        ("table cell binder", """
            module Route.CellBinder
            pure Pick(n: Integer): Integer
              verify "a table cell's binder" {
                (4) == 1
                (6) == 0
                (7) == 0
              }
            {
              return table (n) {
                (m) => table (m) {
                  (4) => 1
                  (_) => 0
                }
              };
            }
            """),

        ("event payload through a let", """
            module Route.EventPayload
            union Signal { Ready(Level: Integer), Idle }
            shape Tally { Total: Integer }
            projection Tally handles Signal {
              init {
                Total: 0,
              }

              when Ready(evt) {
                let level = evt.Level;
                return state with {
                  Total: state.Total + table (level) {
                    (5) => 10
                    (_) => 1
                  },
                };
              }

              when Idle(evt) {
                return state;
              }

              verify "an event payload field, bound in the handler" {
                [
                  Signal.Ready { Level: 5 },
                  Signal.Ready { Level: 1 },
                ] is { Total: 11 }
              }
            }
            """),

        ("union column", """
            module Route.UnionColumn
            union Signal { Ready(Level: Integer), Idle }
            pure Pick(s: Signal): Integer
              verify "a union column with variant cells" {
                (Signal.Ready(1)) == 1
                (Signal.Idle) == 0
              }
            {
              return table (s) {
                (Ready(1)) => 1
                (_) => 0
              };
            }
            """),

        ("variant cell payload", """
            module Route.VariantPayload
            union Signal { Ready(Level: Integer), Idle }
            pure Pick(s: Signal): Integer
              verify "a variant cell whose payload binds" {
                (Signal.Ready(6)) == 6
                (Signal.Idle) == 0
              }
            {
              return table (s) {
                (Ready(level)) => level
                (_) => 0
              };
            }
            """),

        ("wildcard column", """
            module Route.WildcardColumn
            pure Pick(b: Integer, d: Date): Integer
              verify "a column every cell wildcards" {
                (1, Date("2026-01-01")) == 1
                (0, Date("2026-01-01")) == 0
              }
            {
              return table (b, d) {
                (0, _) => 0
                (_, _) => 1
              };
            }
            """),
    ];
}
