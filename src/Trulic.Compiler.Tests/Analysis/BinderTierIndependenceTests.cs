using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// `ModuleAnalysis` is stratified: `BuildWithoutCallReturnTypes` is the
/// declaration/scope/binder tier, and `Build` adds the call-return-type index
/// on top of it. `IntentInferrer` consumes the lower tier, because indexing a
/// call's return type asks the emits inference for the emitted-shape oracle and
/// the emits inference asks an analysis which names a function BINDS — one
/// monolithic constructor spanning two tiers, which met as an unbounded
/// recursion.
/// <para>
/// The whole stratification rests on ONE claim: <c>BoundSites.BindersUnder</c>,
/// the only thing the emits inference reads an analysis for, does not depend on
/// the call-return-type index. That is true of today's implementation — a
/// <c>let</c>'s name is added to the binder set before <c>InferLetType</c> runs
/// and the inferred type is written only to the SCOPE; an arm's binders come
/// from the syntactic <c>ArmBoundNames</c> — but it is one line from being
/// false, and if it became false the cycle would NOT come back as a stack
/// overflow. It would come back as a silently different binder set, which the
/// emits inference turns into a wrong call edge and thence a wrong emitted
/// signature.
/// </para>
/// <para>
/// So it is asserted, not documented: both construction modes must return
/// IDENTICAL binder sets — here over shapes chosen to make the index matter,
/// and in <see cref="EveryGatedDirectory_AgreesOnBindersUnderBothTiers"/> over
/// every gated directory. Neither side derives its expectation from the other:
/// one is built with the tier, one without, and the subject is the binder set.
/// </para>
/// </summary>
public class BinderTierIndependenceTests
{
    /// <summary>
    /// Programs where the call-return-type index has something to say about a
    /// binder's initialiser, so a binder set that consulted it would differ:
    /// a `let` bound to a call the index TYPES, a `let` bound to a call it
    /// POISONS (an emitting callee — the shape #640's index exists to refuse),
    /// a match over a call result, and arm bindings whose payload type does not
    /// resolve at all.
    /// </summary>
    public static TheoryData<string, string> Cases() => new()
    {
        {
            "let bound to a typed call",
            """
            module Tier.A
            union Status {
              Draft
              Sent
            }
            pure StatusOf(n: Integer): Status
              verify "smoke" { (1) == Status.Draft }
            { return Status.Draft; }
            pure Use(n: Integer): Integer
              verify "smoke" { (1) == 1 }
            {
              let t = StatusOf(n);
              return match t {
                Draft => 1
                Sent => 2
              };
            }
            """
        },
        {
            "let bound to an EMITTING call (the index poisons this spelling)",
            """
            module Tier.B
            union Ev {
              Happened
            }
            pure Emitter(n: Integer): Boolean
              verify "smoke" { (1) == true }
            {
              emit Ev.Happened;
              return n > 0;
            }
            pure Use(n: Integer): Integer
              verify "smoke" { (1) == 1 }
            {
              let flag = Emitter(n);
              return match flag {
                true => 1
                false => 0
                _ => 0
              };
            }
            """
        },
        {
            "match directly over a call result",
            """
            module Tier.C
            union Status {
              Draft
              Sent
            }
            pure StatusOf(n: Integer): Status
              verify "smoke" { (1) == Status.Draft }
            { return Status.Draft; }
            pure Use(n: Integer): Integer
              verify "smoke" { (1) == 1 }
            {
              let seen = StatusOf(n);
              return match StatusOf(n) {
                Draft => 1
                Sent => 2
              };
            }
            """
        },
        {
            "arm bindings whose payload type will not resolve",
            """
            module Tier.D
            union Wrapped {
              Set(Value: Missing)
              Clear
            }
            pure Use(w: Wrapped): Integer
              verify "smoke" { (Wrapped.Clear) == 0 }
            {
              return match w {
                Set(inner) => 1
                Clear => 0
              };
            }
            """
        },
        {
            "a let inside an arm body, over a call",
            """
            module Tier.E
            union Status {
              Draft
              Sent
            }
            pure StatusOf(n: Integer): Status
              verify "smoke" { (1) == Status.Draft }
            { return Status.Draft; }
            pure Use(n: Integer): Integer
              verify "smoke" { (1) == 1 }
            {
              return match StatusOf(n) {
                Draft => { let inner = StatusOf(n); return 1; }
                Sent => 2
              };
            }
            """
        },
    };

