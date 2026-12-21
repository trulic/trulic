using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static List<DocEventCase> EventCases(
        IReadOnlyList<BoundModule> sources, List<DocModule> modules, ISet<string>? documented)
    {
        if (!sources.Any(m => m.Declarations.Any(d => d switch
        {
            BoundFunctionDecl f => m.Analysis.FunctionEmits(m.Name, f.Name),
            BoundUnionDecl u => u.Transitions is { Handles.Length: > 0 },
            BoundRecordDecl r => r.Transitions is { Handles.Length: > 0 },
            _ => false,
        }))) return [];

        var links = modules.SelectMany(m => m.DeclarationLinks).ToDictionary(l => (l.Target.Module, l.Target.Kind, l.Target.Name));
        var emitting = new HashSet<DocDeclarationTarget>();
        var handlers = new List<(string Module, string Union, string Case, DocDeclarationTarget Machine)>();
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
                if (block is not { Handles.Length: > 0 } || documented?.Contains(source.Name) == false)
                    continue;
                var kind = declaration is BoundUnionDecl ? "union" : declaration is BoundEntityDecl ? "entity" : "shape";
                if (!links.TryGetValue((source.Name, kind, declaration.Name), out var machine)) continue;
                foreach (var group in block.Handles)
                    if (source.Analysis.VisibleTypeIdentity(group.Union) is { } owner)
                        foreach (var name in group.VariantsNamed)
                            handlers.Add((owner.ModuleName, owner.Name, name, machine.Target));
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
        var emitted = seen.Where(e => documented?.Contains(e.Function.Module) != false)
            .ToLookup(e => (e.Module, e.Union, e.Case), e => e.Function);
        var handled = handlers.ToLookup(h => (h.Module, h.Union, h.Case), h => h.Machine);
        var rows = new List<DocEventCase>();
        foreach (var (module, name) in emitted.Select(g => (g.Key.Module, g.Key.Union))
                     .Union(handled.Select(g => (g.Key.Module, g.Key.Union))))
        {
            if (!unions.TryGetValue((module, name), out var union)) continue;
            foreach (var variant in union.States)
            {
                var known = Ordered(emitted[(module, name, variant)]);
                rows.Add(new(module, name, variant, known,
                    Ordered(emitted[(module, name, null)].Except(known)), Ordered(handled[(module, name, variant)])));
            }
        }
        return SortedEvents(rows);
    }

    private static List<DocEventCase> MergeEvents(IEnumerable<DocEventCase> rows, List<DocModule> modules)
    {
        var kept = new HashSet<string>(modules.Select(m => m.Name), StringComparer.Ordinal);
        List<DocDeclarationTarget> Targets(IEnumerable<DocDeclarationTarget> targets) =>
            Ordered(targets.Where(t => kept.Contains(t.Module)));
        var merged = new List<DocEventCase>();
        foreach (var group in rows.GroupBy(e => (e.Module, e.Union, e.Case)))
        {
            var emitters = Targets(group.SelectMany(e => e.Emitters));
            merged.Add(group.First() with
            {
                Emitters = emitters,
                PossibleEmitters = Targets(group.SelectMany(e => e.PossibleEmitters).Except(emitters)),
                Handlers = Targets(group.SelectMany(e => e.Handlers)),
            });
        }
        return SortedEvents(merged.GroupBy(e => (e.Module, e.Union))
            .Where(group => group.Any(e => e.Emitters.Count + e.PossibleEmitters.Count + e.Handlers.Count > 0))
            .SelectMany(group => group));
    }

    private static List<DocEventCase> SortedEvents(IEnumerable<DocEventCase> rows) =>
        [.. rows.OrderBy(e => e.Module, StringComparer.Ordinal).ThenBy(e => e.Union, StringComparer.Ordinal)
            .ThenBy(e => e.Case, StringComparer.Ordinal)];
}
