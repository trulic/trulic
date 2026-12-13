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

    internal static SourceLocation BareVariantNameLocation(AstNode value) =>
        value is CallExpr call ? call.Target.Location : value.Location;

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

    private HashSet<SourceLocation>? _rejectionHeadLocations;

    private HashSet<SourceLocation> RejectionHeadLocations(ModuleDecl module)
    {
        if (_rejectionHeadLocations is not null)
            return _rejectionHeadLocations;
        var heads = new HashSet<SourceLocation>();
        foreach (var root in CodeRootEnumerator.Enumerate(module))
            if (root.Kind == CodeRootKind.RejectionPayload)
                heads.Add(root.Node.Location);
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
            foreach (var reject in RejectionSites.FindRejectStatements(root.Node))
                heads.Add(reject.Error.Location);
        foreach (var assertion in AllAssertions(module))
            if (assertion.Expected.RejectsValue is { } rejected)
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

    private List<VariantDomain>? BareVariantOwners(
        AstNode value,
        string name,
        IReadOnlyDictionary<string, string> scope,
        HashSet<string>? boundNames)
    {
        if (scope.ContainsKey(name)
            || boundNames?.Contains(name) == true
            || _siteBinders?.Contains(name) == true
            || (value is IdentifierExpr && _subjectMembers.Contains(value.Location)))
        {
            return null;
        }
        if (value is not ConstructExpr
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
        AstNode value,
        string name,
        List<VariantDomain> owners,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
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
        AstNode value,
        UnionVariant variant,
        VariantDomain union,
        IReadOnlyDictionary<string, string> scope,
        HashSet<string>? boundNames)
    {
        var origin = ModuleNamed(union.DeclaringModule);
        switch (value)
        {
            case CallExpr call:
                for (var i = 0; i < Math.Min(call.Arguments.Count, variant.Fields.Count); i++)
                {
                    CheckValueFlow(
                        call.Arguments[i],
                        variant.Fields[i].Type,
                        $"payload field '{variant.Fields[i].Name}' of variant '{union.Name}.{variant.Name}'",
                        scope, boundNames, origin);
                }
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                {
                    if (assignment.Path.Count != 1 || FindField(variant, assignment.Path[0]) is not { } field)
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

    private void ReportUnresolvedBareVariants(ModuleDecl module, ModuleAnalysis analysis)
    {
        var heads = HeadLocations(module);
        foreach (var root in BareVariantRoots(module))
        {
            var callTargets = new HashSet<SourceLocation>();
            foreach (var site in HirReader.After.CollectEvaluated(
                root, analysis, node => BareVariantSpelling(node) is not null))
            {
                if (site.Node is CallExpr { Target: IdentifierExpr target })
                    callTargets.Add(target.Location);
            }

            foreach (var site in HirReader.After.CollectEvaluated(
                root, analysis, node => BareVariantSpelling(node) is not null))
            {
                var key = BareVariantNameLocation(site.Node);
                if (site.Node is IdentifierExpr && callTargets.Contains(key))
                    continue;
                if (heads.Contains(site.Node.Location) || _judgedBareVariants.Contains(key))
                    continue;
                var name = BareVariantSpelling(site.Node)!;
                _siteBinders = site.Binders;
                var owners = BareVariantOwners(site.Node, name, site.Scope, boundNames: null);
                _siteBinders = null;
                if (owners is null)
                    continue;
                _judgedBareVariants.Add(key);
                // The one visible union that declares it is its union (#1241, D3).
                if (owners.Count == 1)
                    continue;
                ReportBareVariantWithoutUnion(site.Node, name, owners);
            }
        }
    }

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
        AstNode operand, AstNode other, BoundSite site, ModuleAnalysis analysis)
    {
        if (!MayHoldBareVariant(operand))
            return;
        // Temporary (#1651): the value-flow checks read the slot's spelling only.
        var otherType = HirReader.After.Read(other, site.Scope, site.Types, site.BoundTypes, analysis) is { } read
            ? read.Name.SpelledAt(read.Location)
            : null;
        if (otherType is null)
            return;
        WithBareOnly(() => CheckValueFlow(
            operand, otherType, "the operand it is compared with", site.Scope,
            boundNames: null, origin: null, unionRule: false));
    }

    private void CheckExpectationValues(
        VerifyExpectation expected,
        TypeRef? resultType,
        string owner,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions,
        bool equalityValueChecked,
        string? rejectsChannel = null,
        IReadOnlyDictionary<string, string>? rowScope = null,
        string rowKind = "verify",
        bool patternItemsChecked = false,
        FunctionDecl? subject = null,
        ChannelSet? rejectsChannels = null)
    {
        var scope = rowScope ?? new Dictionary<string, string>(StringComparer.Ordinal);
        void CheckNested(AstNode value, bool skipRoot = false)
        {
            foreach (var site in HirReader.After.Collect(value, scope, analysis, [], IsValuePositionSite))
                if (!(skipRoot && ReferenceEquals(site.Node, value)))
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
        }

        WithRules(ValueRules.ExpectedSide, () =>
        {
            if (expected.RejectsValue is { } rejected)
            {
                var rootJudged = CheckRejectionPayload(rejected, rejectsChannel, scope, subject, rejectsChannels);
                CheckNested(rejected, skipRoot: rootJudged);
            }
            if (expected.EmitsValues is { } emitted)
                foreach (var value in emitted)
                    CheckNested(value);

            if (expected.EqualityValue is { } equality)
            {
                if (!equalityValueChecked && resultType is not null)
                {
                    CheckValueFlow(
                        equality, resultType, $"the expected value of a {rowKind} row on {owner}",
                        scope, boundNames: null, origin: null, unionRule: false);
                }
                CheckNested(equality);
            }

            if (expected.PatternItems is null)
                return;
            foreach (var item in expected.PatternItems)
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
                        $"field '{field.Path[^1]}' of the expected value of a {rowKind} row on {owner}",
                        scope, boundNames: null, fieldOrigin, unionRule: false);
                }
                CheckNested(field.Value);
            }
        });
    }

    private bool CheckRejectionPayload(
        AstNode rejected, string? channel, IReadOnlyDictionary<string, string> scope, FunctionDecl? subject,
        ChannelSet? channels = null)
    {
        if (channel is null)
            return false;
        _rejectionScope ??= RejectionScope.For(_currentModule!, _allModules ?? []);
        var target = subject is not null
            ? RejectionForms.ResolveTarget(rejected, RejectionChannels.Of(subject, _rejectionScope.Value.Domains), _rejectionScope.Value)
            : channels is not null
                ? RejectionForms.ResolveTarget(rejected, channels, _rejectionScope.Value)
                : RejectionForms.ResolveTarget(rejected, channel, _rejectionScope.Value);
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
                    positional[i], member.Fields[i].Type, $"payload field '{member.Fields[i].Name}' of {where}",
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
                    assignment.Value, field.Type, $"payload field '{field.Name}' of {where}",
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
        TransitionArrow arrow,
        TypeRef? stateType,
        IReadOnlyDictionary<string, string> scope)
    {
        if (arrow.Inherited || arrow.TargetVariant is not (CallExpr or ConstructExpr)
            || BareVariantSpelling(arrow.TargetVariant) is not { } name)
        {
            return;
        }
        if (stateType is null
            || ResolveUnionEntry(stateType.Name, _currentModule) is not { } union
            || union.Variant(name) is not { } variant)
        {
            return;
        }
        CheckBarePayload(arrow.TargetVariant, variant, union, scope, boundNames: null);
    }

    private readonly HashSet<SourceLocation> _subjectMembers = new();

    private void CollectSubjectMembers(ModuleDecl module, ModuleAnalysis analysis)
    {
        void Collect(IEnumerable<VerifyBlock> blocks, TypeRef? subjectType)
        {
            if (subjectType is null)
                return;
            var members = SubjectMemberBindings.FieldTypes(subjectType, analysis);
            if (members.Count == 0)
                return;
            foreach (var block in blocks)
                foreach (var assertion in block.Assertions)
                {
                    if (assertion.Expected.PatternItems is not { } items)
                        continue;
                    foreach (var item in items)
                    {
                        if (item.Predicate is not { } predicate)
                            continue;
                        var bindings = SubjectMemberBindings.Collect(predicate, members, analysis, analysis.Facts);
                        AddMembers(predicate, bindings);
                    }
                }
        }

        void AddMembers(AstNode node, SubjectMemberBindings bindings)
        {
            if (node is IdentifierExpr && bindings.Contains(node))
                _subjectMembers.Add(node.Location);
            foreach (var child in AstWalk.Children(node))
                AddMembers(child, bindings);
        }

        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case FunctionDecl fn:
                    Collect(fn.VerifyBlocks, ExternContracts.GetSuccessType(fn));
                    break;
                case ShapeDecl { Transitions: { } transitions } shape:
                    Collect(transitions.VerifyBlocks, TypeRef.Simple(shape.Name, shape.Location));
                    break;
                case EntityDecl { Transitions: { } transitions } entity:
                    Collect(transitions.VerifyBlocks, TypeRef.Simple(entity.Name, entity.Location));
                    break;
            }
        }
    }

    private void CheckIntrinsicArguments(BoundSite site, ModuleAnalysis analysis)
    {
        foreach (var (argument, slot, member) in IntrinsicCallAnalyzer.ArgumentSlots(site, analysis))
        {
            if (!MayHoldBareVariant(argument))
                continue;
            var origin = slot.Identity is BoundTypeIdentity.Declared declared
                ? ModuleNamed(declared.ModuleName)
                : null;
            WithBareOnly(() => CheckValueFlow(
                // Temporary (#1651): the value-flow checks read the slot's spelling only.
                argument, slot.Name.SpelledAt(slot.Location), $"the argument of '{member}'", site.Scope,
                boundNames: null, origin, unionRule: false));
        }
    }

    private static bool MayHoldBareVariant(AstNode value) =>
        BareVariantSpelling(value) is not null
        || value is MatchExpr or IfExpr or TableExpr or ListExpr or SomeExpr
        || (value is CallExpr { Target: MemberAccessExpr member } call
            && FoldSeedArgument(member.MemberName, call) is not null);

    private static AstNode? FoldSeedArgument(string member, CallExpr call) =>
        IntrinsicMemberCalls.IsReserved(member)
        && IntrinsicCallSignatures.CollectionOperation(member) is
            { ResultKind: CollectionResultKind.FoldSeed, ResultArgumentIndex: var index }
        && index >= 0 && index < call.Arguments.Count
            ? call.Arguments[index]
            : null;
}
