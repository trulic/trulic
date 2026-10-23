using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A union's graph is declared once (#744, Q5). When the union declares it in
/// its own <c>transitions</c> block, a shape's or an entity's
/// <c>transitions on Field</c> block over that union adds clauses only: each
/// member names a transition of the union, with the shape's own parameters,
/// and the <c>check</c>, <c>with</c> and <c>fulfills</c> clauses it adds.
/// <para>
/// <see cref="Check"/> reports what such a block may not hold, and
/// <see cref="Expand"/> rewrites it into the field machine every later pass
/// reads: one transition per non-creation transition of the union, its
/// parameters the union's followed by the shape's, its arrows the union's
/// (copies, marked <see cref="TransitionArrow.Inherited"/>) with the shape's
/// clauses after the union's own. The union's block is marked
/// <see cref="TransitionsBlock.Decorated"/>: it keeps the questions and the
/// shape holds the producers.
/// </para>
/// </summary>
public static class TransitionDecoration
{
    /// <summary>The decorating blocks of <paramref name="modules"/>: per union
    /// with a graph of its own, the shape and entity blocks over it, in
    /// declaration order.</summary>
    private static IEnumerable<(UnionDecl Union, IReadOnlyList<TransitionOwnership.Governor> Governors)> Decorations(
        IReadOnlyList<ModuleDecl> modules) =>
        TransitionOwnership.Governors(modules).Values
            .Where(governors => governors[0].Union.Transitions is not null)
            .Select(governors => (governors[0].Union, governors));

