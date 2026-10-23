using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>The union a bare variant VALUE takes from the slot it fills.</summary>
internal sealed record BareVariantValue(string Variant, VariantDomain Union);

/// <summary>
/// A variant written without its union in a VALUE position (<c>Nothing</c>,
/// <c>Holds(3)</c>, <c>Holds { Slot: 3 }</c>) takes its union from the slot it
/// fills. The slots are the positions the foreign-variant rule
/// (<see cref="DiagnosticCodes.ForeignUnionVariantValue"/>) resolves to a
/// declared union, read by the same walk, plus the other operand of
/// <c>==</c> / <c>!=</c>, an intrinsic argument the policy types, a
/// <c>fold</c> seed, and the expected side of a verify row, in verify,
/// <c>verify … forall</c> rows alike. A slot whose
/// union declares the variant resolves it; a slot whose union does not is
/// TRULIC2099; a bare variant no slot resolves is
/// <see cref="DiagnosticCodes.BareVariantValueWithoutUnion"/>.
/// <para>
/// A name bound at the position (a parameter, a <c>let</c>, a lambda parameter,
/// an arm or row binding, a <c>forall</c> binding, a subject member in an
/// <c>is { … }</c> predicate) is that value, never a variant. So is a function,
/// a transition row's entry, or a type of the same name.
/// </para>
/// <para>
/// <see cref="BareVariantValues"/> exposes the resolution, keyed by the
/// location of the variant name, to <see cref="UfcsRewriter"/>, which writes
/// the union in on the analysis and the code-gen path, and to the LSP symbol
/// graph.
/// </para>
/// </summary>
public sealed partial class TypeChecker
{
    private readonly Dictionary<SourceLocation, BareVariantValue> _bareVariantValues = new();

    /// <summary>Name locations of the bare variants a slot judged: resolved, or
    /// refused with TRULIC2099. Keyed by location because
    /// <see cref="BoundSites"/> rebuilds a root that mentions <c>self</c>, so
    /// node identity differs between two walks of one root.</summary>
    private readonly HashSet<SourceLocation> _judgedBareVariants = new();

    /// <summary>The names bound at the site being checked
    /// (<see cref="BoundSite.Binders"/>). The typed scope omits a binder whose
    /// type does not resolve, and an untyped binder still shadows a
    /// variant.</summary>
    private ISet<string>? _siteBinders;

    /// <summary>True while a position is read for the bare-variant rule alone:
    /// a comparison operand and the expected side of a verify row, where the
    /// other rules of this walk decline.</summary>
    private bool _bareOnly;

    private List<VariantDomain>? _visibleDomains;
    private Dictionary<string, FunctionDecl>? _bareModuleFunctions;

    private static readonly IReadOnlyDictionary<SourceLocation, BareVariantValue> NoBareVariantValues =
        new Dictionary<SourceLocation, BareVariantValue>();

