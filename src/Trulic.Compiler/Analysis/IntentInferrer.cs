using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Infers intent types (emit) from function bodies and transitive calls.
/// Walks each function's AST for EmitStatement nodes, extracts the union
/// type name, and propagates through the call graph.
/// </summary>
public static class IntentInferrer
{
    /// <summary>
    /// Returns the set of <em>fully-qualified</em> union names
    /// (<c>"ModuleName.UnionName"</c>) that appear as the target of any
    /// <c>emit</c> statement anywhere in <paramref name="modules"/>.
    /// Used by codegen to decide which generated unions implement
    /// <c>IDomainEvent</c>.
    /// <para>
    /// Qualifying with the declaring module prevents cross-module false
    /// positives when two modules declare a union with the same short name
    /// and only one of them appears in an <c>emit</c> statement.
    /// </para>
    /// </summary>
    public static HashSet<string> InferEventUnionNames(IReadOnlyList<ModuleDecl> modules)
    {
        // Build a lookup of which modules declare a union with a given short
        // name, so we can resolve `emit T.Variant` to its owning module.
        var unionOwners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var m in modules)
        {
            foreach (var u in m.Declarations.OfType<UnionDecl>())
            {
                if (!unionOwners.TryGetValue(u.Name, out var owners))
                {
                    owners = [];
                    unionOwners[u.Name] = owners;
                }
                owners.Add(m.Name);
            }
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in modules)
        {
            var importedModules = new HashSet<string>(
                m.Imports.Select(i => i.ModulePath),
                StringComparer.Ordinal);

            // Import aliases: every import implicitly aliases to the last
            // segment of its module path (matching SymbolTable.ImportFrom);
            // `import X as Y` overrides that with an explicit alias. Both
            // forms must be tracked so `import App.Events` lets the user
            // write `emit Events.Order.Created(...)` and
            // `import App.Events as Ev` lets them write
            // `emit Ev.Order.Created(...)`.
            var importAliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var imp in m.Imports)
            {
                var alias = string.IsNullOrEmpty(imp.Alias)
                    ? imp.ModulePath.Split('.').Last()
                    : imp.Alias!;
                importAliases[alias] = imp.ModulePath;
            }