    /// <summary>
    /// The errors of the clauses-only blocks: an arrow, a <c>never</c> or an
    /// <c>init</c> in one, or a second one over the same union, is
    /// TRULIC2003 (the union declares the graph); a member naming no
    /// transition of the union, or a clauses-only member over a union with no
    /// graph, is TRULIC2002; a member adding to a creation transition is
    /// TRULIC2163; a shape parameter named as one of the union's is TRULIC2003.
    /// A type the union's transitions take or reject that the block's module
    /// does not see as the union's module does is TRULIC2001, and a block
    /// that rejects another error union than the union's transitions do is
    /// TRULIC2056, both at the block.
    /// </summary>
    public static IReadOnlyList<ModuleDiagnostic> Check(IReadOnlyList<ModuleDecl> modules)
    {
        var diagnostics = new List<ModuleDiagnostic>(
            Refusals(modules).Select(refusal => new ModuleDiagnostic(refusal.Governor.Module.Name, refusal.Diagnostic)));

        // A clauses-only member where no union declares the graph has no
        // arrows to add to.
        var decorated = new HashSet<AstNode>(
            Decorations(modules).SelectMany(d => d.Governors).Select(g => g.Host), ByReference.Instance);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                if (decorated.Contains(declaration) || TransitionOwnership.BlockOf(declaration) is not { TargetField: not null } block)
                    continue;
                foreach (var entry in block.Entries.Where(e => e.Clauses is not null))
                    diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UndefinedSymbol,
                        $"transition '{entry.Name}' declares clauses and no arrow, but the type of field '{block.TargetField}' declares no graph of its own to add them to",
                        DiagnosticSeverity.Error,
                        entry.Location)
                    {
                        Help = $"declare the arrows here, `{entry.Name}: From => To`, or give the field's union a `transitions` block",
                    }));
            }
        diagnostics.AddRange(UngovernedGraphFields(modules));
        return diagnostics;
    }

    /// <summary>What <see cref="Check"/> refuses in the decorating blocks, by
    /// the block's governor. <see cref="Expand"/> leaves a refused block out,
    /// so a refusal is the only diagnostic it raises.</summary>
    private static IEnumerable<(TransitionOwnership.Governor Governor, Diagnostic Diagnostic)> Refusals(
        IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        foreach (var (union, governors) in Decorations(modules))
        {
            // Already expanded (a mutant of an analysed program): nothing
            // here is written.
            if (union.Transitions!.Decorated)
                continue;
            for (var index = 0; index < governors.Count; index++)
                foreach (var diagnostic in Refusals(union, governors, index, lookup))
                    yield return (governors[index], diagnostic);
        }
    }

    private static IEnumerable<Diagnostic> Refusals(
        UnionDecl union,
        IReadOnlyList<TransitionOwnership.Governor> governors,
        int index,
        IReadOnlyDictionary<string, ModuleDecl> lookup)
    {
        static Diagnostic Error(string code, string message, SourceLocation location, string? help = null) =>
            new(code, message, DiagnosticSeverity.Error, location) { Help = help };

        var graph = union.Transitions!;
        var governor = governors[index];
        var block = TransitionOwnership.BlockOf(governor.Host)!;
        var owner = $"{KindOf(governor.Host)} '{governor.HostName}'";
        if (index > 0)
        {
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"union '{union.Name}' is already decorated by {KindOf(governors[0].Host)} '{governors[0].HostName}'; "
                    + $"the `transitions on {block.TargetField}` block of {owner} adds clauses to the same graph a second time",
                block.Location,
                "keep one shape's or entity's block over the union, and move these clauses there");
            yield break;
        }
        var transitions = graph.Entries.GroupBy(e => e.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (block.InitState is not null)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`init` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph, entry included, in its own `transitions` block, so this block adds clauses only",
                block.InitLocation ?? block.Location,
                $"declare the entry in union '{union.Name}'");
        foreach (var claim in block.Never)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`never` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph in its own `transitions` block, so this block adds clauses only",
                claim.HeaderLocation ?? claim.Location,
                $"state the claim in union '{union.Name}'");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries)
        {
            if (entry.Clauses is null)
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' in the `transitions on {block.TargetField}` block of {owner} declares an arrow, "
                        + $"but union '{union.Name}' declares its graph in its own `transitions` block; this block adds clauses only",
                    entry.Location,
                    $"write `{entry.Name}` with its `check` and `with` clauses and no arrow, or move the arrow to union '{union.Name}'");
                continue;
            }
            if (!seen.Add(entry.Name))
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' is given clauses twice in the `transitions on {block.TargetField}` block of {owner}",
                    entry.Location,
                    "merge the two into one");
                continue;
            }
            if (!transitions.TryGetValue(entry.Name, out var declared))
            {
                yield return Error(DiagnosticCodes.UndefinedSymbol,
                    $"'{entry.Name}' names no transition of union '{union.Name}', whose block declares "
                        + (graph.Entries.Count == 0 ? "none" : string.Join(", ", transitions.Keys.Select(n => $"`{n}`"))),
                    entry.Location);
                continue;
            }
            if (declared.IsCreation)
            {
                yield return Error(DiagnosticCodes.CreationArrowNotAllowed,
                    $"transition '{entry.Name}' of union '{union.Name}' enters from `init`, and a shape's or an entity's block holds no creation transition; "
                        + $"{owner} gives it no clauses",
                    entry.Location);
                continue;
            }
            foreach (var parameter in entry.Params.Where(p => declared.Params.Any(q => q.Name == p.Name)))
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"parameter '{parameter.Name}' of transition '{entry.Name}' is already a parameter of the transition in union '{union.Name}'; "
                        + "the shape's parameters follow the union's, so each name is taken once",
                    parameter.Location,
                    "rename the shape's parameter");
        }

        // The union's clauses are read again on the shape, in the shape's
        // module: each type they take or reject must name there what it
        // names in the union's module.
        var lent = graph.Entries.Where(e => !e.IsCreation).ToList();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entry, what, typeName) in LentTypeNames(lent))
        {
            var simple = typeName.Contains('.') ? typeName[(typeName.LastIndexOf('.') + 1)..] : typeName;
            if (VariantDomains.TypeDeclaringModule(governor.UnionModule, simple, lookup) is not { } declaring)
                continue;
            var seenThere = VariantDomains.TypeDeclaringModule(governor.Module, simple, lookup);
            if (seenThere?.Name == declaring.Name || !reported.Add(simple))
                continue;
            yield return Error(DiagnosticCodes.UndefinedType,
                $"the `transitions on {block.TargetField}` block of {owner} takes over transition '{entry.Name}' of union '{union.Name}', "
                    + $"whose {what} names '{simple}' of module '{declaring.Name}'; "
                    + (seenThere is null
                        ? $"module '{governor.Module.Name}' does not import it, so the union's clauses cannot be read here"
                        : $"in module '{governor.Module.Name}' '{simple}' is the one module '{seenThere.Name}' declares"),
                block.Location,
                $"import it: `import {declaring.Name} {{ {simple} }}`");
        }

        // One error channel per block: the shape's clauses reject the error
        // union the union's transitions reject, when they reject one.
        var inherited = lent
            .SelectMany(e => e.Arrows.SelectMany(a => a.Checks.Select(c => c.RejectsExpr))
                .Concat(e.OtherwiseRejects is { } otherwise ? [otherwise] : []))
            .Select(TransitionRejections.ErrorUnionOf)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (inherited.Count == 1)
        {
            foreach (var check in block.Entries.SelectMany(e => e.Clauses?.Checks ?? []))
            {
                if (TransitionRejections.ErrorUnionOf(check.RejectsExpr) is not { } own || own == inherited[0])
                    continue;
                yield return Error(DiagnosticCodes.MixedTransitionRejectionUnions,
                    $"the `transitions on {block.TargetField}` block of {owner} rejects {own}, but union '{union.Name}' "
                        + $"rejects {inherited[0]} in the transitions the block takes over; a transition block rejects a "
                        + "single error union, so its helpers share one typed error channel",
                    check.RejectsExpr.Location,
                    $"reject a member of '{inherited[0]}' here, as the union's transitions do");
                break;
            }
        }
    }

    /// <summary>The type names the union's transitions take (a parameter's
    /// type and its arguments) and reject, with the clause that names each.</summary>
    private static IEnumerable<(TransitionEntry Entry, string What, string TypeName)> LentTypeNames(
        IReadOnlyList<TransitionEntry> entries)
    {
        static IEnumerable<string> Names(TypeRef type) => type.TypeArgs.SelectMany(Names).Prepend(type.Name);
        foreach (var entry in entries)
        {
            foreach (var parameter in entry.Params)
                foreach (var name in Names(parameter.Type))
                    yield return (entry, $"parameter '{parameter.Name}'", name);
            var payloads = entry.Arrows.SelectMany(a => a.Checks.Select(c => c.RejectsExpr))
                .Concat(entry.OtherwiseRejects is { } otherwise ? [otherwise] : []);
            foreach (var payload in payloads)
                if (TransitionRejections.ErrorUnionOf(payload) is { } name)
                    yield return (entry, $"`rejects {CodeGen.TrulicExpressionFormatter.Format(payload)}`", name);
        }
    }

    /// <summary>
    /// The hint on a field that holds a union with a graph of its own when no
    /// block governs the field (TRULIC2164, R3.5): a <c>with</c> update can
    /// set it to any state. Silent once a shape or an entity decorates the
    /// union, since a union is decorated once.
    /// </summary>
    private static IEnumerable<ModuleDiagnostic> UngovernedGraphFields(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
        var decorated = new HashSet<string>(TransitionOwnership.Governors(modules).Keys, StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                var (fields, block) = declaration switch
                {
                    ShapeDecl s => (s.Fields, s.Transitions),
                    EntityDecl e => (e.Fields, e.Transitions),
                    _ => (null, null),
                };
                if (fields is null)
                    continue;
                foreach (var field in fields)
                {
                    if (field.Type.TypeArgs.Count > 0 || field.Name == block?.TargetField
                        || TransitionOwnership.UnionNamed(module, field.Type.Name, lookup) is not { } held
                        || held.Union.Transitions is null
                        || decorated.Contains(TransitionOwnership.Key(held.Module, held.Union)))
                        continue;
                    yield return new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UngovernedGraphField,
                        $"field '{field.Name}' of {KindOf(declaration)} '{HostName(declaration)}' holds union '{held.Union.Name}', "
                            + $"whose `transitions` block declares its graph, but no `transitions on {field.Name}` block governs it: "
                            + "a `with` update can set it to any state",
                        DiagnosticSeverity.Info,
                        field.Location)
                    {
                        Help = $"add `transitions on {field.Name} {{ }}`: the field then moves only along the union's arrows, "
                            + "and the block may add `check` and `with` clauses to them",
                    });
                }
            }
    }

    /// <summary>
    /// The program every later pass reads: each decorating block rewritten
    /// into the field machine the union's graph and its clauses make, and the
    /// union's block marked <see cref="TransitionsBlock.Decorated"/>. A block
    /// <see cref="Check"/> refuses is left out. Idempotent: a union already
    /// marked is skipped.
    /// </summary>
    public static IReadOnlyList<ModuleDecl> Expand(IReadOnlyList<ModuleDecl> modules)
    {
        var refused = new HashSet<AstNode>(Refusals(modules).Select(r => r.Governor.Host), ByReference.Instance);
        var replacements = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        foreach (var (union, governors) in Decorations(modules))
        {
            if (union.Transitions!.Decorated)
                continue;
            replacements[union] = union with { Transitions = union.Transitions with { Decorated = true } };
            foreach (var governor in governors)
            {
                var block = TransitionOwnership.BlockOf(governor.Host)!;
                // A block Check refused, a second one included, is left out,
                // so the refusal is the only diagnostic it raises.
                var kept = refused.Contains(governor.Host) ? null : block with
                {
                    // The union's entry, so the shape's graph has the union's
                    // final states (Replay stays the union's).
                    InitState = union.Transitions.InitState,
                    Never = [],
                    Capabilities = [.. union.Transitions.Capabilities.Concat(block.Capabilities).Distinct(StringComparer.Ordinal)],
                    Entries = [.. union.Transitions.Entries
                        .Where(entry => !entry.IsCreation)
                        .Select(entry => Inherit(entry, block.Entries.FirstOrDefault(e => e.Name == entry.Name && e.Clauses is not null)))],
                };
                replacements[governor.Host] = governor.Host switch
                {
                    ShapeDecl shape => shape with { Transitions = kept },
                    EntityDecl entity => entity with { Transitions = kept },
                    _ => governor.Host,
                };
            }
        }
        if (replacements.Count == 0)
            return modules;
        return [.. modules.Select(module => module.Declarations.Any(replacements.ContainsKey)
            ? module with
            {
                Declarations = [.. module.Declarations.Select(d => replacements.TryGetValue(d, out var r) ? r : d)],
            }
            : module)];
    }

    /// <summary>Whether <paramref name="block"/> is a decorating block as
    /// <see cref="Expand"/> wrote it: its arrows are its union's.</summary>
    public static bool Decorates(TransitionsBlock block) =>
        block.Entries.Any(entry => entry.Arrows.Any(arrow => arrow.Inherited));

    /// <summary>One transition of the union with the shape's clauses for it, if any.</summary>
    private static TransitionEntry Inherit(TransitionEntry declared, TransitionEntry? decoration)
    {
        var clauses = decoration?.Clauses;
        var arrows = declared.Arrows
            .Select(arrow =>
            {
                var copy = AstClone.Deep(arrow);
                return copy with
                {
                    Checks = [.. copy.Checks, .. (clauses?.Checks ?? []).Select(AstClone.Deep)],
                    WithUpdates = [.. copy.WithUpdates, .. (clauses?.WithUpdates ?? []).Select(AstClone.Deep)],
                    Fulfills = [.. copy.Fulfills, .. clauses?.Fulfills ?? []],
                    WithTrailingComma = clauses?.WithTrailingComma ?? false,
                    Inherited = true,
                    InheritedChecks = arrow.Checks.Count,
                    InheritedWithUpdates = arrow.WithUpdates.Count,
                };
            })
            .ToList();
        return new TransitionEntry(
            declared.Name,
            [.. declared.Params.Select(AstClone.Deep), .. decoration?.Params ?? []],
            arrows,
            decoration?.Location ?? declared.Location)
        {
            Doc = decoration?.Doc ?? declared.Doc,
            OtherwiseRejects = declared.OtherwiseRejects is { } otherwise ? AstClone.Deep(otherwise) : null,
            OtherwiseLocation = declared.OtherwiseLocation,
            End = decoration?.End ?? declared.End,
        };
    }

    /// <summary>The <c>check</c> clauses the block that holds the arrow wrote:
    /// all of them, or those after the union's on an inherited arrow. (A
    /// method, not a property: the reflection walks read every property of a
    /// node as its children.)</summary>
    public static IEnumerable<CheckClause> OwnChecks(TransitionArrow arrow) => arrow.Checks.Skip(arrow.InheritedChecks);

    /// <summary>The <c>with</c> updates the block that holds the arrow wrote.</summary>
    public static IEnumerable<FieldAssignment> OwnWithUpdates(TransitionArrow arrow) =>
        arrow.WithUpdates.Skip(arrow.InheritedWithUpdates);

    private static string KindOf(AstNode host) => host is EntityDecl ? "entity" : "shape";

    private static string HostName(AstNode host) => host is EntityDecl entity ? entity.Name : ((ShapeDecl)host).Name;

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
