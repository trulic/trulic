using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.Analysis.Binding;

internal static class MatchBindingShadowRenamer
{
    internal sealed record EmissionRewrite(
        ModuleDecl Module,
        IReadOnlyDictionary<LetStatement, string> SourceBindingNames);

    public static ModuleDecl RewriteModule(ModuleDecl module) =>
        RewriteModuleWithProvenance(module).Module;

    internal static EmissionRewrite RewriteModuleWithProvenance(ModuleDecl module)
    {
        var sourceBindingNames = new Dictionary<LetStatement, string>(LetOccurrenceComparer.Instance);
        List<AstNode>? rewritten = null;
        for (var i = 0; i < module.Declarations.Count; i++)
        {
            var decl = module.Declarations[i];
            var next = RewriteDeclaration(decl, sourceBindingNames);
            if (!ReferenceEquals(next, decl) && rewritten is null)
            {
                rewritten = new List<AstNode>(module.Declarations.Count);
                for (var j = 0; j < i; j++) rewritten.Add(module.Declarations[j]);
            }
            rewritten?.Add(next);
        }
        var rewrittenModule = rewritten is null ? module : module with { Declarations = rewritten };
        return new EmissionRewrite(rewrittenModule, sourceBindingNames);
    }

    private static AstNode RewriteDeclaration(
        AstNode decl, Dictionary<LetStatement, string> sourceBindingNames)
    {
        switch (decl)
        {
            case FunctionDecl fn:
            {
                var bound = new HashSet<string>(System.StringComparer.Ordinal);
                foreach (var p in fn.Params) bound.Add(p.Name);
                AddCapabilityNames(bound, fn.Capabilities);
                var counter = new Counter(sourceBindingNames);
                var body = fn.Body is null ? null : (Block)RewriteRoot(fn.Body, bound, counter);
                if (fn.Checks.Count > 0 && fn.Body is not null)
                    CollectLetNames(fn.Body, bound);
                var checks = RewriteChecks(fn.Checks, bound, counter);
                return body == fn.Body && checks == fn.Checks
                    ? fn
                    : fn with { Body = body, Checks = checks };
            }
            case TypeAliasDecl alias:
            {
                var checks = RewriteChecks(alias.Checks, AliasCheckBound(), new Counter(sourceBindingNames));
                return checks == alias.Checks ? alias : alias with { Checks = checks };
            }
            case ShapeDecl shape:
            {
                var checks = RewriteChecks(shape.Checks, ShapeCheckBound(shape.Fields), new Counter(sourceBindingNames));
                var transitions = RewriteTransitions(shape.Transitions, shape.TypeParams, sourceBindingNames);
                return checks == shape.Checks && transitions == shape.Transitions
                    ? shape
                    : shape with { Checks = checks, Transitions = transitions };
            }
            case EntityDecl entity:
            {
                var checks = RewriteChecks(entity.Checks, ShapeCheckBound(entity.Fields), new Counter(sourceBindingNames));
                var transitions = RewriteTransitions(entity.Transitions, entity.TypeParams, sourceBindingNames);
                return checks == entity.Checks && transitions == entity.Transitions
                    ? entity
                    : entity with { Checks = checks, Transitions = transitions };
            }
            case UnionDecl union:
            {
                var transitions = RewriteTransitions(union.Transitions, union.TypeParams, sourceBindingNames);
                return transitions == union.Transitions ? union : union with { Transitions = transitions };
            }
            default:
                return decl;
        }
    }

