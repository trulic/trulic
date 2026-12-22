using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static List<DocEventCase> EventCases(
        IReadOnlyList<BoundModule> sources, List<DocModule> modules, ISet<string>? documented)
    {
        static bool Active(BoundTransitions? block) => block is not null &&
            (!block.Handles.IsEmpty || block.Entries.Any(e => e.Emits) || block.Lent.Any(l => l.Emits));
        if (!sources.Any(m => m.Declarations.Any(d => d switch
        {
            BoundFunctionDecl f => m.Analysis.FunctionEmits(m.Name, f.Name),
            BoundUnionDecl u => Active(u.Transitions),
            BoundRecordDecl r => Active(r.Transitions),
            _ => false,
        }))) return [];

        var links = modules.SelectMany(m => m.DeclarationLinks).ToDictionary(l => (l.Target.Module, l.Target.Kind, l.Target.Name));
        var commands = new List<(string Module, string Union, string? Case, DocEventSite Site)>();
        var emitting = new HashSet<DocDeclarationTarget>();
        var handlers = new List<(string Module, string Union, string Case, DocEventSite Machine)>();
        var emissions = new Queue<(string Module, string Union, string? Case, DocDeclarationTarget Function)>();
        var unions = new Dictionary<(string Module, string Name), BoundUnionDecl>();
        foreach (var source in sources)
        {
            foreach (var declaration in source.Declarations)
            {
                if (declaration is BoundFunctionDecl { Body: { } body } function
                    && source.Analysis.FunctionEmits(source.Name, function.Name)
                    && links.TryGetValue((source.Name, "function", function.Name), out var caller))
                {
                    emitting.Add(caller.Target);
                    foreach (var emit in HirWalk.EvaluatedDescendantsAndSelf(body).OfType<BoundEmit>())
                    {
                        var value = HirBinder.Unwrap(emit.Event);
                        if (value.Type is { } type && IntentInferrer.EmittedUnion(value.Syntax, source.Analysis) is { } domain)
                            emissions.Enqueue((domain.DeclaringModule!, domain.Name, TransitionFacts.KnownCaseOf(emit.Event, type), caller.Target));
                    }
                }
                if (declaration is BoundUnionDecl union && links.ContainsKey((source.Name, "union", union.Name)))
                    unions[(source.Name, union.Name)] = union;
                var block = declaration switch
                {
                    BoundUnionDecl u => u.Transitions,
                    BoundRecordDecl r => r.Transitions,
                    _ => null,
                };
                if (!Active(block) || block is null)
                    continue;
                var kind = declaration is BoundUnionDecl ? "union" : declaration is BoundEntityDecl ? "entity" : "shape";
                if (!links.TryGetValue((source.Name, kind, declaration.Name), out var machine)) continue;
                var shown = block.Decorating && declaration is BoundRecordDecl record
                    ? block.Displayed(source.GovernedUnion(record)) : block;
                foreach (var entry in shown.Entries)
                {
                    var site = new DocEventSite(source.Name, kind, declaration.Name,
                        documented?.Contains(source.Name) == false ? null : machine.Target.Anchor)
                        { Command = TransitionCoverage.CommandKey(shown, entry) };
                    foreach (var value in entry.Arrows.SelectMany(a => a.Events))
                        if (HirBinder.Unwrap(value).Type is { } type
                            && source.Analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.Declared owner } domain)
                            commands.Add((owner.ModuleName, owner.Name, TransitionFacts.KnownCaseOf(value, domain), site));
                }
                foreach (var group in block.Handles)
                    if (source.Analysis.VisibleTypeIdentity(group.Union) is { } owner)
                    {
                        var site = new DocEventSite(source.Name, kind, declaration.Name,
                            documented?.Contains(source.Name) == false ? null : machine.Target.Anchor)
                        {
                            By = group.Key.IsEmpty ? null : string.Join(", ", group.Key),
                        };
                        foreach (var name in group.VariantsNamed)
                            handlers.Add((owner.ModuleName, owner.Name, name, site));
                        var states = declaration is BoundUnionDecl host ? host.States
                            : declaration is BoundRecordDecl r ? source.GovernedUnion(r)?.States : null;
                        foreach (var fact in group.Facts)
                        foreach (var arrow in fact.Arrows.Where(a => a.FromInit || group.FactArmSources(fact.Name, a, states).Count > 0))
                        foreach (var value in arrow.Events)
                            if (HirBinder.Unwrap(value).Type is { } type
                                && source.Analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.Declared emittedOwner } domain)
                                commands.Add((emittedOwner.ModuleName, emittedOwner.Name, TransitionFacts.KnownCaseOf(value, domain),
                                    site with { By = null, On = $"{owner.ModuleName}.{owner.Name}.{fact.Name}" }));
                    }
            }
        }

        // A caller can emit several cases through different callees, including a callee in a referenced project.
        var seen = new HashSet<(string Module, string Union, string? Case, DocDeclarationTarget Function)>();
        while (emissions.Count > 0)
        {
            var next = emissions.Dequeue();
            if (!seen.Add(next)) continue;
            foreach (var caller in links[(next.Function.Module, "function", next.Function.Name)].CalledBy)
                if (emitting.Contains(caller))
                    emissions.Enqueue((next.Module, next.Union, next.Case, caller));
        }
        var emitted = commands.Concat(seen.Select(e => (e.Module, e.Union, e.Case,
                Site: new DocEventSite(e.Function.Module, e.Function.Kind, e.Function.Name,
                    documented?.Contains(e.Function.Module) == false ? null : e.Function.Anchor))))
            .Distinct().OrderBy(e => e.Site.Module, StringComparer.Ordinal).ThenBy(e => e.Site.Kind, StringComparer.Ordinal)
            .ThenBy(e => e.Site.Name, StringComparer.Ordinal).ThenBy(e => e.Site.Command, StringComparer.Ordinal)
            .ToLookup(e => (e.Module, e.Union, e.Case), e => e.Site);
        var handled = handlers.ToLookup(h => (h.Module, h.Union, h.Case), h => h.Machine);
        static List<DocEventSite> Sites(IEnumerable<DocEventSite> targets) =>
            [.. targets.Distinct().OrderBy(t => t.Module, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal)];

        var rows = new List<DocEventCase>();
        foreach (var (module, name) in emitted.Select(g => (g.Key.Module, g.Key.Union))
                     .Union(handled.Select(g => (g.Key.Module, g.Key.Union))))
        {
            if (!unions.TryGetValue((module, name), out var union)) continue;
            foreach (var variant in union.States)
            {
                var known = emitted[(module, name, variant)];
                rows.Add(new(module, name, variant, [.. known],
                    [.. emitted[(module, name, null)].Except(known)], Sites(handled[(module, name, variant)])));
            }
        }
        return SortedEvents(rows, documented);
    }

    private static List<DocEventCase> MergeEvents(IEnumerable<DocEventCase> rows, List<DocModule> modules, DocBuildStatus? status)
    {
        var kept = new HashSet<string>(modules.Select(m => m.Name), StringComparer.Ordinal);
        var unavailable = new HashSet<string>(status?.UnavailableModules.Select(m => m.Name) ?? [], StringComparer.Ordinal);
        static (string Module, string Kind, string Name, string? Command, string? On) Key(DocEventSite t) => (t.Module, t.Kind, t.Name, t.Command, t.On);
        // A referenced declaration can have a page in another member of this workspace.
        List<DocEventSite> Sites(IEnumerable<DocEventSite> sites) =>
            [.. sites.Where(t => !unavailable.Contains(t.Module))
                .GroupBy(Key)
                .Select(g => g.FirstOrDefault(t => t.Anchor is not null) ?? g.First())
                .OrderBy(t => t.Module, StringComparer.Ordinal).ThenBy(t => t.Kind, StringComparer.Ordinal)
                .ThenBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Command, StringComparer.Ordinal)];
        var merged = new List<DocEventCase>();
        foreach (var group in rows.Where(e => !unavailable.Contains(e.Module)).GroupBy(e => (e.Module, e.Union, e.Case)))
        {
            var emitters = Sites(group.SelectMany(e => e.Emitters));
            var known = new HashSet<(string, string, string, string?, string?)>(emitters.Select(Key));
            merged.Add(group.First() with
            {
                Emitters = emitters,
                PossibleEmitters = Sites(group.SelectMany(e => e.PossibleEmitters).Where(t => !known.Contains(Key(t)))),
                Handlers = Sites(group.SelectMany(e => e.Handlers)),
            });
        }
        return SortedEvents(merged, kept);
    }

    private static List<DocEventCase> SortedEvents(List<DocEventCase> rows, ISet<string>? documented)
    {
        if (documented is not null)
        {
            var local = new HashSet<(string Module, string Union)>(rows
                .Where(e => e.Emitters.Count + e.PossibleEmitters.Count + e.Handlers.Count > 0)
                .Where(e => documented.Contains(e.Module)
                    || e.Emitters.Concat(e.PossibleEmitters).Concat(e.Handlers).Any(t => documented.Contains(t.Module)))
                .Select(e => (e.Module, e.Union)));
            rows.RemoveAll(e => !local.Contains((e.Module, e.Union)));
        }
        return [.. rows.OrderBy(e => e.Module, StringComparer.Ordinal).ThenBy(e => e.Union, StringComparer.Ordinal)
            .ThenBy(e => e.Case, StringComparer.Ordinal)];
    }
}
