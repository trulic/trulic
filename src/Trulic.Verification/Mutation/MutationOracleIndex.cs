using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Verification.Coverage;
using Trulic.Verification.Internal;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal sealed class MutationOracleIndex
{
    private readonly Dictionary<string, HashSet<string>> _refs;
    private readonly Dictionary<string, HashSet<string>> _subjectClosure = new(StringComparer.Ordinal);
    private readonly Dictionary<RowKey, HashSet<string>?> _rowClosure = new();
    private readonly Dictionary<RowKey, List<VerificationResult>> _prefixes = new();
    private readonly HashSet<RowKey> _independentFixtures = [];
    private readonly Dictionary<RowKey, string> _queries = new();
    private readonly Dictionary<RowKey, MutationSubjectKind> _rowKinds = new();
    private readonly HashSet<MutationSubject> _failedOwners = new();
    public IReadOnlySet<MutationSubject> FailedOwners => _failedOwners;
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

        foreach (var qualified in _refs.Keys)
            _subjectClosure[qualified] = ComputeDeclarationClosure(_refs, qualified);

        var assertions = IndexAssertions(baseline.Modules);
        foreach (var row in baseline.SkippedRows)
        {
            var key = new RowKey(row.TargetFunction, row.Line, row.Column);
            var kind = assertions.TryGetValue(key, out var indexed) ? indexed.SubjectKind : MutationSubjectKind.Unknown;
            _failedOwners.Add(new(CheckOwners.DeclarationTarget(row.TargetFunction), kind));
        }
        static RowKey Key(VerificationResult row) => new(row.TargetFunction, row.Line, row.Column);
        var executed = baseline.OracleRows.ToLookup(Key);
        foreach (var row in baseline.OracleRows)
        {
            var key = Key(row);
            if (_rowClosure.ContainsKey(key)) continue;
            if (!assertions.TryGetValue(key, out var indexed)) continue;
            var assertion = indexed.Block.Rows[indexed.Index];
            _rowKinds[key] = indexed.SubjectKind;
            if (assertion.Query is { } name)
                _queries[key] = $"{indexed.Analysis.Module.Name}.{name}";
            var references = indexed.OracleReferences(assertion, row.TargetFunction, out var callsCommand);
            if (assertion.ContinuesHistory)
            {
                var prefix = _prefixes[key] = [];
                foreach (var (prior, _) in indexed.Block.StateStepsBefore(indexed.Index))
                {
                    references.UnionWith(indexed.OracleReferences(prior, row.TargetFunction, out var priorCallsCommand));
                    callsCommand |= priorCallsCommand;
                    if (prior.Expectation.Rejects is null)
                        prefix.AddRange(executed[new(row.TargetFunction, prior.Location.Line, prior.Location.Column)]);
                }
            }
            if (indexed.StateReferences is not null && !callsCommand) _independentFixtures.Add(key);
            _rowClosure[key] = ClosureOf(references);
        }
    }

    public bool RowsFailed(MutationVariant variant) =>
        _failedOwners.Contains(new(variant.TargetFqn, variant.SubjectKind))
        || _failedOwners.Contains(new(variant.TargetFqn, MutationSubjectKind.Unknown));

    private static bool DeliveredTo(VerificationResult row, MutationVariant variant) =>
        row.FlowTrace is not null && variant.SubjectKind == MutationSubjectKind.Entity &&
        row.Calls?.Any(call => call.Function.StartsWith(variant.TargetFqn + ".handles:", StringComparison.Ordinal)) == true;

    public bool SubjectReaches(VerificationResult row, MutationVariant variant)
    {
        if (DeliveredTo(row, variant)) return true;
        if (_queries.TryGetValue(new RowKey(row.TargetFunction, row.Line, row.Column), out var query)
            && (query == variant.TargetFqn && variant.SubjectKind == MutationSubjectKind.Function
                || _subjectClosure.TryGetValue(query, out var called) && called.Contains(variant.TargetFqn)))
            return true;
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
        // A state fixture can name the union that lends the command. Only a separate command
        // in the oracle can observe a change to that union's command arrows.
        if (DeliveredTo(row, variant) && _independentFixtures.Contains(key)) return false;
        if (variant.SubjectKind == MutationSubjectKind.Union && _independentFixtures.Contains(key))
            return false;
        return closure is null || closure.Contains(variant.TargetFqn);
    }

    internal static string OutcomeTarget(MutationVariant variant) => variant.SubjectKind is
        MutationSubjectKind.TypeAlias or MutationSubjectKind.Shape or MutationSubjectKind.Entity
        ? "check:" + variant.TargetFqn : variant.TargetFqn;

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

    public IReadOnlyList<OutcomeKey> RequiredOutcomes(MutationVariant variant)
    {
        if (!_branchTables.TryGetValue(OutcomeTarget(variant), out var sites)) return [];
        var byId = sites.ToDictionary(site => site.BranchId);
        return [.. RequiredSteps(variant)
            .Where(step => byId.ContainsKey(step.BranchId))
            .Select(step => OutcomeKey.At(byId[step.BranchId].Location, byId[step.BranchId].Kind, step.OutcomeId))];
    }

    public bool RowCoversSite(
        VerificationResult row,
        IReadOnlyList<(int BranchId, int OutcomeId)> requiredSteps,
        MutationVariant variant)
    {
        if (requiredSteps.Count == 0)
            return SubjectReaches(row, variant);

        return Covers(row, requiredSteps)
            || _prefixes.TryGetValue(new(row.TargetFunction, row.Line, row.Column), out var prefix)
                && prefix.Any(prior => Covers(prior, requiredSteps));
    }

    private static bool Covers(VerificationResult row, IReadOnlyList<(int BranchId, int OutcomeId)> requiredSteps)
    {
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

        var boundModules = HirBinder.Bind(baseline.Modules);
        var hostNames = MutationScope.HostNamesOf(baseline.Modules, baseline.ModulePaths);
        for (var i = 0; i < baseline.Modules.Count; i++)
        {
            if (hostNames[i].Count == 0) continue;

            var hostModule = baseline.Modules[i];
            var implSources = VerificationPipeline.CollectExternImplSources(
                [hostModule], [baseline.ModulePaths[i]], out _, out _);
            if (implSources.Count == 0) continue;

            var memberTokens = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var roots = new List<SyntaxNode>(implSources.Count);
            var declaredMembersByType = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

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
                var targetModule = boundModules[targetModuleIdx];
                foreach (var decl in targetModule.Declarations)
                {
                    if (LogicHasher.DeclName(decl) is { } name)
                        targetDecls.Add((name, targetModule.Name + "." + name));
                }
            }
            if (targetDecls.Count == 0) continue;

            foreach (var fn in boundModules[i].DeclarationsOf<BoundFunctionDecl>())
            {
                if (fn.Kind != FunctionKind.Extern) continue;
                var implMethodName = fn.Name + "__Impl";
                if (!memberTokens.ContainsKey(implMethodName)) continue;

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

    internal static HashSet<string> ComputeDeclarationClosure(IReadOnlyDictionary<string, HashSet<string>> references, string qualified)
    {
        var closure = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(qualified);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!references.TryGetValue(current, out var edges)) continue;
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

    private sealed record IndexedAssertion(
        BoundVerify Block, int Index, MutationSubjectKind SubjectKind, ModuleAnalysis Analysis, HashSet<string>? StateReferences)
    {
        public HashSet<string> OracleReferences(BoundVerifyRow row, string owner, out bool callsCommand)
        {
            var references = LogicHasher.BoundReferences(row, Analysis);
            callsCommand = false;
            if (StateReferences is null) return references;
            var subject = row.CalledTransition is not null ? HirBinder.Unwrap(row.Inputs[0].Value) : null;
            callsCommand = HirWalk.DescendantsAndSelf(row).OfType<BoundCall>()
                .Any(call => call.Target is BoundTransitionSymbol && !ReferenceEquals(call, subject));
            if (!references.Contains(owner) || callsCommand)
                return references;
            references.Remove(owner);
            references.UnionWith(StateReferences);
            return references;
        }
    }

    private static Dictionary<RowKey, IndexedAssertion> IndexAssertions(IReadOnlyList<ParsedModule> modules)
    {
        var index = new Dictionary<RowKey, IndexedAssertion>();
        var analyses = LogicHasher.ReferenceAnalyses(modules);
        foreach (var module in analyses.Modules)
        {
            var analysis = analyses.For(module);
            var hir = HirBinder.BindOver(module, analysis);
            foreach (var decl in hir.Declarations)
            {
                switch (decl)
                {
                    case BoundFunctionDecl fn:
                        Add(index, $"{hir.Name}.{fn.Name}", fn.Verify, MutationSubjectKind.Function, analysis);
                        break;
                    case BoundTypeAliasDecl alias:
                        Add(index, CheckOwners.CheckTarget(hir.Name, alias.Name), alias.Verify, MutationSubjectKind.TypeAlias, analysis);
                        break;
                    case BoundShapeDecl shape when shape.Transitions is not null:
                        Add(index, $"{hir.Name}.{shape.Name}", shape.Transitions.Verify, MutationSubjectKind.Shape, analysis, shape with { Transitions = null });
                        break;
                    case BoundEntityDecl entity when entity.Transitions is not null:
                        Add(index, $"{hir.Name}.{entity.Name}", entity.Transitions.Verify, MutationSubjectKind.Entity, analysis, entity with { Transitions = null });
                        break;
                    case BoundUnionDecl union when union.Transitions is not null:
                        Add(index, $"{hir.Name}.{union.Name}", union.Transitions.Verify, MutationSubjectKind.Union, analysis, union with { Transitions = null });
                        break;
                }
            }
        }
        return index;
    }

    private static void Add(
        Dictionary<RowKey, IndexedAssertion> index, string target, ImmutableArray<BoundVerify> blocks,
        MutationSubjectKind subjectKind, ModuleAnalysis analysis, BoundDecl? state = null)
    {
        var stateReferences = state is null ? null : LogicHasher.BoundReferences(state, analysis);
        foreach (var block in blocks)
            for (var i = 0; i < block.Rows.Length; i++)
            {
                var assertion = block.Rows[i];
                index[new RowKey(target, assertion.Location.Line, assertion.Location.Column)] =
                    new IndexedAssertion(block, i, subjectKind, analysis, stateReferences);
            }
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