    private static TransitionsBlock? RewriteTransitions(
        TransitionsBlock? transitions, IReadOnlyList<string> typeParams,
        Dictionary<LetStatement, string> sourceBindingNames)
    {
        if (transitions is null) return null;
        List<TransitionEntry>? entries = null;
        for (var i = 0; i < transitions.Entries.Count; i++)
        {
            var entry = transitions.Entries[i];
            // Each entry emits one method: (self, entry params, capabilities).
            var bound = new HashSet<string>(System.StringComparer.Ordinal) { "self" };
            foreach (var p in entry.Params) bound.Add(p.Name);
            foreach (var tp in typeParams) bound.Add(tp);
            AddCapabilityNames(bound, transitions.Capabilities);
            foreach (var arrow in entry.Arrows)
                foreach (var binder in TransitionPatterns.AllSourceBinders(arrow))
                    bound.Add(binder.Name);
            var counter = new Counter(sourceBindingNames);
            var arrows = RewriteArrows(entry.Arrows, bound, counter);
            var otherwise = entry.OtherwiseRejects is { } o ? RewriteRoot(o, bound, counter) : null;
            var nextEntry = arrows == entry.Arrows && ReferenceEquals(otherwise, entry.OtherwiseRejects)
                ? entry
                : entry with { Arrows = arrows, OtherwiseRejects = otherwise };
            if (!ReferenceEquals(nextEntry, entry) && entries is null)
            {
                entries = new List<TransitionEntry>(transitions.Entries.Count);
                for (var j = 0; j < i; j++) entries.Add(transitions.Entries[j]);
            }
            entries?.Add(nextEntry);
        }
        var initRecord = transitions.InitRecord is { } record
            ? RewriteAssignments(record, new HashSet<string>(System.StringComparer.Ordinal),
                new Counter(sourceBindingNames))
            : null;
        var handles = RewriteHandles(transitions.Handles, sourceBindingNames);
        return entries is null && initRecord == transitions.InitRecord && handles == transitions.Handles
            ? transitions
            : transitions with { Entries = entries ?? transitions.Entries, InitRecord = initRecord, Handles = handles };
    }

