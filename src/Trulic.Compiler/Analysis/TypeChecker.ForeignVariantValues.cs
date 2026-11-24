using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a variant of one union used as a VALUE where another union's
/// type is required — a <c>with</c>-update field (<c>d with { S: Other.Active }</c>),
/// a <c>return</c> value (explicit, or implicit through any returning
/// trailing expression — <see cref="BlockReturnSemantics.ReturnedExpressions"/>
/// owns that enumeration: body, if-statement branches, statement-match arm
/// blocks), an annotated <c>let</c>, a construction field, a call argument
/// against a union-typed parameter, a variant payload field, a transition
/// arrow's or a fact's own <c>with { … }</c> update, a verification input
/// (function verify arguments, transition verify entry arguments, the facts
/// of a row of facts), an <c>example</c> block field, or a field of a
/// block's <c>init { … }</c> record —
/// including a value that FLOWS there through match arm / if branch / table
/// row results (<c>CheckValueFlow</c>). A variant value only fits
/// its own union, so such a program cannot build; without this check the
/// mismatch would surface as a raw Roslyn
/// CS0029/CS1503 over generated C# the author never wrote. An <c>ErrorDecl</c>
/// (error union) variant in a plain-union position is the same refusal. One
/// located <see cref="DiagnosticCodes.ForeignUnionVariantValue"/> replaces the
/// host error, naming the variant, the union it belongs to, and the required
/// union — the shape TRULIC3004 / TRULIC2098 / TRULIC2006 already use.
/// <para>
/// SCOPE — determine positively, or decline (the #598 rule). Both sides must
/// pin:
/// <list type="bullet">
///   <item>The VALUE must be a union-qualified variant reference
///   (<c>Other.Active</c>, <c>Other.Bumped(1)</c>,
///   <c>Other.Bumped { Amount: 1 }</c>, or the rewriter's
///   <c>Other.Variants.Active</c> spelling) whose qualifier resolves to a
///   union / error declaration that DECLARES the variant, directly or through
///   an alias chain. A bare variant name,
///   a qualifier that is a shape / module / in-scope binding, a
///   variant the named union does not declare (#592's territory), and a value
///   whose own type would have to be INFERRED rather than read — a call
///   result, an indexer read, an arbitrary computed expression — all decline.
///   That last residual is a missing
///   capability: typing an arbitrary expression is
///   <see cref="ExpressionTypes"/>'s job and it returns null for a call, so
///   there is nothing true to say about the value's union.</item>
///   <item>The TARGET's declared type must itself resolve to a union / error
///   entry via <see cref="VariantDomains.DomainOf(SymbolEntry?, SymbolTable)"/> — the same owner the
///   exhaustiveness tier and the pattern twin (TRULIC2098) consult, so all
///   three reason over one variant domain. An ALIAS over a union resolves
///   through its chain to that union: the alias renames the union,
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
        var roots = CodeRootEnumerator.Enumerate(module, _activeAnalysis?.BuiltOver).ToList();
        // A module of pure data declarations lowers no code root AND no
        // paired declaration surface (examples, transitions, verify inputs),
        // so it never pays for the member-typing index.
        // Examples exist on rootless modules (a shape with examples and no
        // executable code), so roots alone must not gate the declaration pass.
        var hasDeclarationSurface = module.Declarations.Any(d =>
            (d is ShapeDecl s && (s.Examples.Count > 0 || s.Transitions is not null))
            || (d is EntityDecl e && (e.Examples.Count > 0 || e.Transitions is not null))
            || d is UnionDecl { Transitions: not null }
            // A claim's rows are read as a verify block's are (RowsOf), so a
            // claim is surface too: an extern verified only by one (#1276).
            || (d is FunctionDecl f && (f.VerifyBlocks.Count > 0 || f.ForallBlocks.Count > 0))
            || (d is TypeAliasDecl a && a.VerifyBlocks.Count > 0));
        if (roots.Count == 0 && !hasDeclarationSurface)
            return;

        _currentModule = module;
        var analysis = _activeAnalysis!;
        var moduleFunctions = RejectionSites.IndexModuleFunctions(module);
        _bareModuleFunctions = moduleFunctions;
        CollectSubjectMembers(module, analysis);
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
            // foreign variant is a raw CS0029 there.
            // Collected by reference (AST records are value-equal; two
            // identical initializers must stay distinct sites) and selected
            // alongside the standard kinds so each site carries the binder's
            // true scope at the initializer.
            //
            // Reference identity would go stale in a root the walk RECONSTRUCTS
            // — `SelfFieldNormalizer.Normalize` rebuilds any root referencing
            // `self` — but no legal program can put an annotated `let` in such a
            // root, and that is measured rather than argued.
            // `ParseBlockInternal` is the only
            // producer of a `Block`, hence the only path to a `LetStatement`,
            // and the code roots reach it from exactly two places: a function
            // body and a match-arm body (plus if-STATEMENT branches nested
            // inside one of those). A retired `projection`'s handler parses one
            // too, but TRULIC2160 drops the declaration before any pass reads
            // it (#744). The roots that
            // can reference `self` — a shape / entity check condition and its
            // rejects expression, a transition arrow's target payload and its
            // `with`-update values — are all EXPRESSION positions, where a block
            // cannot legally appear: a block-bodied arm there is TRULIC2050,
            // and an if-EXPRESSION branch containing a statement is a parse
            // error. Function bodies are their own roots and carry
            // no `self` (`self` in an arrow is TRULIC2002, "not defined").
            // `AnnotatedLetRootReachabilityTests` pins each of those facts, so
            // a grammar change that admits a block into an expression root
            // fails there instead of silently re-opening this gap.
            var annotatedLets = new Dictionary<AstNode, LetStatement>(NodeIdentityComparer.Instance);
            CollectAnnotatedLets(root.Node, annotatedLets);
            var select = annotatedLets.Count == 0
                ? IsValuePositionSite
                : (Func<AstNode, bool>)(n => IsValuePositionSite(n) || annotatedLets.ContainsKey(n));

            foreach (var site in BoundSites.Collect(root, analysis, select))
            {
                _siteBinders = site.Binders;
                if (annotatedLets.TryGetValue(site.Node, out var let))
                {
                    CheckValueAgainst(
                        site.Node,
                        let.TypeAnnotation!,
                        $"the annotated binding '{let.Name}'",
                        site.Scope);
                }
                CheckValueSite(site, owningFunction, analysis, moduleFunctions);
                _siteBinders = null;
            }

            // An IMPLICIT return — the body's trailing expression statement,
            // which EmitBlock lowers to `return …;` — pairs with the declared
            // return type exactly as an explicit `return` does.
            // The flow expansion inside CheckValueAgainst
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

        // Positions the code-root walk cannot see:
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
                        CheckTransitionVerifyInputs(
                            shape.Name, shape.TypeParams, shape.Fields, shape.Transitions, analysis, moduleFunctions);
                    }
                    CheckExampleBlocks(shape, shape.Name, shape.Examples, analysis, moduleFunctions);
                    break;
                case EntityDecl entity:
                    if (entity.Transitions is not null)
                    {
                        CheckTransitionUpdates(entity.Name, entity.Fields, entity.Transitions, analysis);
                        CheckTransitionVerifyInputs(
                            entity.Name, entity.TypeParams, entity.Fields, entity.Transitions, analysis, moduleFunctions);
                    }
                    CheckExampleBlocks(entity, entity.Name, entity.Examples, analysis, moduleFunctions);
                    break;
                case UnionDecl { Transitions: { } unionTransitions } union:
                    CheckTransitionUpdates(union.Name, [], unionTransitions, analysis);
                    CheckTransitionVerifyInputs(union.Name, union.TypeParams, [], unionTransitions, analysis, moduleFunctions);
                    break;
                case FunctionDecl fn:
                    CheckVerifyRowInputs(fn, analysis, moduleFunctions);
                    break;
                case TypeAliasDecl alias:
                    CheckAliasVerifyInputs(alias, analysis, moduleFunctions);
                    break;
            }
        }

        ReportUnresolvedBareVariants(module, analysis);
    }

    /// <summary>
    /// An <c>example</c> block's assignments pair each field with its declared
    /// type — examples lower to the record's full positional constructor, so a
    /// foreign variant here is a raw CS1503 over the generated constructor
    /// call. Example values are closed expressions
    /// (empty scope); each value is also walked so a construction / call /
    /// payload nested inside answers to the same rules. An example of a
    /// generic declaration fills the instantiation its annotation spells
    /// (#700): <c>example One: Box&lt;Uuid&gt;</c> assigns a <c>Uuid</c>, not
    /// a <c>T</c>, by the substitution a spelled construction uses.
    /// </summary>
    private void CheckExampleBlocks(
        AstNode declaration,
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
            var substitution = example.Type is { } spelled && spelled.Name == declName
                ? BuildTypeSubstitution(declaration, spelled)
                : null;
            foreach (var assignment in example.Assignments)
            {
                var fieldType = ResolveAssignmentPathType(
                    declName, assignment.Path, analysis, out var fieldOrigin);
                if (fieldType is not null)
                {
                    var substituted = Substitute(fieldType, substitution);
                    // The type argument is the one the annotation wrote, so it
                    // resolves in this module, as a spelled construction's does.
                    if (!ReferenceEquals(substituted, fieldType))
                        fieldOrigin = _currentModule;
                    CheckValueAgainst(
                        assignment.Value,
                        substituted,
                        $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{declName}'",
                        emptyScope,
                        fieldOrigin);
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
        // A union block's state is the union itself; a shape's is its field.
        var stateType = transitions.TargetField is null
            ? TypeRef.Simple(declName)
            : fields.FirstOrDefault(f => string.Equals(f.Name, transitions.TargetField, StringComparison.Ordinal))?.Type;

        // A block's `init { … }` (#744) initializes the host's fields: the
        // emitted `Initial` is the host's constructor call, so a foreign
        // variant there is a raw CS1503. It reads no field and no parameter.
        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var assignment in transitions.InitRecord ?? [])
        {
            var fieldType = ResolveAssignmentPathType(
                declName, assignment.Path, analysis, out var fieldOrigin);
            if (fieldType is null)
                continue;
            CheckValueAgainst(
                assignment.Value,
                fieldType,
                $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{declName}'",
                closed,
                fieldOrigin);
        }

        // A command sees its parameters; a fact (#744) the name it binds its
        // variant to. Both write the fields the same way.
        UnionDecl? UnionNamed(string union) => _symbols.ResolveType(union)?.Declaration as UnionDecl;
        // A fact's whole binding holds the value its case holds
        // (TransitionPatterns.HeldBy; Codex 4405584912).
        var members = transitions.Entries
            .Select(entry => (Entry: entry, Group: (HandlesGroup?)null, Names: entry.Params.Select(p => (p.Name, Type: p.Type.Name)).ToList()))
            .Concat(transitions.Handles.SelectMany(group => group.Facts.Select(fact => (
                Entry: fact,
                Group: (HandlesGroup?)group,
                Names: fact.Binding is { } binding
                    ? [(binding, TransitionPatterns.HeldBy(group.Union.Name, UnionNamed(group.Union.Name), fact.Name, group.Union).TypeName)]
                    : new List<(string Name, string Type)>()))));
        IReadOnlyList<FieldDecl>? FieldsOf(string type) => _symbols.ResolveType(type)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        };
        foreach (var (entry, group, names) in members)
        {
            var entryScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
            foreach (var (name, type) in names)
                entryScope[name] = type;

            foreach (var arrow in entry.Arrows)
            {
                // The names the fact's head and the arrow's source bind (#744,
                // #1241 D16) shadow the fields on this arrow alone.
                var scope = entryScope;
                if (TransitionPatterns.ArrowScope(entry.HeadPattern, group, arrow.SourcePatterns,
                        transitions.WholeRecord ? null : stateType, UnionNamed, FieldsOf) is { Count: > 0 } bound)
                {
                    scope = new Dictionary<string, string>(entryScope, StringComparer.Ordinal);
                    foreach (var (binder, typeName, _) in bound)
                    {
                        if (typeName is null) scope.Remove(binder);
                        else scope[binder] = typeName;
                    }
                }
                CheckTransitionTargetPayload(arrow, stateType, scope);
                foreach (var update in arrow.WithUpdates)
                {
                    var fieldType = ResolveAssignmentPathType(
                        declName, update.Path, analysis, out var fieldOrigin);
                    if (fieldType is null)
                        continue;
                    CheckValueAgainst(
                        update.Value,
                        fieldType,
                        $"field '{update.Path[update.Path.Count - 1]}' of '{declName}'",
                        scope,
                        fieldOrigin);
                }
            }
        }
    }

    /// <summary>
    /// Every verify-shaped row a function carries, by kind: <c>verify</c>,
    /// <c>verify … forall</c>. A consumer asks here rather than
    /// naming one list, so a fourth row kind reaches this walk when it is
    /// added rather than the day someone notices.
    /// <para>
    /// <c>RowInputTextGateTests.EveryRowKindAFunctionCarries_IsGated</c> reads the
    /// row-bearing block kinds off <see cref="FunctionDecl"/> and fails until each
    /// one is enumerated here.
    /// </para>
    /// </summary>
    /// <para>
    /// Each block comes with the scope its rows are written in: a <c>verify</c>
    /// row is closed, and a forall row sees what its claim binds
    /// (<see cref="ExpressionRootEnumerator.ClaimScope"/>), so a <c>forall</c>
    /// binding shadows a variant of the same name.
    /// </para>
    private static IEnumerable<(IReadOnlyList<VerifyAssertion> Rows, IReadOnlyDictionary<string, string> Scope, string Kind)>
        RowsOf(FunctionDecl fn)
    {
        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in fn.VerifyBlocks) yield return (block.Assertions, closed, "verify");
        foreach (var block in fn.ForallBlocks)
            yield return (block.Assertions,
                ExpressionRootEnumerator.ClaimScope(block.Bindings, fn).Scope, "forall");
    }

    /// <summary>
    /// A function row's INPUTS are the subject application's arguments —
    /// <c>ManifestEmitter</c> splices them verbatim into the generated
    /// <c>Fn(input, …)</c> call, so a foreign variant here was a raw CS1503
    /// over the verify manifest. Each input is checked directly against its
    /// declared parameter type, and then walked (empty scope — inputs are
    /// closed expressions) so a construction / call / payload nested inside an
    /// input answers to the same rules as one in a body. Verify BODIES are not
    /// code roots (#600); this covers only the structured input surface.
    /// <para>
    /// EVERY row kind, not only <c>verify</c>. A
    /// <c>verify … forall</c> row binds their tuple into the same slots through the
    /// same slots (<see cref="Binding.TypedModule.RowSlotsOf"/>, which
    /// <c>SmtEncoder.EncodeAssertion</c> also binds from), so a walk over
    /// <c>VerifyBlocks</c> alone left those two ungated — and a claim row is
    /// never emitted, so Roslyn did not catch them either (routed from #853).
    /// A claim row's <c>forall</c> binding is in its scope, so a value rooted at
    /// one is declined, the conservative direction for a rule that cannot be
    /// suppressed.
    /// </para>
    /// </summary>
    private void CheckVerifyRowInputs(
        FunctionDecl fn,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        foreach (var (assertions, emptyScope, rowKind) in RowsOf(fn))
        {
            foreach (var assertion in assertions)
            {
                foreach (var slot in DeclaredRowSlots(assertion, analysis))
                {
                    var what = slot.Kind == RowSlotKind.Capability ? "capability" : "parameter";
                    CheckValueAgainst(
                        slot.Input,
                        slot.Declared!,
                        $"{what} '{slot.Name}' of function '{fn.Name}'",
                        emptyScope);
                }

                // The EXPECTED value answers to the function's success type:
                // `ManifestEmitter` lowers it into `var __expected = …` through
                // the same `ExpressionEmitter.EmitCoerced` as a return. Reading
                // only the INPUTS left that position uncovered, which is the
                // blindness `ExpressionRootEnumerator` documents — and an
                // `Instant` literal in a verify row is the position #724 calls
                // the worse half of the defect.
                //
                // ONLY the literal-text rule runs here. TRULIC2099 DECLINES on
                // this side deliberately and by measurement (see
                // `VerifyExpectationSide_ForeignVariant_Declines_WithEvidence`):
                // a foreign variant lowers to object equality, COMPILES, and
                // fails the row at run time, which is the verification tier's
                // own vocabulary rather than a Roslyn error for that rule to
                // replace. The instant rule has the opposite remit — nothing
                // downstream reports a machine-dependent literal at all — so the
                // two rules answer this position differently on purpose.
                if (assertion.Expected.EqualityValue is { } expected)
                {
                    CheckValueFlow(
                        expected,
                        ExternContracts.GetSuccessType(fn),
                        $"the expected value of a {rowKind} row on function '{fn.Name}'",
                        emptyScope,
                        boundNames: null,
                        origin: null,
                        unionRule: false);
                }
                CheckExpectationValues(
                    assertion.Expected, ExternContracts.GetSuccessType(fn), $"function '{fn.Name}'",
                    analysis, moduleFunctions, equalityValueChecked: true,
                    ExternContracts.GetEffectiveRejects(fn)?.Name, emptyScope, rowKind, subject: fn);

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

    private void CheckAliasVerifyInputs(
        TypeAliasDecl alias,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        var emptyScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var baseType = alias.BaseType;
        foreach (var assertion in alias.VerifyBlocks.SelectMany(b => b.Assertions))
        {
            foreach (var slot in DeclaredRowSlots(assertion, analysis))
                CheckValueAgainst(
                    slot.Input, slot.Declared!,
                    $"input of type alias '{alias.Name}'", emptyScope);

            if (assertion.Expected.EqualityValue is { } expected)
                CheckValueFlow(
                    expected, baseType,
                    $"the expected value of a verify row on type alias '{alias.Name}'",
                    emptyScope, boundNames: null, origin: null, unionRule: false);
            CheckExpectationValues(
                assertion.Expected, baseType, $"type alias '{alias.Name}'",
                analysis, moduleFunctions, equalityValueChecked: true);

            foreach (var input in assertion.Inputs)
                foreach (var site in BoundSites.Collect(
                    input, emptyScope, analysis, [], IsValuePositionSite))
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
        }
    }

    /// <summary>The slots the typing pass bound a row's inputs to that
    /// declare a type (<see cref="Binding.TypedModule.RowSlotsOf"/>).</summary>
    private static IEnumerable<RowSlot> DeclaredRowSlots(VerifyAssertion assertion, ModuleAnalysis analysis) =>
        analysis.Typed.RowSlotsOf(assertion).Where(slot => slot.Declared is not null);

    /// <summary>Names the slot a transition row's input binds into, for the
    /// sentence a refusal completes. The receiver is not a parameter of
    /// anything — the entry declares no such name — so it is named as the
    /// subject it is.</summary>
    private static string TransitionSlotPosition(
        RowSlot slot, string entryName, string declName) => slot.Kind switch
    {
        RowSlotKind.Receiver => $"the subject '{declName}' of transition '{entryName}'",
        RowSlotKind.Capability => $"capability '{slot.Name}' of transition '{entryName}'",
        _ => $"parameter '{slot.Name}' of transition '{entryName}'",
    };

    /// <summary>
    /// A transition verify row is a call of the transition entry:
    /// <c>Go(Doc.Start, arg, …)</c>, where positional argument 0 is the shape
    /// instance and arguments 1..N pair with the ENTRY's declared parameters
    /// (later positionals and named assignments are capabilities — never
    /// union-typed). <c>ManifestEmitter.EmitTransitionRunBody</c> splices each
    /// argument into the typed transition call, so a foreign variant here is
    /// a raw CS1503 over the verify manifest.
    /// </summary>
    private void CheckTransitionVerifyInputs(
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (transitions.VerifyBlocks.Count == 0 && transitions.ForallBlocks.Count == 0)
            return;

        // A claim row (#744) sees what its claim binds, as a function's does.
        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        var host = TypeRef.Simple(declName);
        var blocks = transitions.VerifyBlocks
            .Select(block => (block.Assertions, Scope: (IReadOnlyDictionary<string, string>)closed))
            .Concat(transitions.ForallBlocks.Select(block => (
                block.Assertions,
                Scope: (IReadOnlyDictionary<string, string>)TransitionClaims.Scope(block, transitions, host).Scope)));
        foreach (var (assertions, emptyScope) in blocks)
        {
            foreach (var assertion in assertions)
            {
                // The head is call-SHAPED and is not a call: resolving its
                // target by name and pairing by arity answers about a
                // declaration the row never names. The typing pass binds the
                // receiver-first alignment behind it and the table holds it,
                // so a second copy here could not drift from what the emitter
                // lowers.
                if (assertion.TransitionHead() is not { } call)
                {
                    CheckFactRow(declName, typeParams, fields, transitions, assertion, analysis, moduleFunctions);
                    continue;
                }
                var entryName = ((IdentifierExpr)call.Target).Name;

                foreach (var slot in DeclaredRowSlots(assertion, analysis))
                {
                    // Every slot, named by what it is. Filtering to declared
                    // parameters was written for the foreign-variant rule — a
                    // capability is never union-typed — and it silenced the
                    // literal-TEXT rule this walk also carries, which is the
                    // one refusal standing between a zoneless literal and an
                    // `Instant` slot that reads it as UTC.
                    CheckValueAgainst(
                        slot.Input,
                        slot.Declared!,
                        TransitionSlotPosition(slot, entryName, declName),
                        emptyScope);
                }

                // Nested constructions / calls / payloads inside any argument
                // answer to the same rules (closed expressions, empty scope).
                foreach (var site in BoundSites.Collect(call, emptyScope, analysis, [], IsValuePositionSite))
                {
                    if (ReferenceEquals(site.Node, call))
                        continue; // the entry call itself is not a function/variant call
                    CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
                }

                var expectedChecked = CheckTransitionExpectedValue(declName, typeParams, assertion, emptyScope, analysis);
                var error = TransitionRejections.BlockError(transitions, analysis);
                CheckExpectationValues(
                    assertion.Expected, TypeRef.Simple(declName), $"'{declName}'",
                    analysis, moduleFunctions, equalityValueChecked: expectedChecked,
                    error?.Name, patternItemsChecked: expectedChecked,
                    rejectsChannels: error is null ? null : RejectionHeads.SingleChannel(error));
            }
        }
    }

    /// <summary>
    /// A row of facts (#744) folds its sequence through the block's
    /// <c>Replay</c>, whose events are the handled union's: each fact is
    /// spliced into that typed sequence, so a foreign variant there is a raw
    /// CS1503 over the verify manifest, as a projection's event list was.
    /// The state a row names to fold from (<c>from …</c>) is the block's
    /// state, read into the same <c>Replay</c>, so a variant of another union
    /// there is refused as it is at a transition row's subject.
    /// </summary>
    private void CheckFactRow(
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        VerifyAssertion assertion,
        ModuleAnalysis analysis,
        Dictionary<string, FunctionDecl> moduleFunctions)
    {
        if (TransitionFacts.SequenceOf(assertion) is not { } sequence)
            return;
        var closed = new Dictionary<string, string>(StringComparer.Ordinal);
        if (TransitionFacts.FromStateOf(assertion) is { } from
            && TransitionFacts.FromStateType(declName, fields, transitions) is { } state)
            CheckValueAgainst(from, state, TransitionFacts.FromStatePosition(declName), closed);
        var expectedChecked = CheckTransitionExpectedValue(declName, typeParams, assertion, closed, analysis);
        if (TransitionFacts.GroupOf(transitions, sequence, analysis, TransitionFacts.UnionsIn(analysis)) is not { } group)
            return;
        var error = TransitionRejections.FactError(group, analysis);
        CheckExpectationValues(
            assertion.Expected, TypeRef.Simple(declName), $"'{declName}'",
            analysis, moduleFunctions, equalityValueChecked: expectedChecked,
            error?.Name, patternItemsChecked: expectedChecked,
            rejectsChannels: error is null ? null : RejectionHeads.SingleChannel(error));
        foreach (var fact in sequence.Elements)
        {
            CheckValueAgainst(fact, group.Union, $"the row of facts of '{declName}'", closed);
            foreach (var site in BoundSites.Collect(fact, closed, analysis, [], IsValuePositionSite))
                CheckValueSite(site, owningFunction: null, analysis, moduleFunctions);
        }
    }

    /// <summary>
    /// A transition row's expected value (<c>== value</c>) against the row's
    /// result (<see cref="TransitionFacts.ExpectedValueType"/>), and each
    /// field an <c>is { Field: value }</c> pattern names against that field's
    /// type, with every rule a value flow answers to, the foreign-variant rule
    /// among them.
    /// A function row's expected value keeps that rule's measured decline
    /// (<see cref="CheckVerifyRowInputs"/>): there a foreign variant lowers to
    /// an object equality the verification tier fails at run time. A
    /// transition row's is lowered at the union's slot where the union holds
    /// type cases, which the host refuses (TRULIC0001), and elsewhere to an
    /// equality of a record or union with a value that can never be one, so
    /// the row could only ever fail: the build refuses it here instead (#744).
    /// Returns whether the values were checked, so the bare-variant pass does
    /// not check them a second time.
    /// </summary>
    private bool CheckTransitionExpectedValue(
        string declName, IReadOnlyList<string> typeParams, VerifyAssertion assertion,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (TransitionFacts.ExpectedValueType(declName, typeParams) is not { } result)
            return false;
        if (assertion.Expected.EqualityValue is { } expected)
            CheckValueAgainst(expected, result, TransitionFacts.ExpectedValuePosition(declName), scope);
        foreach (var item in assertion.Expected.PatternItems ?? [])
            if (item.Field is { } field
                && ResolveAssignmentPathType(result.Name, field.Path, analysis, out var fieldOrigin) is { } fieldType)
                CheckValueAgainst(
                    field.Value, fieldType,
                    $"field '{field.Path[^1]}' of {TransitionFacts.ExpectedValuePosition(declName)}",
                    scope, fieldOrigin);
        return true;
    }

    /// <summary>The node kinds that PLACE a value against a declared type:
    /// <c>return</c>, <c>with</c>-update, construction, and calls (function
    /// arguments and positional variant payloads).</summary>
    private static bool IsValuePositionSite(AstNode node) =>
        node is ReturnStatement or WithExpr or ConstructExpr or CallExpr
            or BinaryExpr { Operator: "==" or "!=" };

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
                var baseType = ExpressionTypes.TypeNameOf(with.Base, site.Scope, analysis);
                if (baseType is null)
                    return;
                foreach (var assignment in with.Assignments)
                {
                    switch (assignment)
                    {
                        case FieldAssignment plain:
                        {
                            var fieldType = ResolveAssignmentPathType(
                                baseType, plain.Path, analysis, out var fieldOrigin);
                            if (fieldType is null)
                                continue;
                            CheckValueAgainst(
                                plain.Value,
                                fieldType,
                                $"field '{plain.Path[plain.Path.Count - 1]}' of '{baseType}'",
                                site.Scope,
                                fieldOrigin);
                            break;
                        }

                        // An INDEXED path (`Items[0]: …`, `Inners[0].S: …`)
                        // writes through the collection: the emitter lowers it
                        // to `.SetItem(index, value)` / `.UpdateItem(index, …)`
                        // (ExpressionEmitter.EmitIndexedSegments), so the value
                        // answers to the ELEMENT type at the end of the path.
                        case IndexedFieldAssignment indexed:
                        {
                            var targetType = ResolveIndexedPathType(
                                baseType, indexed.Segments, analysis, out var elementOrigin);
                            if (targetType is null)
                                continue;
                            var last = indexed.Segments[indexed.Segments.Count - 1];
                            var where = last.Index is not null
                                ? $"the element type of field '{last.FieldName}' of '{baseType}'"
                                : $"field '{last.FieldName}' of '{baseType}'";
                            CheckValueAgainst(indexed.Value, targetType, where, site.Scope, elementOrigin);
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
                CheckIntrinsicArguments(site, analysis);
                break;

            case BinaryExpr comparison:
                CheckComparisonOperand(comparison.Left, comparison.Right, site, analysis);
                CheckComparisonOperand(comparison.Right, comparison.Left, site, analysis);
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
        var typeEntry = ResolveTypeEntry(typeName);
        var declaration = typeEntry?.Declaration;
        if (declaration is ShapeDecl or EntityDecl)
        {
            // A GENERIC construction instantiates its type parameters:
            // `Box<Status> { Value: … }` assigns a `Status`, not a `T`, and
            // the emitted C# builds `Box<Status>`.
            // Substitution uses the type arguments the author WROTE at this
            // construction, so it is positively determined; a construction
            // with no arguments (or an arity mismatch, TRULIC2019's business)
            // substitutes nothing.
            var substitution = BuildTypeSubstitution(declaration, construct.Type);
            foreach (var assignment in construct.Assignments)
            {
                var fieldType = ResolveAssignmentPathType(
                    typeName, assignment.Path, analysis, out var fieldOrigin);
                if (fieldType is null)
                    continue;
                var substituted = Substitute(fieldType, substitution);
                // A SUBSTITUTED field type is no longer the dependency's
                // vocabulary: the type argument is the one the author wrote at
                // THIS construction, so it resolves here.
                if (!ReferenceEquals(substituted, fieldType))
                    fieldOrigin = _currentModule;
                CheckValueAgainst(
                    assignment.Value,
                    substituted,
                    $"field '{assignment.Path[assignment.Path.Count - 1]}' of '{typeName}'",
                    scope,
                    fieldOrigin);
            }
            return;
        }

        // Union-qualified named-record variant construction. The owner comes
        // from the same extractor the pattern twin uses, so both spellings
        // (`Union.Variant`, `Union.Variants.Variant`) resolve identically.
        var ownerName = ExpressionTypes.PatternOwnerSpelling(construct, analysis);
        var variantName = MatchArmSubsumption.VariantName(construct);
        if (ownerName is null || variantName is null)
            return;
        var owner = ResolveValueOwner(ownerName, out var ownerOrigin);
        var variant = owner?.Variant(variantName);
        if (owner is null || variant is null)
            return;
        if (owner.IsEnum)
        {
            ReportEnumMemberApplied(owner.Name, variantName, "a record", construct.Location);
            return;
        }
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
                scope,
                ownerOrigin);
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
            // A subject application fills the slots a row's inputs fill: the
            // parameters, then the capabilities in `using` order. Its
            // arguments are inputs, so every rule judges them, on the expected
            // side of a row too.
            case ItExpr when analysis.Typed.SymbolOf(call.Target) is Binding.Symbol.Declaration subject
                             && analysis.FunctionsByName.TryGetValue(subject.Name, out var underTest):
                WithRules(ValueRules.All, () =>
                {
                    for (var i = 0; i < call.Arguments.Count; i++)
                        if (Binding.Typer.PositionalRowSlot(underTest, i) is ({ } type, var slotName, var kind))
                            CheckValueAgainst(
                                call.Arguments[i], type,
                                Binding.RowSlot.SourceIn(kind, slotName, $"function '{underTest.Name}'"), scope);
                });
                return;
            default:
                return;
        }

        var callee = ResolveCalleeEntry(qualifier, name, moduleFunctions, out var calleeModule);
        if (callee is not null)
        {
            // The callee's parameter types are written in ITS module — resolve
            // them through that module's import closure, not this one's.
            var calleeOrigin = ModuleNamed(calleeModule);
            var count = Math.Min(call.Arguments.Count, callee.Params.Count);
            for (var i = 0; i < count; i++)
            {
                CheckValueAgainst(
                    call.Arguments[i],
                    callee.Params[i].Type,
                    $"parameter '{callee.Params[i].Name}' of function '{callee.Name}'",
                    scope,
                    calleeOrigin);
            }
            return;
        }

        // Positional variant payload: `Union.Variant(arg, …)`. A target whose
        // root segment is an in-scope binding is a VALUE path (a member call on
        // a local), not a variant reference — decline before attributing an
        // owner.
        var ownerName = ExpressionTypes.PatternOwnerSpelling(call, analysis);
        var variantName = MatchArmSubsumption.VariantName(call);
        if (ownerName is null || variantName is null || RootIsInScope(call.Target, scope))
            return;
        var owner = ResolveValueOwner(ownerName, out var ownerOrigin);
        var variant = owner?.Variant(variantName);
        if (owner is null || variant is null)
            return;
        if (owner.IsEnum)
        {
            ReportEnumMemberApplied(owner.Name, variantName, "a call", call.Location);
            return;
        }
        var payloadCount = Math.Min(call.Arguments.Count, variant.Fields.Count);
        for (var i = 0; i < payloadCount; i++)
        {
            CheckValueAgainst(
                call.Arguments[i],
                variant.Fields[i].Type,
                $"payload field '{variant.Fields[i].Name}' of variant '{owner.Name}.{variant.Name}'",
                scope,
                ownerOrigin);
        }
    }

    /// <summary>
    /// Pair a value expression with the position's declared type. The value is
    /// first EXPANDED through the result-flow constructs — <c>match</c> arm
    /// bodies, <c>if</c>-expression branches, <c>table</c> row results, and
    /// block trailing expressions per <see cref="BlockReturnSemantics"/> — so a
    /// variant reference that flows to the position through one of them
    /// answers to the same rule as one placed directly, so
    /// <c>return table (…) { (…) =&gt; Other.Nix }</c> cannot leak a raw
    /// CS0029. Names bound along the way (arm payload binders, table-row
    /// destructuring binders, block <c>let</c>s) join the decline set: this
    /// walk never TYPES those bindings — it only refuses to judge a leaf
    /// rooted at one, so the binder's scoping rules are declined-around, never
    /// re-derived. Explicit <c>return</c> / <c>reject</c> statements inside
    /// arm blocks are separate walk sites and are not expanded here.
    /// </summary>
    /// <param name="origin">The module whose vocabulary
    /// <paramref name="requiredType"/> is written in — the declaring module of
    /// the callee / shape / union the type was read off. Null (and the module
    /// being checked) both mean "resolve locally"; see
    /// <see cref="ResolveUnionEntry"/>.</param>
    private void CheckValueAgainst(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
        ModuleDecl? origin = null) =>
        CheckValueFlow(value, requiredType, position, scope, boundNames: null, origin);

    /// <param name="unionRule">
    /// Whether the foreign-variant refusal (TRULIC2099) runs at the leaves, as
    /// well as the rules that answer for any declared type. False at the one
    /// position where that rule declines on purpose — a verify row's EXPECTED
    /// value — so a documented decline is not reversed by a caller that wanted
    /// a different rule.
    /// </param>
    private void CheckValueFlow(
        AstNode value,
        TypeRef requiredType,
        string position,
        IReadOnlyDictionary<string, string> scope,
        HashSet<string>? boundNames,
        ModuleDecl? origin,
        bool unionRule = true)
    {
        switch (value)
        {
            // A match arm's expression body parses wrapped in an ExprStatement.
            case ExprStatement exprStatement:
                CheckValueFlow(exprStatement.Expression, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            case MatchExpr match:
                foreach (var arm in match.Arms)
                {
                    HashSet<string>? armBound = null;
                    foreach (var bound in ExpressionTypes.ArmBoundNames(match, arm))
                    {
                        armBound ??= CopyBound(boundNames);
                        armBound.Add(bound);
                    }
                    CheckValueFlow(arm.Body, requiredType, position, scope, armBound ?? boundNames, origin, unionRule);
                }
                return;

            case IfExpr ifExpr:
                CheckValueFlow(ifExpr.ThenBranch, requiredType, position, scope, boundNames, origin, unionRule);
                CheckValueFlow(ifExpr.ElseBranch, requiredType, position, scope, boundNames, origin, unionRule);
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
                    CheckValueFlow(row.Result, requiredType, position, scope, rowBound ?? boundNames, origin, unionRule);
                }
                return;

            case Block block:
            {
                // The OWNER enumerates every expression the block returns —
                // trailing expressions, if-STATEMENT branch blocks, and
                // statement-position match arm blocks included — with the
                // arms and lets crossed, whose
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
                    foreach (var crossed in returned.ArmsCrossed)
                    {
                        foreach (var bound in ExpressionTypes.ArmBoundNames(crossed.Match, crossed.Arm))
                        {
                            if (ReferenceEquals(merged, boundNames))
                                merged = CopyBound(boundNames);
                            merged!.Add(bound);
                        }
                    }
                    CheckValueFlow(returned.Expr, requiredType, position, scope, merged, origin, unionRule);
                }
                return;
            }

            // `xs.fold(seed, f)` is the seed's type (the policy's FoldSeed
            // result), so the seed fills the position the fold's result fills.
            case CallExpr { Target: MemberAccessExpr member } call
                when FoldSeedArgument(member.MemberName, call) is { } seed:
                CheckValueFlow(seed, requiredType, position, scope, boundNames, origin, unionRule);
                return;

            // Explicit control-flow statements in arm bodies are separate walk
            // sites (a `return` pairs with the function's return type there);
            // a lambda's body does not flow to the enclosing position.
            case ReturnStatement or RejectStatement or LambdaExpr:
                return;

            default:
                CheckLeafValue(value, requiredType, position, scope, boundNames, origin, unionRule);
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
        HashSet<string>? boundNames,
        ModuleDecl? origin,
        bool unionRule = true)
    {
        // A position may be typed by an ALIAS over a container
        // (`type Amounts: List<Status>`), in which case the container shape —
        // and the element type the value answers to — is one or more hops away.
        // An element unwrap keyed on the literal name would never reach an
        // alias whose chain ends in a CONTAINER.
        requiredType = ResolveContainerShape(requiredType, origin);

        if (_rules != ValueRules.BareOnly)
            CheckScalarLiteralText(value, requiredType, position, origin);

        // CONTAINER ELEMENT POSITIONS. The emitter
        // COERCES a literal into its declared ELEMENT type — `EmitCoerced`
        // lowers `[…]` against `List<T>` to `TrulicList.Of<T>(…)` and
        // `Some(x)` against `Option<T>` to `Option.Some<T>(…)` — so an
        // element answers to T, not to the container, and a foreign variant
        // there is a raw CS1503 / CS0029. Recursing through
        // <see cref="CheckValueFlow"/> (not straight to the leaf) means an
        // element reached through a match arm / if branch / table row is
        // covered too, and a nested container (`List<List<T>>`) unwraps one
        // level per recursion.
        //
        // The emitter's coercion table is enumerated exhaustively here — its
        // other rows carry no union element type and are declined by
        // construction: a string literal into Uuid/Instant/LocalDateTime/Date/Time
        // and an untyped `None` into `default(T)` place no variant; a list
        // literal into `Bytes` lowers to `byte[]`, whose element type is never
        // a union. `Map` has no literal form to coerce. `EmitterCoercionTable`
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
                            scope, boundNames, origin);
                    }
                    return;
                case SomeExpr someValue when string.Equals(requiredType.Name, "Option", StringComparison.Ordinal):
                    CheckValueFlow(
                        someValue.Value, requiredType.TypeArgs[0], $"the element type of {position}",
                        scope, boundNames, origin);
                    return;
            }
        }

        if (BareVariantSpelling(value) is { } bareName
            && BareVariantOwners(value, bareName, scope, boundNames) is { } bareOwners)
        {
            JudgeBareVariant(value, bareName, bareOwners, requiredType, position, scope, boundNames, origin);
            return;
        }

        if (!unionRule || _rules != ValueRules.All)
            return;

        var required = ResolveUnionEntry(requiredType.Name, origin);
        if (required is null)
            return;

        var variantName = MatchArmSubsumption.VariantName(value);
        // A bare name has no owner extractable (PatternUnionOwner yields null),
        // so unqualified values decline here — positively determined only.
        var ownerName = ExpressionTypes.PatternOwnerSpelling(value, _activeAnalysis);
        if (variantName is null || ownerName is null)
            return;
        // A dotted path rooted at an in-scope binding (`d.S`) — or at a name
        // bound along the flow expansion (an arm payload binder, a block let)
        // — is a member access on a value, not a variant reference, even when
        // a same-named union exists.
        if (RootDeclines(value, scope, boundNames))
            return;
        var owner = ResolveValueOwner(ownerName);
        if (owner is null)
        {
            ReportOwnerOfAnotherKind(value, ownerName, variantName, required, position);
            return;
        }
        if (!owner.Declares(variantName))
        {
            if (!owner.SameAs(required))
                ReportOwnerOfAnotherKind(value, ownerName, variantName, required, position, owner);
            return;
        }
        // NOMINAL IDENTITY IS NOT ENOUGH. Once the
        // target resolves in its DECLARING module, the two sides can name
        // different declarations that share a name — a consumer's own `Status`
        // and a dependency's hidden `Status` — and comparing names alone
        // equates them, so `Take(Status.Draft)` would pass analysis and emit
        // CS1503. `SameAs` compares declaring module + name, the identity the
        // shared owner carries.
        if (owner.SameAs(required))
            return;
        // A variant of a union the required union lists as a type case fills
        // that case as it is (#1241, D8): `Wrap(Status)` takes `Status.Draft`.
        if (_activeAnalysis?.Typed.ConversionAt(value) is Binding.Conversion.ToCase
            || required.TypeCaseOf(owner.Name) is not null)
            return;

        ReportForeignVariant(value, variantName, [owner], required, position);
    }

    /// <summary>
    /// The TRULIC2099 refusal: <paramref name="variantName"/> belongs to
    /// <paramref name="owners"/> (one for a qualified value; every visible union
    /// that declares a bare one), and <paramref name="required"/> does not
    /// declare it.
    /// </summary>
    private void ReportForeignVariant(
        AstNode value,
        string variantName,
        List<VariantDomain> owners,
        VariantDomain required,
        string position) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForeignUnionVariantValue,
            ForeignVariantMessage(variantName, owners, required, position,
                required.Declares(variantName) ? _activeAnalysis?.ModuleAliasRemedy(value, required.Name, variantName) : null),
            DiagnosticSeverity.Error,
            value.Location));

    /// <summary>
    /// The TRULIC2099 refusal of <c>Status.Full(s)</c> where the required union
    /// declares <c>Full</c> but the bare owner <c>Status</c> names another
    /// declaration visible here that has no such case: a shape, entity, trait
    /// or alias over no union, or a union or enum (<paramref name="union"/>)
    /// that does not declare it. The value cannot be the required union's.
    /// Where the required union does not declare the case either, nothing is
    /// said (#592).
    /// </summary>
    private void ReportOwnerOfAnotherKind(
        AstNode value, string ownerName, string variantName, VariantDomain required, string position,
        VariantDomain? union = null)
    {
        if (ownerName.IndexOf('.') >= 0
            || !required.Declares(variantName)
            || ResolveTypeEntry(ownerName) is not { } entry)
            return;
        var kind = union is not null
            ? entry.Declaration is TypeAliasDecl ? "alias" : union.IsEnum ? "enum" : entry.Declaration is ErrorDecl ? "error" : "union"
            : entry.Declaration switch
            {
                ShapeDecl => "shape",
                EntityDecl => "entity",
                TraitDecl => "trait",
                TypeAliasDecl => "alias",
                _ => null,
            };
        // An example of that name is a value of the declaration where it is
        // read whole; applied, as `Status.Full(s)` or `Status.Full { … }`, it
        // names no case. A rejection of the declaration's own checks is a name
        // it does carry.
        var applied = value is CallExpr or ConstructExpr;
        if (kind is null
            || !applied && entry.Declaration is ShapeDecl { Examples: var shapeExamples } && shapeExamples.Any(e => e.Name == variantName)
            || !applied && entry.Declaration is EntityDecl { Examples: var entityExamples } && entityExamples.Any(e => e.Name == variantName)
            || _activeAnalysis?.DomainsOfModule(entry.ModuleName)?.AliasRejectionsOf(ownerName)?.Declares(variantName) == true)
            return;
        var requiredLabel = required.DeclaringModule is { } module ? $"{module}.{required.Name}" : required.Name;
        var lacks = union is null ? ""
            : entry.Declaration is TypeAliasDecl
                ? $" over the {(union.IsEnum ? "enum" : "union")} '{union.DeclaringModule}.{union.Name}', which declares no '{variantName}'"
                : $", which declares no '{variantName}'";
        var remedy = string.Equals(entry.ModuleName, _currentModule?.Name, StringComparison.Ordinal)
            ? $"or rename the local {kind}"
            : $"or leave '{ownerName}' out of the import of '{entry.ModuleName}'";
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForeignUnionVariantValue,
            $"Value '{ownerName}.{variantName}' names '{ownerName}', which here is the {kind} " +
            $"'{entry.ModuleName}.{ownerName}'{lacks}, not '{requiredLabel}' — the declared union of {position}. " +
            $"Write the case through an import of '{required.DeclaringModule ?? required.Name}' that reaches " +
            $"'{required.Name}', {remedy}.",
            DiagnosticSeverity.Error,
            value.Location));
    }

    /// <summary>The TRULIC2099 message. Two DIFFERENT unions that share a name
    /// — two owners, or an owner and the required union — are qualified by
    /// module, or the message reads "a variant of 'Other' and 'Other'" or "of
    /// 'Status', not of 'Status'" and names no fix the author can act
    /// on.</summary>
    internal static string ForeignVariantMessage(
        string variantName, List<VariantDomain> owners, VariantDomain required, string position,
        string? moduleAliasRemedy = null)
    {
        var nameCollision = owners.Any(o => string.Equals(o.Name, required.Name, StringComparison.Ordinal));
        var labels = OwnerLabels([.. owners, required]);
        var ownerLabel = string.Join(" and ", labels.Take(owners.Count).Select(l => $"'{l}'"));
        var requiredLabel = labels[^1];

        // The required union may declare a SAME-NAMED variant (the #612 repro:
        // both unions declare `Active`), in which case re-qualifying is the
        // fix; otherwise the author needs a variant the required union has.
        // Under a name collision re-qualifying cannot help — the spelling is
        // already right and the declaration is wrong.
        var fix = nameCollision
            ? $"they are different declarations that share a name — the value must come from " +
              $"'{requiredLabel}'"
            : required.Declares(variantName)
                ? $"qualify it with '{required.Name}'"
                : $"use a variant of '{required.Name}'";
        return $"Value '{variantName}' is a variant of {ownerLabel}, not of '{requiredLabel}' — the declared " +
            $"union of {position}. The value can never be a '{requiredLabel}'"
            + (moduleAliasRemedy is not null ? $". {moduleAliasRemedy}." : $"; {fix}.");
    }

    /// <summary>
    /// The union / error domain a type NAME denotes, or null when it is not
    /// one. Resolution routes through <see cref="VariantDomains.DomainOf(SymbolEntry?, SymbolTable)"/>
    /// — the single owner of "type entry → variant domain" (#613) — so the
    /// effective variants (with the extern faults)
    /// are the same set the exhaustiveness tier and TRULIC2098 see.
    /// <c>includeErrorTypes</c> admits an <c>ErrorDecl</c> or built-in error
    /// name on either side.
    /// <para>
    /// An ALIAS over a union resolves through its chain to the union it
    /// renames. A value position typed by
    /// <c>type StatusAlias: Status</c> accepts exactly <c>Status</c>'s
    /// variants — verified: the same-union spelling compiles clean, the
    /// foreign one is a raw CS0029 — so declining here would leave a real leak.
    /// The pattern twin (TRULIC2098) resolves alias chains too, so the two
    /// sides agree. The walk itself is
    /// <see cref="VariantDomains.ResolveThroughAliases"/> — one owner, and
    /// termination there is CYCLE DETECTION with no depth cap, so a cyclic
    /// alias chain terminates instead of hanging and an acyclic one of any
    /// length still resolves.
    /// </para>
    /// </summary>
    private VariantDomain? ResolveUnionEntry(string typeName, ModuleDecl? origin)
    {
        // A type name written in a DEPENDENCY's declaration means whatever that
        // module's import closure says it means. Resolving it in the consumer's
        // scope is wrong in both directions:
        // it misses a name a selective import hid, and a
        // global name-only fallback misses it AGAIN as soon as any other
        // module in the analysis set declares the same name, because a
        // name-only index cannot say which declaration the dependency meant.
        // The declaring module is not a guess: it comes from the resolved
        // declaration itself (the callee's symbol entry, the field's owning
        // shape), so resolution happens where the name was written and the
        // question never becomes ambiguous.
        if (origin is not null && !ReferenceEquals(origin, _currentModule))
            return ResolveUnionInOrigin(typeName, origin);

        // A name that does not resolve locally — or resolves to something that
        // is not a union (a shape, an entity, a built-in) — has its answer
        // HERE, because `origin` already said this module is where the type was
        // written. Reaching outside for a same-named union in an unrelated
        // module would produce a false refusal naming a union the author never
        // mentioned. The walk stops on a null alias
        // base, which is exactly that.
        return VariantDomains.ResolveThroughAliases<VariantDomain>(
            typeName,
            _currentModule?.Name,
            // Hop 0 resolves in THIS module; later hops resolve where the alias
            // was written, so a base union the consumer never imported is still
            // reached (the alias renames it, and its internals are not the
            // consumer's import list's business).
            stepAtHome: name =>
            {
                var entry = ResolveTypeEntry(name, includeErrorTypes: true);
                var domain = VariantDomains.DomainOf(entry, _symbols);
                if (domain is not null)
                    return (domain, null, null);
                return entry?.Declaration is TypeAliasDecl alias
                    ? (null, alias.BaseType, entry.ModuleName)
                    : (null, null, null);
            },
            stepInDeclaringModule: ResolveUnionStepInOrigin,
            out _);
    }

    /// <summary>
    /// The domain <paramref name="typeName"/> denotes inside
    /// <paramref name="origin"/>'s own scope — its declarations plus its direct
    /// imports, selective import lists honoured. Alias chains are followed in
    /// that same scope, so a parameter declared through an alias private to the
    /// dependency (<c>type SA: Status</c>) still reaches its union.
    /// </summary>
    private VariantDomain? ResolveUnionInOrigin(string typeName, ModuleDecl origin)
    {
        return VariantDomains.ResolveThroughAliases<VariantDomain>(
            typeName,
            origin.Name,
            stepAtHome: name => StepInOrigin(name, origin),
            stepInDeclaringModule: ResolveUnionStepInOrigin,
            out _);
    }

    /// <summary>One hop of the alias walk inside <paramref name="origin"/>'s
    /// own scope, reporting the alias's declaring module so the walk continues
    /// there.</summary>
    private (VariantDomain? Domain, TypeRef? AliasBase, string? DeclaringModule) StepInOrigin(
        string name, ModuleDecl origin)
    {
        var scope = OriginScopeOf(origin);
        if (scope.LookupDomain(name) is { } domain)
            return (domain, null, null);
        var alias = scope.LookupAlias(name);
        return alias is null ? (null, null, null) : (null, alias.Value.Base, alias.Value.DeclaringModule);
    }

    /// <summary>The same hop, keyed by declaring-module NAME — what the walk
    /// hands back after following an alias.</summary>
    private (VariantDomain? Domain, TypeRef? AliasBase, string? DeclaringModule) ResolveUnionStepInOrigin(
        string name, string moduleName)
    {
        var module = ModuleNamed(moduleName);
        return module is null ? (null, null, null) : StepInOrigin(name, module);
    }

    /// <summary>
    /// The ONE gateway to the symbol table in this rule. Everything that
    /// resolves a type NAME through <see cref="SymbolTable"/> — the target's
    /// declared type, an alias hop, a shape/entity for a path segment, and the
    /// VALUE'S QUALIFIER — goes through here, so the ambiguity guard cannot be
    /// forgotten by a new caller.
    /// <para>
    /// The set holds BARE declaration names. A module-qualified value owner
    /// (<c>A.Status.Draft</c>) never reaches it: <see cref="ResolveValueOwner(string, out ModuleDecl?)"/>
    /// resolves the qualifier and the owner as a pair, so only a bare spelling
    /// of an ambiguous name declines. The guard can only engage in a program
    /// that already carries <c>TRULIC2003</c> / <c>TRULIC2082</c>, so it never
    /// costs a legal program anything (<c>AmbiguityGuardConvergenceTests</c>).
    /// </para>
    /// </summary>
    private SymbolEntry? ResolveTypeEntry(string typeName, bool includeErrorTypes = false)
    {
        if (_currentModule is not null && OriginScopeOf(_currentModule).IsAmbiguous(typeName))
            return null;
        return _symbols.ResolveType(typeName, includeErrorTypes);
    }

    /// <summary>
    /// The FUNCTION-kind sibling of <see cref="ResolveTypeEntry"/>: the one
    /// place this rule turns a written call target into a callee, guarded the
    /// same way. A callee's declared PARAMETER type becomes the required union,
    /// so an undetermined callee is an undetermined ownership claim — and the
    /// evidence is stark: with two imported <c>Take</c>s a first-wins answer
    /// makes the refusal appear or vanish purely with IMPORT ORDER, and in the
    /// order where it appears the emitted C# compiles clean.
    /// <para>
    /// The guard lives HERE and not in <see cref="RejectionSites.ResolveCallee"/>
    /// deliberately: that helper is shared with the rejection call-graph,
    /// contract validation, taint, alias-mixing and narrowing analyzers, and
    /// changing first-wins under them would silently move their diagnostics.
    /// What is guarded is the QUESTION this rule asks of it.
    /// </para>
    /// <para>
    /// The key is the SPELLING the author writes, because that is what the
    /// symbol table registers and what the emitter lowers: a bare <c>Take</c>,
    /// or the qualified <c>{alias}.{member}</c> pair. A qualifier is how an
    /// author disambiguates a colliding bare name, so it must keep working —
    /// and two modules sharing an alias only make a call undecidable for the
    /// members they BOTH export. Unlike the value side, the qualifier survives
    /// to this point, so the distinction is available.
    /// </para>
    /// </summary>
    private FunctionDecl? ResolveCalleeEntry(
        string? qualifier,
        string name,
        Dictionary<string, FunctionDecl> moduleFunctions,
        out string? declaringModule)
    {
        declaringModule = null;
        if (_currentModule is not null)
        {
            // The alias-qualified spelling the symbol table registers is
            // `{alias}.{member}`, where the alias is the qualifier's LAST
            // segment — the same fallback RejectionSites.ResolveCallee applies.
            var spelling = qualifier is null
                ? name
                : LastPathSegment(qualifier) + "." + name;
            if (OriginScopeOf(_currentModule).IsAmbiguousFunction(spelling))
                return null;
        }
        return RejectionSites.ResolveCallee(
            qualifier, name, _symbols, moduleFunctions, out declaringModule);
    }

    /// <summary>The last dotted segment of a module path — the alias an import
    /// binds when it declares none, and the segment
    /// <see cref="RejectionSites.ResolveCallee"/> falls back to.</summary>
    private static string LastPathSegment(string path)
    {
        var index = path.LastIndexOf('.');
        return index < 0 ? path : path.Substring(index + 1);
    }

    /// <summary>
    /// One module's type-name scope: the variant domains it can see (the shared
    /// owner's index, #613) and the alias chains visible alongside them. Built
    /// per origin module and cached — a consumer typically has one or two
    /// dependencies, and a module with no foreign-declared target never builds
    /// one at all.
    /// <para>
    /// AMBIGUITY IS DECLINED, NOT RESOLVED. A name two visible declarations
    /// claim — the module's own plus an import, or two imports — is
    /// <c>TRULIC2003</c> / <c>TRULIC2082</c>, but those are REPORTED, not
    /// halting: <c>SemanticAnalyzer.Analyze</c> has a single exit and runs type
    /// checking regardless, and both the symbol table and
    /// <see cref="VariantDomainIndex"/> are first-wins. Taking the first would
    /// state an ownership claim that was never determined, on a non-overridable
    /// error. This is NOT a global name-only poison:
    /// it is scoped to ONE module's actual visible scope, so
    /// an unrelated module declaring the same name is no obstacle.
    /// </para>
    /// <para>
    /// The guard is part of the LOOKUP, not of its callers: "remember to check
    /// the set" is a rule a new resolution path cannot inherit. The backing maps are
    /// private and the only way to read them is through
    /// <see cref="LookupDomain"/> / <see cref="LookupAlias"/> /
    /// <see cref="LookupAggregate"/>, each of which declines an ambiguous name
    /// before answering. <c>AmbiguityGuardConvergenceTests</c> enumerates every
    /// SYMBOL KIND this rule resolves and asserts each one declines.
    /// </para>
    /// <para>
    /// The axis is the symbol KIND, not the call site: an ambiguous CALLEE is
    /// not a type, and an enumeration of type-resolution entry points walks
    /// straight past it. This scope
    /// therefore carries a claim set per kind: types and functions.
    /// </para>
    /// <para>
    /// The ambiguity sets are NOT rebuilt here: they are the module's own
    /// <see cref="SymbolTable.ContestedTypeNames"/> and
    /// <see cref="SymbolTable.ContestedFunctionNames"/>, recorded by the table
    /// at the same points that raise TRULIC2003 / TRULIC2082. Rounds 14, 15 and
    /// 16 each found a different way a RECONSTRUCTION of "is this name
    /// contested" diverged from <c>SymbolTable.ImportFrom</c> — the alias, the
    /// (alias, member) key, and the type/function partition of a selective
    /// import list. A copy that must agree with an owner but is maintained
    /// beside it keeps diverging, so the copy is gone.
    /// </para>
    /// </summary>
    private sealed class OriginScope
    {
        private readonly VariantDomainIndex _domains;
        private readonly Dictionary<string, (TypeRef Base, string DeclaringModule)> _aliasBases;
        private readonly Dictionary<string, Aggregate> _aggregates;
        private readonly HashSet<string> _ambiguous;
        private readonly HashSet<string> _ambiguousFunctions;

        internal OriginScope(
            VariantDomainIndex domains,
            Dictionary<string, (TypeRef Base, string DeclaringModule)> aliasBases,
            Dictionary<string, Aggregate> aggregates,
            HashSet<string> ambiguous,
            HashSet<string> ambiguousFunctions)
        {
            _domains = domains;
            _aliasBases = aliasBases;
            _aggregates = aggregates;
            _ambiguous = ambiguous;
            _ambiguousFunctions = ambiguousFunctions;
        }

        /// <summary>Whether the module's own symbol table refused a second
        /// binding of this TYPE name — the table's answer, not a re-derivation
        /// of it. Consulted by <c>TypeChecker.ResolveTypeEntry</c>.</summary>
        public bool IsAmbiguous(string name) => _ambiguous.Contains(name);

        /// <summary>Whether the module's own symbol table refused a second
        /// binding of this call spelling — bare <c>Take</c> or qualified
        /// <c>Shared.Take</c>, in the FUNCTION namespace. The table records
        /// both forms and keeps the two namespaces apart, so the alias, the
        /// member and the type/function partition are all its answer rather
        /// than this rule's model of it.</summary>
        public bool IsAmbiguousFunction(string spelling) => _ambiguousFunctions.Contains(spelling);

        /// <summary>The variant domain the name denotes here, or null when it
        /// denotes none — or when two declarations claim it.</summary>
        public VariantDomain? LookupDomain(string name) =>
            _ambiguous.Contains(name) ? null : _domains.DomainOf(name);

        /// <summary>The base type of the alias the name denotes here TOGETHER
        /// WITH the module that declared it, or null — same decline on
        /// ambiguity. The declaring module is what lets the walk continue in the
        /// alias's own scope rather than the consumer's.</summary>
        public (TypeRef Base, string DeclaringModule)? LookupAlias(string name) =>
            !_ambiguous.Contains(name) && _aliasBases.TryGetValue(name, out var found)
                ? found
                : null;

        /// <summary>The shape / entity the name denotes here, with its declaring
        /// module, or null — same decline on ambiguity.</summary>
        public Aggregate? LookupAggregate(string name) =>
            !_ambiguous.Contains(name) && _aggregates.TryGetValue(name, out var aggregate)
                ? aggregate
                : null;
    }

    /// <summary>A shape / entity visible to a module, with the module that
    /// DECLARED it — so a path stepping into this type keeps resolving in the
    /// vocabulary its fields were written in.</summary>
    private sealed record Aggregate(IReadOnlyList<FieldDecl> Fields, ModuleDecl Owner);

    private Dictionary<AstNode, OriginScope>? _originScopes;
    private IReadOnlyDictionary<string, ModuleDecl>? _allModuleLookup;

    private OriginScope OriginScopeOf(ModuleDecl origin)
    {
        _originScopes ??= new Dictionary<AstNode, OriginScope>(NodeIdentityComparer.Instance);
        if (_originScopes.TryGetValue(origin, out var cached))
            return cached;
        // Reserve the slot before building: a cyclic import would otherwise
        // recurse. Imports are acyclic (TRULIC2081) but that is another
        // reported-not-halting check, so this must not depend on it.
        var placeholder = new OriginScope(
            new VariantDomainIndex([]),
            new Dictionary<string, (TypeRef Base, string DeclaringModule)>(StringComparer.Ordinal),
            new Dictionary<string, Aggregate>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
        _originScopes[origin] = placeholder;

        // The lookup over the project is built once for this checker and reused
        // by every origin scope: rebuilding it here is a whole-project build run
        // once per module.
        _allModuleLookup ??= _allModules is not null
            ? UfcsRewriter.BuildModuleLookup(_allModules)
            : null;
        var domains = VariantDomains.BuildIndex(origin, _allModules, _allModuleLookup);

        // The base TYPE REF, not its name: an alias may rename a CONTAINER
        // (`type Amounts: List<Status>`), and dropping the type arguments here
        // would lose the element type the value must answer to.
        var aliasBases = new Dictionary<string, (TypeRef Base, string DeclaringModule)>(StringComparer.Ordinal);
        var aggregates = new Dictionary<string, Aggregate>(StringComparer.Ordinal);
        // THE AMBIGUITY SETS ARE THE TABLE'S, NOT A COPY. When the analysis
        // set's tables are available the origin's own table answers; without
        // them only the checked module's table is in hand, and a foreign origin
        // contributes nothing rather than a guess.
        var originTable = _symbolTables is not null
            && _symbolTables.TryGetValue(origin.Name, out var found)
                ? found
                : ReferenceEquals(origin, _currentModule) ? _symbols : null;
        var ambiguous = originTable is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(originTable.ContestedTypeNames, StringComparer.Ordinal);
        var ambiguousFunctions = originTable is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(originTable.ContestedFunctionNames, StringComparer.Ordinal);

        void AddDeclarations(ModuleDecl module, HashSet<string>? nameFilter)
        {
            foreach (var declaration in module.Declarations)
            {
                var name = declaration switch
                {
                    TypeAliasDecl a => a.Name,
                    ShapeDecl sh => sh.Name,
                    EntityDecl e => e.Name,
                    UnionDecl u => u.Name,
                    EnumDecl en => en.Name,
                    ErrorDecl er => er.Name,
                    _ => null,
                };
                if (name is null || (nameFilter is not null && !nameFilter.Contains(name)))
                    continue;

                switch (declaration)
                {
                    case TypeAliasDecl typeAlias when !aliasBases.ContainsKey(typeAlias.Name):
                        aliasBases[typeAlias.Name] = (typeAlias.BaseType, module.Name);
                        break;
                    case ShapeDecl shape when !aggregates.ContainsKey(shape.Name):
                        aggregates[shape.Name] = new Aggregate(shape.Fields, module);
                        break;
                    case EntityDecl entity when !aggregates.ContainsKey(entity.Name):
                        aggregates[entity.Name] = new Aggregate(entity.Fields, module);
                        break;
                }
            }
        }

        // Scope order mirrors VariantDomains.BuildIndex: the module's own
        // declarations shadow imports, imports are not transitive.
        AddDeclarations(origin, nameFilter: null);
        if (_allModules is not null)
        {
            foreach (var import in origin.Imports)
            {
                foreach (var imported in _allModules)
                {
                    if (!string.Equals(imported.Name, import.ModulePath, StringComparison.Ordinal)
                        || ReferenceEquals(imported, origin))
                    {
                        continue;
                    }
                    AddDeclarations(
                        imported,
                        import.TypeList.Count > 0
                            ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                            : null);
                }
            }
        }

        var scope = new OriginScope(
            domains, aliasBases, aggregates, ambiguous, ambiguousFunctions);
        _originScopes[origin] = scope;
        return scope;
    }

    /// <summary>The analysis-set module with this name, or null — the hop from
    /// a resolved symbol entry's declaring module NAME to its AST.</summary>
    private ModuleDecl? ModuleNamed(string? moduleName)
    {
        if (moduleName is null)
            return null;
        if (_currentModule is not null
            && string.Equals(_currentModule.Name, moduleName, StringComparison.Ordinal))
        {
            return _currentModule;
        }
        if (_allModules is null)
            return null;
        foreach (var module in _allModules)
            if (string.Equals(module.Name, moduleName, StringComparison.Ordinal))
                return module;
        return null;
    }

    /// <summary>The module being checked — the origin for every type name the
    /// author wrote HERE, and the identity that tells a foreign origin from a
    /// local one.</summary>
    private ModuleDecl? _currentModule;

    /// <summary>
    /// The union / error domain a value's qualifier denotes. Alias-qualified
    /// variant values use the same declaration-identity walk as target types.
    /// A module-qualified owner (<c>L.Status</c>, from
    /// <see cref="ExpressionTypes.PatternOwnerSpelling"/>) resolves its
    /// qualifier and owner as a pair, so a local namesake never answers.
    /// </summary>
    private VariantDomain? ResolveValueOwner(string ownerName) =>
        ResolveValueOwner(ownerName, out _);

    /// <summary>
    /// An enum member is a constant (#353): <c>Channel.Web()</c> and
    /// <c>Channel.Web { }</c> are refused here, the one owner of TRULIC2138, so
    /// the emitter never invokes a C# enum field (CS1955).
    /// </summary>
    private void ReportEnumMemberApplied(string owner, string member, string form, SourceLocation location) =>
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.EnumMemberApplied,
            $"Enum member '{owner}.{member}' is a constant and cannot be applied as {form}. "
            + $"An enum member carries no payload; write '{owner}.{member}'.",
            DiagnosticSeverity.Error,
            location));

    /// <summary>As <see cref="ResolveValueOwner(string)"/>, additionally
    /// reporting the module that DECLARED the union — the origin its variants'
    /// PAYLOAD field types are written in, which is a target-side question even
    /// though the union itself was reached from a value.</summary>
    private VariantDomain? ResolveValueOwner(string ownerName, out ModuleDecl? declaringModule)
    {
        // A dotted owner whose qualifier and owner resolve to no pair names
        // nothing: its last segment is never read alone, where a local
        // namesake would answer (`Q.Status` with an undefined `Q`).
        var domain = ownerName.IndexOf('.') >= 0 && _activeAnalysis is { } analysis
            ? analysis.ConstructType(TypeRef.Simple(ownerName)) is { } qualified
                ? analysis.VariantDomainOf(qualified, analysis.VariantInjectionScope())
                : null
            : ResolveUnionEntry(ownerName[(ownerName.LastIndexOf('.') + 1)..], _currentModule);
        declaringModule = domain?.DeclaringModule is { } moduleName
            ? ModuleNamed(moduleName)
            : null;
        return domain;
    }

    /// <summary>Mirrors <c>ModuleAnalysis.BaseTypeName</c>'s cap so a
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
        string rootTypeName,
        IReadOnlyList<PathSegment> segments,
        ModuleAnalysis analysis,
        out ModuleDecl? origin)
    {
        var currentName = rootTypeName;
        TypeRef? current = null;
        origin = _currentModule;
        foreach (var segment in segments)
        {
            // Thread the running origin INTO the next segment, so a path that
            // steps through a dependency's private type keeps resolving there
            // — the same reason the plain path walk carries it.
            current = ResolveAssignmentPathType(
                currentName, [segment.FieldName], analysis, out origin, rootOrigin: origin);
            if (current is null)
                return null;
            if (segment.Index is not null)
            {
                // The field may be typed by an ALIAS over a container
                // (`type Amounts: List<Status>`), so resolve the container
                // shape before stepping into its element — the same
                // round-9 lesson as the value-side unwrap. The alias belongs to
                // the module that declared the field, so it resolves there.
                current = ElementTypeOf(ResolveContainerShape(current, origin));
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
    /// through an alias.
    /// </summary>
    private TypeRef ResolveContainerShape(TypeRef declared, ModuleDecl? origin)
    {
        // Foreign-declared types resolve their aliases in the module that WROTE
        // them, exactly as the union path does — the alias may be
        // private to that dependency, and a same-named alias here or in an
        // unrelated module must not answer for it.
        var foreign = origin is not null && !ReferenceEquals(origin, _currentModule)
            ? OriginScopeOf(origin)
            : null;

        var current = declared;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (current.TypeArgs.Count > 0)
                return current;

            if (foreign is not null)
            {
                var foreignAlias = foreign.LookupAlias(current.Name);
                if (foreignAlias is null)
                    return declared;
                current = foreignAlias.Value.Base;
                continue;
            }

            if (ResolveTypeEntry(current.Name)?.Declaration is TypeAliasDecl alias)
            {
                current = alias.BaseType;
                continue;
            }

            return declared;
        }
        return declared;
    }

    /// <summary>
    /// The terminal type name an alias chain reaches, resolving in the module
    /// that WROTE the reference — the scalar sibling of
    /// <see cref="ResolveContainerShape"/>, which answers for containers and
    /// hands back the written type when the chain ends at a scalar.
    /// </summary>
    private string ResolveScalarBaseName(TypeRef declared, ModuleDecl? origin)
    {
        var foreign = origin is not null && !ReferenceEquals(origin, _currentModule)
            ? OriginScopeOf(origin)
            : null;

        var current = declared;
        for (var depth = 0; depth < AliasChainDepthCap; depth++)
        {
            if (current.TypeArgs.Count > 0)
                return current.Name;

            if (foreign is not null)
            {
                var foreignAlias = foreign.LookupAlias(current.Name);
                if (foreignAlias is null)
                    return current.Name;
                current = foreignAlias.Value.Base;
                continue;
            }

            if (ResolveTypeEntry(current.Name)?.Declaration is TypeAliasDecl alias)
            {
                current = alias.BaseType;
                continue;
            }

            return current.Name;
        }
        return current.Name;
    }

    /// <summary>
    /// The literal-TEXT rules for a target-typed position, read from
    /// <see cref="ScalarLiteralTextRules"/> — the one owner the literal
    /// SPELLING (<c>Instant("…")</c>) reads too. The position supplies the
    /// declared type; the owner supplies the verdict and the words.
    /// </summary>
    private void CheckScalarLiteralText(
        AstNode value, TypeRef requiredType, string position, ModuleDecl? origin)
    {
        if (value is not LiteralExpr { Kind: LiteralKind.String } literal)
            return;
        var baseName = ResolveScalarBaseName(requiredType, origin);
        if (baseName is null)
            return;
        var refusal = ScalarLiteralTextRules.Check(
            baseName, literal.RawValue, $"the declared type of {position}", literal.Location);
        if (refusal is not null)
            _diagnostics.Add(refusal);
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
    /// (resolving to the bare name "List" would make every
    /// element position undecidable). A segment whose declaration is not a
    /// visible shape / entity field falls back to the binder's name-only
    /// member index, wrapped as an argument-less <c>TypeRef</c> — the one rule
    /// still applies, and only its container-element half declines there,
    /// because no element type is knowable. Null when a segment does not
    /// resolve at all — that path declines entirely.
    /// </summary>
    private TypeRef? ResolveAssignmentPathType(
        string rootTypeName,
        IReadOnlyList<string> path,
        ModuleAnalysis analysis,
        out ModuleDecl? origin,
        ModuleDecl? rootOrigin = null)
    {
        var currentName = rootTypeName;
        TypeRef? current = null;
        origin = rootOrigin ?? _currentModule;
        foreach (var segment in path)
        {
            // EVERY segment resolves in the module that declared the type it
            // steps through, not just the first.
            // `outer with { In.V: … }` over a selectively imported `Outer` whose
            // field type `Inner` was never selected would otherwise lose the
            // origin after hop 1, fail to resolve `Inner` in the consumer's
            // table, and decline the whole path — leaking CS0029.
            var aggregate = ResolveAggregate(currentName, origin);
            var declared = aggregate?.Fields.FirstOrDefault(f =>
                string.Equals(f.Name, segment, StringComparison.Ordinal))?.Type;
            if (declared is not null)
            {
                // The field's type name is written in the vocabulary of the
                // module that DECLARED the shape / entity, which need not be
                // this one — an imported `Doc { S: Status }` types `S` by the
                // dependency's `Status` even when a selective import kept that
                // name out of here.
                origin = aggregate!.Owner;
                current = declared;
                currentName = declared.Name;
                continue;
            }

            // The binder's name-only member index resolves over THIS module's
            // import closure, so it can only answer for a LOCAL origin; asking
            // it about a dependency's private type would answer in the wrong
            // vocabulary.
            var next = origin is null || ReferenceEquals(origin, _currentModule)
                ? ExpressionTypes.ResolveMember(currentName, segment, analysis)
                : null;
            if (next is null)
            {
                origin = null;
                return null;
            }
            origin = _currentModule;
            current = TypeRef.Simple(next);
            currentName = next;
        }
        return current;
    }

    /// <summary>
    /// The shape / entity <paramref name="typeName"/> denotes, with the module
    /// that declared it. A LOCAL origin resolves through the symbol table (the
    /// import closure it already models); a FOREIGN origin resolves through
    /// that module's own scope, so a dependency-private type a selective import
    /// never exported is still reachable. An ambiguous name declines on both
    /// paths — first-wins would attribute fields that were never determined.
    /// </summary>
    private Aggregate? ResolveAggregate(string typeName, ModuleDecl? origin)
    {
        if (origin is null || ReferenceEquals(origin, _currentModule))
        {
            var entry = ResolveTypeEntry(typeName);
            var fields = entry?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => null,
            };
            if (fields is null)
                return null;
            var owner = ModuleNamed(entry!.ModuleName) ?? _currentModule;
            return owner is null ? null : new Aggregate(fields, owner);
        }

        return OriginScopeOf(origin).LookupAggregate(typeName);
    }
}
