using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The reachability domain a proven claim credits outcomes over
/// (<c>SmtEncoder.EncodeOutcomes</c>) holds every input assumption the
/// claim's proof assumes (<c>DischargeInternal</c>) (#1276). The two are
/// built apart: the reachability side keeps the alias and record checks
/// apart so a dead outcome's reason can name them, and the proof side tracks
/// its assumptions for the unsat core. So this pins what they must share:
/// for every claim of the corpus, each assumption of the proof that reads
/// only the claim's inputs is implied by the reachability query's domain.
/// An assumption the proof gains and reachability does not turns it red.
/// </summary>
public class ReachabilityDomainParityTests
{
    private const string Fixtures = """
        module Test.Parity

        error E {
          Bad
        }

        union Color {
          Red
          Green
        }

        type Qty: Integer
          check value >= 0 rejects E.Bad
          verify "q" {
            (-1) rejects E.Bad
            (0) == 0
          }

        pure Code(c: Color): Integer
          verify "red" {
            (Color.Red) == 0
          }
          verify "green" {
            (Color.Green) == 1
          }
          verify "never negative" forall (c: Color) {
            (c) >= 0
          }
        {
          if (c == Color.Red) {
            return 0;
          }
          if (c == Color.Green) {
            return 1;
          }
          return 2;
        }

        pure Same(c: Color): Color
          verify "red" {
            (Color.Red) == Color.Red
          }
          verify "itself" forall (c: Color) {
            (c) == c
          }
        {
          return c;
        }

        pure Count(q: Qty): Integer
          verify "zero" {
            (0) == 0
          }
          verify "never negative" forall (q: Qty) {
            (q) >= 0
          }
        {
          if (q < 0) {
            return -1;
          }
          return q;
        }

        pure Id(n: Integer): Integer
          rejects E
          check n >= 0 rejects E.Bad
          verify "id" {
            (1) == 1
            (-1) rejects E.Bad
          }
        {
          return n;
        }

        pure Keep(n: Integer): Integer
          rejects E
          verify "kept" {
            (1) == 1
          }
          verify "an input Id passes is kept" forall (n: Integer) where Id(n) == n {
            (n) == n
          }
        {
          if (n < 0) {
            return 0;
          }
          return n;
        }

        pure Large(n: Integer): Integer
          verify "small" {
            (1) == 0
          }
          verify "large over a product" forall (n: Integer) where n * 2 > 10 {
            (n) == 1
          }
        {
          if (n > 5) {
            return 1;
          }
          return 0;
        }

        shape Account {
          Balance: Integer
          Limit: Integer

          check Balance >= 0 - Limit rejects Overdrawn
          check Limit >= 0 rejects NegativeLimit
        }

        type Wallet: Account

        union Op {
          Move(From: Account)
          Stop
        }

        pure Held(a: Account): Integer
          verify "zero" {
            (Account { Balance: 0, Limit: 0 }) == 0
          }
          verify "within the limit" forall (a: Account) {
            (a) >= 0
          }
        {
          if (a.Balance >= 0 - a.Limit) {
            return 1;
          }
          return -1;
        }

        pure Through(w: Wallet): Integer
          verify "zero" {
            (Account { Balance: 0, Limit: 0 }) == 0
          }
          verify "within the limit" forall (w: Wallet) {
            (w) >= 0
          }
        {
          if (w.Balance >= 0 - w.Limit) {
            return 1;
          }
          return -1;
        }

        pure Payload(o: Op): Integer
          verify "stop" {
            (Op.Stop) == 1
          }
          verify "never below" forall (o: Op) {
            (o) >= 0
          }
        {
          return match o {
            Op.Move(from) => if (from.Limit >= 0) { 1 } else { -1 }
            Op.Stop => 1
          };
        }
        """;

    /// <summary>
    /// A library and a module that declares an alias under the name of the
    /// library's (#1276): <c>Stock</c>'s base and <c>Bag.Quantity</c> are the
    /// library's <c>Qty</c>, zero or more, and this module's <c>Qty</c> is a
    /// hundred or more. Each side states the library's check of each input,
    /// so a side that reads either name in this module states the other.
    /// </summary>
    private const string CollisionLibrary = """
        module Test.Lib

        error E {
          Bad
        }

        type Qty: Integer
          check value >= 0 rejects E.Bad
          verify "q" {
            (-1) rejects E.Bad
            (0) == 0
          }

        type Stock: Qty

        shape Bag {
          Quantity: Qty
        }

        entity Tag(Id) {
          Id: Integer
          Level: Qty
        }

        type Crate: Bag

        union Ev {
          Add(N: Qty)
          Clear
        }
        """;