    /// <summary>Every module under the gated directories, parsed once.</summary>
    private static List<ModuleDecl> GatedCorpus()
    {
        var root = GoldenFile.RepoRoot();
        var dirs = new[]
        {
            "examples", "stdlib", "patterns",
            "src/Trulic.Verification", "src/Trulic.Cli",
            "src/Trulic.Compiler", "src/Trulic.Lsp",
        };

        var modules = new List<ModuleDecl>();
        foreach (var dir in dirs)
        {
            var path = System.IO.Path.Combine(root, dir);
            if (!System.IO.Directory.Exists(path)) continue;
            foreach (var file in System.IO.Directory.EnumerateFiles(
                path, "*.trulic", System.IO.SearchOption.AllDirectories))
            {
                modules.Add(TrulicParser.Parse(System.IO.File.ReadAllText(file)));
            }
        }

        // Non-vacuity: an empty corpus would agree with itself.
        Assert.True(modules.Count >= 20,
            $"expected the gated corpus, found {modules.Count} modules — a sweep over it would be vacuous");
        return modules;
    }

    /// <summary>
    /// The MODULE-SET axis of the same question. `IntentInferrer` passes the
    /// full module set rather than `[module]` alone — the single-module overload
    /// whose own doc names the hazard: it reports a legally-imported sibling's
    /// `entity`/`shape` as undeclared. This records that the two agree on every
    /// gated directory. A future
    /// divergence here is a real behaviour change in the emits graph and must be
    /// explained rather than absorbed.
    /// </summary>
    [Fact]
    public void EveryGatedDirectory_AgreesOnBindersUnderEitherModuleSet()
    {
        var modules = GatedCorpus();
        var divergent = new List<string>();
        foreach (var module in modules)
        {
            var whole = BindersOf(modules, module, withCallReturnTypes: false);
            var starved = BindersOf(new[] { module }, module, withCallReturnTypes: false);
            foreach (var (fn, bound) in whole)
            {
                var other = starved.TryGetValue(fn, out var o) ? o : null;
                if (other is null || !bound.SequenceEqual(other, StringComparer.Ordinal))
                    divergent.Add($"{module.Name}.{fn}");
            }
        }

        Assert.True(divergent.Count == 0,
            "BindersUnder moved when the emits inference was given the whole module set instead of "
            + "the module alone. That is a real behaviour change in the emits graph — it must be "
            + "explained in the PR body, not absorbed:\n  " + string.Join("\n  ", divergent.Take(20)));
    }

