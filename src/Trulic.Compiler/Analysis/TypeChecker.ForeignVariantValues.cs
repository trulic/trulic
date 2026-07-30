using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// #612: refuses a variant of one union used as a VALUE where another union's
/// type is required — a <c>with</c>-update field (<c>d with { S: Other.Active }</c>),
/// a <c>return</c> value, a construction field, a call argument against a
/// union-typed parameter, a variant payload field, a transition arrow's own
/// <c>with { … }</c> update, or a verify row's input. A variant value only fits
/// its own union, so such a program cannot build; without this check the
/// mismatch passed <c>compile check</c> and surfaced as a raw Roslyn
/// CS0029/CS1503 over generated C# the author never wrote. An <c>ErrorDecl</c>
/// (error union) variant in a plain-union position is the same refusal. One
/// located <see cref="DiagnosticCodes.ForeignUnionVariantValue"/> replaces the
/// host error, naming the variant, the union it belongs to, and the required
/// union — the shape TRULIC3004 / TRULIC2098 / TRULIC2006 already use.
/// <para>
/// SCOPE — determine positively, or decline (the #598 rule, inherited via
/// #609). Both sides must pin:
/// <list type="bullet">
///   <item>The VALUE must be a union-qualified variant reference
///   (<c>Other.Active</c>, <c>Other.Bumped(1)</c>,
///   <c>Other.Bumped { Amount: 1 }</c>, or the rewriter's
///   <c>Other.Variants.Active</c> spelling) whose qualifier resolves to a
///   union / error declaration that DECLARES the variant. A bare variant name,
///   a qualifier that is a shape / alias / module / in-scope binding, a
///   variant the named union does not declare (#592's territory), and a value
///   that flows through a call result or a match / if expression all
///   decline.</item>
///   <item>The TARGET's declared type must itself resolve to a union / error
///   entry via <c>TransitionAnalyzer.SubjectUnionOf</c> — the same owner the
///   exhaustiveness tier and the pattern twin (TRULIC2098) consult, so all
///   three reason over one variant domain. An alias over a union resolves to
///   the alias name, which is not a union entry, so it declines — matching the
///   alias decline in the pattern analyzer.</item>
/// </list>
/// The scope/typing walk is the binder's (<see cref="BoundSites"/> /
/// <see cref="ExpressionTypes"/>), never re-derived here, so let-shadowing,
/// lambda parameters, and arm payload bindings are honoured.
/// </para>
/// </summary>
public sealed partial class TypeChecker
{
    private void CheckForeignVariantValues(ModuleDecl module)
    {
        var roots = CodeRootEnumerator.Enumerate(module).ToList();
        // A module of pure data declarations lowers no code root, so it never
        // pays for the member-typing index.
        if (roots.Count == 0)
            return;

        var analysis = ModuleAnalysis.Build(module, _allModules ?? [module]);
        var moduleFunctions = RejectionSites.IndexModuleFunctions(module);
        var bodiedFunctions = module.Declarations
            .OfType<FunctionDecl>()
            .Where(f => f.Body is not null)
            .ToList();

        foreach (var root in roots)
        {
            // A `return` answers to the enclosing FUNCTION's declared return
            // type. CodeRoot does not carry the owner, so recover it by body
            // identity — reference equality, because AST records are
            // value-equal and two same-shaped bodies must not collide.
            // Projection handler bodies also contain `return`s (of the
            // projection's state shape, never a union) — they resolve no
            // owning function here and their returns decline.
            FunctionDecl? owningFunction = null;
            foreach (var fn in bodiedFunctions)
            {
                if (ReferenceEquals(fn.Body, root.Node))
                {
                    owningFunction = fn;
                    break;
                }
            }

            foreach (var site in BoundSites.Collect(root, analysis, IsValuePositionSite))
                CheckValueSite(site, owningFunction, analysis, moduleFunctions);
        }

        // Positions the code-root walk cannot see (PR #624 review):
        // a transition arrow's own `with { Field: … }` updates (the enumerator
        // roots each update VALUE, so the value-vs-field pairing lives only on
        // the arrow), and function verify-row inputs (verify rows are not code
        // roots, #600 — but their inputs are subject-application arguments the
        // manifest emitter splices verbatim).
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl { Transitions: not null } shape:
                    CheckTransitionUpdates(shape.Name, shape.Fields, shape.Transitions, analysis);
                    break;
                case EntityDecl { Transitions: not null } entity:
                    CheckTransitionUpdates(entity.Name, entity.Fields, entity.Transitions, analysis);
                    break;
                case FunctionDecl fn:
                    CheckVerifyRowInputs(fn, analysis, moduleFunctions);
                    break;
            }
        }
    }

    /// <summary>
    /// A transition arrow's <c>with { Field: value }</c> updates write shape /
    /// entity fields directly — <c>TransitionEmitter</c> splices each value
    /// verbatim into <c>self with { Field = … }</c>, so a foreign variant here
    /// was a raw CS0029 over the generated transition method.
    /// <see cref="CodeRootEnumerator"/> roots each update VALUE (nested sites
    /// inside it are covered by the main walk above); the value-vs-declared-
    /// field pairing is only on the arrow, so it is checked here. The scope is
    /// the same one the enumerator builds for arrow roots: the declaration's
    /// fields plus the entry's parameters.
    /// </summary>
    private void CheckTransitionUpdates(
        string declName,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        ModuleAnalysis analysis)
    {
        var fieldScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
            fieldScope[field.Name] = field.Type.Name;

        foreach (var entry in transitions.Entries)
        {
            var scope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
            foreach (var p in entry.Params)
                scope[p.Name] = p.Type.Name;

            foreach (var arrow in entry.Arrows)
            {
                foreach (var update in arrow.WithUpdates)
                {
                    var fieldType = ResolveAssignmentPathType(declName, update.Path, analysis);
                    if (fieldType is null)
                        continue;
                    CheckValueAgainst(
                        update.Value,
                        fieldType,
                        $"field '{update.Path[update.Path.Count - 1]}' of '{declName}'",
                        scope);
                }
            }
        }
    }

    /// <summary>
    /// A function verify row's INPUTS are the subject application's arguments
    /// — <c>ManifestEmitter</c> splices them verbatim into the generated
    /// <c>Fn(input, …)</c> call, so a foreign variant here was a raw CS1503
    /// over the verify manifest. Each input is checked directly against its
    /// declared parameter type, and then walked (empty scope — inputs are
    /// closed expressions) so a construction / call / payload nested inside an
    /// input answers to the same rules as one in a body. Verify BODIES are not
    /// code roots (#600); this covers only the structured input surface.
    /// </summary>
    private void CheckVerifyRowInputs(
        FunctionDecl fn,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (fn.VerifyBlocks.Count == 0)
            return;

        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in fn.VerifyBlocks)
        {
            foreach (var assertion in block.Assertions)
            {
                var count = Math.Min(assertion.Inputs.Count, fn.Params.Count);
                for (var i = 0; i < count; i++)
                {
                    CheckValueAgainst(
                        assertion.Inputs[i],
                        fn.Params[i].Type.Name,
                        $"parameter '{fn.Params[i].Name}' of function '{fn.Name}'",
                        emptyScope);
                }

                foreach (var input in assertion.Inputs)
                {
                    var sites = BoundSites.Collect(
                        input, emptyScope, analysis, [], IsValuePositionSite);
                    foreach (var site in sites)
                        CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
                }
            }
        }
    }

    /// <summary>The node kinds that PLACE a value against a declared type:
    /// <c>return</c>, <c>with</c>-update, construction, and calls (function
    /// arguments and positional variant payloads).</summary>
    private static bool IsValuePositionSite(AstNode node) =>
        node is ReturnStatement or WithExpr or ConstructExpr or CallExpr;

    private void CheckValueSite(
        BoundSite site,
        FunctionDecl? owningFunction,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        switch (site.Node)
        {
            case ReturnStatement ret when owningFunction is not null:
                CheckValueAgainst(
                    ret.Value,
                    owningFunction.ReturnType.Name,
                    $"the return type of function '{owningFunction.Name}'",
                    site.Scope);
                break;

            case WithExpr with:
            {
                // The base must positively type (binder resolution over the
                // threaded scope); an unresolvable base declines every field.
                var baseType = ExpressionTypes.ResolveDeclaredType(with.Base, site.Scope, analysis);
                if (baseType is null)
                    return;
                foreach (var assignment in with.Assignments.OfType<FieldAssignment>())
                {
                    // Deep paths resolve segment by segment; an indexed path
                    // (IndexedFieldAssignment) has no resolvable element type
                    // here and declines.
                    var fieldType = ResolveAssignmentPathType(baseType, assignment.Path, analysis);
                    if (fieldType is null)
                        continue;
                    CheckValueAgainst(
                        assignment.Value,
                        fieldType,
                        $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{baseType}'",
                        site.Scope);
                }
                break;
            }

            case ConstructExpr construct:
                CheckConstruction(construct, site.Scope, analysis);
                break;

            case CallExpr call:
                CheckCall(call, site.Scope, analysis, moduleFunctions);
                break;
        }
    }

    /// <summary>
    /// Construction fields: a shape / entity construction checks each assigned
    /// field against its declared type; a named-record VARIANT construction
    /// (<c>Union.Variant { Field: value }</c>) checks each assignment against
    /// the variant's declared payload field — the named half of the payload
    /// position. A bare-name variant record (unqualified) declines: nothing
    /// positively attributes an owner.
    /// </summary>
    private void CheckConstruction(
        ConstructExpr construct,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        var typeName = construct.Type.Name;
        if (_symbols.ResolveType(typeName)?.Declaration is ShapeDecl or EntityDecl)
        {
            foreach (var assignment in construct.Assignments)
            {
                var fieldType = ResolveAssignmentPathType(typeName, assignment.Path, analysis);
                if (fieldType is null)
                    continue;
                CheckValueAgainst(
                    assignment.Value,
                    fieldType,
                    $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{typeName}'",
                    scope);
            }
            return;
        }

        // Union-qualified named-record variant construction. The owner comes
        // from the same extractor the pattern twin uses, so both spellings
        // (`Union.Variant`, `Union.Variants.Variant`) resolve identically.
        var ownerName = ExpressionTypes.PatternUnionOwner(construct);
        var variantName = MatchArmSubsumption.VariantName(construct);
        if (ownerName is null || variantName is null)
            return;
        var owner = ResolveUnionEntry(ownerName);
        var variant = FindVariant(owner, variantName);
        if (owner is null || variant is null)
            return;
        foreach (var assignment in construct.Assignments)
        {
            if (assignment.Path.Count != 1)
                continue;
            var field = FindField(variant, assignment.Path[0]);
            if (field is null)
                continue;
            CheckValueAgainst(
                assignment.Value,
                field.Type.Name,
                $"payload field '{field.Name}' of variant '{owner.Name}.{variant.Name}'",
                scope);
        }
    }

    /// <summary>
    /// Calls: arguments against a resolved callee's declared parameter types,
    /// or — when the target is a union-qualified variant reference rather than
    /// a function — positional payload arguments against the variant's
    /// declared payload fields. A member-access target (an unresolved UFCS
    /// spelling) declines: argument positions cannot be positively aligned.
    /// </summary>
    private void CheckCall(
        CallExpr call,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        string? qualifier;
        string name;
        switch (call.Target)
        {
            case IdentifierExpr id:
                qualifier = null;
                name = id.Name;
                break;
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                name = q.Parts[q.Parts.Count - 1];
                qualifier = string.Join(".", q.Parts.Take(q.Parts.Count - 1));
                break;
            default:
                return;
        }

        var callee = RejectionSites.ResolveCallee(qualifier, name, _symbols, moduleFunctions);
        if (callee is not null)
        {
            var count = Math.Min(call.Arguments.Count, callee.Params.Count);
            for (var i = 0; i < count; i++)
            {
                CheckValueAgainst(
                    call.Arguments[i],
                    callee.Params[i].Type.Name,
                    $"parameter '{callee.Params[i].Name}' of function '{callee.Name}'",
                    scope);
            }
            return;
        }

        // Positional variant payload: `Union.Variant(arg, …)`. A target whose
        // root segment is an in-scope binding is a VALUE path (a member call on
        // a local), not a variant reference — decline before attributing an
        // owner.
        var ownerName = ExpressionTypes.PatternUnionOwner(call);
        var variantName = MatchArmSubsumption.VariantName(call);
        if (ownerName is null || variantName is null || RootIsInScope(call.Target, scope))
            return;
        var owner = ResolveUnionEntry(ownerName);
        var variant = FindVariant(owner, variantName);
        if (owner is null || variant is null)
            return;
        var payloadCount = Math.Min(call.Arguments.Count, variant.Fields.Count);
        for (var i = 0; i < payloadCount; i++)
        {
            CheckValueAgainst(
                call.Arguments[i],
                variant.Fields[i].Type.Name,
                $"payload field '{variant.Fields[i].Name}' of variant '{owner.Name}.{variant.Name}'",
                scope);
        }
    }

    /// <summary>
    /// The one refusal. Fires only when BOTH sides pin: the required type name
    /// resolves to a union / error domain, the value is a union-qualified
    /// variant reference whose owner declares the variant, and the owner is a
    /// DIFFERENT union than the required one. Everything else declines
    /// silently — an honest refusal, never a guess.
    /// </summary>
    private void CheckValueAgainst(
        AstNode value,
        string requiredTypeName,
        string position,
        IReadOnlyDictionary<string, string> scope)
    {
        var required = ResolveUnionEntry(requiredTypeName);
        if (required is null)
            return;

        var variantName = MatchArmSubsumption.VariantName(value);
        // A bare name has no owner extractable (PatternUnionOwner yields null),
        // so unqualified values decline here — positively determined only.
        var ownerName = ExpressionTypes.PatternUnionOwner(value);
        if (variantName is null || ownerName is null)
            return;
        // A dotted path rooted at an in-scope binding (`d.S`) is a member
        // access on a value, not a variant reference — even when a same-named
        // union exists.
        if (RootIsInScope(value, scope))
            return;
        var owner = ResolveUnionEntry(ownerName);
        if (owner is null || FindVariant(owner, variantName) is null)
            return;
        if (string.Equals(owner.Name, required.Name, StringComparison.Ordinal))
            return;

        // The required union may declare a SAME-NAMED variant (the #612 repro:
        // both unions declare `Active`), in which case re-qualifying is the
        // fix; otherwise the author needs a variant the required union has.
        var fix = FindVariant(required, variantName) is not null
            ? $"qualify it with '{required.Name}'"
            : $"use a variant of '{required.Name}'";
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForeignUnionVariantValue,
            $"Value '{variantName}' is a variant of '{owner.Name}', not of '{required.Name}' — the declared " +
            $"union of {position}. The value can never be a '{required.Name}'; {fix}.",
            DiagnosticSeverity.Error,
            value.Location));
    }

    /// <summary>
    /// The union / error domain a type NAME denotes, or null when it is not
    /// one. Resolution routes through <c>TransitionAnalyzer.SubjectUnionOf</c>
    /// — the single owner of "type entry → variant domain" — so the effective
    /// variants (extern faults, the injected <c>InvalidState</c>) are the same
    /// set the exhaustiveness tier and TRULIC2098 see. <c>includeErrorTypes</c>
    /// admits an <c>ErrorDecl</c> or built-in error name on either side.
    /// </summary>
    private TransitionAnalyzer.SubjectUnion? ResolveUnionEntry(string typeName) =>
        TransitionAnalyzer.SubjectUnionOf(
            _symbols.ResolveType(typeName, includeErrorTypes: true), _symbols);

    private static UnionVariant? FindVariant(TransitionAnalyzer.SubjectUnion? union, string name)
    {
        if (union is null)
            return null;
        for (var i = 0; i < union.Variants.Count; i++)
        {
            if (string.Equals(union.Variants[i].Name, name, StringComparison.Ordinal))
                return union.Variants[i];
        }
        return null;
    }

    private static FieldDecl? FindField(UnionVariant variant, string name)
    {
        for (var i = 0; i < variant.Fields.Count; i++)
        {
            if (string.Equals(variant.Fields[i].Name, name, StringComparison.Ordinal))
                return variant.Fields[i];
        }
        return null;
    }

    /// <summary>Whether a qualified value's ROOT segment names an in-scope
    /// binding — making the whole expression a value path, not a type-qualified
    /// variant reference.</summary>
    private static bool RootIsInScope(AstNode value, IReadOnlyDictionary<string, string> scope) =>
        value switch
        {
            QualifiedIdentifierExpr q when q.Parts.Count >= 1 => scope.ContainsKey(q.Parts[0]),
            CallExpr c => RootIsInScope(c.Target, scope),
            MemberAccessExpr m => RootIsInScope(m.Object, scope),
            IdentifierExpr id => scope.ContainsKey(id.Name),
            _ => false,
        };

    /// <summary>
    /// The declared type at the end of an assignment path (<c>S</c>, or a deep
    /// <c>A.B</c>) whose root object has type <paramref name="rootTypeName"/>,
    /// resolved segment by segment through the binder's member index. Null when
    /// any segment does not resolve — that path declines.
    /// </summary>
    private static string? ResolveAssignmentPathType(
        string rootTypeName, IReadOnlyList<string> path, ModuleAnalysis analysis)
    {
        var current = rootTypeName;
        foreach (var segment in path)
        {
            var next = ExpressionTypes.ResolveMember(current, segment, analysis);
            if (next is null)
                return null;
            current = next;
        }
        return current;
    }
}