    private const string CollisionApp = """
        module Test.App

        import Test.Lib { Stock, Bag, Tag, Crate, Ev }

        error F {
          Small
        }

        type Qty: Integer
          check value >= 100 rejects F.Small
          verify "q" {
            (1) rejects F.Small
            (100) == 100
          }

        pure Level(s: Stock): Integer
          verify "hundred" {
            (100) == 1
          }
          verify "never negative" forall (s: Stock) {
            (s) >= 0
          }
        {
          if (s >= 100) {
            return 1;
          }
          return s;
        }

        pure Held(b: Bag): Integer
          verify "hundred" {
            (Bag { Quantity: 100 }) == 1
          }
          verify "never negative" forall (b: Bag) {
            (b) >= 0
          }
        {
          if (b.Quantity >= 100) {
            return 1;
          }
          return b.Quantity;
        }

        pure Marked(t: Tag): Integer
          verify "hundred" {
            (Tag { Id: 1, Level: 100 }) == 1
          }
          verify "never negative" forall (t: Tag) {
            (t) >= 0
          }
        {
          if (t.Level >= 100) {
            return 1;
          }
          return t.Level;
        }

        pure Packed(c: Crate): Integer
          verify "hundred" {
            (Bag { Quantity: 100 }) == 1
          }
          verify "never negative" forall (c: Crate) {
            (c) >= 0
          }
        {
          if (c.Quantity >= 100) {
            return 1;
          }
          return c.Quantity;
        }

        pure Counted(e: Ev): Integer
          verify "clear" {
            (Ev.Clear) == 1
          }
          verify "never negative" forall (e: Ev) {
            (e) >= 0
          }
        {
          return match e {
            Ev.Add(n) => if (n >= 100) { 1 } else { n }
            Ev.Clear => 1
          };
        }
        """;

