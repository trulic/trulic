using System.Collections.Immutable;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public sealed partial class TypeChecker
{
    private readonly HashSet<SourceLocation> _judgedBareVariants = new();

    private ISet<string>? _siteBinders;

    private enum ValueRules
    {
        All,

        ExpectedSide,

        BareOnly,
    }

    private ValueRules _rules;

    private List<VariantDomain>? _visibleDomains;
    private Dictionary<string, FunctionDecl>? _bareModuleFunctions;

    internal static bool HasBareVariantCandidate(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> scope,
        IReadOnlyDictionary<string, ModuleDecl>? lookup,
        ModuleAnalysis? baseAnalysis = null)
    {
        var slotted = SlottedBareRejections(module);
        if (slotted.Count > 0)
            return true;
        HashSet<string> BuildVariantNames()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var ownDomains = baseAnalysis is not null
                ? baseAnalysis.RejectionDomains.Domains
                : VariantDomains.BuildIndex(module, scope, lookup).Domains;
            foreach (var domain in ownDomains
                         .Concat(VariantDomains.BuildIndex(ImportClosure(module, scope, lookup), module).Domains))
                foreach (var variant in domain.EffectiveVariants)
                    names.Add(variant.Name);
            return names;
        }
        var variantNames = baseAnalysis is not null
            ? baseAnalysis.GetOrAddBareVariantCandidateNames(BuildVariantNames)
            : BuildVariantNames();
        if (variantNames.Count == 0)
            return false;

        var heads = HeadLocations(module);
        bool Visit(AstNode node)
        {
            if (BareVariantSpelling(node) is { } name
                && variantNames.Contains(name)
                && (!heads.Contains(node.Location) || slotted.Contains(node.Location)))
            {
                return true;
            }
            foreach (var child in AstWalk.EvaluatedChildren(node))
                if (Visit(child))
                    return true;
            return false;
        }
        foreach (var root in BareVariantRoots(module))
            if (Visit(root.Node))
                return true;
        return false;
    }

    private static List<ModuleDecl> ImportClosure(
        ModuleDecl module, IReadOnlyList<ModuleDecl> scope, IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var closure = new List<ModuleDecl>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        var queue = new Queue<ModuleDecl>();
        queue.Enqueue(module);
        while (queue.Count > 0)
        {
            var next = queue.Dequeue();
            closure.Add(next);
            foreach (var import in next.Imports)
                if (seen.Add(import.ModulePath)
                    && (lookup is not null && lookup.TryGetValue(import.ModulePath, out var found)
                        || (found = scope.FirstOrDefault(m => string.Equals(m.Name, import.ModulePath, StringComparison.Ordinal))) is not null))
                    queue.Enqueue(found!);
        }
        return closure;
    }

    internal static IEnumerable<ExpressionRoot> BareVariantRoots(ModuleDecl module) =>
        ExpressionRootEnumerator.EmittedRoots(module)
            .Concat(ExpressionRootEnumerator.ClaimRoots(module));

    internal static string? BareVariantSpelling(AstNode value) => value switch
    {
        IdentifierExpr { Name: not "_" } id => id.Name,
        CallExpr { Target: IdentifierExpr id } => id.Name,
        ConstructExpr { Type: { TypeArgs.Count: 0 } type } construct
            when type.Name.IndexOf('.') < 0
                && (construct.Assignments.Count == 0 || !construct.Assignments[0].IsMapEntry) => type.Name,
        _ => null,
    };

    internal static string? BareVariantSpelling(BoundExpr value) => HirBinder.Unwrap(value) switch
    {
        BoundReference { WrittenName: { } name } when name != "_" => name,
        BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundReference { WrittenName: { } name } => name,
        BoundRecord { Written: { Arity: 0, Head: var name }, Fields: var fields }
            when name.IndexOf('.') < 0
                && (fields.Length == 0 || !fields[0].IsMapEntry) => name,
        _ => null,
    };

    internal static SourceLocation BareVariantNameLocation(AstNode value) =>
        value is CallExpr call ? call.Target.Location : value.Location;

    internal static SourceLocation BareVariantNameLocation(BoundExpr value) =>
        HirBinder.Unwrap(value) is BoundCall call ? call.Callee.Location : value.Location;

    internal static HashSet<SourceLocation> SlottedBareRejections(ModuleDecl module)
    {
        var locations = new HashSet<SourceLocation>();
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var check in function.Checks)
                Add(check.RejectsExpr);
            if (ExternContracts.GetEffectiveRejects(function) is null)
                continue;
            if (function.Body is not null)
                foreach (var reject in RejectionSites.FindRejectStatements(function.Body))
                    Add(reject.Error);
        }

        return locations;

        void Add(AstNode head)
        {
            if (BareVariantSpelling(head) is not null)
                locations.Add(head.Location);
        }
    }

    internal static HashSet<SourceLocation> HeadLocations(ModuleDecl module)
    {
        var heads = new HashSet<SourceLocation>();
        void AddHead(AstNode? head)
        {
            if (head is not null)
                heads.Add(head.Location);
        }

        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            if (root.Kind is CodeRootKind.RejectionPayload or CodeRootKind.TransitionTarget)
                AddHead(root.Node);
        }

        void VisitStatements(AstNode node)
        {
            switch (node)
            {
                case RejectStatement reject:
                    AddHead(reject.Error);
                    break;
            }
            foreach (var child in AstWalk.Children(node))
                VisitStatements(child);
        }
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
            VisitStatements(root.Node);

        // A transition row's head names its entry, which the row calls.
        foreach (var declaration in module.Declarations)
        {
            var transitions = declaration switch
            {
                ShapeDecl shape => shape.Transitions,
                EntityDecl entity => entity.Transitions,
                UnionDecl union => union.Transitions,
                _ => null,
            };
            if (transitions is null)
                continue;
            foreach (var block in transitions.VerifyBlocks)
                foreach (var assertion in block.Assertions)
                    AddHead(assertion.TransitionHead());
        }

        foreach (var assertion in AllAssertions(module))
        {
            AddHead(assertion.Expected.RejectsValue);
            if (assertion.Expected.EmitsValues is { } emitted)
                foreach (var value in emitted)
                    AddHead(value);
        }
        return heads;
    }

    private static HashSet<SourceLocation> HeadLocations(BoundModule hir)
    {
        var heads = new HashSet<SourceLocation>();
        void AddHead(BoundNode? head)
        {
            if (head is not null)
                heads.Add(head.Location);
        }
        void AddTransitionHeads(BoundTransitions? transitions)
        {
            if (transitions is null)
                return;
            foreach (var entry in transitions.Entries)
            {
                foreach (var arrow in entry.Arrows)
                {
                    foreach (var check in arrow.Checks) AddHead(check.Rejects);
                    if (!arrow.Inherited) AddHead(arrow.Target);
                }
                if (entry.Clauses is { } clauses)
                    foreach (var check in clauses.Checks) AddHead(check.Rejects);
                AddHead(entry.OtherwiseRejects);
            }
            foreach (var group in transitions.Handles)
            {
                foreach (var fact in group.Facts)
                {
                    foreach (var arrow in fact.Arrows)
                    {
                        foreach (var check in arrow.Checks) AddHead(check.Rejects);
                        if (!arrow.Inherited) AddHead(arrow.Target);
                    }
                    AddHead(fact.OtherwiseRejects);
                }
            }
            // A transition row's head names its entry, which the row calls.
            foreach (var block in transitions.Verify)
                foreach (var row in block.Rows)
                    if (row.Written.TransitionHead() is { } transitionHead)
                        heads.Add(transitionHead.Location);
        }

        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var check in fn.Checks) AddHead(check.Rejects);
                    if (fn.Body is { } body)
                        foreach (var reject in FindRejectStatements(body))
                            AddHead(reject.Error);
                    break;
                case BoundRecordDecl record:
                    foreach (var check in record.Checks) AddHead(check.Rejects);
                    AddTransitionHeads(ActiveTransitionsOf(record, hir));
                    break;
                case BoundUnionDecl union:
                    AddTransitionHeads(union.Transitions);
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks) AddHead(check.Rejects);
                    break;
            }
        }

        foreach (var row in AllVerifyRows(hir))
        {
            AddHead(row.Expectation.Rejects);
            if (row.Expectation.Emits is { } emitted)
                foreach (var value in emitted)
                    AddHead(value);
        }
        return heads;
    }

    private HashSet<SourceLocation>? _rejectionHeadLocations;

    private HashSet<SourceLocation> RejectionHeadLocations(BoundModule hir)
    {
        if (_rejectionHeadLocations is not null)
            return _rejectionHeadLocations;
        var heads = new HashSet<SourceLocation>();
        void AddTransitionRejects(BoundTransitions? transitions)
        {
            if (transitions is null)
                return;
            foreach (var entry in transitions.Entries)
            {
                foreach (var arrow in entry.Arrows)
                    foreach (var check in arrow.Checks)
                        heads.Add(check.Rejects.Location);
                if (entry.Clauses is { } clauses)
                    foreach (var check in clauses.Checks)
                        heads.Add(check.Rejects.Location);
                if (entry.OtherwiseRejects is { } otherwise)
                    heads.Add(otherwise.Location);
            }
            foreach (var group in transitions.Handles)
                foreach (var fact in group.Facts)
                {
                    foreach (var arrow in fact.Arrows)
                        foreach (var check in arrow.Checks)
                            heads.Add(check.Rejects.Location);
                    if (fact.OtherwiseRejects is { } otherwise)
                        heads.Add(otherwise.Location);
                }
        }

        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var check in fn.Checks) heads.Add(check.Rejects.Location);
                    if (fn.Body is { } body)
                        foreach (var reject in FindRejectStatements(body))
                            heads.Add(reject.Error.Location);
                    break;
                case BoundRecordDecl record:
                    foreach (var check in record.Checks) heads.Add(check.Rejects.Location);
                    AddTransitionRejects(ActiveTransitionsOf(record, hir));
                    break;
                case BoundUnionDecl union:
                    AddTransitionRejects(union.Transitions);
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks) heads.Add(check.Rejects.Location);
                    break;
            }
        }
        foreach (var row in AllVerifyRows(hir))
            if (row.Expectation.Rejects is { } rejected)
                heads.Add(rejected.Location);
        return _rejectionHeadLocations = heads;
    }

    private static IEnumerable<VerifyAssertion> AllAssertions(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            IEnumerable<VerifyBlock> blocks = declaration switch
            {
                FunctionDecl fn => fn.VerifyBlocks,
                TypeAliasDecl alias => alias.VerifyBlocks,
                ShapeDecl { Transitions: { } transitions } => transitions.VerifyBlocks,
                EntityDecl { Transitions: { } transitions } => transitions.VerifyBlocks,
                UnionDecl { Transitions: { } transitions } => transitions.VerifyBlocks,
                _ => [],
            };
            foreach (var block in blocks)
                foreach (var assertion in block.Assertions)
                    yield return assertion;
        }
    }

    private static IEnumerable<BoundVerifyRow> AllVerifyRows(BoundModule hir)
    {
        foreach (var declaration in hir.Declarations)
        {
            ImmutableArray<BoundVerify> blocks = declaration switch
            {
                BoundFunctionDecl fn => fn.Verify,
                BoundTypeAliasDecl alias => alias.Verify,
                BoundRecordDecl record when ActiveTransitionsOf(record, hir) is { } transitions => transitions.Verify,
                BoundUnionDecl { Transitions: { } transitions } => transitions.Verify,
                _ => ImmutableArray<BoundVerify>.Empty,
            };
            foreach (var block in blocks)
                foreach (var row in block.Rows)
                    yield return row;
        }
    }

    private List<VariantDomain>? BareVariantOwners(
        BoundExpr value,
        string name,
        Dictionary<string, string> scope,
        HashSet<string>? boundNames)
    {
        var unwrapped = HirBinder.Unwrap(value);
        if (scope.ContainsKey(name)
            || boundNames?.Contains(name) == true
            || _siteBinders?.Contains(name) == true
            || (unwrapped is BoundReference { WrittenName: not null } && _subjectMembers.Contains(unwrapped.Location)))
        {
            return null;
        }
        if (unwrapped is not BoundRecord
            && (_bareModuleFunctions?.ContainsKey(name) == true || _symbols.ResolveFunction(name) is not null))
        {
            return null;
        }
        if (_symbols.ResolveType(name, includeErrorTypes: true) is not null)
            return null;

        _visibleDomains ??= _symbols.AllTypes
            .Select(entry => VariantDomains.DomainOf(entry, _symbols))
            .OfType<VariantDomain>()
            .ToList();
        List<VariantDomain>? owners = null;
        foreach (var domain in _visibleDomains)
        {
            if (!domain.Declares(name) || owners?.Any(o => o.SameAs(domain)) == true)
                continue;
            (owners ??= []).Add(domain);
        }
        return owners;
    }

    private void JudgeBareVariant(
        BoundExpr value,
        string name,
        List<VariantDomain> owners,
        TypeRef requiredType,
        string position,
        Dictionary<string, string> scope,
        HashSet<string>? boundNames,
        ModuleDecl? origin)
    {
        var key = BareVariantNameLocation(value);
        if (_judgedBareVariants.Contains(key))
            return;
        var required = ResolveUnionEntry(requiredType.Name, origin);
        if (required is null)
            return;
        _judgedBareVariants.Add(key);

        if (required.Variant(name) is { } variant)
        {
            CheckBarePayload(value, variant, required, scope, boundNames);
            return;
        }
        ReportForeignVariant(value, name, owners, required, position);
    }

    private void CheckBarePayload(
        BoundExpr value,
        UnionVariant variant,
        VariantDomain union,
        Dictionary<string, string> scope,
        HashSet<string>? boundNames)
    {
        var origin = ModuleNamed(union.DeclaringModule);
        switch (HirBinder.Unwrap(value))
        {
            case BoundCall call:
                for (var i = 0; i < Math.Min(call.Arguments.Length, variant.Fields.Count); i++)
                {
                    CheckValueFlow(
                        call.Arguments[i],
                        variant.Fields[i].Type,
                        $"payload field '{variant.Fields[i].Name}' of variant '{union.Name}.{variant.Name}'",
                        scope, boundNames, origin);
                }
                break;
            case BoundRecord construct:
                foreach (var assignment in construct.Fields)
                {
                    if (assignment.Path.Length != 1 || FindField(variant, assignment.Path[0]) is not { } field)
                        continue;
                    CheckValueFlow(
                        assignment.Value,
                        field.Type,
                        $"payload field '{field.Name}' of variant '{union.Name}.{variant.Name}'",
                        scope, boundNames, origin);
                }
                break;
        }
    }

    private void ReportUnresolvedBareVariants(BoundModule hir)
    {
        var heads = HeadLocations(hir);
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        foreach (var root in ExpressionRoots(hir, includeVerifyTaggedWith: false))
        {
            pending.Push(root);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (current is BoundExpr wrappedExpr)
                {
                    var unwrapped = HirBinder.Unwrap(wrappedExpr);
                    if (BareVariantSpelling(unwrapped) is { } name)
                    {
                        var key = BareVariantNameLocation(unwrapped);
                        if (!heads.Contains(unwrapped.Location) && !_judgedBareVariants.Contains(key))
                        {
                            var scope = hir.ScopeAt(unwrapped);
                            _siteBinders = scope?.Binders;
                            var owners = BareVariantOwners(unwrapped, name, ScopeNamesOf(scope), boundNames: null);
                            _siteBinders = null;
                            if (owners is not null)
                            {
                                _judgedBareVariants.Add(key);
                                // The one visible union that declares it is its union (#1241, D3).
                                if (owners.Count != 1)
                                    ReportBareVariantWithoutUnion(unwrapped, name, owners);
                            }
                        }
                    }

                    if (unwrapped is BoundCall call
                        && HirBinder.Unwrap(call.Callee) is BoundReference { WrittenName: not null })
                    {
                        for (var i = call.Arguments.Length - 1; i >= 0; i--)
                            pending.Push(call.Arguments[i]);
                        continue;
                    }
                    current = unwrapped;
                }

                scratch.Clear();
                HirWalk.AppendEvaluatedChildren(current, scratch);
                for (var i = scratch.Count - 1; i >= 0; i--)
                    pending.Push(scratch[i]);
            }
        }
    }

    private void ReportBareVariantWithoutUnion(
        BoundExpr value, string name, List<VariantDomain> owners, string? help = null) =>
        ReportBareVariantWithoutUnion(HirBinder.Unwrap(value).Syntax, name, owners, help);

    private void ReportBareVariantWithoutUnion(
        AstNode value, string name, List<VariantDomain> owners, string? help = null)
    {
        var labels = OwnerLabels(owners);
        var qualified = string.Join(" or ", labels.Select(label => $"'{label}.{name}'"));
        var declares = owners.Count == 1
            ? $"'{labels[0]}' declares it"
            : $"{JoinLabels(labels)} each declare it";
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.BareVariantValueWithoutUnion,
            $"Variant '{name}' is written without its union, and its position does not give one " +
            $"union. {declares}; write the union: {qualified}.",
            DiagnosticSeverity.Error,
            BareVariantNameLocation(value))
        {
            Length = (value switch
                     {
                         CallExpr call => call.Target,
                         ConstructExpr construct => construct.Type,
                         _ => value,
                     }) is { End: { } end } written
                     && end.Line == written.Location.Line
                ? end.Column - written.Location.Column
                : name.Length,
            Help = help ?? "a bare variant takes its union from a declared type: a return type, an annotated " +
                "`let`, a parameter, a field, a variant payload, or the other operand of `==` or `!=`",
        });
    }

    private static List<string> OwnerLabels(IReadOnlyList<VariantDomain> owners) =>
        owners.Select(owner =>
                owners.Count(o => string.Equals(o.Name, owner.Name, StringComparison.Ordinal)) > 1
                && owner.DeclaringModule is not null
                    ? $"{owner.DeclaringModule}.{owner.Name}"
                    : owner.Name)
            .ToList();

    private static string JoinLabels(List<string> labels) =>
        labels.Count == 1
            ? $"'{labels[0]}'"
            : string.Join(", ", labels.Take(labels.Count - 1).Select(l => $"'{l}'")) + $" and '{labels[^1]}'";

    private void CheckComparisonOperand(
        BoundExpr operand,
        BoundExpr other,
        BoundScope? scope,
        Dictionary<string, string> scopeNames,
        ModuleAnalysis analysis)
    {
        if (!MayHoldBareVariant(operand))
            return;
        // Temporary (#1651): the value-flow checks read the slot's spelling only.
        var otherType = MemberCallAnalyzer.ReadType(other, scope, analysis) is { } read
            ? read.Name.SpelledAt(read.Location)
            : null;
        if (otherType is null)
            return;
        WithBareOnly(() => CheckValueFlow(
            operand, otherType, "the operand it is compared with", scopeNames,
            boundNames: null, origin: null, unionRule: false));
    }

    private void CheckExpectationValues(
        BoundExpectation expected,
        TypeRef? resultType,
        string owner,
        BoundModule hir,
        Dictionary<string, FunctionDecl> moduleFunctions,
        bool equalityValueChecked,
        string? rejectsChannel = null,
        Dictionary<string, string>? rowScope = null,
        string rowKind = "verify",
        bool patternItemsChecked = false,
        BoundFunctionDecl? subject = null,
        ChannelSet? rejectsChannels = null)
    {
        var analysis = hir.Analysis;
        var scope = rowScope ?? EmptyScope;
        void CheckNested(BoundExpr value, bool skipRoot = false) =>
            CheckValueSitesUnder(value, owningFunction: null, hir, moduleFunctions, fallbackScope: scope, skipRoot: skipRoot);

        WithRules(ValueRules.ExpectedSide, () =>
        {
            if (expected.Rejects is { } rejected)
            {
                var rootJudged = CheckRejectionPayload(rejected, rejectsChannel, scope, subject, hir, rejectsChannels);
                CheckNested(rejected, skipRoot: rootJudged);
            }
            if (expected.Emits is { } emitted)
                foreach (var value in emitted)
                    CheckNested(value);

            if (expected.Equality is { } equality)
            {
                if (!equalityValueChecked && resultType is not null)
                {
                    CheckValueFlow(
                        equality, resultType, $"the expected value of a {rowKind} row on {owner}",
                        scope, boundNames: null, origin: null, unionRule: false);
                }
                CheckNested(equality);
            }

            if (expected.PatternItems is not { } items)
                return;
            foreach (var item in items)
            {
                if (item.Predicate is { } predicate)
                    CheckNested(predicate);
                if (item.Field is not { } field)
                    continue;
                if (!patternItemsChecked && resultType is not null
                    && ResolveAssignmentPathType(resultType.Name, field.Path, analysis, out var fieldOrigin) is { } fieldType)
                {
                    CheckValueFlow(
                        field.Value, fieldType,
                        $"field '{field.Path[field.Path.Length - 1]}' of the expected value of a {rowKind} row on {owner}",
                        scope, boundNames: null, fieldOrigin, unionRule: false);
                }
                CheckNested(field.Value);
            }
        });
    }

    private bool CheckRejectionPayload(
        BoundExpr rejected, string? channel, Dictionary<string, string> scope, BoundFunctionDecl? subject,
        BoundModule hir, ChannelSet? channels = null)
    {
        if (channel is null)
            return false;
        _rejectionScope ??= RejectionScope.For(_currentModule!, ActiveAllModules);
        var rejectedSyntax = HirBinder.Unwrap(rejected).Syntax;
        var target = subject is not null
            ? RejectionForms.ResolveTarget(rejectedSyntax, subject.ChannelsIn(_rejectionScope.Value.Domains), _rejectionScope.Value)
            : channels is not null
                ? RejectionForms.ResolveTarget(rejectedSyntax, channels, _rejectionScope.Value)
                : RejectionForms.ResolveTarget(rejectedSyntax, channel, _rejectionScope.Value);
        if (target.Kind is not (RejectionTargetKind.Resolved or RejectionTargetKind.ForeignOwner)
            || target.Domain is not { } domain
            || target.Member is not { } member)
        {
            return false;
        }
        var origin = ModuleNamed(domain.DeclaringModule);
        var where = $"variant '{domain.Name}.{member.Name}'";
        if (target.Form.PositionalPayload is { } positional)
        {
            for (var i = 0; i < Math.Min(positional.Count, member.Fields.Count); i++)
            {
                CheckValueFlow(
                    hir.Slotted(positional[i]) ?? hir.Bind(positional[i]),
                    member.Fields[i].Type, $"payload field '{member.Fields[i].Name}' of {where}",
                    scope, boundNames: null, origin, unionRule: false);
            }
        }
        if (target.Form.NamedPayload is { } named)
        {
            foreach (var assignment in named)
            {
                if (assignment.Path.Count != 1 || FindField(member, assignment.Path[0]) is not { } field)
                    continue;
                CheckValueFlow(
                    hir.Slotted(assignment.Value) ?? hir.Bind(assignment.Value),
                    field.Type, $"payload field '{field.Name}' of {where}",
                    scope, boundNames: null, origin, unionRule: false);
            }
        }
        return true;
    }

    private RejectionScope? _rejectionScope;

    private void WithBareOnly(Action check) => WithRules(ValueRules.BareOnly, check);

    private void WithRules(ValueRules rules, Action check)
    {
        var outer = _rules;
        _rules = rules;
        try
        {
            check();
        }
        finally
        {
            _rules = outer;
        }
    }

    private void CheckTransitionTargetPayload(
        BoundTransitionArrow arrow,
        TypeRef? stateType,
        Dictionary<string, string> scope)
    {
        if (arrow.Inherited || arrow.Target is null)
            return;
        var target = HirBinder.Unwrap(arrow.Target);
        if (target is not (BoundCall or BoundRecord)
            || BareVariantSpelling(target) is not { } name)
        {
            return;
        }
        if (stateType is null
            || ResolveUnionEntry(stateType.Name, _currentModule) is not { } union
            || union.Variant(name) is not { } variant)
        {
            return;
        }
        CheckBarePayload(target, variant, union, scope, boundNames: null);
    }

    private readonly HashSet<SourceLocation> _subjectMembers = new();

    private void CollectSubjectMembers(BoundModule hir)
    {
        var analysis = hir.Analysis;
        void Collect(ImmutableArray<BoundVerify> blocks, TypeRef? subjectType)
        {
            if (subjectType is null)
                return;
            var members = SubjectMemberBindings.FieldTypes(subjectType, analysis);
            if (members.Count == 0)
                return;
            foreach (var block in blocks)
                foreach (var row in block.Rows)
                {
                    if (row.Expectation.PatternItems is not { } items)
                        continue;
                    foreach (var item in items)
                    {
                        if (item.Predicate is not { } predicate)
                            continue;
                        var bindings = SubjectMemberBindings.Collect(
                            HirBinder.Unwrap(predicate).Syntax, members, analysis, analysis.Facts);
                        foreach (var node in HirWalk.DescendantsAndSelf(predicate))
                            if (node is BoundReference { WrittenName: not null } && bindings.Contains(node.Syntax))
                                _subjectMembers.Add(node.Location);
                    }
                }
        }

        foreach (var declaration in hir.Declarations)
        {
            switch (declaration)
            {
                case BoundFunctionDecl fn:
                    Collect(fn.Verify, fn.SuccessType.Written);
                    break;
                case BoundRecordDecl record when ActiveTransitionsOf(record, hir) is { } transitions:
                    Collect(transitions.Verify, TypeRef.Simple(record.Name, record.Location));
                    break;
            }
        }
    }

    private void CheckIntrinsicArguments(
        BoundCall call,
        BoundScope? scope,
        Dictionary<string, string> scopeNames,
        BoundModule hir)
    {
        if (KeyedIntrinsicCall(call, scope, scopeNames, hir) is not (var memberName, var baseType, var kind, var expected)
            || expected.Count != call.Arguments.Length)
        {
            return;
        }
        var analysis = hir.Analysis;
        var element = kind == "List" && baseType.TypeArguments.Count == 1 ? baseType.TypeArguments[0] : null;
        var (mapKey, mapValue) = kind == "Map" && baseType.TypeArguments.Count == 2
            ? (baseType.TypeArguments[0], baseType.TypeArguments[1])
            : ((BoundType?)null, (BoundType?)null);
        for (var i = 0; i < expected.Count; i++)
        {
            var argument = call.Arguments[i];
            if (!MayHoldBareVariant(argument))
                continue;
            if (IntrinsicCallSignatures.ArgumentSlot(expected[i], element, mapKey, mapValue, analysis, call.Location)
                is not { } slot)
                continue;
            var origin = slot.Identity is BoundTypeIdentity.Declared declared
                ? ModuleNamed(declared.ModuleName)
                : null;
            WithBareOnly(() => CheckValueFlow(
                // Temporary (#1651): the value-flow checks read the slot's spelling only.
                argument, slot.Name.SpelledAt(slot.Location), $"the argument of '{memberName}'", scopeNames,
                boundNames: null, origin, unionRule: false));
        }
    }

    private static (string MemberName, BoundType Base, string Kind, IReadOnlyList<IntrinsicArgument> Expected)?
        KeyedIntrinsicCall(
            BoundCall call,
            BoundScope? scope,
            Dictionary<string, string> scopeNames,
            BoundModule hir)
    {
        var analysis = hir.Analysis;
        var callee = HirBinder.Unwrap(call.Callee);
        string memberName;
        BoundType? receiver;
        if (callee.WrittenMemberAccess is (var obj, var accessName))
        {
            memberName = accessName;
            if (!IntrinsicMemberCalls.IsReserved(memberName)) return null;
            receiver = call.ReceiverType ?? MemberCallAnalyzer.ReadType(obj, scope, analysis);
        }
        else if (callee is BoundMemberAccess ma)
        {
            memberName = ma.Member;
            if (!IntrinsicMemberCalls.IsReserved(memberName)) return null;
            receiver = call.ReceiverType ?? MemberCallAnalyzer.ReadType(ma.Object, scope, analysis);
        }
        else if (call.WrittenCallPath is { Count: >= 2 } parts)
        {
            memberName = parts[parts.Count - 1];
            if (!IntrinsicMemberCalls.IsReserved(memberName)) return null;
            var prefixCount = parts.Count - 1;
            var calledPath = (QualifiedIdentifierExpr)((CallExpr)call.Syntax).Target;
            receiver = call.ReceiverType
                ?? hir.PathPrefixTypeAt(callee, prefixCount)
                ?? MemberCallAnalyzer.FallbackRead(MemberCallAnalyzer.PrefixSyntax(calledPath, prefixCount), scope, analysis);
        }
        else
        {
            return null;
        }

        if (receiver is null
            || analysis.ResolveBaseType(receiver)?.Base is not { Identity: BoundTypeIdentity.BuiltIn kind } baseType
            || IntrinsicCallSignatures.ArgumentsOf(kind.Name, memberName) is not { } expected
            || (scope is null
                ? IntrinsicReceivers.WouldRefuse(call.Syntax, scopeNames, MemberCallAnalyzer.EmptyTypes, null, analysis)
                : IntrinsicReceivers.WouldRefuse(call.Syntax, scopeNames, scope.Types, scope.BoundTypes, analysis)))
        {
            return null;
        }
        return (memberName, baseType, kind.Name, expected);
    }

    private static bool MayHoldBareVariant(BoundExpr value)
    {
        var unwrapped = HirBinder.Unwrap(value);
        return BareVariantSpelling(unwrapped) is not null
            || unwrapped is BoundMatch or BoundConditional or BoundTable or BoundList or BoundSome
            || (unwrapped is BoundCall call && FoldSeedArgument(call) is not null);
    }

    private static BoundExpr? FoldSeedArgument(BoundCall call) =>
        call.Callee.WrittenMemberAccess is (_, var member)
        && IntrinsicMemberCalls.IsReserved(member)
        && IntrinsicCallSignatures.CollectionOperation(member) is
            { ResultKind: CollectionResultKind.FoldSeed, ResultArgumentIndex: var index }
        && index >= 0 && index < call.Arguments.Length
            ? call.Arguments[index]
            : null;
}
