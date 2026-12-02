using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Coverage;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The per-run indexes that decide, for each variant, which baseline verify
/// rows are entitled to judge it (oracle closure, ADR-0019) and which of
/// those actually reach the edited site (coverage pre-filter). Built once
/// per run, eagerly, so every query is a read over immutable state — the
/// variant loop is parallel.
/// <para>
/// Reference roots and declaration edges use the same source-bound binder
/// identities as <see cref="LogicHasher.BuildReferenceGraph"/>. A label or
/// an unrelated declaration with the same spelling adds no oracle dependency.
/// </para>
/// </summary>
internal sealed class MutationOracleIndex
{
    private readonly Dictionary<string, HashSet<string>> _refs;
    private readonly Dictionary<string, HashSet<string>> _subjectClosure = new(StringComparer.Ordinal);
    private readonly Dictionary<RowKey, HashSet<string>?> _rowClosure = new();
    private readonly Dictionary<RowKey, MutationSubjectKind> _rowKinds = new();
    private readonly HashSet<(string Target, MutationSubjectKind Kind)> _failedOwners = new();
    private readonly IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> _branchTables;
    private readonly Dictionary<string, List<ControlPrerequisites.Prerequisite>> _prerequisites;

    private readonly record struct RowKey(string Target, int Line, int Column);

    public MutationOracleIndex(MutationBaseline baseline, bool includeHostCallEdges = false)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        _branchTables = baseline.BranchTables;
        _prerequisites = ControlPrerequisites.Of(baseline.Modules, baseline.BranchTables);
        (_, _refs) = LogicHasher.BuildReferenceGraph(baseline.Modules);
        if (includeHostCallEdges)
            AddHostCallEdges(baseline);

        // Precompute every declaration's closure now: the variant loop is
        // parallel, so all queries must be reads over immutable state.
        foreach (var qualified in _refs.Keys)
            _subjectClosure[qualified] = ComputeDeclarationClosure(qualified);