    [Fact]
    public void EveryInputAssumptionOfAProof_BoundsTheReachabilityDomain()
    {
        var fixtures = new List<ModuleDecl> { TrulicParser.Parse(Fixtures) };
        Assert.Empty(Errors(fixtures));
        var collisions = new List<ModuleDecl> { TrulicParser.Parse(CollisionLibrary), TrulicParser.Parse(CollisionApp) };
        Assert.Empty(Errors(collisions));

        var missing = new List<string>();
        var compared = 0;
        var numericCompared = 0;
        var assumptions = 0;
        var fixtureClaims = new List<string>();
        var collisionClaims = new List<string>();
        foreach (var system in Corpus(fixtures, collisions).Concat(NumericSystems()))
        foreach (var index in Enumerable.Range(0, system.Count))
        {
            // Each module as the dispatcher reads it: lowered and rewritten
            // against the system, so a match arm's variant reads as there.
            var module = ProofClaimKeys.Normalize(system, index, UfcsRewriter.BuildCalleeEmits(system));
            var analysis = ModuleAnalysis.Build(module, system);
            foreach (var fn in module.Declarations.OfType<FunctionDecl>().Where(f => f.Body is not null))
            foreach (var claim in fn.ForallBlocks)
            {
                if (Compare(module, fn, claim, analysis, missing) is not var (stated, domain)) continue;
                compared++;
                if (module.Name.StartsWith("Test.NumericParity", StringComparison.Ordinal)) numericCompared++;
                assumptions += stated.Count;
                if (ReferenceEquals(system, fixtures))
                    fixtureClaims.Add($"{fn.Name} \"{claim.Name}\": {string.Join(" ; ", stated)}");
                if (ReferenceEquals(system, collisions))
                    collisionClaims.Add($"{fn.Name}: proof {string.Join(" ; ", stated)} | domain {string.Join(" ; ", domain)}");
            }
        }

        Assert.Empty(missing);
        Assert.Equal(12, numericCompared);
        // Both sides, whole: the check of the library's `Qty`, never this
        // module's, over an alias input, a shape's field, an entity's field,
        // a field read through an alias over a shape, and a union payload.
        // The comparison above runs one way, so it is this pin that turns red
        // when the domain reads a name in this module.
        static string Range(string term) =>
            $"(and (>= {term} (- 9223372036854775808)) (<= {term} 9223372036854775807))";
        static string Both(string stated) => $"proof {stated} | domain {stated}";
        Assert.Equal(
            [
                "Level: proof (>= s 0) | domain (>= s (- 9223372036854775808)) ; (<= s 9223372036854775807) ; (>= s 0)",
                "Held: " + Both($"{Range("(Field_Quantity b)")} ; (>= (Field_Quantity b) 0)"),
                "Marked: " + Both($"{Range("(Field_Level t)")} ; (>= (Field_Level t) 0)"),
                "Packed: " + Both($"{Range("(Field_Quantity c)")} ; (>= (Field_Quantity c) 0)"),
                "Counted: " + Both("(or (is_Ev_Add e) (is_Ev_Clear e)) ; (not (and (is_Ev_Add e) (is_Ev_Clear e))) ; "
                    + $"{Range("(Ev_Add_N e)")} ; (>= (Ev_Add_N e) 0)"),
            ],
            collisionClaims);
        // Every fixture claim is compared, over each assumption its proof
        // states of its inputs: the variants of `Color`, the check of `Qty`,
        // the `where` and the check of the `Id` it calls, and the `where` and
        // the range of its `n * 2`. A corpus the encoder stops reading cannot
        // pass by comparing nothing.
        Assert.Equal(
            [
                "Code \"never negative\": (or (is_Color_Red c) (is_Color_Green c)) ; "
                    + "(not (and (is_Color_Red c) (is_Color_Green c)))",
                "Same \"itself\": (or (is_Color_Red c) (is_Color_Green c)) ; "
                    + "(not (and (is_Color_Red c) (is_Color_Green c)))",
                "Count \"never negative\": (>= q 0)",
                "Keep \"an input Id passes is kept\": (= n n) ; (>= n 0)",
                "Large \"large over a product\": (> (* n 2) 10) ; "
                    + "(and (>= (* n 2) (- 9223372036854775808)) (<= (* n 2) 9223372036854775807))",
                // A record's two scoped checks, directly and through an alias
                // over the record (pass-9 review N25: the record axioms the
                // merge of #1286 moved into the domain's named assumptions),
                // and a union payload of that record.
                $"Held \"within the limit\": {Range("(Field_Balance a)")} ; {Range("(Field_Limit a)")} ; "
                    + $"(>= (Field_Balance a) (- 0 (Field_Limit a))) ; {Range("(- 0 (Field_Limit a))")} ; (>= (Field_Limit a) 0)",
                $"Through \"within the limit\": {Range("(Field_Balance w)")} ; {Range("(Field_Limit w)")} ; "
                    + $"(>= (Field_Balance w) (- 0 (Field_Limit w))) ; {Range("(- 0 (Field_Limit w))")} ; (>= (Field_Limit w) 0)",
                "Payload \"never below\": (or (is_Op_Move o) (is_Op_Stop o)) ; (not (and (is_Op_Move o) (is_Op_Stop o))) ; "
                    + Range("(Field_Limit (Op_Move_From o))"),
            ],
            fixtureClaims);
        Assert.True(compared >= 14, $"only {compared} claims were compared");
        Assert.True(assumptions >= 90, $"only {assumptions} assumptions were compared");
    }

    private static IEnumerable<IReadOnlyList<ModuleDecl>> NumericSystems()
    {
        foreach (var input in new[] { "Integer", "Decimal", "Rational" })
        foreach (var representation in new[] { "Integer", "Decimal" })
        foreach (var record in new[] { false, true })
        {
            var type = record ? "Box" : input;
            var value = record ? "x.Amount" : "x";
            var sample = record ? "Box { Amount: 0 }" : "0";
            var module = TrulicParser.Parse($$"""
                module Test.NumericParity{{input}}{{representation}}{{record}}
                shape Box { Amount: {{input}} }
                pure Identity(x: {{type}}): Rational
                  verify "zero" { ({{sample}}) == 0.0 }
                  verify "representable input" forall (x) where ({{value}} + 0.0).to{{representation}}Exact() >= 0 {
                    (x) == {{value}}
                  }
                { return {{value}}; }
                """);
            Assert.Empty(Errors([module]));
            yield return new[] { module };
        }
    }

