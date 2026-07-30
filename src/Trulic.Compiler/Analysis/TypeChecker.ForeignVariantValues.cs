using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// #612: refuses a variant of one union used as a VALUE where another union's
/// type is required — a <c>with</c>-update field (<c>d with { S: Other.Active }</c>),
/// a <c>return</c> value (explicit, or implicit through any returning
/// trailing expression — <see cref="BlockReturnSemantics.ReturnedExpressions"/>
/// owns that enumeration: body, if-statement branches, statement-match arm
/// blocks), an annotated <c>let</c>, a construction field, a call argument
/// against a union-typed parameter, a variant payload field, a transition
/// arrow's own <c>with { … }</c> update, a verification input (function verify
/// arguments, transition verify entry arguments, projection verify events),
/// an <c>example</c> block field, or a projection <c>init</c> field —
/// including a value that FLOWS there through match arm / if branch / table
/// row results (<c>CheckValueFlow</c>). A variant value only fits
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
///   union / error declaration that DECLARES the variant — resolved DIRECTLY,
///   never through an alias chain: an alias-qualified value (<c>SA.Draft</c>)
///   denotes nothing at all (CS0117), so claiming it is a variant of the
///   aliased union would be a falsehood. A bare variant name,
///   a qualifier that is a shape / alias / module / in-scope binding, a
///   variant the named union does not declare (#592's territory), and a value
///   whose own type would have to be INFERRED rather than read — a call
///   result, an indexer read, an arbitrary computed expression — all decline.
///   That last residual is not an expired justification but a missing
///   capability: typing an arbitrary expression is
///   <see cref="ExpressionTypes"/>'s job and it returns null for a call, so
///   there is nothing true to say about the value's union.</item>
///   <item>The TARGET's declared type must itself resolve to a union / error
///   entry via <see cref="VariantDomains.DomainOf(SymbolEntry?, SymbolTable)"/> — the same owner the
///   exhaustiveness tier and the pattern twin (TRULIC2098) consult, so all
///   three reason over one variant domain. An ALIAS over a union resolves
///   through its chain to that union (round 6): the alias renames the union,
///   so the position accepts exactly its variants. What still declines is a
///   target whose declared type resolves to no union at all — a shape, a
///   primitive, an unresolved name.</item>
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
        // A module of pure data declarations lowers no code root AND no
        // paired declaration surface (examples, transitions, verify inputs,
        // projection init), so it never pays for the member-typing index.
        // Examples exist on rootless modules (a shape with examples and no
        // executable code), so roots alone must not gate the declaration pass.
        var hasDeclarationSurface = module.Declarations.Any(d =>
            d is ProjectionDecl
            || (d is ShapeDecl s && (s.Examples.Count > 0 || s.Transitions is not null))
            || (d is EntityDecl e && (e.Examples.Count > 0 || e.Transitions is not null))
            || (d is FunctionDecl f && f.VerifyBlocks.Count > 0));
        if (roots.Count == 0 && !hasDeclarationSurface)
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

            // An ANNOTATED let (`let s: Status = …`) pairs its initializer with
            // the explicit annotation — codegen emits a typed local, so a
            // foreign variant was a raw CS0029 (PR #624 review, round 2).
            // Collected by reference (AST records are value-equal; two
            // identical initializers must stay distinct sites) and selected
            // alongside the standard kinds so each site carries the binder's
            // true scope at the initializer. A root that mentions `self` is
            // RECONSTRUCTED by the walk's normalization, in which case these
            // reference keys never match and the pairing declines silently.
            var annotatedLets = new Dictionary<AstNode, LetStatement>(NodeIdentityComparer.Instance);
            CollectAnnotatedLets(root.Node, annotatedLets);
            var select = annotatedLets.Count == 0
                ? IsValuePositionSite
                : (Func<AstNode, bool>)(n => IsValuePositionSite(n) || annotatedLets.ContainsKey(n));

            foreach (var site in BoundSites.Collect(root, analysis, select))
            {
                if (annotatedLets.TryGetValue(site.Node, out var let))
                {
                    CheckValueAgainst(
                        site.Node,
                        let.TypeAnnotation!,
                        $"the annotated binding '{let.Name}'",
                        site.Scope);
                }
                CheckValueSite(site, owningFunction, analysis, moduleFunctions);
            }

            // An IMPLICIT return — the body's trailing expression statement,
            // which EmitBlock lowers to `return …;` — pairs with the declared
            // return type exactly as an explicit `return` does (PR #624
            // review, round 2). The flow expansion inside CheckValueAgainst
            // follows BlockReturnSemantics: block let names join the decline
            // set, and a statement-shaped trailing match flows through its arm
            // blocks' own returned expressions.
            if (owningFunction is not null)
            {
                CheckValueAgainst(
                    owningFunction.Body!,
                    owningFunction.ReturnType,
                    $"the return type of function '{owningFunction.Name}'",
                    root.Scope);
            }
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
                case ShapeDecl shape:
                    if (shape.Transitions is not null)
                    {
                        CheckTransitionUpdates(shape.Name, shape.Fields, shape.Transitions, analysis);
                        CheckTransitionVerifyInputs(shape.Transitions, analysis, moduleFunctions);
                    }
                    CheckExampleBlocks(shape.Name, shape.Examples, analysis, moduleFunctions);
                    break;
                case EntityDecl entity:
                    if (entity.Transitions is not null)
                    {
                        CheckTransitionUpdates(entity.Name, entity.Fields, entity.Transitions, analysis);
                        CheckTransitionVerifyInputs(entity.Transitions, analysis, moduleFunctions);
                    }
                    CheckExampleBlocks(entity.Name, entity.Examples, analysis, moduleFunctions);
                    break;
                case FunctionDecl fn:
                    CheckVerifyRowInputs(fn, analysis, moduleFunctions);
                    break;
                case ProjectionDecl proj:
                    CheckProjectionInit(proj, analysis);
                    CheckProjectionVerifyInputs(proj, analysis, moduleFunctions);
                    break;
            }
        }
    }

    /// <summary>
    /// An <c>example</c> block's assignments pair each field with its declared
    /// type — examples lower to the record's full positional constructor, so a
    /// foreign variant here was a raw CS1503 over the generated constructor
    /// call (PR #624 review, round 2). Example values are closed expressions
    /// (empty scope); each value is also walked so a construction / call /
    /// payload nested inside answers to the same rules.
    /// </summary>
    private void CheckExampleBlocks(
        string declName,
        IReadOnlyList<ExampleBlock> examples,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (examples.Count == 0)
            return;

        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var example in examples)
        {
            foreach (var assignment in example.Assignments)
            {
                var fieldType = ResolveAssignmentPathType(declName, assignment.Path, analysis);
                if (fieldType is not null)
                {
                    CheckValueAgainst(
                        assignment.Value,
                        fieldType,
                        $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{declName}'",
                        emptyScope);
                }

                foreach (var site in BoundSites.Collect(
                    assignment.Value, emptyScope, analysis, [], IsValuePositionSite))
                {
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
                }
            }
        }
    }

    /// <summary>
    /// A projection's <c>init</c> block parses to a synthetic <c>_Init</c>
    /// construction whose assignments initialize the STATE shape's fields — the
    /// emitted <c>Initial</c> is that shape's constructor call, so a foreign
    /// variant here was a raw CS1503 (PR #624 review, round 2). The state
    /// shape is the projection's own name; the synthetic type name resolves to
    /// nothing, which is why the ordinary construction check declined. Nested
    /// sites inside init values are covered by the main walk — the init block
    /// IS a code root.
    /// </summary>
    private void CheckProjectionInit(ProjectionDecl proj, ModuleAnalysis analysis)
    {
        if (proj.InitBlock.TrailingExpr is not ConstructExpr init)
            return;

        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var assignment in init.Assignments)
        {
            var fieldType = ResolveAssignmentPathType(proj.Name, assignment.Path, analysis);
            if (fieldType is null)
                continue;
            CheckValueAgainst(
                assignment.Value,
                fieldType,
                $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{proj.Name}'",
                emptyScope);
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
                // Alignment mirrors ManifestEmitter.BuildFunctionCall: a NAMED
                // capability input (`moment: "…"`) does NOT advance the
                // parameter index — the emitter moves capabilities after the
                // positional arguments — so only POSITIONAL inputs pair with
                // declared parameters, in order. A raw index over Inputs would
                // pair a leading capability with the first parameter and skip
                // the real argument entirely (PR #624 review, round 4).
                // Positional inputs beyond the declared parameters supply
                // capabilities in declaration order, never a union-typed
                // parameter, so the pairing stops there.
                var paramIndex = 0;
                foreach (var input in assertion.Inputs)
                {
                    if (input is FieldAssignment)
                        continue;
                    if (paramIndex >= fn.Params.Count)
                        break;
                    CheckValueAgainst(
                        input,
                        fn.Params[paramIndex].Type,
                        $"parameter '{fn.Params[paramIndex].Name}' of function '{fn.Name}'",
                        emptyScope);
                    paramIndex++;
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

    /// <summary>
    /// A transition verify row is a call of the transition entry:
    /// <c>Go(Doc.Start, arg, …)</c>, where positional argument 0 is the shape
    /// instance and arguments 1..N pair with the ENTRY's declared parameters
    /// (later positionals and named assignments are capabilities — never
    /// union-typed). <c>ManifestEmitter.EmitTransitionRunBody</c> splices each
    /// argument into the typed transition call, so a foreign variant here was
    /// a raw CS1503 over the verify manifest (PR #624 review, round 3).
    /// </summary>
    private void CheckTransitionVerifyInputs(
        TransitionsBlock transitions,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (transitions.VerifyBlocks.Count == 0)
            return;

        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in transitions.VerifyBlocks)
        {
            foreach (var assertion in block.Assertions)
            {
                if (assertion.Inputs.Count == 0
                    || assertion.Inputs[0] is not CallExpr call
                    || call.Target is not IdentifierExpr entryName)
                {
                    continue;
                }

                var entry = transitions.Entries
                    .FirstOrDefault(e => string.Equals(e.Name, entryName.Name, StringComparison.Ordinal));
                if (entry is not null)
                {
                    var positionalIndex = 0;
                    foreach (var arg in call.Arguments)
                    {
                        // Named assignments supply capabilities; positional 0
                        // is the shape instance (an example reference — not a
                        // union, declines naturally either way).
                        if (arg is FieldAssignment)
                            continue;
                        var paramIndex = positionalIndex - 1;
                        positionalIndex++;
                        if (paramIndex < 0 || paramIndex >= entry.Params.Count)
                            continue;
                        CheckValueAgainst(
                            arg,
                            entry.Params[paramIndex].Type,
                            $"parameter '{entry.Params[paramIndex].Name}' of transition '{entry.Name}'",
                            emptyScope);
                    }
                }

                // Nested constructions / calls / payloads inside any argument
                // answer to the same rules (closed expressions, empty scope).
                foreach (var site in BoundSites.Collect(call, emptyScope, analysis, [], IsValuePositionSite))
                {
                    if (ReferenceEquals(site.Node, call))
                        continue; // the entry call itself is not a function/variant call
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
                }
            }
        }
    }

    /// <summary>
    /// A projection verify row's event list feeds the fold — each event is
    /// passed to the generated <c>Apply</c> (or collected into a typed
    /// <c>Replay</c> array) of the projection's declared EVENT UNION, so a
    /// foreign variant here was a raw CS1503 over the verify manifest
    /// (PR #624 review, round 3).
    /// </summary>
    private void CheckProjectionVerifyInputs(
        ProjectionDecl proj,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (proj.VerifyBlocks.Count == 0)
            return;

        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in proj.VerifyBlocks)
        {
            foreach (var assertion in block.Assertions)
            {
                if (assertion.Inputs.Count == 0 || assertion.Inputs[0] is not ListExpr events)
                    continue;
                foreach (var evt in events.Elements)
                {
                    CheckValueAgainst(
                        evt,
                        proj.EventUnion,
                        $"the event list of projection '{proj.Name}'",
                        emptyScope);

                    foreach (var site in BoundSites.Collect(evt, emptyScope, analysis, [], IsValuePositionSite))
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
                    owningFunction.ReturnType,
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
                foreach (var assignment in with.Assignments)
                {
                    switch (assignment)
                    {
                        case FieldAssignment plain:
                        {
                            var fieldType = ResolveAssignmentPathType(baseType, plain.Path, analysis);
                            if (fieldType is null)
                                continue;
                            CheckValueAgainst(
                                plain.Value,
                                fieldType,
                                $"field '{plain.Path[plain.Path.Count - 1]}' of '{baseType}'",
                                site.Scope);
                            break;
                        }

                        // An INDEXED path (`Items[0]: …`, `Inners[0].S: …`)
                        // writes through the collection: the emitter lowers it
                        // to `.SetItem(index, value)` / `.UpdateItem(index, …)`
                        // (ExpressionEmitter.EmitIndexedSegments), so the value
                        // answers to the ELEMENT type at the end of the path.
                        // This used to decline because the rule only carried
                        // type NAMES and could not see through `List<T>`;
                        // round 5 threaded the full TypeRef, so the old
                        // justification expired and the position is checked
                        // (PR #624 review, round 6).
                        case IndexedFieldAssignment indexed:
                        {
                            var targetType = ResolveIndexedPathType(baseType, indexed.Segments, analysis);
                            if (targetType is null)
                                continue;
                            var last = indexed.Segments[indexed.Segments.Count - 1];
                            var where = last.Index is not null
                                ? $"the element type of field '{last.FieldName}' of '{baseType}'"
                                : $"field '{last.FieldName}' of '{baseType}'";
                            CheckValueAgainst(indexed.Value, targetType, where, site.Scope);
                            break;
                        }
                    }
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
        var declaration = _symbols.ResolveType(typeName)?.Declaration;
        if (declaration is ShapeDecl or EntityDecl)
        {
            // A GENERIC construction instantiates its type parameters:
            // `Box<Status> { Value: … }` assigns a `Status`, not a `T`, and
            // the emitted C# builds `Box<Status>` (PR #624 review, round 7).
            // Substitution uses the type arguments the author WROTE at this
            // construction, so it is positively determined; a construction
            // with no arguments (or an arity mismatch, TRULIC2019's business)
            // substitutes nothing and behaves exactly as before.
            var substitution = BuildTypeSubstitution(declaration, construct.Type);
            foreach (var assignment in construct.Assignments)
            {
                var fieldType = ResolveAssignmentPathType(typeName, assignment.Path, analysis);
                if (fieldType is null)
                    continue;
                fieldType = Substitute(fieldType, substitution);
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
        var owner = ResolveValueOwner(ownerName);
        var variant = owner?.Variant(variantName);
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
                field.Type,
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
                    callee.Params[i].Type,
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
        var owner = ResolveValueOwner(ownerName);
        var variant = owner?.Variant(variantName);
        if (owner is null || variant is null)
            return;
        var payloadCount = Math.Min(call.Arguments.Count, variant.Fields.Count);
        for (var i = 0; i < payloadCount; i++)
        {
            CheckValueAgainst(
                call.Arguments[i],
                variant.Fields[i].Type,
                $"payload field '{variant.Fields[i].Name}' of variant '{owner.Name}.{variant.Name}'",
                scope);
        }
    }

    /// <summary>
    /// Pair a value expression with the position's declared type. The value is
    /// first EXPANDED through the result-flow constructs — <c>match</c> arm
    /// bodies, <c>if</c>-expression branches, <c>table</c> row results, and
    /// block trailing expressions per <see cref="BlockReturnSemantics"/> — so a
    /// variant reference that flows to the position through one of them
    /// answers to the same rule as one placed directly (PR #624 review,
    /// round 2: <c>return table (…) { (…) =&gt; Other.Nix }</c> leaked a raw
    /// CS0029). Names bound along the way (arm payload binders, table-row
    /// destructuring binders, block <c>let</c>s) join the decline set: this
    /// walk never TYPES those bindings — it only refuses to judge a leaf
    /// rooted at one, so the binder's scoping rules are declined-around, never
    /// re-derived. Explicit <c>return</c> / <c>reject</c> statements inside
    /// arm blocks are separate walk sites and are not expanded here.
    /// </summary>
    private void CheckValueAgainst(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope) =>
        CheckValueFlow(value, requiredType, position, scope, boundNames: null);

    private void CheckValueFlow(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
        HashSet<string>? boundNames)
    {
        switch (value)
        {
            // A match arm's expression body parses wrapped in an ExprStatement.
            case ExprStatement exprStatement:
                CheckValueFlow(exprStatement.Expression, requiredType, position, scope, boundNames);
                return;

            case MatchExpr match:
                foreach (var arm in match.Arms)
                {
                    HashSet<string>? armBound = null;
                    foreach (var bound in ExpressionTypes.ArmBoundNames(arm.Pattern))
                    {
                        armBound ??= CopyBound(boundNames);
                        armBound.Add(bound);
                    }
                    CheckValueFlow(arm.Body, requiredType, position, scope, armBound ?? boundNames);
                }
                return;

            case IfExpr ifExpr:
                CheckValueFlow(ifExpr.ThenBranch, requiredType, position, scope, boundNames);
                CheckValueFlow(ifExpr.ElseBranch, requiredType, position, scope, boundNames);
                return;

            case TableExpr table:
                foreach (var row in table.Rows)
                {
                    HashSet<string>? rowBound = null;
                    foreach (var pattern in row.Patterns)
                    {
                        foreach (var bound in ExpressionTypes.ArmBoundNames(pattern))
                        {
                            rowBound ??= CopyBound(boundNames);
                            rowBound.Add(bound);
                        }
                    }
                    CheckValueFlow(row.Result, requiredType, position, scope, rowBound ?? boundNames);
                }
                return;

            case Block block:
            {
                // The OWNER enumerates every expression the block returns —
                // trailing expressions, if-STATEMENT branch blocks, and
                // statement-position match arm blocks included (PR #624
                // review, round 3) — with the arms and lets crossed, whose
                // names join the decline set.
                foreach (var returned in BlockReturnSemantics.ReturnedExpressions(block))
                {
                    var merged = boundNames;
                    foreach (var letName in returned.LetsCrossed)
                    {
                        if (ReferenceEquals(merged, boundNames))
                            merged = CopyBound(boundNames);
                        merged!.Add(letName);
                    }
                    foreach (var arm in returned.ArmsCrossed)
                    {
                        foreach (var bound in ExpressionTypes.ArmBoundNames(arm.Pattern))
                        {
                            if (ReferenceEquals(merged, boundNames))
                                merged = CopyBound(boundNames);
                            merged!.Add(bound);
                        }
                    }
                    CheckValueFlow(returned.Expr, requiredType, position, scope, merged);
                }
                return;
            }

            // Explicit control-flow statements in arm bodies are separate walk
            // sites (a `return` pairs with the function's return type there);
            // a lambda's body does not flow to the enclosing position.
            case ReturnStatement or RejectStatement or LambdaExpr:
                return;

            default:
                CheckLeafValue(value, requiredType, position, scope, boundNames);
                return;
        }
    }

    private static HashSet<string> CopyBound(HashSet<string>? boundNames) =>
        boundNames is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(boundNames, StringComparer.Ordinal);

    /// <summary>
    /// The one refusal. Fires only when BOTH sides pin: the required type name
    /// resolves to a union / error domain, the value is a union-qualified
    /// variant reference whose owner declares the variant, and the owner is a
    /// DIFFERENT union than the required one. Everything else declines
    /// silently — an honest refusal, never a guess.
    /// </summary>
    private void CheckLeafValue(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
        HashSet<string>? boundNames)
    {
        // A position may be typed by an ALIAS over a container
        // (`type Amounts: List<Status>`), in which case the container shape —
        // and the element type the value answers to — is one or more hops away
        // (Copilot review, round 9). Round 6 taught the target side to follow
        // alias chains to a UNION and round 8 taught the cross-module index to
        // follow them too, but the element unwrap below keyed on the literal
        // name, so an alias whose chain ends in a CONTAINER never reached it.
        requiredType = ResolveContainerShape(requiredType);

        // CONTAINER ELEMENT POSITIONS (PR #624 review, round 5). The emitter
        // COERCES a literal into its declared ELEMENT type — `EmitCoerced`
        // lowers `[…]` against `List<T>` to `TrulicList.Of<T>(…)` and
        // `Some(x)` against `Option<T>` to `Option.Some<T>(…)` — so an
        // element answers to T, not to the container, and a foreign variant
        // there was a raw CS1503 / CS0029. Recursing through
        // <see cref="CheckValueFlow"/> (not straight to the leaf) means an
        // element reached through a match arm / if branch / table row is
        // covered too, and a nested container (`List<List<T>>`) unwraps one
        // level per recursion.
        //
        // The emitter's coercion table is enumerated exhaustively here — its
        // other rows carry no union element type and are declined by
        // construction: a string literal into Uuid/DateTime/Date/Time and an
        // untyped `None` into `default(T)` place no variant; a list literal
        // into `Bytes` lowers to `byte[]`, whose element type is never a
        // union. `Map` has no literal form to coerce. `EmitterCoercionTable`
        // (E2E) pins that enumeration so a new coercion row shows up as a
        // missing cell rather than as another leaked CS id.
        if (requiredType.TypeArgs.Count == 1)
        {
            switch (value)
            {
                case ListExpr listValue when string.Equals(requiredType.Name, "List", StringComparison.Ordinal):
                    foreach (var element in listValue.Elements)
                    {
                        CheckValueFlow(
                            element, requiredType.TypeArgs[0], $"the element type of {position}",
                            scope, boundNames);
                    }
                    return;
                case SomeExpr someValue when string.Equals(requiredType.Name, "Option", StringComparison.Ordinal):
                    CheckValueFlow(
                        someValue.Value, requiredType.TypeArgs[0], $"the element type of {position}",
                        scope, boundNames);
                    return;
            }
        }

        var required = ResolveUnionEntry(requiredType.Name);
        if (required is null)
            return;

        var variantName = MatchArmSubsumption.VariantName(value);
        // A bare name has no owner extractable (PatternUnionOwner yields null),
        // so unqualified values decline here — positively determined only.
        var ownerName = ExpressionTypes.PatternUnionOwner(value);
        if (variantName is null || ownerName is null)
            return;
        // A dotted path rooted at an in-scope binding (`d.S`) — or at a name
        // bound along the flow expansion (an arm payload binder, a block let)
        // — is a member access on a value, not a variant reference, even when
        // a same-named union exists.
        if (RootDeclines(value, scope, boundNames))
            return;
        var owner = ResolveValueOwner(ownerName);
        if (owner is null || !owner.Declares(variantName))
            return;
        if (string.Equals(owner.Name, required.Name, StringComparison.Ordinal))
            return;

        // The required union may declare a SAME-NAMED variant (the #612 repro:
        // both unions declare `Active`), in which case re-qualifying is the
        // fix; otherwise the author needs a variant the required union has.
        var fix = required.Declares(variantName)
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
    /// one. Resolution routes through <see cref="VariantDomains.DomainOf(SymbolEntry?, SymbolTable)"/>
    /// — the single owner of "type entry → variant domain" (#613) — so the
    /// effective variants (extern faults, the injected <c>InvalidState</c>)
    /// are the same set the exhaustiveness tier and TRULIC2098 see.
    /// <c>includeErrorTypes</c> admits an <c>ErrorDecl</c> or built-in error
    /// name on either side.
    /// <para>
    /// An ALIAS over a union resolves through its chain to the union it
    /// renames (PR #624 review, round 6). A value position typed by
    /// <c>type StatusAlias: Status</c> accepts exactly <c>Status</c>'s
    /// variants — verified: the same-union spelling compiles clean, the
    /// foreign one was a raw CS0029 — so declining here left a real leak.
    /// This is the VALUE side only, and the asymmetry with the pattern twin
    /// (which still declines an alias-typed subject) is deliberate: an
    /// alias-typed <c>match</c> subject does not compile AT ALL today, even
    /// with correct same-union patterns — the matrix records
    /// <c>pattern/alias-of-union/bare-nullary</c> as CS0103 under #620 — so a
    /// refusal there would not REPLACE a host error, it would add a second
    /// error on a construct that is broken end to end. Here the legal
    /// counterpart compiles clean, so the refusal is a true replacement. When
    /// #620 makes alias-typed subjects lower, the twin should follow this
    /// resolution. The walk is depth-capped, so a cyclic alias chain
    /// terminates instead of hanging.
    /// </para>
    /// </summary>
    private VariantDomain? ResolveUnionEntry(string typeName)
    {
        var name = typeName;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            var entry = _symbols.ResolveType(name, includeErrorTypes: true);
            var domain = VariantDomains.DomainOf(entry, _symbols);
            if (domain is not null)
                return domain;
            if (entry is null)
            {
                // The name is not visible in THIS module's scope AT ALL. A
                // declared dependency type can still be real: with
                // `import A { Take }` the callee resolves but its parameter's
                // union was never selected, so the consumer's symbol table has
                // `Take` and not `Status` while the emitted call is still
                // typed by it (PR #624 review, round 7). Fall back to the
                // analysis set — but ONLY here. A name that DOES resolve
                // locally to something that is not a union (a shape, an
                // entity, a built-in) has its answer already: it is not a
                // variant domain. Falling back for it would let a same-named
                // union in an unrelated, unimported module masquerade as the
                // target and produce a false refusal naming a union the author
                // never mentioned (PR #624 review, round 8).
                return ResolveCrossModuleDomain(name);
            }
            if (entry.Declaration is not TypeAliasDecl alias)
                return null;
            name = alias.BaseType.Name;
        }
        return null;
    }

    /// <summary>
    /// The domain of a union / error declared ANYWHERE in the analysis set,
    /// used only when the module's own scope cannot see the name — a declared
    /// dependency type behind a selective import. Resolved ONLY when the name
    /// is unambiguous across the set: two modules declaring different unions
    /// with one name make it undecidable which the dependency meant, so the
    /// lookup declines rather than guessing (the #598 rule). Built once per
    /// <c>Check</c>, and only when a lookup actually misses.
    /// </summary>
    private VariantDomain? ResolveCrossModuleDomain(string typeName)
    {
        if (_allModules is null)
            return null;
        _crossModuleIndex ??= BuildCrossModuleIndex(_allModules);

        // Follow the dependency's OWN alias chain: a callee may declare its
        // parameter as an alias private to its module (`type SA: Status`),
        // which this module's symbol table cannot see and which is not itself
        // a variant domain (PR #624 review, round 8). Depth-capped like the
        // local chain, so a cyclic alias terminates.
        var name = typeName;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (_crossModuleIndex.Domains.TryGetValue(name, out var domain))
                return domain; // null when the name is ambiguity-poisoned
            if (!_crossModuleIndex.AliasBases.TryGetValue(name, out var baseRef) || baseRef is null)
                return null;
            name = baseRef.Name;
        }
        return null;
    }

    private CrossModuleIndex? _crossModuleIndex;

    /// <summary>
    /// Union / error domains and alias chains declared ANYWHERE in the
    /// analysis set, each keyed by name and POISONED to null when two
    /// different declarations claim the same name — resolving a poisoned name
    /// would be a guess about which module the dependency meant, so callers
    /// decline (the #598 rule applied to the fallback itself).
    /// </summary>
    private sealed record CrossModuleIndex(
        Dictionary<string, VariantDomain?> Domains,
        Dictionary<string, TypeRef?> AliasBases);

    private static CrossModuleIndex BuildCrossModuleIndex(IReadOnlyList<ModuleDecl> allModules)
    {
        var domains = new Dictionary<string, VariantDomain?>(StringComparer.Ordinal);
        // The base TYPE REF, not its name: an alias may rename a CONTAINER
        // (`type Amounts: List<Status>`), and dropping the type arguments here
        // would lose the element type the value must answer to (round 9).
        var aliasBases = new Dictionary<string, TypeRef?>(StringComparer.Ordinal);
        var declarationOf = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        var scope = VariantDomains.InjectionScope.Build(allModules);

        void Claim<TValue>(Dictionary<string, TValue?> map, string name, AstNode declaration, TValue value)
            where TValue : class
        {
            if (declarationOf.TryGetValue(name, out var prior))
            {
                if (!ReferenceEquals(prior, declaration))
                {
                    // A second, different declaration of this name: poison it
                    // in BOTH maps, so an alias and a union sharing a name are
                    // undecidable together rather than one shadowing the other.
                    map[name] = null;
                    if (domains.ContainsKey(name)) domains[name] = null;
                    if (aliasBases.ContainsKey(name)) aliasBases[name] = null;
                }
                return;
            }
            declarationOf[name] = declaration;
            map[name] = value;
        }

        foreach (var module in allModules)
        {
            foreach (var declaration in module.Declarations)
            {
                if (VariantDomains.DomainOf(module.Name, declaration, scope) is { } domain)
                {
                    Claim(domains, domain.Name, declaration, domain);
                }
                else if (declaration is TypeAliasDecl alias)
                {
                    Claim(aliasBases, alias.Name, declaration, alias.BaseType);
                }
            }
        }
        return new CrossModuleIndex(domains, aliasBases);
    }

    /// <summary>
    /// The union / error domain a VALUE'S QUALIFIER denotes — DIRECT resolution
    /// only, never through an alias chain (PR #624 review, round 7).
    /// <para>
    /// The asymmetry with <see cref="ResolveUnionEntry"/> is the point. A
    /// TARGET typed by <c>type SA: Status</c> genuinely accepts <c>Status</c>'s
    /// variants — the alias renames the union — but a VALUE written
    /// <c>SA.Draft</c> denotes NOTHING: an alias emits as a wrapper type with
    /// no static variant members, so the spelling is CS0117 whatever the
    /// target is (verified in both directions — it fails even when the target
    /// IS <c>Status</c>). Attributing it to <c>Status</c> made this rule state
    /// a falsehood ("'Draft' is a variant of 'Status'") on a program whose
    /// real defect is the bad qualifier — #592's territory, and not something
    /// a non-overridable error may claim. Round 6 introduced that over-fire by
    /// sharing one resolver for both sides; the two questions are now
    /// separate.
    /// </para>
    /// </summary>
    private VariantDomain? ResolveValueOwner(string ownerName) =>
        VariantDomains.DomainOf(
            _symbols.ResolveType(ownerName, includeErrorTypes: true), _symbols);

    /// <summary>Mirrors <c>ModuleAnalysis.ResolveBaseTypeName</c>'s cap so a
    /// cyclic alias chain terminates.</summary>
    private const int AliasChainDepthCap = 32;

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

    /// <summary>As <see cref="RootIsInScope"/>, additionally declining a root
    /// bound along the flow expansion (arm binders, table-row binders, block
    /// lets) — names this check refuses to judge rather than type.</summary>
    private static bool RootDeclines(
        AstNode value, IReadOnlyDictionary<string, string> scope, HashSet<string>? boundNames)
    {
        if (RootIsInScope(value, scope))
            return true;
        if (boundNames is null || boundNames.Count == 0)
            return false;
        return value switch
        {
            QualifiedIdentifierExpr q when q.Parts.Count >= 1 => boundNames.Contains(q.Parts[0]),
            CallExpr c => RootDeclines(c.Target, scope, boundNames),
            MemberAccessExpr m => RootDeclines(m.Object, scope, boundNames),
            IdentifierExpr id => boundNames.Contains(id.Name),
            _ => false,
        };
    }

    /// <summary>Collects every annotated <c>let</c> under a root, keyed by its
    /// initializer node's REFERENCE identity. Rides on the single owned
    /// traversal (<see cref="AstWalk.Children"/>).</summary>
    private static void CollectAnnotatedLets(AstNode node, Dictionary<AstNode, LetStatement> map)
    {
        if (node is LetStatement { TypeAnnotation: not null } let)
            map[let.Value] = let;
        foreach (var child in AstWalk.Children(node))
            CollectAnnotatedLets(child, map);
    }

    /// <summary>Reference-identity comparer: AST nodes are value-equal
    /// records, so identical initializers would otherwise collide.</summary>
    private sealed class NodeIdentityComparer : IEqualityComparer<AstNode>
    {
        public static readonly NodeIdentityComparer Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>
    /// The declared type an INDEXED assignment path writes to. Each segment
    /// resolves its declared field type; an INDEXED segment then steps into
    /// the collection's element type — <c>List&lt;T&gt;</c> yields <c>T</c> and
    /// <c>Map&lt;K, V&gt;</c> yields <c>V</c>, matching what
    /// <c>SetItem</c> / <c>UpdateItem</c> assign. Null when a segment's field
    /// is not visible, or when an indexed segment's field is not a container
    /// carrying an element type (a <c>Bytes</c> index, an unresolved generic):
    /// no element type is knowable there, so that path still declines — the
    /// one residual, and it is about the CONTAINER, not about indexing.
    /// </summary>
    private TypeRef? ResolveIndexedPathType(
        string rootTypeName, IReadOnlyList<PathSegment> segments, ModuleAnalysis analysis)
    {
        var currentName = rootTypeName;
        TypeRef? current = null;
        foreach (var segment in segments)
        {
            current = ResolveAssignmentPathType(currentName, [segment.FieldName], analysis);
            if (current is null)
                return null;
            if (segment.Index is not null)
            {
                // The field may be typed by an ALIAS over a container
                // (`type Amounts: List<Status>`), so resolve the container
                // shape before stepping into its element — the same
                // round-9 lesson as the value-side unwrap.
                current = ElementTypeOf(ResolveContainerShape(current));
                if (current is null)
                    return null;
            }
            currentName = current.Name;
        }
        return current;
    }

    /// <summary>
    /// The <c>type parameter → type argument</c> map a generic construction
    /// establishes, or null when there is nothing to substitute (a
    /// non-generic declaration, a bare reference, or an arity mismatch — the
    /// latter is <c>TRULIC2019</c>'s to report, and substituting a partial
    /// map here would invent types the author did not write).
    /// </summary>
    private static Dictionary<string, TypeRef>? BuildTypeSubstitution(
        AstNode declaration, TypeRef written)
    {
        var typeParams = declaration switch
        {
            ShapeDecl shape => shape.TypeParams,
            EntityDecl entity => entity.TypeParams,
            UnionDecl union => union.TypeParams,
            _ => null,
        };
        if (typeParams is null || typeParams.Count == 0 || written.TypeArgs.Count != typeParams.Count)
            return null;

        var map = new Dictionary<string, TypeRef>(typeParams.Count, StringComparer.Ordinal);
        for (var i = 0; i < typeParams.Count; i++)
            map[typeParams[i]] = written.TypeArgs[i];
        return map;
    }

    /// <summary>Applies a type substitution through a declared type, so a
    /// field typed <c>T</c> becomes the concrete argument and one typed
    /// <c>List&lt;T&gt;</c> keeps its shape with the argument substituted.</summary>
    private static TypeRef Substitute(TypeRef type, Dictionary<string, TypeRef>? substitution)
    {
        if (substitution is null)
            return type;
        if (type.TypeArgs.Count == 0)
            return substitution.TryGetValue(type.Name, out var concrete) ? concrete : type;

        var args = new List<TypeRef>(type.TypeArgs.Count);
        var changed = false;
        foreach (var arg in type.TypeArgs)
        {
            var substituted = Substitute(arg, substitution);
            changed |= !ReferenceEquals(substituted, arg);
            args.Add(substituted);
        }
        return changed ? type with { TypeArgs = args } : type;
    }

    /// <summary>
    /// The container a declared type denotes, following alias chains until a
    /// type carrying TYPE ARGUMENTS is reached — so a position typed
    /// <c>Amounts</c> (<c>type Amounts: List&lt;Status&gt;</c>) answers to
    /// <c>List&lt;Status&gt;</c> and its elements to <c>Status</c>. Returns
    /// the input unchanged when the chain reaches no container (the ordinary
    /// union case, where <see cref="ResolveUnionEntry"/> takes over), so this
    /// is purely additive to the union path. TARGET side only, like every
    /// other alias traversal here: a value's qualifier is never followed
    /// through an alias (round 7).
    /// </summary>
    private TypeRef ResolveContainerShape(TypeRef declared)
    {
        var current = declared;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (current.TypeArgs.Count > 0)
                return current;

            var entry = _symbols.ResolveType(current.Name);
            if (entry?.Declaration is TypeAliasDecl alias)
            {
                current = alias.BaseType;
                continue;
            }

            // Not visible locally — the alias may belong to a dependency whose
            // types a selective import hid (round 8's index, which keeps the
            // base TypeRef precisely so a container survives the hop).
            if (entry is null && _allModules is not null)
            {
                _crossModuleIndex ??= BuildCrossModuleIndex(_allModules);
                if (_crossModuleIndex.AliasBases.TryGetValue(current.Name, out var baseRef)
                    && baseRef is not null)
                {
                    current = baseRef;
                    continue;
                }
            }

            return declared;
        }
        return declared;
    }

    /// <summary>The type an INDEX into <paramref name="container"/> yields —
    /// a list's element or a map's value — or null when the type carries no
    /// indexable element type.</summary>
    private static TypeRef? ElementTypeOf(TypeRef container) => container switch
    {
        { Name: "List", TypeArgs.Count: 1 } => container.TypeArgs[0],
        { Name: "Map", TypeArgs.Count: 2 } => container.TypeArgs[1],
        _ => null,
    };

    /// <summary>
    /// The declared type at the end of an assignment path (<c>S</c>, or a deep
    /// <c>A.B</c>) whose root object has type <paramref name="rootTypeName"/>.
    /// Returns the FULL <see cref="TypeRef"/> — container type arguments
    /// included — by preferring the declared <c>FieldDecl.Type</c> of each
    /// segment, so a <c>List&lt;Status&gt;</c> field keeps its element type
    /// (PR #624 review, round 5: resolving to the bare name "List" made every
    /// element position undecidable). A segment whose declaration is not a
    /// visible shape / entity field falls back to the binder's name-only
    /// member index, wrapped as an argument-less <c>TypeRef</c> — the one rule
    /// still applies, and only its container-element half declines there,
    /// because no element type is knowable. Null when a segment does not
    /// resolve at all — that path declines entirely, as before.
    /// </summary>
    private TypeRef? ResolveAssignmentPathType(
        string rootTypeName, IReadOnlyList<string> path, ModuleAnalysis analysis)
    {
        var currentName = rootTypeName;
        TypeRef? current = null;
        foreach (var segment in path)
        {
            var fields = _symbols.ResolveType(currentName)?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => null,
            };
            var declared = fields?.FirstOrDefault(f =>
                string.Equals(f.Name, segment, StringComparison.Ordinal))?.Type;
            if (declared is not null)
            {
                current = declared;
                currentName = declared.Name;
                continue;
            }

            var next = ExpressionTypes.ResolveMember(currentName, segment, analysis);
            if (next is null)
                return null;
            current = TypeRef.Simple(next);
            currentName = next;
        }
        return current;
    }
}