    private static IReadOnlyList<HandlesGroup> RewriteHandles(
        IReadOnlyList<HandlesGroup> groups,
        Dictionary<LetStatement, string> sourceBindingNames)
    {
        List<HandlesGroup>? rewritten = null;
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            var counter = new Counter(sourceBindingNames);
            List<TransitionEntry>? facts = null;
            for (var i = 0; i < group.Facts.Count; i++)
            {
                var fact = group.Facts[i];
                var bound = new HashSet<string>(System.StringComparer.Ordinal) { "self", "event" };
                foreach (var sibling in group.Facts)
                    if (string.Equals(sibling.Name, fact.Name, System.StringComparison.Ordinal))
                    {
                        if (sibling.Binding is { } binding)
                            bound.Add(binding);
                        foreach (var binder in TransitionPatterns.Binders(sibling.HeadPattern))
                            bound.Add(binder.Name);
                        foreach (var arrow in sibling.Arrows)
                            foreach (var binder in TransitionPatterns.AllSourceBinders(arrow))
                                bound.Add(binder.Name);
                    }
                var arrows = RewriteArrows(fact.Arrows, bound, counter);
                var next = arrows == fact.Arrows ? fact : fact with { Arrows = arrows };
                if (!ReferenceEquals(next, fact) && facts is null)
                {
                    facts = new List<TransitionEntry>(group.Facts.Count);
                    for (var j = 0; j < i; j++) facts.Add(group.Facts[j]);
                }
                facts?.Add(next);
            }
            var nextGroup = facts is null ? group : group with { Facts = facts };
            if (!ReferenceEquals(nextGroup, group) && rewritten is null)
            {
                rewritten = new List<HandlesGroup>(groups.Count);
                for (var j = 0; j < g; j++) rewritten.Add(groups[j]);
            }
            rewritten?.Add(nextGroup);
        }
        return rewritten ?? groups;
    }

    private static IReadOnlyList<TransitionArrow> RewriteArrows(
        IReadOnlyList<TransitionArrow> arrows, HashSet<string> bound, Counter counter)
    {
        List<TransitionArrow>? rewritten = null;
        for (var a = 0; a < arrows.Count; a++)
        {
            var arrow = arrows[a];
            var guard = arrow.Guard is { } g ? RewriteRoot(g, bound, counter) : null;
            var checks = RewriteChecks(arrow.Checks, bound, counter);
            var target = arrow.TargetVariant is { } targetVariant
                ? RewriteRoot(targetVariant, bound, counter)
                : null;
            var updates = RewriteAssignments(arrow.WithUpdates, bound, counter);
            var nextArrow = checks == arrow.Checks
                && ReferenceEquals(guard, arrow.Guard)
                && ReferenceEquals(target, arrow.TargetVariant)
                && updates == arrow.WithUpdates
                ? arrow
                : arrow with
                {
                    Guard = guard,
                    Checks = checks,
                    TargetVariant = target,
                    WithUpdates = updates,
                };
            if (!ReferenceEquals(nextArrow, arrow) && rewritten is null)
            {
                rewritten = new List<TransitionArrow>(arrows.Count);
                for (var j = 0; j < a; j++) rewritten.Add(arrows[j]);
            }
            rewritten?.Add(nextArrow);
        }
        return rewritten ?? arrows;
    }

    private static IReadOnlyList<FieldAssignment> RewriteAssignments(
        IReadOnlyList<FieldAssignment> assignments, HashSet<string> bound, Counter counter)
    {
        List<FieldAssignment>? rewritten = null;
        for (var u = 0; u < assignments.Count; u++)
        {
            var update = assignments[u];
            var value = RewriteRoot(update.Value, bound, counter);
            var next = ReferenceEquals(value, update.Value) ? update : update with { Value = value };
            if (!ReferenceEquals(next, update) && rewritten is null)
            {
                rewritten = new List<FieldAssignment>(assignments.Count);
                for (var j = 0; j < u; j++) rewritten.Add(assignments[j]);
            }
            rewritten?.Add(next);
        }
        return rewritten ?? assignments;
    }

    private static IReadOnlyList<CheckClause> RewriteChecks(
        IReadOnlyList<CheckClause> checks, HashSet<string> bound, Counter counter)
    {
        List<CheckClause>? rewritten = null;
        for (var i = 0; i < checks.Count; i++)
        {
            var check = checks[i];
            var condition = RewriteRoot(check.Condition, bound, counter);
            var rejects = RewriteRoot(check.RejectsExpr, bound, counter);
            var next = ReferenceEquals(condition, check.Condition) && ReferenceEquals(rejects, check.RejectsExpr)
                ? check
                : check with { Condition = condition, RejectsExpr = rejects };
            if (!ReferenceEquals(next, check) && rewritten is null)
            {
                rewritten = new List<CheckClause>(checks.Count);
                for (var j = 0; j < i; j++) rewritten.Add(checks[j]);
            }
            rewritten?.Add(next);
        }
        return rewritten ?? checks;
    }

    private static void AddCapabilityNames(HashSet<string> bound, IReadOnlyList<string> capabilities)
    {
        foreach (var cap in capabilities)
        {
            bound.Add(cap);
            bound.Add(CSharpSpelling.ToCamelCase(cap));
        }
    }

    private static readonly string[] GeneratedCheckLocals =
        ["errors", "input", "path", "draft", "map", "value"];

    private static HashSet<string> AliasCheckBound() =>
        new HashSet<string>(GeneratedCheckLocals, System.StringComparer.Ordinal);

    private static HashSet<string> ShapeCheckBound(IReadOnlyList<FieldDecl> fields)
    {
        var bound = new HashSet<string>(GeneratedCheckLocals, System.StringComparer.Ordinal);
        foreach (var f in fields) bound.Add(f.Name);
        return bound;
    }

    private static void CollectLetNames(AstNode node, HashSet<string> into)
    {
        if (node is LetStatement l) into.Add(l.Name);
        foreach (var child in AstWalk.Children(node))
            CollectLetNames(child, into);
    }

    private sealed class Counter
    {
        public Counter(Dictionary<LetStatement, string> sourceBindingNames) =>
            SourceBindingNames = sourceBindingNames;

        private int _next;
        public Dictionary<LetStatement, string> SourceBindingNames { get; }
        public string Fresh(string name) => "__arm" + _next++ + "_" + name;
        public string FreshLocal(string name) => "__local" + _next++ + "_" + name;
    }

    private sealed class LetOccurrenceComparer : IEqualityComparer<LetStatement>
    {
        public static readonly LetOccurrenceComparer Instance = new();

        public bool Equals(LetStatement? x, LetStatement? y) => ReferenceEquals(x, y);
        public int GetHashCode(LetStatement obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static AstNode RewriteRoot(AstNode root, HashSet<string> bound, Counter counter)
    {
        if (!ContainsBindingHost(root)) return root;
        return Rewrite(root, bound, new Dictionary<string, string>(System.StringComparer.Ordinal), counter);
    }

    private static bool ContainsBindingHost(AstNode node)
    {
        if (node is MatchExpr or TableExpr or LetStatement) return true;
        foreach (var child in AstWalk.Children(node))
            if (ContainsBindingHost(child)) return true;
        return false;
    }

    private static AstNode Rewrite(
        AstNode node, HashSet<string> bound, Dictionary<string, string> renames, Counter counter)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return renames.TryGetValue(id.Name, out var to)
                    ? new IdentifierExpr(to, id.Location) { End = id.End }
                    : id;
            case QualifiedIdentifierExpr q when q.Parts.Count > 0
                && renames.TryGetValue(q.Parts[0], out var qTo):
            {
                var parts = new List<string>(q.Parts.Count) { qTo };
                for (var i = 1; i < q.Parts.Count; i++) parts.Add(q.Parts[i]);
                return new QualifiedIdentifierExpr(parts, q.Location);
            }
            case MatchExpr me:
            {
                var subject = Rewrite(me.Subject, bound, renames, counter);
                var arms = new List<MatchArm>(me.Arms.Count);
                foreach (var arm in me.Arms)
                {
                    var armBound = new HashSet<string>(bound, System.StringComparer.Ordinal);
                    var armRenames = new Dictionary<string, string>(renames, System.StringComparer.Ordinal);
                    var pattern = BindDeclarationSpace(
                        [arm.Pattern], arm.Guard, arm.Body, bound, armBound, armRenames, counter)[0];
                    arms.Add(arm with
                    {
                        Pattern = pattern,
                        Guard = arm.Guard is null ? null : Rewrite(arm.Guard, armBound, armRenames, counter),
                        Body = Rewrite(arm.Body, armBound, armRenames, counter),
                    });
                }
                return me with { Subject = subject, Arms = arms };
            }
            case TableExpr te:
            {
                var inputs = RewriteList(te.InputVars, bound, renames, counter);
                var rows = new List<TableRow>(te.Rows.Count);
                foreach (var row in te.Rows)
                {
                    var rowBound = new HashSet<string>(bound, System.StringComparer.Ordinal);
                    var rowRenames = new Dictionary<string, string>(renames, System.StringComparer.Ordinal);
                    var patterns = BindDeclarationSpace(
                        row.Patterns, guard: null, row.Result, bound, rowBound, rowRenames, counter);
                    rows.Add(row with
                    {
                        Patterns = patterns,
                        Result = Rewrite(row.Result, rowBound, rowRenames, counter),
                    });
                }
                return te with { InputVars = inputs, Rows = rows };
            }
            case Block bl:
            {
                var local = new HashSet<string>(bound, System.StringComparer.Ordinal);
                var localRenames = new Dictionary<string, string>(renames, System.StringComparer.Ordinal);
                var claimed = new HashSet<string>(bound, System.StringComparer.Ordinal);
                foreach (var s in bl.Statements)
                    if (s is LetStatement l)
                        local.Add(l.Name);
                var statements = new List<AstNode>(bl.Statements.Count);
                foreach (var s in bl.Statements)
                {
                    if (s is LetStatement let)
                    {
                        var value = Rewrite(let.Value, local, localRenames, counter);
                        string? renamed = null;
                        if (!claimed.Add(let.Name))
                        {
                            renamed = counter.FreshLocal(let.Name);
                            localRenames[let.Name] = renamed;
                            local.Add(renamed);
                        }
                        else
                        {
                            localRenames.Remove(let.Name);
                        }
                        var rewrittenLet = ReferenceEquals(value, let.Value) && renamed is null
                            ? let
                            : let with { Name = renamed ?? let.Name, Value = value };
                        statements.Add(rewrittenLet);
                        if (renamed is not null)
                            counter.SourceBindingNames.Add(rewrittenLet, let.Name);
                    }
                    else
                    {
                        statements.Add(Rewrite(s, local, localRenames, counter));
                    }
                }
                return bl with
                {
                    Statements = statements,
                    TrailingExpr = bl.TrailingExpr is null
                        ? null
                        : Rewrite(bl.TrailingExpr, local, localRenames, counter),
                };
            }
            case LambdaExpr la:
            {
                var inner = new HashSet<string>(bound, System.StringComparer.Ordinal) { la.Parameter };
                var innerRenames = new Dictionary<string, string>(renames, System.StringComparer.Ordinal);
                innerRenames.Remove(la.Parameter);
                return la with { Body = Rewrite(la.Body, inner, innerRenames, counter) };
            }
            case LetStatement let2:
                // A let reached outside a block statement list (defensive).
                return let2 with { Value = Rewrite(let2.Value, bound, renames, counter) };
            case BinaryExpr b:
                return b with
                {
                    Left = Rewrite(b.Left, bound, renames, counter),
                    Right = Rewrite(b.Right, bound, renames, counter),
                };
            case UnaryExpr u:
                return u with { Operand = Rewrite(u.Operand, bound, renames, counter) };
            case IfExpr ife:
                return ife with
                {
                    Condition = Rewrite(ife.Condition, bound, renames, counter),
                    ThenBranch = Rewrite(ife.ThenBranch, bound, renames, counter),
                    ElseBranch = Rewrite(ife.ElseBranch, bound, renames, counter),
                };
            case MemberAccessExpr m:
                return m with { Object = Rewrite(m.Object, bound, renames, counter) };
            case IndexExpr ix:
                return ix with
                {
                    Collection = Rewrite(ix.Collection, bound, renames, counter),
                    Index = Rewrite(ix.Index, bound, renames, counter),
                };
            case RoundedExpr rounded:
                return rounded with
                {
                    Operand = Rewrite(rounded.Operand, bound, renames, counter),
                    Increment = rounded.Increment is null ? null : Rewrite(rounded.Increment, bound, renames, counter),
                };
            case CallExpr c:
                return c with
                {
                    Target = Rewrite(c.Target, bound, renames, counter),
                    Arguments = RewriteList(c.Arguments, bound, renames, counter),
                };
            case SomeExpr se:
                return se with { Value = Rewrite(se.Value, bound, renames, counter) };
            case BindingPattern bp:
                return bp;
            case ListExpr le:
                return le with { Elements = RewriteList(le.Elements, bound, renames, counter) };
            case WithExpr we:
                return we with
                {
                    Base = Rewrite(we.Base, bound, renames, counter),
                    Assignments = RewriteList(we.Assignments, bound, renames, counter),
                };
            case FieldAssignment fa:
                return fa with { Value = Rewrite(fa.Value, bound, renames, counter) };
            case IndexedFieldAssignment ifa:
            {
                var segments = new List<PathSegment>(ifa.Segments.Count);
                foreach (var seg in ifa.Segments)
                    segments.Add(seg.Index is null ? seg : seg with { Index = Rewrite(seg.Index, bound, renames, counter) });
                return ifa with { Segments = segments, Value = Rewrite(ifa.Value, bound, renames, counter) };
            }
            case ConstructExpr ce:
            {
                var assignments = new List<FieldAssignment>(ce.Assignments.Count);
                foreach (var asn in ce.Assignments)
                    assignments.Add(asn with { Value = Rewrite(asn.Value, bound, renames, counter) });
                return ce with { Assignments = assignments };
            }
            case ReturnStatement r:
                return r with { Value = Rewrite(r.Value, bound, renames, counter) };
            case ExprStatement es:
                return es with { Expression = Rewrite(es.Expression, bound, renames, counter) };
            case RejectStatement rj:
                return rj with { Error = Rewrite(rj.Error, bound, renames, counter) };
            case EmitStatement em:
                return em with { Event = Rewrite(em.Event, bound, renames, counter) };
            case IfStatement ifs:
                return ifs with
                {
                    Condition = Rewrite(ifs.Condition, bound, renames, counter),
                    ThenBlock = (Block)Rewrite(ifs.ThenBlock, bound, renames, counter),
                    ElseBlock = ifs.ElseBlock is null ? null : (Block)Rewrite(ifs.ElseBlock, bound, renames, counter),
                };
            default:
                return node;
        }
    }

    private static List<AstNode> BindDeclarationSpace(
        IReadOnlyList<AstNode> patterns, AstNode? guard, AstNode body, HashSet<string> enclosing,
        HashSet<string> spaceBound, Dictionary<string, string> spaceRenames, Counter counter)
    {
        HashSet<string>? repeated = null;
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var pattern in patterns)
            foreach (var name in ExpressionTypes.ArmBoundNames(pattern))
                if (!seen.Add(name))
                    (repeated ??= new HashSet<string>(System.StringComparer.Ordinal)).Add(name);

        Dictionary<int, string>? byOccurrence = null;
        var occurrence = 0;
        var handled = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var pattern in patterns)
        {
            foreach (var name in ExpressionTypes.ArmBoundNames(pattern))
            {
                var index = occurrence++;
                var isRepeated = repeated is not null && repeated.Contains(name);
                if (isRepeated
                    || enclosing.Contains(name)
                    || RebindsName(body, name)
                    || (guard is not null && RebindsName(guard, name)))
                {
                    var fresh = counter.Fresh(name);
                    (byOccurrence ??= new Dictionary<int, string>())[index] = fresh;
                    // Last occurrence wins, mirroring ExtendWithArmBindings.
                    spaceRenames[name] = fresh;
                    spaceBound.Add(fresh);
                }
                else if (handled.Add(name))
                {
                    spaceRenames.Remove(name);
                    spaceBound.Add(name);
                }
            }
        }

        var result = new List<AstNode>(patterns.Count);
        if (byOccurrence is null)
        {
            result.AddRange(patterns);
            return result;
        }
        var cursor = 0;
        foreach (var pattern in patterns)
            result.Add(RenamePatternBinders(pattern, byOccurrence, ref cursor));
        return result;
    }

    private static bool RebindsName(AstNode node, string name)
    {
        if (node is LetStatement l && string.Equals(l.Name, name, System.StringComparison.Ordinal))
            return true;
        foreach (var child in AstWalk.Children(node))
            if (RebindsName(child, name)) return true;
        return false;
    }

    private static AstNode RenamePatternBinders(
        AstNode pattern, Dictionary<int, string> byOccurrence, ref int cursor)
    {
        switch (pattern)
        {
            case BindingPattern binding:
            {
                var @case = RenamePatternBinders(binding.Case, byOccurrence, ref cursor);
                var name = (IdentifierExpr)RenameBinderPosition(binding.Name, byOccurrence, ref cursor);
                return ReferenceEquals(@case, binding.Case) && ReferenceEquals(name, binding.Name)
                    ? binding : binding with { Case = @case, Name = name };
            }
            case SomeExpr some:
            {
                var value = RenameBinderPosition(some.Value, byOccurrence, ref cursor);
                return ReferenceEquals(value, some.Value) ? some : some with { Value = value };
            }
            case CallExpr call:
            {
                var args = new List<AstNode>(call.Arguments.Count);
                foreach (var arg in call.Arguments) args.Add(RenameBinderPosition(arg, byOccurrence, ref cursor));
                return call with { Arguments = args };
            }
            case ConstructExpr ctor:
            {
                var assignments = new List<FieldAssignment>(ctor.Assignments.Count);
                foreach (var asn in ctor.Assignments)
                {
                    var value = RenameBinderPosition(asn.Value, byOccurrence, ref cursor);
                    assignments.Add(ReferenceEquals(value, asn.Value) ? asn : asn with { Value = value });
                }
                return ctor with { Assignments = assignments };
            }
            default:
                return pattern;
        }
    }

    private static AstNode RenameBinderPosition(
        AstNode value, Dictionary<int, string> byOccurrence, ref int cursor)
    {
        if (value is IdentifierExpr id)
        {
            if (!ExpressionTypes.IsBinder(id)) return value;
            var index = cursor++;
            return byOccurrence.TryGetValue(index, out var to)
                ? new IdentifierExpr(to, id.Location) { End = id.End }
                : value;
        }
        return RenamePatternBinders(value, byOccurrence, ref cursor);
    }

    private static List<AstNode> RewriteList(
        IReadOnlyList<AstNode> nodes, HashSet<string> bound,
        Dictionary<string, string> renames, Counter counter)
    {
        var result = new List<AstNode>(nodes.Count);
        foreach (var n in nodes) result.Add(Rewrite(n, bound, renames, counter));
        return result;
    }
}