    private static IEnumerable<string> Errors(IReadOnlyList<ModuleDecl> system) =>
        SemanticAnalyzer.Analyze(system).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}");

    /// <summary>The fixtures, the shipped examples, and each end-to-end probe
    /// that parses and analyzes clean, each as one system.</summary>
    private static IEnumerable<IReadOnlyList<ModuleDecl>> Corpus(
        IReadOnlyList<ModuleDecl> fixtures, IReadOnlyList<ModuleDecl> collisions)
    {
        yield return fixtures;
        yield return collisions;
        var examples = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "examples"), "*.trulic", SearchOption.AllDirectories);
        Array.Sort(examples, StringComparer.Ordinal);
        yield return [.. examples.Select(p => TrulicParser.Parse(File.ReadAllText(p)))];
        var probes = Directory.GetDirectories(
            Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes"));
        Array.Sort(probes, StringComparer.Ordinal);
        foreach (var probe in probes)
        {
            var files = Directory.GetFiles(probe, "*.trulic");
            Array.Sort(files, StringComparer.Ordinal);
            var parsed = files.Select(f => TrulicParser.TryParse(File.ReadAllText(f))).ToList();
            if (files.Length == 0 || parsed.Any(p => p.Module is null
                || p.Diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)))
                continue;
            List<ModuleDecl> system = [.. parsed.Select(p => p.Module!)];
            if (!Errors(system).Any()) yield return system;
        }
    }

    /// <summary>
    /// Discharges <paramref name="claim"/>, encodes its reachability domain on
    /// a second encoder, and adds to <paramref name="missing"/> each input
    /// assumption of the proof that domain does not imply. Returns the input
    /// assumptions it compared and the domain's terms over the inputs, or
    /// null when the claim has no answer to compare: its proof is refused, or
    /// one side does not encode (no credit then follows from it).
    /// </summary>
    private static (List<string> Stated, List<string> Domain)? Compare(
        ModuleDecl module, FunctionDecl fn, ForallBlock claim, ModuleAnalysis analysis, List<string> missing)
    {
        if (ProofRefusalPredicate.Check(claim.Where, claim.Assertions, fn, module, analysis) is not null)
            return null;
        IReadOnlyList<BoolExpr>? assumed = null;
        using var proof = new SmtEncoder(fn, module, analysis) { AntecedentSink = a => assumed = [.. a] };
        proof.Discharge(claim);
        if (assumed is null) return null;

        using var reach = new SmtEncoder(fn, module, analysis);
        if (reach.EncodeOutcomes(claim) is not { } encoding) return null;

        var inputs = claim.Bindings.Select(b => b.Name).Concat(fn.Params.Select(p => p.Name))
            .ToHashSet(StringComparer.Ordinal);
        var ctx = reach.Context;
        var stated = new List<string>();
        static string Flat(Expr term) =>
            string.Join(" ", term.ToString().Split((char[])['\n', ' '], StringSplitOptions.RemoveEmptyEntries));
        var domain = encoding.Domain.Concat(encoding.Aliases.Select(alias => alias.Term))
            .Where(term => ReadsOnly(term, inputs)).DistinctBy(term => term.Id).Select(Flat).ToList();
        foreach (var assumption in assumed.Where(a => ReadsOnly(a, inputs)).DistinctBy(a => a.Id))
        {
            stated.Add(Flat(assumption));
            var translated = (BoolExpr)assumption.Translate(ctx);
            using var solver = SolverBounds.NewSolver(ctx);
            foreach (var term in encoding.Domain) solver.Assert(term);
            foreach (var (term, _) in encoding.Aliases) solver.Assert(term);
            solver.Assert(ctx.MkNot(translated));
            if (solver.Check() != Status.UNSATISFIABLE)
                missing.Add($"{module.Name}.{fn.Name} \"{claim.Name}\": {assumption}");
        }
        return (stated, domain);
    }

    /// <summary>Whether every constant <paramref name="term"/> reads is one of
    /// <paramref name="inputs"/>: an assumption about a value the goal
    /// computes (a callee's result, a projection the row reads) is not one of
    /// the domain's.</summary>
    private static bool ReadsOnly(Expr term, HashSet<string> inputs)
    {
        var seen = new HashSet<uint>();
        var stack = new Stack<Expr>([term]);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (!seen.Add(e.Id)) continue;
            if (e.IsQuantifier)
            {
                stack.Push(((Quantifier)e).Body);
                continue;
            }
            if (!e.IsApp) continue;
            if (e.NumArgs == 0 && e.FuncDecl.DeclKind == Z3_decl_kind.Z3_OP_UNINTERPRETED
                && !inputs.Contains(e.FuncDecl.Name.ToString()))
                return false;
            foreach (var arg in e.Args) stack.Push(arg);
        }
        return true;
    }
}