    private static Dictionary<string, List<string>> BindersOf(
        IReadOnlyList<ModuleDecl> modules, ModuleDecl module, bool withCallReturnTypes)
    {
        var analysis = withCallReturnTypes
            ? ModuleAnalysis.Build(module, modules)
            : ModuleAnalysis.BuildWithoutCallReturnTypes(module, modules);

        var byFunction = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            if (fn.Body is null) continue;
            byFunction[fn.Name] = BoundSites.BindersUnder(
                    fn.Body,
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    analysis)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
        }
        return byFunction;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void BindersUnder_IsTheSameWithAndWithoutTheCallReturnTypeTier(string shape, string source)
    {
        var module = TrulicParser.Parse(source);
        var modules = new List<ModuleDecl> { module };

        var withTier = BindersOf(modules, module, withCallReturnTypes: true);
        var withoutTier = BindersOf(modules, module, withCallReturnTypes: false);

        // Non-vacuity: the fixture really does bind names, so two empty maps
        // cannot pass as agreement.
        Assert.NotEmpty(withTier);
        Assert.Contains(withTier, kv => kv.Value.Count > 0);

        var expected = withTier.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}=[{string.Join(",", kv.Value)}]").ToList();
        var actual = withoutTier.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}=[{string.Join(",", kv.Value)}]").ToList();

        Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal),
            $"'{shape}': the binder set moved with the call-return-type tier, so the emits "
            + "inference — which reads the lower tier — is seeing different binders than the full "
            + $"analysis would give it.\n  with:    {string.Join(" ", expected)}"
            + $"\n  without: {string.Join(" ", actual)}");
    }

    /// <summary>
    /// The same equality over every gated directory. The targeted cases above
    /// are shapes someone chose; this one is every shape that actually ships,
    /// so a construct nobody thought to cross is covered too. Zero divergence is
    /// the only passing answer — a single disagreement means the emits inference
    /// is reading a different binder set than the full analysis would give it,
    /// and the stratification is unsound.
    /// </summary>
    [Fact]
    public void EveryGatedDirectory_AgreesOnBindersUnderBothTiers()
    {
        var modules = GatedCorpus();

        var divergent = new List<string>();
        var functionsChecked = 0;
        foreach (var module in modules)
        {
            var withTier = BindersOf(modules, module, withCallReturnTypes: true);
            var withoutTier = BindersOf(modules, module, withCallReturnTypes: false);
            functionsChecked += withTier.Count;
            foreach (var (fn, bound) in withTier)
            {
                var other = withoutTier.TryGetValue(fn, out var o) ? o : null;
                if (other is null || !bound.SequenceEqual(other, StringComparer.Ordinal))
                {
                    divergent.Add(
                        $"{module.Name}.{fn}: with=[{string.Join(",", bound)}] "
                        + $"without=[{(other is null ? "<absent>" : string.Join(",", other))}]");
                }
            }
        }

        Assert.True(functionsChecked >= 60,
            $"only {functionsChecked} function bodies checked — the sweep is too thin to mean anything");
        Assert.True(divergent.Count == 0,
            "BindersUnder disagrees between the two ModuleAnalysis tiers. The emits inference reads "
            + "the lower tier, so it is seeing a different binder set than the full analysis would "
            + "give it, and the stratification behind that choice is unsound:\n  "
            + string.Join("\n  ", divergent.Take(20)));
    }

    [Fact]
    public void EveryGatedDirectory_AgreesOnPrecisePerSiteBindersAcrossBothTiers()
    {
        var modules = GatedCorpus();
        var sitesChecked = 0;
        foreach (var module in modules)
        {
            var full = PreciseBindersOf(modules, module, withCallReturnTypes: true);
            var lower = PreciseBindersOf(modules, module, withCallReturnTypes: false);
            sitesChecked += full.Count;
            Assert.Equal(full, lower);
        }

        Assert.True(sitesChecked >= 500,
            $"only {sitesChecked} expression sites checked; the precise binder sweep is too thin");
    }

    private static List<string> PreciseBindersOf(
        IReadOnlyList<ModuleDecl> modules, ModuleDecl module, bool withCallReturnTypes)
    {
        var analysis = withCallReturnTypes
            ? ModuleAnalysis.Build(module, modules)
            : ModuleAnalysis.BuildWithoutCallReturnTypes(module, modules);
        var result = new List<string>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(root, analysis, static _ => true))
            {
                result.Add(
                    $"{site.Node.GetType().Name}@{site.Node.Location.Line}:{site.Node.Location.Column}" +
                    $"=[{string.Join(",", site.Binders.OrderBy(n => n, StringComparer.Ordinal))}]");
            }
        }
        return result;
    }

}
