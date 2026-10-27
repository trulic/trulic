using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The single canonical code-generation orchestration consumed by every
/// path that turns parsed <c>.trulic</c> modules into C# source:
/// <c>Trulic.SourceGenerator.TrulicGenerator</c> (build-time
/// <see cref="Microsoft.CodeAnalysis.IIncrementalGenerator"/>) and the
/// <c>trulic compile</c> CLI / LSP path (<c>VerificationPipeline.EmitAll</c>).
/// </summary>
/// <remarks>
/// Both paths must produce <b>byte-identical</b> output for the same input
/// and consumer configuration (issue #234). The only way to guarantee that is
/// for them to share one orchestration: precompute the module lookup and
/// event-union set once, then emit domain types and the verification manifest
/// for every module in one fixed order. A second implementation of this loop
/// is a drift hazard — route new callers through here instead.
/// <para>
/// <c>CodegenPathParityTests</c> pins the
/// invariant by running the real source generator and the CLI emit path over a
/// shared corpus and asserting identical <c>(HintName, SourceText)</c> maps.
/// </para>
/// </remarks>
public static class CodeGenPipeline
{
    /// <summary>
    /// <see cref="EmitProject(IReadOnlyList{ModuleDecl}, IReadOnlyList{string}, TrulicProjectConfig?, CSharpHost?)"/>,
    /// additionally returning the branch-instrumentation table gathered during
    /// emission (target FQN → <see cref="EmittedBranchSite"/>s) — the authoritative
    /// branchId → source-span map source-level coverage reporting needs.
    /// Materialises the output: the table is only complete once every file
    /// has been emitted.
    /// </summary>
    public static List<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        out IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        BranchTableCollector.Begin();
        try
        {
            var sources = new List<(string HintName, string SourceText)>(EmitProject(modules, modulePaths, config));
            branchTables = BranchTableCollector.Finish();
            return sources;
        }
        catch
        {
            BranchTableCollector.Finish();
            throw;
        }
    }

    /// <summary>
    /// Emit C# for a whole project — domain types (<see cref="CSharpEmitter"/>)
    /// plus the verification manifest (<see cref="ManifestEmitter"/>) — for
    /// every module in <paramref name="modules"/>, in a single canonical order.
    /// </summary>
    /// <param name="modules">
    /// The parsed, semantically-analysed modules in the compilation. The full
    /// set is needed so cross-module concerns (UFCS lowering, imported event
    /// unions, namespace resolution) see every module.
    /// </param>
    /// <param name="modulePaths">
    /// The originating <c>.trulic</c> file path for each module, positionally
    /// aligned with <paramref name="modules"/>. Stamped onto every
    /// <c>VerifyEntry.SourceFile</c> by the manifest emitter, so callers that
    /// want identical output must supply identical path strings.
    /// </param>
    /// <param name="config">
    /// Project configuration (<c>trulic.json</c>) carried into emission — today
    /// the <c>namespace_prefix</c> (#306, ADR-0006) folded into emit namespaces.
    /// </param>
    /// <returns>
    /// <c>(HintName, SourceText)</c> pairs ready to feed into
    /// <c>context.AddSource</c> or an in-memory Roslyn compilation. Hint names
    /// are unique across the whole project.
    /// </returns>
    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config = null,
        CSharpHost? host = null)
    {
        if (modules is null) throw new System.ArgumentNullException(nameof(modules));
        if (modulePaths is null) throw new System.ArgumentNullException(nameof(modulePaths));
        if (modules.Count != modulePaths.Count)
        {
            // The two lists are paired by position (modules[i] originates from
            // modulePaths[i]); a length mismatch would otherwise surface as a
            // cryptic IndexOutOfRange deep in emission.
            throw new System.ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));
        }

        // A decorated union's graph and its shape's clauses make the shape's
        // field machine (#744, Q5). Analysis hands over the expanded program;
        // a caller that emits parsed modules gets the same one (idempotent).
        return EmitProjectCore(Analysis.TransitionDecoration.Expand(modules), modulePaths, config, host ?? CSharpHost.CSharp14);
    }

    private static List<(string HintName, string SourceText)> EmitProjectCore(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        CSharpHost host)
    {
        // Branch instrumentation ids are unique across the whole project
        // emission (see ExpressionEmitter.BeginBranchIdSession): a verify
        // row's recorded branch path spans every instrumented function the
        // entry executed, so per-function 0-based ids would alias between a
        // caller and its callees and misattribute outcome coverage. The
        // canonical module order below makes the allocation deterministic.
        ExpressionEmitter.BeginBranchIdSession();
        // Every emitter of this run spells a pattern over a union with type
        // cases for this host (#1241, D7): the module's own code and its
        // verification manifest alike.
        var previousHost = ExpressionEmitter.SwapHost(host);
        try
        {
            return EmitProjectFiles(modules, modulePaths, config, host);
        }
        finally
        {
            ExpressionEmitter.SwapHost(previousHost);
            ExpressionEmitter.EndBranchIdSession();
            ExpressionEmitter.ClearRegistries();
            CommonEmitter.ClearEmissionContext();
        }
    }

    private static List<(string HintName, string SourceText)> EmitProjectFiles(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        CSharpHost host)
    {
        // Emit in a canonical module order so the output is a function of the
        // module *set*, not of how files happened to be discovered (the
        // generator sees AdditionalTexts; the CLI sees Directory.GetFiles).
        // Materialise the sorted module/path lists so the *same* order drives
        // both the emission loop AND the allModules the emitters receive —
        // order-sensitive emit decisions (e.g. cross-module type-collision
        // reporting, chosen via a stable scan over allModules) would otherwise
        // still depend on discovery order despite the sort (#234).
        var order = new int[modules.Count];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        System.Array.Sort(order, (a, b) =>
        {
            var byName = string.CompareOrdinal(modules[a].Name, modules[b].Name);
            return byName != 0 ? byName : string.CompareOrdinal(modulePaths[a], modulePaths[b]);
        });
        var orderedModules = new List<ModuleDecl>(modules.Count);
        var orderedPaths = new List<string>(modules.Count);
        foreach (var i in order)
        {
            orderedModules.Add(modules[i]);
            orderedPaths.Add(modulePaths[i]);
        }

        // Precompute the cross-module lookup and event-union set once (from the
        // ordered list) so the per-module Emit calls don't rebuild them.
        var moduleLookup = CSharpEmitter.BuildModuleLookup(orderedModules);
        var eventUnionNames = CSharpEmitter.BuildEventUnionNames(orderedModules);
        // The emitted-shape oracle, hoisted for the same reason: RewriteModule's
        // fallback runs BuildCalleeEmits over the module set — itself an
        // InferEmits per module — so leaving it to the per-module Emit call is
        // whole-project work run once per module, and once per module per
        // VARIANT on the mutation runner's emit path (which funnels through
        // this method). One instance is correct for every module's rewrite:
        // the map is keyed by (declaring module, function) and built from the
        // same ordered set.
        var calleeEmits = Analysis.UfcsRewriter.BuildCalleeEmits(orderedModules);
        // The transitive Logic Hash map (#207) is O(declarations²) over the whole
        // module set; compute it once here rather than letting every per-module
        // ManifestEmitter.Emit rebuild it (which made whole-project emission
        // super-linear — the dominant cost of source-generator/CLI emit on large
        // projects). The map is a function of the module *set*, so one instance
        // is correct for every module's manifest.
        //
        // Skip it entirely when no module has a verify row: the map is read
        // only when stamping a VerifyEntry's Logic Hash, so a domain-types-only
        // project — or one whose only obligations are forall claims,
        // which carry no hash — pays nothing for hashing (restoring the
        // pre-hoist behavior, where the per-module early-out ran before hashing).
        var targetHashes = orderedModules.Any(ManifestEmitter.HasVerifyRows)
            ? Analysis.LogicHasher.ComputeTargetHashes(orderedModules)
            : (IReadOnlyDictionary<string, ulong>)new Dictionary<string, ulong>(0);

        // First pass: emit every file, tagging each domain file with the module
        // that produced it and counting how many modules emit each hint name.
        // Manifest hints are already module-qualified and globally unique, so
        // they pass through untouched.
        var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>();
        var domainHintCounts = new Dictionary<string, int>(System.StringComparer.Ordinal);

        for (int k = 0; k < orderedModules.Count; k++)
        {
            var module = orderedModules[k];
            var sourceFile = orderedPaths[k];

            foreach (var (hintName, sourceText) in CSharpEmitter.Emit(module, orderedModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits, host))
            {
                emitted.Add((module.Name, true, hintName, sourceText));
                domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
            }

            foreach (var (hintName, sourceText) in ManifestEmitter.Emit(module, orderedModules, sourceFile, config, targetHashes, calleeEmits))
                emitted.Add((module.Name, false, hintName, sourceText));
        }

        // Second pass: a per-type hint name (Order.g.cs) is unique within a
        // module but not across one — two modules may legitimately declare a
        // same-named type in different namespaces (e.g. Examples.Core.OrderStatus
        // and Examples.EventsAndProjections.OrderStatus). AddSource demands
        // globally-unique hint names, so qualify *only the colliding* domain
        // files with the full module name; unique names stay bare to keep
        // generated file names short and stable. The qualifier is the dotted
        // module name verbatim — module names are unique and a type segment
        // never contains a dot, so the result is injective (a sanitised form
        // like Replace('.','_') is not: Acme.One and Acme_One would collapse).
        var result = new List<(string HintName, string SourceText)>(emitted.Count);
        foreach (var (moduleName, isDomain, hintName, sourceText) in emitted)
        {
            var qualified = isDomain && domainHintCounts[hintName] > 1
                ? moduleName + "." + hintName
                : hintName;
            result.Add((qualified, sourceText));
        }

        // A closed record needs the attribute its runtime may not declare
        // (#1241, D7): one internal copy for the assembly, where a record is
        // emitted closed.
        if (host.NeedsClosedTypeAttribute
            && orderedModules.Any(module => module.Declarations.Any(declaration =>
                declaration is ErrorDecl or UnionDecl { TypeCases.Count: 0 })))
        {
            result.Add((CSharpHost.ClosedTypeAttributeHintName, CSharpHost.ClosedTypeAttributeSource));
        }

        // A union declaration needs two types its runtime may not declare
        // (#1241, D7): one internal copy of each the project cannot reach,
        // for the assembly, where a union with
        // type cases is emitted. Every such union is a union declaration on
        // this host, so the copy is emitted exactly where it is used.
        if (host.NeedsUnionSupport
            && orderedModules.Any(module => module.Declarations.Any(declaration =>
                declaration is UnionDecl { TypeCases.Count: > 0 })))
        {
            result.Add((CSharpHost.UnionSupportHintName, host.UnionSupportSource));
        }

        return result;
    }
}