            foreach (var f in m.Declarations.OfType<FunctionDecl>())
            {
                if (f.Body is null) continue;

                foreach (var (qualifier, shortName) in FindAllDirectEmitRefs(f.Body))
                {
                    var qualified = ResolveOwningModule(qualifier, shortName, m.Name, importedModules, importAliases, unionOwners);
                    result.Add(qualified);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Resolve an <c>emit T.Variant</c> reference to <c>"OwningModule.T"</c>.
    /// When the emit was written with an explicit qualifier
    /// (<c>emit ModuleOrAlias.T.Variant</c>), the qualifier wins after alias
    /// resolution. Unqualified emits prefer the emitting module, then a
    /// visible import that declares <c>T</c>, then fall back to local
    /// qualification.
    /// </summary>
    private static string ResolveOwningModule(
        string? qualifier,
        string shortName,
        string emittingModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> unionOwners)
    {
        if (qualifier is not null)
        {
            if (importAliases.TryGetValue(qualifier, out var aliased))
                return aliased + "." + shortName;
            if (importedModules.Contains(qualifier) || string.Equals(qualifier, emittingModule, StringComparison.Ordinal))
                return qualifier + "." + shortName;
        }

        // Unresolvable short name — fall back to local qualification. The
        // resulting FQN won't match any declared union, so CSharpEmitter
        // simply doesn't mark anything as IDomainEvent for it. Reaching this
        // branch implies an unresolved type reference, which is caught
        // upstream by TRULIC2001 (UndefinedType) during semantic analysis;
        // the fallback exists for analyzer robustness rather than for any
        // well-formed program.
        if (!unionOwners.TryGetValue(shortName, out var owners) || owners.Count == 0)
            return emittingModule + "." + shortName;

        // Same-module wins (the common case).
        if (owners.Contains(emittingModule))
            return emittingModule + "." + shortName;

        // Otherwise the first imported owner.
        foreach (var owner in owners)
            if (importedModules.Contains(owner))
                return owner + "." + shortName;

        // Unresolvable across imports — fall back to local qualification.
        return emittingModule + "." + shortName;
    }

    /// <summary>
    /// Returns a map of function name → inferred emit type name for all
    /// functions in the module that directly or transitively emit events.
    /// </summary>
    public static IReadOnlyDictionary<string, string> InferEmits(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules = null)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();

        // The callee index is keyed by SIMPLE NAME, so its scope decides which
        // `Ready` a call named `Ready` resolves to. Callers disagreed about that
        // scope — `CSharpEmitter` passed the whole project, `ManifestEmitter`
        // passed the imports, and the comment at the manifest site asserted the
        // two matched — so an emitting function in a module the caller does NOT
        // import silently claimed every same-named call in the project. Measured
        // at the merge base: an unimported `Far.Ready` turned `App.Caller`'s
        // emitted signature from `bool` into `DomainOutcome<bool>` (#602 review
        // round 23). Narrowing here rather than at the three call sites makes
        // them agree by construction instead of by comment.
        // `UfcsRewriter.VisibleDeclarations` is the one visibility walk behind
        // the field index, the alias scope and the imported-function index, and
        // it honours each import's TYPE LIST. Round 23 wrote a second walk here
        // that reduced visibility to module NAMES, so `import Lib { Status }`
        // admitted every function in `Lib` and a hidden emitting `Ready`
        // overwrote the local one (#602 review round 24). This PR had already
        // applied the import-filter rule to the alias index (rounds 3, 11) and
        // the field index (round 10); the new index did not inherit it because
        // it did not go through the owner. Now it does.
        var allFunctions = new List<FunctionDecl>();
        var unionNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (decl, _) in UfcsRewriter.VisibleDeclarations(module, allModules, moduleLookup: null))
        {
            switch (decl)
            {
                case FunctionDecl f: allFunctions.Add(f); break;
                case UnionDecl u: unionNames.Add(u.Name); break;
            }
        }

        // A dotted target is a call exactly when its head is not a variant
        // domain — `Status.Ready(1)` constructs, it does not call. `BuildIndex`
        // applies the import filter itself, so it is given the raw set rather
        // than a pre-narrowed one: two filters over one question is how an index
        // ends up answering neither.
        var domains = VariantDomains.BuildIndex(module, allModules);

        // NOT `BoundNames.OfModule`. That set is the module-wide
        // over-approximation — every binding anywhere in the module — and
        // CLAUDE.md sends qualified-name consumers to it because for the
        // emitter's import-qualifier strip, DECLINING means leaving the path
        // alone, which is conservative. Here the decline branch reports a CALL
        // EDGE, which is a positive claim about the emits graph, so an
        // over-approximate input turns every collision into a wrong answer: a
        // shape field named `App`, in module `App`, made `App.Status.Ready(n)`
        // in an unrelated function emit `DomainOutcome<Status>` (#602 review
        // round 25). Same rule, same mechanism, opposite safety.
        var analysis = ModuleAnalysis.Build(module);

        // Qualifiers a variant construction may legally carry. The SAME helper
        // the pattern position reads, so the two cannot answer differently.
        var moduleQualifiers = UfcsRewriter.ModuleQualifiers(module);

        // Phase 1: Direct inference — find all emit statements in each function body
        var directEmits = new Dictionary<string, string>();
        foreach (var func in allFunctions)
        {
            if (func.Body is null) continue;
            var emitTypes = FindAllDirectEmitTypes(func.Body);
            if (emitTypes.Count == 0) continue;

            // Use the first valid union type; multiple distinct types would be
            // a semantic error caught elsewhere
            var validType = emitTypes.FirstOrDefault(t => unionNames.Contains(t))
                            ?? emitTypes.First();
            directEmits[func.Name] = validType;
        }

        // Phase 2: Transitive inference — propagate through call graph
        // Only produce results for functions in the current module
        var result = new Dictionary<string, string>();
        foreach (var kvp in directEmits)
            if (functions.Any(f => f.Name == kvp.Key))
                result[kvp.Key] = kvp.Value;

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var func in functions)
            {
                if (func.Body is null || result.ContainsKey(func.Name)) continue;

                // The binder's answer for THIS function, not the module. A name
                // bound in another declaration cannot shadow a qualifier here.
                var boundNames = FunctionBinders(func, analysis);

                foreach (var calleeName in FindCallTargets(func.Body, domains, boundNames, moduleQualifiers))
                {
                    if (directEmits.TryGetValue(calleeName, out var emitType)
                        || result.TryGetValue(calleeName, out emitType))
                    {
                        result[func.Name] = emitType;
                        changed = true;
                        break;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Walks an AST node tree to find all <c>emit</c> statements and yields
    /// the union reference each one targets as a (qualifier?, shortName)
    /// pair. The qualifier preserves any explicit module-or-alias path the
    /// author wrote, so resolution can honour aliased imports.
    /// </summary>
    private static List<(string?, string)> FindAllDirectEmitRefs(AstNode node)
    {
        var refs = new List<(string?, string)>();
        CollectEmitRefs(node, refs);
        return refs;
    }

    /// <summary>
    /// Backwards-compatible helper retained for callers that only care
    /// about union short names. Forwards to the qualifier-aware
    /// collector and drops the qualifier.
    /// </summary>
    private static HashSet<string> FindAllDirectEmitTypes(AstNode node)
    {
        var refs = new List<(string?, string)>();
        CollectEmitRefs(node, refs);
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, name) in refs)
            types.Add(name);
        return types;
    }

    private static void CollectEmitRefs(AstNode node, List<(string?, string)> refs)
    {
        switch (node)
        {
            case EmitStatement emit:
                var emitRef = ExtractEmitRef(emit.Event);
                if (emitRef is not null)
                    refs.Add(emitRef.Value);
                break;

            case Block block:
                foreach (var stmt in block.Statements)
                    CollectEmitRefs(stmt, refs);
                if (block.TrailingExpr is not null)
                    CollectEmitRefs(block.TrailingExpr, refs);
                break;

            case IfStatement ifs:
                CollectEmitRefs(ifs.ThenBlock, refs);
                if (ifs.ElseBlock is not null)
                    CollectEmitRefs(ifs.ElseBlock, refs);
                break;

            case MatchExpr match:
                foreach (var arm in match.Arms)
                    CollectEmitRefs(arm.Body, refs);
                break;
        }
    }

    /// <summary>
    /// Extracts the union reference from an <c>emit</c> expression.
    /// e.g. <c>OrderEvent.OrderSubmitted(...)</c> → <c>(null, "OrderEvent")</c>;
    /// <c>App.Inventory.OrderEvent.OrderSubmitted(...)</c> → <c>("App.Inventory", "OrderEvent")</c>.
    /// The optional qualifier preserves any module-or-alias path the
    /// author wrote so the caller can resolve aliased imports.
    /// </summary>
    private static (string? Qualifier, string ShortName)? ExtractEmitRef(AstNode eventExpr)
    {
        switch (eventExpr)
        {
            // emit OrderEvent.OrderSubmitted(...) — CallExpr with QualifiedIdentifierExpr target
            case CallExpr { Target: QualifiedIdentifierExpr qid } when qid.Parts.Count >= 2:
                return ExtractQualifiedRef(qid.Parts);

            // emit OrderEvent.OrderSubmitted { ... } — ConstructExpr with dotted type name
            case ConstructExpr ctor when ctor.Type.Name.Contains('.'):
                {
                    var parts = ctor.Type.Name.Split('.');
                    return ExtractQualifiedRef(parts);
                }

            // emit OrderEvent.OrderSubmitted — bare QualifiedIdentifierExpr (no args)
            case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                return ExtractQualifiedRef(qid.Parts);

            default:
                return null;
        }
    }

    /// <summary>
    /// Given a dotted path of length ≥2 like
    /// <c>["App", "Inventory", "OrderEvent", "OrderSubmitted"]</c>, return
    /// <c>(qualifier, unionShortName)</c> where the qualifier is the module
    /// (or alias) prefix if any. For a two-segment path
    /// <c>["OrderEvent", "OrderSubmitted"]</c> the qualifier is null and the
    /// short name is <c>"OrderEvent"</c>.
    /// </summary>
    private static (string? Qualifier, string ShortName) ExtractQualifiedRef(IReadOnlyList<string> parts)
    {
        // parts[^1] is the variant; parts[^2] is the union short name;
        // everything before parts[^2] is the module/alias qualifier.
        var shortName = parts[parts.Count - 2];
        if (parts.Count == 2)
            return (null, shortName);
        var qualifier = string.Join(".", parts.Take(parts.Count - 2));
        return (qualifier, shortName);
    }

    /// <summary>
    /// Comprehensive call target finder — traverses the full AST to find all
    /// function call sites, including nested calls in arguments, binary
    /// expressions, with-expressions, constructors, match arms, etc.
    /// </summary>
    /// <summary>
    /// The names bound inside one function: its parameters plus every binder the
    /// binder's own walk finds under its body (lets, lambda parameters, match-arm
    /// and table-row payload bindings).
    /// <para>
    /// Function-scoped rather than per-site, and that is a stated narrowing: a
    /// name bound in one branch is reported for the whole body, so a variant
    /// domain colliding with a binding elsewhere in the SAME function still
    /// declines to "call". That residual is far smaller than the module-wide set
    /// it replaces — which collided across unrelated declarations — and it is
    /// pinned by a test rather than left implicit.
    /// </para>
    /// </summary>
    private static HashSet<string> FunctionBinders(FunctionDecl func, ModuleAnalysis analysis)
    {
        var bound = func.Body is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : (HashSet<string>)BoundSites.BindersUnder(
                func.Body,
                new Dictionary<string, string>(StringComparer.Ordinal),
                analysis);

        foreach (var parameter in func.Params)
            bound.Add(parameter.Name);
        return bound;
    }

    /// <summary>
    /// True when a dotted call-shaped target constructs a union or error variant
    /// rather than calling anything — <c>Status.Ready(1)</c>, not
    /// <c>Shared.Ready(1)</c>.
    /// <para>
    /// Positively determined through <see cref="VariantDomains"/>, the single
    /// owner of "does this variant exist" (#613). A head that is ALSO a bound
    /// value is a genuine collision, and there the answer is "call": a member
    /// path whose head is a value is a UFCS receiver, and dropping a real call
    /// edge under-marks the caller, which emits a body returning a wrapper from
    /// an unwrapped signature. Declining toward "call" keeps that direction
    /// safe.
    /// </para>
    /// <para>
    /// The owner is the segment BEFORE the variant, not the first segment.
    /// Round 23 read <c>Parts[0]</c>, which is the MODULE QUALIFIER in
    /// <c>Lib.Status.Ready(n)</c> and <c>L.Status.Ready(n)</c> — both legal — so
    /// the domain lookup missed and an edge was reported for a constructor
    /// (#602 review round 24). That round varied the construct kind and held
    /// qualifier DEPTH fixed at one.
    /// </para>
    /// </summary>
    private static bool ConstructsAVariant(
        QualifiedIdentifierExpr path,
        VariantDomainIndex domains,
        ISet<string> boundNames,
        ISet<string> moduleQualifiers)
    {
        if (path.Parts.Count < 2) return false;
        if (boundNames.Contains(path.Parts[0])) return false;

        var ownerIndex = path.Parts.Count - 2;

        // Anything before the owner has to be a module path or alias. If it is
        // not, this is a member path of some other shape and we decline toward
        // "call", which is the safe direction.
        if (ownerIndex > 0)
        {
            var prefix = string.Join(".", path.Parts.Take(ownerIndex));
            if (!moduleQualifiers.Contains(prefix)) return false;
        }

        var domain = domains.DomainOf(path.Parts[ownerIndex]);
        return domain is not null && domain.Declares(path.Parts[path.Parts.Count - 1]);
    }

    private static IEnumerable<string> FindCallTargets(
        AstNode node,
        VariantDomainIndex domains,
        ISet<string> boundNames,
        ISet<string> moduleQualifiers)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var target in FindCallTargets(stmt, domains, boundNames, moduleQualifiers))
                        yield return target;
                if (block.TrailingExpr is not null)
                    foreach (var target in FindCallTargets(block.TrailingExpr, domains, boundNames, moduleQualifiers))
                        yield return target;
                break;
            case ExprStatement expr:
                foreach (var target in FindCallTargets(expr.Expression, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case ReturnStatement ret:
                foreach (var target in FindCallTargets(ret.Value, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case LetStatement let:
                foreach (var target in FindCallTargets(let.Value, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case IfStatement ifs:
                foreach (var target in FindCallTargets(ifs.Condition, domains, boundNames, moduleQualifiers))
                    yield return target;
                foreach (var target in FindCallTargets(ifs.ThenBlock, domains, boundNames, moduleQualifiers))
                    yield return target;
                if (ifs.ElseBlock is not null)
                    foreach (var target in FindCallTargets(ifs.ElseBlock, domains, boundNames, moduleQualifiers))
                        yield return target;
                break;
            case CallExpr call:
                // The called NAME, in every spelling the parser produces. A
                // member-access target (`n.Inner()`) and a dotted one
                // (`Info.Amount.Big()`) are calls to `Inner` / `Big` just as
                // much as a bare identifier is — the UFCS lowering only changes
                // how they are WRITTEN, not who is called.
                //
                // Reading only the bare spelling made this inference disagree
                // with itself across the rewrite (#602 review round 21): run on
                // the source tree it missed the edge, run again on the lowered
                // tree it found it, so a caller was annotated Boolean by the
                // rewriter and emitted as `DomainOutcome<bool>` by the emitter.
                // That is round 14's rule — type the lowered node, not the
                // source spelling — and the answer here is to read a call graph
                // that does not depend on which side of the lowering it is
                // taken from.
                switch (call.Target)
                {
                    case IdentifierExpr id:
                        yield return id.Name;
                        break;
                    case MemberAccessExpr member:
                        yield return member.MemberName;
                        break;
                    // A dotted target is a call only when it is not a variant
                    // construction. `Status.Ready(1)` and `Shared.Ready(1)` are
                    // the same syntax and different constructs; classifying from
                    // the final segment made an unrelated emitting `Ready`
                    // anywhere in scope wrap the CONSTRUCTOR's containing
                    // function in `DomainOutcome<T>` and advertise an intent it
                    // does not have (#602 review round 23). The segments never
                    // say which — the head does.
                    case QualifiedIdentifierExpr { Parts.Count: >= 1 } qualified
                        when !ConstructsAVariant(qualified, domains, boundNames, moduleQualifiers):
                        yield return qualified.Parts[qualified.Parts.Count - 1];
                        break;
                }
                // …and any call nested inside the target's own receiver path.
                foreach (var target in FindCallTargets(call.Target, domains, boundNames, moduleQualifiers))
                    yield return target;
                foreach (var arg in call.Arguments)
                    foreach (var target in FindCallTargets(arg, domains, boundNames, moduleQualifiers))
                        yield return target;
                break;
            case MemberAccessExpr standalone:
                foreach (var target in FindCallTargets(standalone.Object, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case BinaryExpr bin:
                foreach (var target in FindCallTargets(bin.Left, domains, boundNames, moduleQualifiers))
                    yield return target;
                foreach (var target in FindCallTargets(bin.Right, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case WithExpr with:
                foreach (var target in FindCallTargets(with.Base, domains, boundNames, moduleQualifiers))
                    yield return target;
                foreach (var assignment in with.Assignments)
                    foreach (var target in FindCallTargets(assignment, domains, boundNames, moduleQualifiers))
                        yield return target;
                break;
            case FieldAssignment field:
                foreach (var target in FindCallTargets(field.Value, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null)
                        foreach (var target in FindCallTargets(seg.Index, domains, boundNames, moduleQualifiers))
                            yield return target;
                foreach (var target in FindCallTargets(indexed.Value, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    foreach (var target in FindCallTargets(assignment.Value, domains, boundNames, moduleQualifiers))
                        yield return target;
                break;
            case EmitStatement emit:
                foreach (var target in FindCallTargets(emit.Event, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case RejectStatement rej:
                foreach (var target in FindCallTargets(rej.Error, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
            case MatchExpr match:
                foreach (var target in FindCallTargets(match.Subject, domains, boundNames, moduleQualifiers))
                    yield return target;
                foreach (var arm in match.Arms)
                {
                    foreach (var target in FindCallTargets(arm.Body, domains, boundNames, moduleQualifiers))
                        yield return target;
                    if (arm.Guard is not null)
                        foreach (var target in FindCallTargets(arm.Guard, domains, boundNames, moduleQualifiers))
                            yield return target;
                }
                break;
            case LambdaExpr lambda:
                foreach (var target in FindCallTargets(lambda.Body, domains, boundNames, moduleQualifiers))
                    yield return target;
                break;
        }
    }
}