        var assertions = IndexAssertions(baseline.Modules);
        foreach (var row in baseline.SkippedRows)
        {
            var key = new RowKey(row.TargetFunction, row.Line, row.Column);
            var kind = assertions.TryGetValue(key, out var indexed) ? indexed.SubjectKind : MutationSubjectKind.Unknown;
            _failedOwners.Add((CheckOwners.DeclarationTarget(row.TargetFunction), kind));
        }
        foreach (var row in baseline.OracleRows)
        {
            var key = new RowKey(row.TargetFunction, row.Line, row.Column);
            if (_rowClosure.ContainsKey(key)) continue;
            // A row whose assertion cannot be located cannot have its
            // independence positively determined — record the decline (null)
            // so the runner disqualifies it rather than letting it judge.
            _rowClosure[key] = assertions.TryGetValue(key, out var indexed)
                ? ClosureOf(LogicHasher.BoundReferences(indexed.Assertion, indexed.Analysis))
                : null;
            if (indexed is not null) _rowKinds[key] = indexed.SubjectKind;
        }
    }

    /// <summary>Whether the variant belongs to an owner whose rows failed.</summary>
    public bool RowsFailed(MutationVariant variant) =>
        _failedOwners.Contains((variant.TargetFqn, variant.SubjectKind))
        || _failedOwners.Contains((variant.TargetFqn, MutationSubjectKind.Unknown));

    /// <summary>
    /// Whether executing the subject of <paramref name="row"/> can reach
    /// <paramref name="variant"/> — the subject has the same declaration
    /// identity, or the target sits in the subject's transitive name-reference closure.
    /// Over-approximate: a false positive only selects an extra row.
    /// </summary>
    public bool SubjectReaches(VerificationResult row, MutationVariant variant)
    {
        if (string.Equals(CheckOwners.DeclarationTarget(row.TargetFunction), variant.TargetFqn, StringComparison.Ordinal))
        {
            if (!_rowKinds.TryGetValue(
                    new RowKey(row.TargetFunction, row.Line, row.Column), out var kind))
                return false;
            if (kind == variant.SubjectKind) return true;
            return _subjectClosure.TryGetValue(CheckOwners.DeclarationTarget(row.TargetFunction), out var exactClosure)
                && exactClosure.Contains(variant.TargetFqn);
        }
        return _subjectClosure.TryGetValue(CheckOwners.DeclarationTarget(row.TargetFunction), out var closure)
            && closure.Contains(variant.TargetFqn);
    }

    /// <summary>
    /// Whether the row is DISQUALIFIED from a variant's oracle: the mutated
    /// declaration is in the row's expression closure (input construction or
    /// expected side) while the row's subject is not the mutated declaration
    /// itself — or the row's expressions could not be located at all (a
    /// decline must return nothing, so an unlocatable row never judges).
    /// </summary>
    public bool RowEntangled(VerificationResult row, MutationVariant variant)
    {
        var key = new RowKey(row.TargetFunction, row.Line, row.Column);
        if (string.Equals(CheckOwners.DeclarationTarget(row.TargetFunction), variant.TargetFqn, StringComparison.Ordinal)
            && _rowKinds.TryGetValue(key, out var kind)
            && kind == variant.SubjectKind)
            return false;
        var closure = _rowClosure.TryGetValue(key, out var c)
            ? c
            : null;
        return closure is null || closure.Contains(variant.TargetFqn);
    }

    internal static string OutcomeTarget(MutationVariant variant) => variant.SubjectKind is
        MutationSubjectKind.TypeAlias or MutationSubjectKind.Shape or MutationSubjectKind.Entity
        ? "check:" + variant.TargetFqn : variant.TargetFqn;

    /// <summary>
    /// The (branchId, outcomeId) steps every execution reaching the
    /// variant's edited site must have recorded: for each instrumented
    /// decision of the mutated declaration whose outcome span contains the
    /// site, the containing outcome. A guard names none: its leaf runs
    /// whichever side it takes, so a site in it needs neither side, and an
    /// arm's or row's span is its body, so a site in its pattern or guard
    /// needs no arm (review r4438976701). Sites outside every recorded outcome
    /// span (straight-line positions, check clauses, spans the parser left
    /// open) contribute nothing — the documented over-approximation: such a
    /// site is treated as reached by every row that reaches the declaration,
    /// so it can select extra execution but cannot skip a judge. Code
    /// that no span holds but that runs only after an outcome (the statements
    /// after an <c>if</c> whose then block leaves the function, a guard leaf
    /// after the operand that lets evaluation go on) needs that outcome too
    /// (<see cref="ControlPrerequisites"/>, Copilot r4441051816, review N17).
    /// </summary>
    public IReadOnlyList<(int BranchId, int OutcomeId)> RequiredSteps(MutationVariant variant)
    {
        if (variant.SubjectKind is not (MutationSubjectKind.Function or MutationSubjectKind.TypeAlias
                or MutationSubjectKind.Shape or MutationSubjectKind.Entity)
            || !variant.Module.Declarations.Any(declaration =>
                MutationVariantGenerator.SubjectKindOf(declaration) == variant.SubjectKind
                && $"{variant.Module.Name}.{LogicHasher.DeclName(declaration)}" == variant.TargetFqn)
            || !_branchTables.TryGetValue(OutcomeTarget(variant), out var sites))
            return Array.Empty<(int, int)>();

        var required = new List<(int, int)>();
        foreach (var site in sites)
        {
            if (site.Kind is BranchSiteKind.Guard or BranchSiteKind.Condition or BranchSiteKind.Check) continue;
            foreach (var outcome in site.Outcomes)
            {
                if (outcome.End is not { } end) continue;
                if (Compare(outcome.Location, variant.Location) <= 0 && Compare(variant.Location, end) < 0)
                {
                    required.Add((site.BranchId, outcome.OutcomeId));
                    break;
                }
            }
        }
        foreach (var prerequisite in _prerequisites.GetValueOrDefault(OutcomeTarget(variant)) ?? [])
        {
            if (Compare(prerequisite.From, variant.Location) > 0 || Compare(variant.Location, prerequisite.To) >= 0)
                continue;
            var site = sites.FirstOrDefault(s => s.Kind == prerequisite.Kind
                && s.Location.Line == prerequisite.Site.Line && s.Location.Column == prerequisite.Site.Column);
            if (site is null) continue;
            foreach (var outcome in prerequisite.Outcomes)
                if (!required.Contains((site.BranchId, outcome)))
                    required.Add((site.BranchId, outcome));
        }
        return required;
    }

    /// <summary>The outcomes <see cref="RequiredSteps"/> names, by the key
    /// coverage names them by.</summary>
    public IReadOnlyList<OutcomeKey> RequiredOutcomes(MutationVariant variant)
    {
        if (!_branchTables.TryGetValue(OutcomeTarget(variant), out var sites)) return [];
        var byId = sites.ToDictionary(site => site.BranchId);
        return [.. RequiredSteps(variant)
            .Where(step => byId.ContainsKey(step.BranchId))
            .Select(step => OutcomeKey.At(byId[step.BranchId].Location, byId[step.BranchId].Kind, step.OutcomeId))];
    }

    /// <summary>
    /// Whether the baseline row's recorded execution reaches the variant's
    /// site: every required step is on its branch path (branch ids are unique
    /// across the whole compiled project, so a callee's steps in a caller's
    /// row cannot alias). With no required steps the site is anywhere in the
    /// declaration, and reach degrades to <see cref="SubjectReaches"/> —
    /// over-approximate, never under. Baseline determinism makes the
    /// pre-filter sound: a variant differs from the original only AT the
    /// site, so a row whose baseline execution never reaches the site runs
    /// identically against the variant.
    /// </summary>
    public bool RowCoversSite(
        VerificationResult row,
        IReadOnlyList<(int BranchId, int OutcomeId)> requiredSteps,
        MutationVariant variant)
    {
        if (requiredSteps.Count == 0)
            return SubjectReaches(row, variant);

        if (row.BranchPath is not { Count: > 0 } path) return false;
        foreach (var (branchId, outcomeId) in requiredSteps)
        {
            var found = false;
            foreach (var step in path)
            {
                if (step.BranchId == branchId && step.OutcomeId == outcomeId)
                {
                    found = true;
                    break;
                }
            }
            if (!found) return false;
        }
        return true;
    }

    private static int Compare(SourceLocation a, SourceLocation b)
    {
        var byLine = a.Line.CompareTo(b.Line);
        return byLine != 0 ? byLine : a.Column.CompareTo(b.Column);
    }

    private void AddHostCallEdges(MutationBaseline baseline)
    {
        if (!baseline.Modules.Any(m => m.ImplPaths.Count > 0))
            return;

        var hostNames = MutationScope.HostNamesOf(baseline.Modules, baseline.ModulePaths);
        for (var i = 0; i < baseline.Modules.Count; i++)
        {
            if (hostNames[i].Count == 0) continue;

            var hostModule = baseline.Modules[i];
            var implSources = VerificationPipeline.CollectExternImplSources(
                [hostModule], [baseline.ModulePaths[i]], out _, out _);
            if (implSources.Count == 0) continue;

            // Index member declarations (methods, properties, and fields —
            // including delegate-typed fields) across this host module's impl
            // files so each extern function gets edges only for declarations
            // its own `{Name}__Impl` body (and local helpers/delegates it
            // references) actually names.
            var memberTokens = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var roots = new List<SyntaxNode>(implSources.Count);
            var declaredMembersByType = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            // Pass 1: parse all impl files, merge declared fields/properties
            // across partial type declarations, and index methods, properties,
            // fields, and instance constructors/initializers under their type
            // names so `new Probe(n).Ok` follows constructor calls.
            foreach (var (_, sourceText) in implSources)
            {
                var root = CSharpSyntaxTree.ParseText(sourceText).GetRoot();
                roots.Add(root);

                foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                    RecordTokens(memberTokens, method.Identifier.ValueText, method);
                foreach (var prop in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
                    RecordTokens(memberTokens, prop.Identifier.ValueText, prop);
                foreach (var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())
                {
                    foreach (var variable in field.Declaration.Variables)
                        RecordTokens(memberTokens, variable.Identifier.ValueText, variable);
                }

                foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    var typeName = typeDecl.Identifier.ValueText;
                    if (!declaredMembersByType.TryGetValue(typeName, out var declaredMembers))
                        declaredMembersByType[typeName] = declaredMembers = new HashSet<string>(StringComparer.Ordinal);

                    foreach (var member in typeDecl.Members)
                    {
                        switch (member)
                        {
                            case FieldDeclarationSyntax f:
                                foreach (var v in f.Declaration.Variables)
                                    declaredMembers.Add(v.Identifier.ValueText);
                                if (!f.Modifiers.Any(SyntaxKind.StaticKeyword))
                                    RecordTokens(memberTokens, typeName, f);
                                break;
                            case PropertyDeclarationSyntax p:
                                declaredMembers.Add(p.Identifier.ValueText);
                                if (p.Initializer is not null && !p.Modifiers.Any(SyntaxKind.StaticKeyword))
                                    RecordTokens(memberTokens, typeName, p.Initializer);
                                break;
                            case ConstructorDeclarationSyntax ctor:
                                if (!ctor.Modifiers.Any(SyntaxKind.StaticKeyword))
                                    RecordTokens(memberTokens, typeName, ctor);
                                break;
                        }
                    }
                }
            }

            // Pass 2: index assignments to declared fields/properties across
            // all partial declarations, including enclosing control conditions
            // that govern which value is assigned, while skipping shadowed locals.
            foreach (var root in roots)
            {
                foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    if (!declaredMembersByType.TryGetValue(typeDecl.Identifier.ValueText, out var declaredMembers)
                        || declaredMembers.Count == 0)
                    {
                        continue;
                    }

                    foreach (var assignment in typeDecl.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                    {
                        // Skip assignments belonging to a nested type; the outer loop visits it separately.
                        if (!ReferenceEquals(assignment.FirstAncestorOrSelf<TypeDeclarationSyntax>(), typeDecl))
                            continue;

                        var targetName = ResolveAssignedMemberName(assignment, declaredMembers);
                        if (targetName is not null)
                        {
                            RecordTokens(memberTokens, targetName, assignment.Right);
                            RecordEnclosingControlConditions(memberTokens, targetName, assignment);
                        }
                    }
                }
            }

            var targetDecls = new List<(string Name, string Fqn)>();
            foreach (var targetModuleIdx in hostNames[i])
            {
                var targetModule = baseline.Modules[targetModuleIdx];
                foreach (var decl in targetModule.Declarations)
                {
                    if (LogicHasher.DeclName(decl) is { } name)
                        targetDecls.Add((name, targetModule.Name + "." + name));
                }
            }
            if (targetDecls.Count == 0) continue;

            foreach (var fn in hostModule.Declarations.OfType<FunctionDecl>())
            {
                if (fn.Kind != FunctionKind.Extern) continue;
                var implMethodName = fn.Name + "__Impl";
                if (!memberTokens.ContainsKey(implMethodName)) continue;

                // Collect identifiers reachable from `{Name}__Impl` through local
                // helper methods, properties, and delegate fields in the same
                // host module's impl files.
                var reachableIds = new HashSet<string>(StringComparer.Ordinal);
                var visitedMembers = new HashSet<string>(StringComparer.Ordinal) { implMethodName };
                var queue = new Queue<string>();
                queue.Enqueue(implMethodName);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    if (!memberTokens.TryGetValue(current, out var ids)) continue;
                    foreach (var id in ids)
                    {
                        reachableIds.Add(id);
                        if (memberTokens.ContainsKey(id) && visitedMembers.Add(id))
                            queue.Enqueue(id);
                    }
                }

                var hostFqn = hostModule.Name + "." + fn.Name;
                foreach (var (declName, targetFqn) in targetDecls)
                {
                    if (!reachableIds.Contains(declName)
                        && !reachableIds.Contains(declName + "Transitions"))
                        continue;

                    if (!_refs.TryGetValue(hostFqn, out var edges))
                        _refs[hostFqn] = edges = new HashSet<string>(StringComparer.Ordinal);
                    edges.Add(targetFqn);
                }
            }
        }
    }

    private HashSet<string> ComputeDeclarationClosure(string qualified)
    {
        var closure = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(qualified);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!_refs.TryGetValue(current, out var edges)) continue;
            foreach (var edge in edges)
                if (closure.Add(edge))
                    pending.Push(edge);
        }
        return closure;
    }

    private HashSet<string> ClosureOf(HashSet<string> tokens)
    {
        // Seeds are binder-resolved declaration identities.
        var closure = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        foreach (var qualified in _refs.Keys)
        {
            if (tokens.Contains(qualified) && closure.Add(qualified))
                pending.Push(qualified);
        }
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!_refs.TryGetValue(current, out var edges)) continue;
            foreach (var edge in edges)
                if (closure.Add(edge))
                    pending.Push(edge);
        }
        return closure;
    }

    /// <summary>
    /// Locate every verify assertion by the (target FQN, line, column) key
    /// the manifest stamps on its entry — the same positions
    /// <c>ManifestEmitter</c> emits rows for: function blocks, shape/entity
    /// transition blocks and union transition blocks.
    /// </summary>
    private sealed record IndexedAssertion(VerifyAssertion Assertion, MutationSubjectKind SubjectKind, ModuleAnalysis Analysis);

    private static Dictionary<RowKey, IndexedAssertion> IndexAssertions(IReadOnlyList<ModuleDecl> modules)
    {
        var index = new Dictionary<RowKey, IndexedAssertion>();
        var analyses = LogicHasher.ReferenceAnalyses(modules);
        foreach (var module in analyses.Modules)
        {
            var analysis = analyses.For(module);
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl fn:
                        Add(index, $"{module.Name}.{fn.Name}", fn.VerifyBlocks, MutationSubjectKind.Function, analysis);
                        break;
                    case TypeAliasDecl alias:
                        Add(index, CheckOwners.CheckTarget(module.Name, alias.Name), alias.VerifyBlocks, MutationSubjectKind.TypeAlias, analysis);
                        break;
                    case ShapeDecl shape when shape.Transitions is not null:
                        Add(index, $"{module.Name}.{shape.Name}", shape.Transitions.VerifyBlocks, MutationSubjectKind.Shape, analysis);
                        break;
                    case EntityDecl entity when entity.Transitions is not null:
                        Add(index, $"{module.Name}.{entity.Name}", entity.Transitions.VerifyBlocks, MutationSubjectKind.Entity, analysis);
                        break;
                    case UnionDecl union when union.Transitions is not null:
                        Add(index, $"{module.Name}.{union.Name}", union.Transitions.VerifyBlocks, MutationSubjectKind.Union, analysis);
                        break;
                }
            }
        }
        return index;
    }

    private static void Add(
        Dictionary<RowKey, IndexedAssertion> index, string target, IReadOnlyList<VerifyBlock> blocks,
        MutationSubjectKind subjectKind, ModuleAnalysis analysis)
    {
        foreach (var block in blocks)
            foreach (var assertion in block.Assertions)
                index[new RowKey(target, assertion.Location.Line, assertion.Location.Column)] =
                    new IndexedAssertion(assertion, subjectKind, analysis);
    }

    private static void RecordTokens(Dictionary<string, HashSet<string>> map, string name, SyntaxNode node)
    {
        if (!map.TryGetValue(name, out var ids))
            map[name] = ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in node.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.IdentifierToken))
                ids.Add(token.ValueText);
        }
    }

    private static void RecordEnclosingControlConditions(
        Dictionary<string, HashSet<string>> map,
        string targetName,
        AssignmentExpressionSyntax assignment)
    {
        for (SyntaxNode? cur = assignment.Parent; cur is not null; cur = cur.Parent)
        {
            switch (cur)
            {
                case IfStatementSyntax ifStmt:
                    RecordTokens(map, targetName, ifStmt.Condition);
                    break;
                case SwitchStatementSyntax switchStmt:
                    RecordTokens(map, targetName, switchStmt.Expression);
                    break;
                case SwitchSectionSyntax switchSection:
                    foreach (var label in switchSection.Labels)
                        RecordTokens(map, targetName, label);
                    break;
                case SwitchExpressionSyntax switchExpr:
                    RecordTokens(map, targetName, switchExpr.GoverningExpression);
                    break;
                case SwitchExpressionArmSyntax arm:
                    RecordTokens(map, targetName, arm.Pattern);
                    if (arm.WhenClause is not null)
                        RecordTokens(map, targetName, arm.WhenClause);
                    break;
                case ConditionalExpressionSyntax cond:
                    RecordTokens(map, targetName, cond.Condition);
                    break;
                case WhileStatementSyntax whileStmt:
                    RecordTokens(map, targetName, whileStmt.Condition);
                    break;
                case DoStatementSyntax doStmt:
                    RecordTokens(map, targetName, doStmt.Condition);
                    break;
                case ForStatementSyntax { Condition: { } forCond }:
                    RecordTokens(map, targetName, forCond);
                    break;
                case ForEachStatementSyntax forEach:
                    RecordTokens(map, targetName, forEach.Expression);
                    break;
                case ForEachVariableStatementSyntax forEachVar:
                    RecordTokens(map, targetName, forEachVar.Expression);
                    break;
                case BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or TypeDeclarationSyntax:
                    return;
            }
        }
    }

    private static string? ResolveAssignedMemberName(
        AssignmentExpressionSyntax assignment,
        HashSet<string> declaredMembers)
    {
        switch (assignment.Left)
        {
            case IdentifierNameSyntax id:
                var name = id.Identifier.ValueText;
                if (!declaredMembers.Contains(name))
                    return null;
                return IsShadowedByLocalOrParameter(assignment, name) ? null : name;

            case MemberAccessExpressionSyntax access:
                var memberName = access.Name.Identifier.ValueText;
                return declaredMembers.Contains(memberName) ? memberName : null;

            default:
                return null;
        }
    }

    private static bool ContainsDesignation(SyntaxNode root, string name, bool stopAtNestedScopes) =>
        root.DescendantNodes(n => !stopAtNestedScopes
                || n == root
                || n is not (BlockSyntax
                    or AnonymousFunctionExpressionSyntax
                    or LocalFunctionStatementSyntax
                    or SwitchExpressionArmSyntax
                    or SwitchSectionSyntax))
            .OfType<SingleVariableDesignationSyntax>()
            .Any(d => string.Equals(d.Identifier.ValueText, name, StringComparison.Ordinal));

    private static bool IsShadowedByLocalOrParameter(AssignmentExpressionSyntax assignment, string name)
    {
        var child = (SyntaxNode)assignment;
        for (SyntaxNode? cur = assignment.Parent; cur is not null; child = cur, cur = cur.Parent)
        {
            switch (cur)
            {
                case BlockSyntax block:
                    foreach (var stmt in block.Statements)
                    {
                        if (ReferenceEquals(stmt, child))
                            break;
                        if (stmt is LocalDeclarationStatementSyntax localDecl
                            && localDecl.Declaration.Variables.Any(v => string.Equals(v.Identifier.ValueText, name, StringComparison.Ordinal)))
                        {
                            return true;
                        }
                        if (ContainsDesignation(stmt, name, stopAtNestedScopes: true))
                            return true;
                    }
                    break;

                case IfStatementSyntax ifStmt when ReferenceEquals(ifStmt.Statement, child):
                    if (ContainsDesignation(ifStmt.Condition, name, stopAtNestedScopes: true))
                        return true;
                    break;

                case ConditionalExpressionSyntax cond when ReferenceEquals(cond.WhenTrue, child):
                    if (ContainsDesignation(cond.Condition, name, stopAtNestedScopes: true))
                        return true;
                    break;

                case SwitchExpressionArmSyntax arm:
                    if (ContainsDesignation(arm.Pattern, name, stopAtNestedScopes: false))
                        return true;
                    break;

                case SwitchSectionSyntax section:
                    foreach (var label in section.Labels)
                    {
                        if (ContainsDesignation(label, name, stopAtNestedScopes: false))
                            return true;
                    }
                    break;

                case ForStatementSyntax { Declaration: { } forDecl }:
                    if (forDecl.Variables.Any(v => string.Equals(v.Identifier.ValueText, name, StringComparison.Ordinal)))
                        return true;
                    break;

                case ForEachStatementSyntax forEach:
                    if (string.Equals(forEach.Identifier.ValueText, name, StringComparison.Ordinal))
                        return true;
                    break;

                case ForEachVariableStatementSyntax forEachVar:
                    if (ContainsDesignation(forEachVar.Variable, name, stopAtNestedScopes: false))
                        return true;
                    break;

                case CatchClauseSyntax { Declaration: { } catchDecl }:
                    if (string.Equals(catchDecl.Identifier.ValueText, name, StringComparison.Ordinal))
                        return true;
                    break;

                case LocalFunctionStatementSyntax localFn:
                    if (localFn.ParameterList.Parameters.Any(p => string.Equals(p.Identifier.ValueText, name, StringComparison.Ordinal)))
                        return true;
                    break;

                case SimpleLambdaExpressionSyntax simpleLambda:
                    if (string.Equals(simpleLambda.Parameter.Identifier.ValueText, name, StringComparison.Ordinal))
                        return true;
                    break;

                case ParenthesizedLambdaExpressionSyntax parenLambda:
                    if (parenLambda.ParameterList.Parameters.Any(p => string.Equals(p.Identifier.ValueText, name, StringComparison.Ordinal)))
                        return true;
                    break;

                case AnonymousMethodExpressionSyntax { ParameterList: { } anonParams }:
                    if (anonParams.Parameters.Any(p => string.Equals(p.Identifier.ValueText, name, StringComparison.Ordinal)))
                        return true;
                    break;

                case BaseMethodDeclarationSyntax method:
                    return method.ParameterList.Parameters.Any(p => string.Equals(p.Identifier.ValueText, name, StringComparison.Ordinal));

                case AccessorDeclarationSyntax:
                    return string.Equals(name, "value", StringComparison.Ordinal);

                case TypeDeclarationSyntax:
                    return false;
            }
        }
        return false;
    }
}
