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
    /// </summary>
    public static IReadOnlyList<ModuleDiagnostic> Check(IReadOnlyList<ModuleDecl> modules)
    {
        var diagnostics = new List<ModuleDiagnostic>();
        void Add(TransitionOwnership.Governor governor, string code, string message, SourceLocation location, string? help = null) =>
            diagnostics.Add(new ModuleDiagnostic(
                governor.Module.Name,
                new Diagnostic(code, message, DiagnosticSeverity.Error, location) { Help = help }));

        foreach (var (union, governors) in Decorations(modules))
        {
            // Already expanded (a mutant of an analysed program): nothing
            // here is written.
            if (union.Transitions!.Decorated)
                continue;
            var graph = union.Transitions!;
            var transitions = graph.Entries.GroupBy(e => e.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            for (var index = 0; index < governors.Count; index++)
            {
                var governor = governors[index];
                var block = TransitionOwnership.BlockOf(governor.Host)!;
                var owner = $"{KindOf(governor.Host)} '{governor.HostName}'";
                if (index > 0)
                {
                    Add(governor, DiagnosticCodes.DuplicateDeclaration,
                        $"union '{union.Name}' is already decorated by {KindOf(governors[0].Host)} '{governors[0].HostName}'; "
                            + $"the `transitions on {block.TargetField}` block of {owner} adds clauses to the same graph a second time",
                        block.Location,
                        "keep one shape's or entity's block over the union, and move these clauses there");
                    continue;
                }
                if (block.InitState is not null)
                    Add(governor, DiagnosticCodes.DuplicateDeclaration,
                        $"`init` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph, entry included, in its own `transitions` block, so this block adds clauses only",
                        block.InitLocation ?? block.Location,
                        $"declare the entry in union '{union.Name}'");
                foreach (var claim in block.Never)
                    Add(governor, DiagnosticCodes.DuplicateDeclaration,
                        $"`never` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph in its own `transitions` block, so this block adds clauses only",
                        claim.HeaderLocation ?? claim.Location,
                        $"state the claim in union '{union.Name}'");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in block.Entries)
                {
                    if (entry.Clauses is null)
                    {
                        Add(governor, DiagnosticCodes.DuplicateDeclaration,
                            $"transition '{entry.Name}' in the `transitions on {block.TargetField}` block of {owner} declares an arrow, "
                                + $"but union '{union.Name}' declares its graph in its own `transitions` block; this block adds clauses only",
                            entry.Location,
                            $"write `{entry.Name}` with its `check` and `with` clauses and no arrow, or move the arrow to union '{union.Name}'");
                        continue;
                    }
                    if (!seen.Add(entry.Name))
                    {
                        Add(governor, DiagnosticCodes.DuplicateDeclaration,
                            $"transition '{entry.Name}' is given clauses twice in the `transitions on {block.TargetField}` block of {owner}",
                            entry.Location,
                            "merge the two into one");
                        continue;
                    }
                    if (!transitions.TryGetValue(entry.Name, out var declared))
                    {
                        Add(governor, DiagnosticCodes.UndefinedSymbol,
                            $"'{entry.Name}' names no transition of union '{union.Name}', whose block declares "
                                + (graph.Entries.Count == 0 ? "none" : string.Join(", ", transitions.Keys.Select(n => $"`{n}`"))),
                            entry.Location);
                        continue;
                    }
                    if (declared.IsCreation)
                    {
                        Add(governor, DiagnosticCodes.CreationArrowNotAllowed,
                            $"transition '{entry.Name}' of union '{union.Name}' enters from `init`, and a shape's or an entity's block holds no creation transition; "
                                + $"{owner} gives it no clauses",
                            entry.Location);
                        continue;
                    }
                    foreach (var parameter in entry.Params.Where(p => declared.Params.Any(q => q.Name == p.Name)))
                        Add(governor, DiagnosticCodes.DuplicateDeclaration,
                            $"parameter '{parameter.Name}' of transition '{entry.Name}' is already a parameter of the transition in union '{union.Name}'; "
                                + "the shape's parameters follow the union's, so each name is taken once",
                            parameter.Location,
                            "rename the shape's parameter");
                }
            }
        }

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
    /// union's block marked <see cref="TransitionsBlock.Decorated"/>. What
    /// <see cref="Check"/> refuses in a block is left out of it. Idempotent: a
    /// union already marked is skipped.
    /// </summary>
    public static IReadOnlyList<ModuleDecl> Expand(IReadOnlyList<ModuleDecl> modules)
    {
        var replacements = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        foreach (var (union, governors) in Decorations(modules))
        {
            if (union.Transitions!.Decorated)
                continue;
            replacements[union] = union with { Transitions = union.Transitions with { Decorated = true } };
            // Every block over the union is expanded, a refused one too, so a
            // refusal above is the only diagnostic it raises: what Check
            // refused (an arrow, `never`, `init`) is left out, and a second
            // block is dropped.
            for (var index = 0; index < governors.Count; index++)
            {
                var governor = governors[index];
                var block = TransitionOwnership.BlockOf(governor.Host)!;
                var expanded = block with
                {
                    InitState = null,
                    Never = [],
                    Capabilities = [.. union.Transitions.Capabilities.Concat(block.Capabilities).Distinct(StringComparer.Ordinal)],
                    Entries = [.. union.Transitions.Entries
                        .Where(entry => !entry.IsCreation)
                        .Select(entry => Inherit(entry, block.Entries.FirstOrDefault(e => e.Name == entry.Name && e.Clauses is not null)))],
                };
                var kept = index == 0 ? expanded : null;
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