    /// <summary>
    /// The union each bare variant value of <paramref name="module"/> takes,
    /// keyed by the location of the variant name. Runs the analysis rewrite and
    /// the slot walk the type checker runs, so the code-gen rewrite and the LSP
    /// read the answer the diagnostics were given. A module with no bare variant
    /// in a value position returns at once.
    /// </summary>
    internal static IReadOnlyDictionary<SourceLocation, BareVariantValue> BareVariantValues(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? UfcsRewriter.BuildModuleLookup(allModules) : null);
        IReadOnlyList<ModuleDecl> scope = allModules
            ?? lookup?.Values.ToList()
            ?? (IReadOnlyList<ModuleDecl>)[module];
        if (!scope.Any(m => ReferenceEquals(m, module)))
            scope = [module, .. scope.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))];

        if (!HasBareVariantCandidate(module, scope, lookup))
            return NoBareVariantValues;

        var table = new SymbolTable(module.Name);
        table.Register(module);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                    || !lookup.TryGetValue(import.ModulePath, out var imported))
                {
                    continue;
                }
                var source = new SymbolTable(imported.Name);
                source.Register(imported);
                table.ImportFrom(source, import);
            }
        }

        var rewritten = UfcsRewriter.RewriteModule(
            module, table, allModules: scope, moduleLookup: lookup, calleeEmits: calleeEmits);
        var checkScope = scope.Select(m => ReferenceEquals(m, module) ? rewritten : m).ToList();
        var analysis = ModuleAnalysis.Build(rewritten, checkScope);
        var checker = new TypeChecker(
            table, checkScope, new Dictionary<string, SymbolTable> { [module.Name] = table }, analysis)
        {
            _activeAnalysis = analysis,
        };
        checker.CheckForeignVariantValues(rewritten);
        return checker._bareVariantValues;
    }

    /// <summary>Whether any evaluated position of <paramref name="module"/>
    /// spells a variant name a visible union declares — the cheap gate before
    /// the slot walk.</summary>
    private static bool HasBareVariantCandidate(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> scope,
        IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var variantNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in VariantDomains.BuildIndex(module, scope, lookup).Domains)
            foreach (var variant in domain.EffectiveVariants)
                variantNames.Add(variant.Name);
        if (variantNames.Count == 0)
            return false;

        var heads = HeadLocations(module);
        bool Visit(AstNode node)
        {
            if (BareVariantSpelling(node) is { } name
                && variantNames.Contains(name)
                && !heads.Contains(node.Location))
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

    /// <summary>
    /// Every root a bare variant value can sit in: what an emitter lowers, and
    /// the <c>forall</c> rows, which the solver and the sampler read through
    /// the same rewrite, in the claim's scope.
    /// </summary>
    private static IEnumerable<ExpressionRoot> BareVariantRoots(ModuleDecl module) =>
        ExpressionRootEnumerator.EmittedRoots(module)
            .Concat(ExpressionRootEnumerator.ClaimRoots(module));

    /// <summary>
    /// The variant name a value spells WITHOUT a union, or null: a bare name,
    /// a positional construction <c>Name(…)</c>, or a named-record construction
    /// <c>Name { … }</c>. Whether the name is a variant at all is
    /// <see cref="BareVariantOwners"/>' question.
    /// </summary>
    internal static string? BareVariantSpelling(AstNode value) => value switch
    {
        IdentifierExpr { Name: not "_" } id => id.Name,
        CallExpr { Target: IdentifierExpr id } => id.Name,
        ConstructExpr { Type: { TypeArgs.Count: 0 } type } construct
            when type.Name.IndexOf('.') < 0
                && (construct.Assignments.Count == 0 || !construct.Assignments[0].IsMapEntry) => type.Name,
        _ => null,
    };

    /// <summary>The location of the variant NAME a bare spelling writes — the
    /// key every consumer of <see cref="BareVariantValues"/> reads.</summary>
    internal static SourceLocation BareVariantNameLocation(AstNode value) =>
        value is CallExpr call ? call.Target.Location : value.Location;

    /// <summary>
    /// The heads a bare name may spell without being a variant VALUE: a
    /// rejection form (<c>rejects InvalidQuantity</c>, <c>reject E</c>, a verify
    /// row's <c>rejects</c>), an emitted event, a transition target, which
    /// its emitter qualifies from the state field, and a transition row's entry
    /// (<see cref="RowInputSlots.TransitionRowHead"/>). Their payload values are
    /// still values.
    /// </summary>
    private static HashSet<SourceLocation> HeadLocations(ModuleDecl module)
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
                case EmitStatement emit:
                    AddHead(emit.Event);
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
                _ => null,
            };
            if (transitions is null)
                continue;
            foreach (var block in transitions.VerifyBlocks)
                foreach (var assertion in block.Assertions)
                    AddHead(RowInputSlots.TransitionRowHead(assertion));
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

    private static IEnumerable<VerifyAssertion> AllAssertions(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            IEnumerable<VerifyBlock> blocks = declaration switch
            {
                FunctionDecl fn => fn.VerifyBlocks,
                TypeAliasDecl alias => alias.VerifyBlocks,
                ProjectionDecl projection => projection.VerifyBlocks,
                ShapeDecl { Transitions: { } transitions } => transitions.VerifyBlocks,
                EntityDecl { Transitions: { } transitions } => transitions.VerifyBlocks,
                _ => [],
            };
            foreach (var block in blocks)
                foreach (var assertion in block.Assertions)
                    yield return assertion;
        }
    }

    /// <summary>
    /// The visible unions that declare the variant <paramref name="value"/>
    /// spells, or null when the spelling is not a bare variant here: the name is
    /// bound at the position, names a function or a type, or no visible union
    /// declares it.
    /// </summary>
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

        // The unions the symbol table makes visible here — the set
        // TRULIC2002 accepts a bare variant name from, so a name this rule
        // reads as a variant is never also undefined.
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

    /// <summary>
    /// Judges a bare variant against the union its slot requires: the slot's
    /// union declares it (resolved, and its payload values are slots of the
    /// variant's fields), or not (TRULIC2099). A slot that types to no union
    /// leaves it unjudged, for <see cref="ReportUnresolvedBareVariants"/>.
    /// </summary>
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
            _bareVariantValues[key] = new BareVariantValue(name, required);
            CheckBarePayload(value, variant, required, scope, boundNames);
            return;
        }
        ReportForeignVariant(value, name, owners, required, position);
    }

    /// <summary>The payload values of a resolved bare construction fill the
    /// variant's declared fields, as a qualified construction's do.</summary>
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

    /// <summary>
    /// A bare variant in a position no slot resolves to one union: an
    /// un-annotated <c>let</c>, an untyped callback argument, a position typed
    /// by no union, or a slot whose union is undetermined. Reads every position
    /// an emitter lowers (<see cref="ExpressionRootEnumerator.EmittedRoots"/>),
    /// because the emitted C# would name nothing there.
    /// </summary>
    private void ReportUnresolvedBareVariants(ModuleDecl module, ModuleAnalysis analysis)
    {
        var heads = HeadLocations(module);
        foreach (var root in BareVariantRoots(module))
        {
            var callTargets = new HashSet<SourceLocation>();
            foreach (var site in BoundSites.CollectEvaluated(
                root, analysis, node => BareVariantSpelling(node) is not null))
            {
                if (site.Node is CallExpr { Target: IdentifierExpr target })
                    callTargets.Add(target.Location);
            }

            foreach (var site in BoundSites.CollectEvaluated(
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
                {
                    _bareVariantValues[key] = new BareVariantValue(name, owners[0]);
                    continue;
                }
                ReportBareVariantWithoutUnion(site.Node, name, owners);
            }
        }
    }

    private void ReportBareVariantWithoutUnion(AstNode value, string name, List<VariantDomain> owners)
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
            Length = name.Length,
            Help = "a bare variant takes its union from a declared type: a return type, an annotated " +
                "`let`, a parameter, a field, a variant payload, or the other operand of `==` or `!=`",
        });
    }

    /// <summary>Union names for a message, qualified by module where two of
    /// them share a name.</summary>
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

    /// <summary>
    /// In <c>==</c> and <c>!=</c>, an operand whose declared type is a union is
    /// the slot of a bare variant on the other side.
    /// </summary>
    private void CheckComparisonOperand(
        AstNode operand, AstNode other, BoundSite site, ModuleAnalysis analysis)
    {
        if (!MayHoldBareVariant(operand))
            return;
        var otherType = ExpressionTypes.Read(other, site.Scope, site.Types, null, analysis)?.Type;
        if (otherType is null)
            return;
        WithBareOnly(() => CheckValueFlow(
            operand, otherType, "the operand it is compared with", site.Scope,
            boundNames: null, origin: null, unionRule: false));
    }

    /// <summary>
    /// The expected side of a verify row: <c>== value</c> / <c>is value</c>
    /// against the row's result type, each <c>is { Field: value }</c> item
    /// against that field, a <c>rejects</c> payload against the fields of the
    /// member it names in <paramref name="rejectsChannel"/>, and the
    /// constructions nested in any of them or in an <c>emits</c> event. Read for
    /// the bare-variant rule alone; the foreign-variant rule declines this side
    /// (see <see cref="CheckVerifyRowInputs"/>).
    /// </summary>
    private void CheckExpectationBareVariants(
        VerifyExpectation expected,
        TypeRef? resultType,
        string owner,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions,
        bool equalityValueChecked,
        string? rejectsChannel = null,
        IReadOnlyDictionary<string, string>? rowScope = null,
        string rowKind = "verify")
    {
        var emptyScope = rowScope ?? new Dictionary<string, string>(StringComparer.Ordinal);
        void CheckNested(AstNode value)
        {
            foreach (var site in BoundSites.Collect(value, emptyScope, analysis, [], IsValuePositionSite))
                CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
        }

        WithBareOnly(() =>
        {
            if (expected.RejectsValue is { } rejected)
            {
                CheckRejectionPayload(rejected, rejectsChannel, emptyScope);
                CheckNested(rejected);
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
                        emptyScope, boundNames: null, origin: null, unionRule: false);
                }
                foreach (var site in BoundSites.Collect(equality, emptyScope, analysis, [], IsValuePositionSite))
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
            }

            if (expected.PatternItems is null)
                return;
            foreach (var item in expected.PatternItems)
            {
                if (item.Field is not { } field)
                    continue;
                if (resultType is not null
                    && ResolveAssignmentPathType(resultType.Name, field.Path, analysis, out var fieldOrigin) is { } fieldType)
                {
                    CheckValueFlow(
                        field.Value, fieldType,
                        $"field '{field.Path[^1]}' of the expected value of a {rowKind} row on {owner}",
                        emptyScope, boundNames: null, fieldOrigin, unionRule: false);
                }
                foreach (var site in BoundSites.Collect(field.Value, emptyScope, analysis, [], IsValuePositionSite))
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
            }
        });
    }

    /// <summary>The payload values of a <c>rejects</c> expectation fill the
    /// fields of the member it names, resolved against the subject's channel by
    /// <see cref="RejectionForms.ResolveTarget"/> — the owner the row's own
    /// check and its manifest read.</summary>
    private void CheckRejectionPayload(
        AstNode rejected, string? channel, IReadOnlyDictionary<string, string> scope)
    {
        if (channel is null)
            return;
        _rejectionScope ??= RejectionScope.For(_currentModule!, _allModules ?? []);
        var target = RejectionForms.ResolveTarget(rejected, channel, _rejectionScope.Value);
        if (target.Kind is not (RejectionTargetKind.Resolved or RejectionTargetKind.ForeignOwner)
            || target.Domain is not { } domain
            || target.Member is not { } member)
        {
            return;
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
    }

    private RejectionScope? _rejectionScope;

    private void WithBareOnly(Action check)
    {
        var outer = _bareOnly;
        _bareOnly = true;
        try
        {
            check();
        }
        finally
        {
            _bareOnly = outer;
        }
    }

    /// <summary>A bare transition target's payload values fill the target
    /// variant's fields; the target takes the state field's union.</summary>
    private void CheckTransitionTargetPayload(
        TransitionArrow arrow,
        IReadOnlyList<FieldDecl> fields,
        string targetField,
        IReadOnlyDictionary<string, string> scope)
    {
        if (arrow.TargetVariant is not (CallExpr or ConstructExpr)
            || BareVariantSpelling(arrow.TargetVariant) is not { } name)
        {
            return;
        }
        var stateType = fields.FirstOrDefault(f => string.Equals(f.Name, targetField, StringComparison.Ordinal))?.Type;
        if (stateType is null
            || ResolveUnionEntry(stateType.Name, _currentModule) is not { } union
            || union.Variant(name) is not { } variant)
        {
            return;
        }
        CheckBarePayload(arrow.TargetVariant, variant, union, scope, boundNames: null);
    }

    /// <summary>The names a verify row's <c>is { … }</c> predicate roots at the
    /// row's subject, by location: a subject member is that member, never a
    /// variant.</summary>
    private readonly HashSet<SourceLocation> _subjectMembers = new();

    /// <summary>
    /// Records the subject members of every predicate item, as the binder's
    /// shared decision (<see cref="SubjectMemberBindings"/>) selects them for
    /// the manifest. The subject is the row's result: a function's success
    /// type, a transition row's declaration, a projection's state.
    /// </summary>
    private void CollectSubjectMembers(ModuleDecl module, ModuleAnalysis analysis)
    {
        void Collect(IEnumerable<VerifyBlock> blocks, string? subjectType)
        {
            if (subjectType is null)
                return;
            var declared = ResolveTypeEntry(subjectType)?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                TraitDecl trait => trait.Fields,
                _ => null,
            };
            if (declared is null || declared.Count == 0)
                return;
            var fields = new HashSet<string>(declared.Select(f => f.Name), StringComparer.Ordinal);
            foreach (var block in blocks)
                foreach (var assertion in block.Assertions)
                {
                    if (assertion.Expected.PatternItems is not { } items)
                        continue;
                    foreach (var item in items)
                    {
                        if (item.Predicate is not { } predicate)
                            continue;
                        var bindings = SubjectMemberBindings.Collect(predicate, fields, analysis);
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
                    Collect(fn.VerifyBlocks, ExternContracts.GetSuccessType(fn).Name);
                    break;
                case ShapeDecl { Transitions: { } transitions } shape:
                    Collect(transitions.VerifyBlocks, shape.Name);
                    break;
                case EntityDecl { Transitions: { } transitions } entity:
                    Collect(transitions.VerifyBlocks, entity.Name);
                    break;
                case ProjectionDecl projection:
                    Collect(projection.VerifyBlocks, projection.Name);
                    break;
            }
        }
    }

    /// <summary>
    /// An intrinsic call's arguments fill the slots the policy keyed by the
    /// receiver's kind and the member gives them
    /// (<see cref="IntrinsicCallAnalyzer.ArgumentSlots"/>), such as a list's
    /// element in <c>contains</c>. A member the policy gives no argument type
    /// leaves its arguments unjudged.
    /// </summary>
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
                argument, slot.Type, $"the argument of '{member}'", site.Scope,
                boundNames: null, origin, unionRule: false));
        }
    }

    /// <summary>Whether <see cref="CheckValueFlow"/> can reach a bare variant
    /// in <paramref name="value"/>: a bare spelling, a result-flow construct, a
    /// container literal, or a <c>fold</c> whose seed is its result.</summary>
    private static bool MayHoldBareVariant(AstNode value) =>
        BareVariantSpelling(value) is not null
        || value is MatchExpr or IfExpr or TableExpr or ListExpr or SomeExpr
        || (value is CallExpr { Target: MemberAccessExpr member } call
            && FoldSeedArgument(member.MemberName, call) is not null);

    /// <summary>The seed of a <c>fold</c>-shaped intrinsic call, whose result
    /// is the seed's type (<see cref="CollectionResultKind.FoldSeed"/>), or
    /// null.</summary>
    private static AstNode? FoldSeedArgument(string member, CallExpr call) =>
        IntrinsicMemberCalls.IsReserved(member)
        && IntrinsicCallSignatures.CollectionOperation(member) is
            { ResultKind: CollectionResultKind.FoldSeed, ResultArgumentIndex: var index }
        && index >= 0 && index < call.Arguments.Count
            ? call.Arguments[index]
            : null;
}
