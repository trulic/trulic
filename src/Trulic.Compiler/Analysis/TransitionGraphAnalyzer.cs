using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class TransitionGraphAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(
        BoundModule hir, Func<BoundExpr, string?>? entered = null)
    {
        var effectiveEntered = entered ?? TransitionTargets.EnteredBy(hir);
        var diagnostics = new List<Diagnostic>();
        foreach (var shape in hir.DeclarationsOf<BoundShapeDecl>())
        {
            if (shape.Transitions is not null)
                diagnostics.AddRange(Analyze(shape, hir, effectiveEntered));
        }
        foreach (var entity in hir.DeclarationsOf<BoundEntityDecl>())
        {
            if (entity.Transitions is not null)
                diagnostics.AddRange(Analyze(entity, hir, effectiveEntered));
        }
        foreach (var union in hir.DeclarationsOf<BoundUnionDecl>())
            diagnostics.AddRange(Analyze(union, effectiveEntered));
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> Analyze(
        BoundRecordDecl record, BoundModule hir, Func<BoundExpr, string?>? entered = null) =>
        AnalyzeHosted(
            record.Name,
            record is BoundEntityDecl ? "entity" : "shape",
            record.Fields,
            record.Transitions,
            hir,
            entered ?? TransitionTargets.EnteredBy(hir));

    internal static IReadOnlyList<Diagnostic> Analyze(
        BoundUnionDecl union, Func<BoundExpr, string?>? entered = null) =>
        union.Transitions is { } block
            ? AnalyzeCore(union.Name, "union", block, union, unionHost: true, entered)
            : [];

    public static IReadOnlyList<Diagnostic> Analyze(
        ShapeDecl shape, SymbolTable symbols, Func<AstNode, string?>? entered = null) =>
        AnalyzeHosted(shape.Name, "shape", shape.Fields, shape.Transitions, symbols, entered);

    public static IReadOnlyList<Diagnostic> Analyze(
        EntityDecl entity, SymbolTable symbols, Func<AstNode, string?>? entered = null) =>
        AnalyzeHosted(entity.Name, "entity", entity.Fields, entity.Transitions, symbols, entered);

    public static IReadOnlyList<Diagnostic> Analyze(UnionDecl union, Func<AstNode, string?>? entered = null) =>
        union.Transitions is { } block
            ? AnalyzeCore(union.Name, "union", block, union, unionHost: true, entered)
            : [];

    private static List<Diagnostic> AnalyzeHosted(
        string declarationName,
        string declarationKind,
        ImmutableArray<BoundField> fields,
        BoundTransitions? transitions,
        BoundModule hir,
        Func<BoundExpr, string?>? entered)
    {
        if (transitions is null)
            return [];

        var targetField = fields.FirstOrDefault(f => f.Name == transitions.TargetField);
        if (targetField is null)
            return [];

        var fieldType = targetField.Type.Type
            ?? hir.BindWritten(targetField.Type)
            ?? hir.Analysis.BindTypeNamed(targetField.Type.Head, targetField.Type.Location);
        if (fieldType is null
            || hir.Analysis.DeclarationOf(fieldType) is not { Declaration: UnionDecl unionSyntax, Module: var unionModule })
            return [];

        var stateUnion = hir.Declaring(unionModule).Declaration<BoundUnionDecl>(unionSyntax.Name);
        if (stateUnion is null)
            return [];

        if (!transitions.Decorating && stateUnion.Transitions is { Decorated: true })
            return [];

        return AnalyzeCore(declarationName, declarationKind, transitions, stateUnion, unionHost: false, entered);
    }

    private static List<Diagnostic> AnalyzeCore(
        string declarationName,
        string declarationKind,
        BoundTransitions transitions,
        BoundUnionDecl stateUnion,
        bool unionHost,
        Func<BoundExpr, string?>? entered)
    {
        var diagnostics = new List<Diagnostic>();
        var graph = TransitionGraph.Of(transitions, stateUnion, entered);

        foreach (var arrow in graph.UnplacedBound)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnrecognizedTransitionTarget,
                $"Transition target in {declarationKind} '{declarationName}' is not a " +
                    "variant reference: expected a variant name (`Confirmed`), a qualified " +
                    "name (`Status.Confirmed`), a payload-carrying variant call " +
                    "(`Cancelled(reason)`), or `unchanged`",
                DiagnosticSeverity.Error,
                arrow.Target!.Location));
        }

        CheckCreationArrows(transitions, declarationName, declarationKind, unionHost, diagnostics);
        CheckNeverClaims(transitions, graph, diagnostics);
        if (!transitions.Decorating)
            CheckUnreachableStates(transitions, graph, declarationName, declarationKind, diagnostics);
        return diagnostics;
    }

    private static void CheckCreationArrows(
        BoundTransitions transitions,
        string declarationName,
        string declarationKind,
        bool unionHost,
        List<Diagnostic> diagnostics)
    {
        foreach (var entry in transitions.Entries)
        {
            var creation = entry.Arrows.Where(a => a.FromInit).ToList();
            if (creation.Count == 0)
                continue;

            if ((transitions.InitState ?? (transitions.InitRecord is null ? null : "{ ... }")) is { } init)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InitDeclaredAndUsed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' enters its target " +
                        $"from `init`, but the block also declares `init {init}`; the entry is declared " +
                        "or made by creation arrows, not both",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = $"remove `init {init}`, or make '{entry.Name}' move an existing state",
                });
            }

            if (!unionHost)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' enters its target " +
                        $"from `init`, but a {declarationKind} block cannot create its state: the other " +
                        $"fields of '{declarationName}' have no value to start from",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = "declare the transitions on the state union, or construct the value and move it with an arrow from a state",
                });
            }
            else if (creation.Count != entry.Arrows.Length
                     || creation.Any(a => a.Sources.Length > 0))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' mixes a creation " +
                        "arrow (`init => ...`) with arrows from states; a creation transition takes no state",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = $"split '{entry.Name}' into a creation transition and a transition from states",
                });
            }
            else if (creation.FindIndex(arrow => arrow.Guard is null) is var closing
                     && closing >= 0 && closing < creation.Count - 1)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    !entry.Arrows.Any(arrow => arrow.Guard is not null)
                        ? $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' has {creation.Count} " +
                            "creation arrows and no `when` guard, so only the first is ever taken"
                        : $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' closes its chain of " +
                            $"{creation.Count} creation arrows at arrow {closing + 1}, which has no `when` guard, " +
                            "so the arrows after it are never taken",
                    DiagnosticSeverity.Error,
                    creation[closing + 1].Location)
                {
                    Help = "keep one arrow from `init`, guard the earlier ones with `when`, or declare a creation transition for each start state",
                });
            }
            else if (creation.FirstOrDefault(a => a.IsUnchanged) is { } keeps)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' writes " +
                        "`init => unchanged`, but there is no state to keep before the value exists",
                    DiagnosticSeverity.Error,
                    keeps.Location)
                {
                    Help = $"name the state '{entry.Name}' creates: `{entry.Name}: init => State`",
                });
            }
        }
    }

    private static void CheckNeverClaims(
        BoundTransitions transitions,
        TransitionGraph graph,
        List<Diagnostic> diagnostics)
    {
        foreach (var claim in transitions.Never)
        {
            IEnumerable<string> sources = claim.FromInit
                ? claim.Sources.Prepend(TransitionGraph.Entry)
                : claim.Sources;
            foreach (var source in sources)
            {
                var because = claim.Because is not null ? $" ({claim.Because})" : "";
                var route = graph.Route(source, claim.Target);
                if (claim.Ever)
                {
                    if (route is null)
                        continue;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverEverRouteExists,
                        $"'never ever {source} => {claim.Target}' is false: the route " +
                            $"{FormatRoute(route)} reaches '{claim.Target}'{because}",
                        DiagnosticSeverity.Error,
                        claim.Location));
                    continue;
                }

                if (graph.HasEdge(source, claim.Target))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverArrowExists,
                        $"'never {source} => {claim.Target}' is false: an arrow goes from " +
                            $"'{source}' to '{claim.Target}'{because}",
                        DiagnosticSeverity.Error,
                        claim.Location));
                }
                else if (route is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverHoldsButRouteExists,
                        $"'{source}' still reaches '{claim.Target}' through {FormatRoute(route)}; " +
                            "write `never ever` to rule out the route",
                        DiagnosticSeverity.Info,
                        claim.Location));
                }
            }
        }
    }

    private static void CheckUnreachableStates(
        BoundTransitions transitions,
        TransitionGraph graph,
        string declarationName,
        string declarationKind,
        List<Diagnostic> diagnostics)
    {
        IEnumerable<string> unreachable;
        if (graph.HasEntry)
        {
            var reached = graph.ReachableFromEntry();
            unreachable = graph.States.Where(s => !reached.Contains(s));
        }
        else
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in graph.States)
            {
                if (graph.Successors(state).Count > 0)
                    named.Add(state);
                foreach (var target in graph.Successors(state))
                    named.Add(target);
            }
            foreach (var arrow in transitions.Entries.Concat(transitions.Handles.SelectMany(g => g.Facts)).SelectMany(e => e.Arrows))
                foreach (var source in arrow.Sources)
                    named.Add(source);
            unreachable = graph.States.Where(s => !named.Contains(s));
        }

        foreach (var state in unreachable)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableState,
                graph.HasEntry
                    ? $"State '{state}' in {declarationKind} '{declarationName}' is unreachable: no route from `init` enters it"
                    : $"State '{state}' in {declarationKind} '{declarationName}' is unreachable: never entered by any transition",
                DiagnosticSeverity.Warning,
                transitions.Location));
        }
    }

    private static List<Diagnostic> AnalyzeHosted(
        string declarationName,
        string declarationKind,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        SymbolTable symbols,
        Func<AstNode, string?>? entered)
    {
        if (transitions is null)
            return [];

        var targetField = fields.FirstOrDefault(f => f.Name == transitions.TargetField);
        if (targetField is null)
            return [];

        if (symbols.ResolveType(targetField.Type.Name)?.Declaration is not UnionDecl unionDecl)
            return [];

        return AnalyzeCore(declarationName, declarationKind, transitions, unionDecl, unionHost: false, entered);
    }

    private static List<Diagnostic> AnalyzeCore(
        string declarationName,
        string declarationKind,
        TransitionsBlock transitions,
        UnionDecl stateUnion,
        bool unionHost,
        Func<AstNode, string?>? entered)
    {
        var diagnostics = new List<Diagnostic>();
        var graph = TransitionGraph.Of(transitions, stateUnion, entered);

        foreach (var arrow in graph.Unplaced)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnrecognizedTransitionTarget,
                $"Transition target in {declarationKind} '{declarationName}' is not a " +
                    "variant reference: expected a variant name (`Confirmed`), a qualified " +
                    "name (`Status.Confirmed`), a payload-carrying variant call " +
                    "(`Cancelled(reason)`), or `unchanged`",
                DiagnosticSeverity.Error,
                arrow.TargetVariant!.Location));
        }

        CheckCreationArrows(transitions, declarationName, declarationKind, unionHost, diagnostics);
        CheckNeverClaims(transitions, graph, diagnostics);
        if (!TransitionDecoration.Decorates(transitions))
            CheckUnreachableStates(transitions, graph, declarationName, declarationKind, diagnostics);
        return diagnostics;
    }

    private static void CheckCreationArrows(
        TransitionsBlock transitions,
        string declarationName,
        string declarationKind,
        bool unionHost,
        List<Diagnostic> diagnostics)
    {
        foreach (var entry in transitions.Entries)
        {
            var creation = entry.Arrows.Where(a => a.FromInit).ToList();
            if (creation.Count == 0)
                continue;

            if ((transitions.InitState ?? (transitions.InitRecord is null ? null : "{ ... }")) is { } init)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InitDeclaredAndUsed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' enters its target " +
                        $"from `init`, but the block also declares `init {init}`; the entry is declared " +
                        "or made by creation arrows, not both",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = $"remove `init {init}`, or make '{entry.Name}' move an existing state",
                });
            }

            if (!unionHost)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' enters its target " +
                        $"from `init`, but a {declarationKind} block cannot create its state: the other " +
                        $"fields of '{declarationName}' have no value to start from",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = "declare the transitions on the state union, or construct the value and move it with an arrow from a state",
                });
            }
            else if (creation.Count != entry.Arrows.Count
                     || creation.Any(a => a.SourceVariants.Count > 0))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' mixes a creation " +
                        "arrow (`init => ...`) with arrows from states; a creation transition takes no state",
                    DiagnosticSeverity.Error,
                    creation[0].Location)
                {
                    Help = $"split '{entry.Name}' into a creation transition and a transition from states",
                });
            }
            else if (creation.FindIndex(arrow => arrow.Guard is null) is var closing
                     && closing >= 0 && closing < creation.Count - 1)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    !TransitionChains.IsGuarded(entry)
                        ? $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' has {creation.Count} " +
                            "creation arrows and no `when` guard, so only the first is ever taken"
                        : $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' closes its chain of " +
                            $"{creation.Count} creation arrows at arrow {closing + 1}, which has no `when` guard, " +
                            "so the arrows after it are never taken",
                    DiagnosticSeverity.Error,
                    creation[closing + 1].Location)
                {
                    Help = "keep one arrow from `init`, guard the earlier ones with `when`, or declare a creation transition for each start state",
                });
            }
            else if (creation.FirstOrDefault(a => a.IsUnchanged) is { } keeps)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CreationArrowNotAllowed,
                    $"Transition '{entry.Name}' in {declarationKind} '{declarationName}' writes " +
                        "`init => unchanged`, but there is no state to keep before the value exists",
                    DiagnosticSeverity.Error,
                    keeps.Location)
                {
                    Help = $"name the state '{entry.Name}' creates: `{entry.Name}: init => State`",
                });
            }
        }
    }

    private static void CheckNeverClaims(
        TransitionsBlock transitions,
        TransitionGraph graph,
        List<Diagnostic> diagnostics)
    {
        foreach (var claim in transitions.Never)
        {
            var sources = claim.FromInit
                ? claim.SourceVariants.Prepend(TransitionGraph.Entry)
                : claim.SourceVariants;
            foreach (var source in sources)
            {
                var because = claim.Because is not null ? $" ({claim.Because})" : "";
                var route = graph.Route(source, claim.TargetVariant);
                if (claim.Ever)
                {
                    if (route is null)
                        continue;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverEverRouteExists,
                        $"'never ever {source} => {claim.TargetVariant}' is false: the route " +
                            $"{FormatRoute(route)} reaches '{claim.TargetVariant}'{because}",
                        DiagnosticSeverity.Error,
                        claim.Location));
                    continue;
                }

                if (graph.HasEdge(source, claim.TargetVariant))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverArrowExists,
                        $"'never {source} => {claim.TargetVariant}' is false: an arrow goes from " +
                            $"'{source}' to '{claim.TargetVariant}'{because}",
                        DiagnosticSeverity.Error,
                        claim.Location));
                }
                else if (route is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.NeverHoldsButRouteExists,
                        $"'{source}' still reaches '{claim.TargetVariant}' through {FormatRoute(route)}; " +
                            "write `never ever` to rule out the route",
                        DiagnosticSeverity.Info,
                        claim.Location));
                }
            }
        }
    }

    private static string FormatRoute(IReadOnlyList<string> route) => string.Join(" => ", route);

    private static void CheckUnreachableStates(
        TransitionsBlock transitions,
        TransitionGraph graph,
        string declarationName,
        string declarationKind,
        List<Diagnostic> diagnostics)
    {
        IEnumerable<string> unreachable;
        if (graph.HasEntry)
        {
            var reached = graph.ReachableFromEntry();
            unreachable = graph.States.Where(s => !reached.Contains(s));
        }
        else
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in graph.States)
            {
                if (graph.Successors(state).Count > 0)
                    named.Add(state);
                foreach (var target in graph.Successors(state))
                    named.Add(target);
            }
            foreach (var arrow in transitions.Entries.Concat(transitions.Handles.SelectMany(g => g.Facts)).SelectMany(e => e.Arrows))
                foreach (var source in arrow.SourceVariants)
                    named.Add(source);
            unreachable = graph.States.Where(s => !named.Contains(s));
        }

        foreach (var state in unreachable)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableState,
                graph.HasEntry
                    ? $"State '{state}' in {declarationKind} '{declarationName}' is unreachable: no route from `init` enters it"
                    : $"State '{state}' in {declarationKind} '{declarationName}' is unreachable: never entered by any transition",
                DiagnosticSeverity.Warning,
                transitions.Location));
        }
    }
}
