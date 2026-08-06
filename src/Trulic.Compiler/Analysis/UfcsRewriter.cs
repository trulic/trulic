using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis;

internal static class UfcsRewriter
{
    private static readonly TypeRef UnknownLambdaParameterType = TypeRef.Simple("UnknownLambdaParam");

    /// <summary>
    /// The opaque type an arm/row binding gets when its payload type cannot be
    /// positively resolved. Binding a sentinel rather than REMOVING the name
    /// keeps both halves of the decline honest: nothing resolves through the
    /// unknown type (same as absence), yet the name still reads as a VALUE —
    /// so <see cref="VariantValueUnionType"/> declines a head the pattern
    /// bound instead of mistaking it for a visible union of the same name.
    /// Same exposure model as <see cref="UnknownLambdaParameterType"/>.
    /// </summary>
    private static readonly TypeRef UnresolvedArmBindingType = TypeRef.Simple("UnresolvedArmBinding");

    /// <summary>
    /// Cross-module call qualification context, active only on the code-gen
    /// path. <see cref="_importedFunctionClasses"/> maps an imported function
    /// name to the C# static class it is emitted into (e.g. <c>Clamp</c> →
    /// <c>SharedFunctions</c>), used for bare calls.
    /// <see cref="_aliasQualifiedFunctionClasses"/> is keyed by
    /// <c>(import-alias, function-name)</c> so an alias-qualified
    /// <c>Shared.Clamp(...)</c> resolves to the class of the module that
    /// alias actually names — two imported modules exporting a same-named
    /// function therefore stay distinct. Held in thread-local state because
    /// <see cref="RewriteModule"/> walks the whole tree through many helpers;
    /// it is set for the duration of a single rewrite and cleared afterwards.
    /// The semantic-analysis path leaves it null, so name resolution there is
    /// unaffected.
    /// </summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _importedFunctionClasses;

    [ThreadStatic]
    private static IReadOnlyDictionary<(string Alias, string Function), string>? _aliasQualifiedFunctionClasses;

    /// <summary>
    /// This module's own functions and the C# static class they are emitted
    /// into (<c>{ShortName}Functions</c>). A UFCS call lowers a member access to
    /// a BARE call (<c>value.Validate()</c> → <c>Validate(value)</c>), and a bare
    /// name only resolves inside that class — so every emit target that is not
    /// the functions class (an alias struct, a shape/entity record, a
    /// <c>…Transitions</c> class, a projection class) needs the call qualified or
    /// the emitted C# names nothing. Set only on the C# emission path, where the
    /// emit target is known; the SMT/logic-hash and analysis paths leave it null
    /// so the verification encoding and the logic hash never see the qualifier.
    /// </summary>
    [ThreadStatic]
    private static string? _localFunctionClass;

    [ThreadStatic]
    private static HashSet<string>? _localFunctionNames;

    /// <summary>
    /// True while rewriting a declaration whose emitted code lands somewhere
    /// OTHER than the module's functions class. Inside the functions class a
    /// bare call already resolves to its sibling, so it is left alone and the
    /// emitted function bodies are unchanged.
    /// </summary>
    [ThreadStatic]
    private static bool _qualifyLocalCalls;

    /// <summary>
    /// Maps each union name to its set of variant names, so a bare
    /// identifier pattern in a <c>match</c> arm (e.g. <c>Draft</c>) can be
    /// qualified to the C# type pattern <c>OrderStatus.Draft_</c>. Held in
    /// thread-local state for the duration of a single rewrite.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<string, HashSet<string>>? _unionVariants;

    /// <summary>
    /// The variant-domain owner (#613) for this module's scope, and the single
    /// answer to "does this variant exist / who owns it / what is its payload".
    /// A variant is not a declared type, so its payload is absent from the
    /// module's shape/entity/trait field map; a projection handler's
    /// event-payload binding is typed by its variant, and this is what lets a
    /// member access on that binding (<c>evt.G</c>) resolve. Built on both the
    /// analysis and the code-gen path, so the two agree on what a handler
    /// body's names mean.
    /// </summary>
    [ThreadStatic]
    private static VariantDomainIndex? _variantDomains;

    /// <summary>
    /// What each spellable module prefix BINDS in this module (#592 review).
    /// A qualified pattern may be re-rooted only when its prefix binds the
    /// module that DECLARED the subject's union; anything else names something
    /// this module cannot legally see and is left exactly as written, so the
    /// emitted C# still refuses it (see <see cref="QualifierNamesOwner"/>).
    /// </summary>
    [ThreadStatic]
    private static ImportBindings? _importBindings;

    /// <summary>True while rewriting for code generation (no symbol table).</summary>
    [ThreadStatic]
    private static bool _codeGenPath;

    /// <summary>
    /// True only while rewriting for C# source emission (<see cref="CodeGen.CSharpEmitter"/>).
    /// The symbol-less code-gen path is shared by SMT VC generation, proof/conjecture
    /// key derivation and logic hashing, so it is too broad to gate the alias-comparison
    /// <c>.Value</c> lowering: that lowering exists purely to dodge a C# overload-resolution
    /// footgun (#371) and must not perturb the verification encoding or logic hash. This
    /// flag scopes it to the one path that emits compilable C#.
    /// </summary>
    [ThreadStatic]
    private static bool _csharpEmissionPath;

    /// <summary>
    /// Constrained type aliases visible to the module, mapped to their declared
    /// base type. A decision table's input variable (or a <c>match</c> subject,
    /// per #289) typed by an alias is rewritten to a <c>.Value</c> access so the
    /// table's constant and relational patterns match against the alias's
    /// primitive base. The base may itself be an alias
    /// (<c>type Cents: Integer; type Amount: Cents</c>), so the chain is walked
    /// to the underlying primitive — see <see cref="AliasUnwrapDepth"/>.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<string, AliasEntry>? _aliasBaseByName;

    /// <summary>An alias's base type and the module that DECLARED it. The
    /// declaring module is what lets a chain continue in the alias's OWN scope
    /// rather than the consumer's — see <see cref="ResolveVariantDomain"/>.</summary>
    private readonly record struct AliasEntry(TypeRef Base, string DeclaringModule);

    /// <summary>
    /// Variant domains visible inside a module OTHER than the one being
    /// rewritten, built on demand and cached for the rewrite. Needed because an
    /// alias chain that leaves the consumer's scope must keep resolving in the
    /// scope of whoever declared the alias.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<string, VariantDomainIndex>? _domainsByModule;

    [ThreadStatic]
    private static IReadOnlyDictionary<string, ModuleDecl>? _moduleLookup;

    /// <summary>The module being rewritten. The alias walk canonicalises a
    /// hop that stays in this module back to its null scope spelling.</summary>
    [ThreadStatic]
    private static string? _consumingModuleName;

    /// <summary>
    /// Shape field names that an unqualified identifier inside the current
    /// transition entry should resolve to — rewritten to <c>self.&lt;field&gt;</c>
    /// so the generated transition method (which receives the shape as
    /// <c>self</c>) compiles. Null outside a transition entry.
    /// </summary>
    [ThreadStatic]
    private static HashSet<string>? _transitionFieldRefs;

    /// <summary>
    /// Build a reusable module-name lookup with first-wins semantics so duplicate
    /// module names don't throw. Orchestrators that emit per-module should call
    /// this once and pass the result to <see cref="RewriteModule"/> via
    /// <c>moduleLookup</c> to avoid rebuilding on every call.
    /// </summary>
    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
        {
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        }
        return lookup;
    }

    public static ModuleDecl RewriteModule(
        ModuleDecl module,
        SymbolTable? symbols = null,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        IReadOnlyDictionary<string, string>? importedFunctionClasses = null,
        IReadOnlyDictionary<(string Alias, string Function), string>? aliasQualifiedFunctionClasses = null,
        bool csharpEmission = false)
    {
        _importedFunctionClasses = importedFunctionClasses;
        _aliasQualifiedFunctionClasses = aliasQualifiedFunctionClasses;
        _csharpEmissionPath = csharpEmission;
        try
        {
            return RewriteModuleCore(module, symbols, allModules, moduleLookup);
        }
        finally
        {
            _importedFunctionClasses = null;
            _aliasQualifiedFunctionClasses = null;
            _unionVariants = null;
            _variantDomains = null;
            _importBindings = null;
            _codeGenPath = false;
            _csharpEmissionPath = false;
            _transitionFieldRefs = null;
            _aliasBaseByName = null;
            _domainsByModule = null;
            _moduleLookup = null;
            _consumingModuleName = null;
            _localFunctionClass = null;
            _localFunctionNames = null;
            _qualifyLocalCalls = false;
        }
    }

    private static ModuleDecl RewriteModuleCore(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        // Include zero-arg pure functions: they can never be UFCS *targets*
        // (TryRewriteUfcsCall enforces Params.Count > 0), but TryResolveExprType
        // needs to know their return types so a `let x = ZeroArgFn()` binding
        // can resolve, allowing a downstream `x.OtherFn()` UFCS call to lower.
        var functionsByName = module.Declarations
            .OfType<FunctionDecl>()
            .Where(f => f.Kind == FunctionKind.Pure)
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // Supplement with imported pure functions from the symbol table so that
        // UFCS works on functions imported from other modules (semantic analysis path).
        if (symbols is not null)
        {
            foreach (var entry in symbols.AllFunctions)
            {
                if (entry.Declaration is FunctionDecl importedFunc &&
                    importedFunc.Kind == FunctionKind.Pure &&
                    !functionsByName.ContainsKey(entry.Name))
                {
                    functionsByName[entry.Name] = importedFunc;
                }
            }
        }
        else if (moduleLookup is not null || allModules is not null)
        {
            // Fallback for code-gen and test-emitter call sites that have module
            // declarations available but no symbol table.
            // Prefer a precomputed lookup (orchestrators should pass one to avoid
            // O(N²) when emitting per module). If only `allModules` is supplied,
            // build a first-wins map so duplicate module names don't throw —
            // duplicate-module diagnostics elsewhere handle the error case.
            var moduleByName = moduleLookup ?? BuildModuleLookup(allModules!);

            foreach (var import in module.Imports)
            {
                if (!moduleByName.TryGetValue(import.ModulePath, out var sourceModule))
                    continue;

                // Hoist the imported-name set out of the per-function filter so
                // it isn't re-evaluated for every pure function in the source.
                var importedNames = import.TypeList.Count > 0
                    ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                    : null;

                foreach (var func in sourceModule.Declarations.OfType<FunctionDecl>())
                {
                    if (func.Kind != FunctionKind.Pure)
                        continue;
                    if (importedNames is not null && !importedNames.Contains(func.Name))
                        continue;
                    if (!functionsByName.ContainsKey(func.Name))
                        functionsByName[func.Name] = func;
                }
            }
        }

        // Build a combined field-lookup from shapes, entities, and traits for
        // member-access resolution (trait-typed subjects resolve their fields too).
        var typeFieldsByName = new Dictionary<string, IReadOnlyList<FieldDecl>>(StringComparer.Ordinal);
        foreach (var s in module.Declarations.OfType<ShapeDecl>())
            typeFieldsByName[s.Name] = s.Fields;
        foreach (var e in module.Declarations.OfType<EntityDecl>())
            typeFieldsByName[e.Name] = e.Fields;
        foreach (var t in module.Declarations.OfType<TraitDecl>())
            typeFieldsByName[t.Name] = t.Fields;

        // The variant-domain owner (#613) indexes the module itself plus its
        // *direct* imports only. Imports are not transitive — a module does not
        // re-export what it imports (SymbolTable.ImportFrom binds only the
        // source module's own declarations) — and each import's type filter is
        // honored, so only actually-visible domains contribute.
        //
        // Built on BOTH paths, because its payload half types a projection
        // handler's event-payload binding. Its name half feeds bare-pattern
        // qualification and is read code-gen-only (below), so the match
        // exhaustiveness analyzer keeps seeing variant names directly.
        //
        // `allModules`/`moduleLookup` are supplied by code gen and VC
        // generation; SemanticAnalyzer does NOT (it passes the symbol table
        // alone), so on the analysis path this index holds the module's OWN
        // declarations only. A projection whose event union is IMPORTED
        // therefore does not type its payload binding during analysis, and a
        // UFCS call on that payload (`evt.G.Risky()`) is left un-lowered —
        // measured: TRULIC2095 fires for a local event union and is missed for
        // an imported one. Code gen still lowers both, so nothing is
        // mis-emitted; the gap is a missed analysis-path diagnostic, and
        // closing it means widening what SemanticAnalyzer passes here. Tracked
        // separately — do not "fix" it by assuming this index is complete on
        // the analysis path.
        var variantDomains = VariantDomains.BuildIndex(module, allModules, moduleLookup);
        _variantDomains = variantDomains;

        // What each spellable prefix.member binds (see the field docs). Built
        // by the shared owner from exactly what SymbolTable.ImportFrom binds:
        // the implicit alias of a plain `import Probe.Lib` (`Lib`) is a
        // spelling, and selective type lists are honoured per MEMBER, so two
        // disjoint selective imports under one alias stay distinct.
        _importBindings = ImportBindings.For(
            module,
            moduleLookup ?? (allModules is not null ? BuildModuleLookup(allModules) : null));

        // The module's own functions, and the class they emit into. Read only by
        // QualifyCrossModuleCall, and only for declarations that emit outside
        // that class (see `_qualifyLocalCalls`).
        if (_csharpEmissionPath)
        {
            var localNames = new HashSet<string>(
                module.Declarations.OfType<FunctionDecl>().Select(f => f.Name), StringComparer.Ordinal);
            if (localNames.Count > 0)
            {
                _localFunctionNames = localNames;
                _localFunctionClass = EmittedTypeNames.FunctionsClass(module.Name);
            }
        }

        _codeGenPath = symbols is null;
        if (symbols is null)
        {
            // Index alias names across every visible module (aliases are
            // often declared in a shared module and used cross-module).
            //
            // THIS INDEX IS UNSCOPED, and that is a known defect being fixed in
            // PR #638, not here: it ignores imports entirely and resolves a
            // simple name first-wins across the whole compilation, so an alias
            // in a module this one never imported can win. Since
            // CodeGenPipeline.EmitProject orders modules by NAME, which one wins
            // is decided by alphabetical accident — reproducibly, on every
            // machine. `ResolveVariantDomain` below reads it, so the alias-chain
            // half of a subject's domain inherits the flaw; the union half is
            // properly scoped via VariantDomains.BuildIndex. Measured faces are
            // committed as probes/620-alias-index-scope. Do NOT add a second
            // scoped index here: #638 replaces this block with
            // BuildVisibleAliasIndex (module + direct imports, selective filters
            // honoured, poison-on-conflict) and this PR rebases onto it.
            var aliasSource = allModules ?? (IReadOnlyList<ModuleDecl>)[module];
            var aliasBase = new Dictionary<string, AliasEntry>(StringComparer.Ordinal);
            foreach (var m in aliasSource)
                foreach (var a in m.Declarations.OfType<TypeAliasDecl>())
                    if (!aliasBase.ContainsKey(a.Name)) // first-wins on duplicate names
                        aliasBase[a.Name] = new AliasEntry(a.BaseType, m.Name);
            _aliasBaseByName = aliasBase;
            _moduleLookup = moduleLookup
                ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
            _domainsByModule = new Dictionary<string, VariantDomainIndex>(StringComparer.Ordinal);
            _consumingModuleName = module.Name;

            // Index every visible variant domain — the module itself plus its
            // *direct* imports only (imports are not transitive, and each
            // import's type filter is honored), via the single variant-domain
            // owner (#613). The owner covers unions AND errors, with the
            // EFFECTIVE error variants (extern faults, the injected
            // InvalidState), so a match on an error-typed subject qualifies
            // its arms exactly like a union subject's.
            var unionVariants = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var domain in variantDomains.Domains)
            {
                if (!unionVariants.ContainsKey(domain.Name))
                    unionVariants[domain.Name] = new HashSet<string>(
                        domain.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal);
            }
            _unionVariants = unionVariants;
        }

        var declarations = module.Declarations
            .Select(decl => RewriteDeclaration(decl, functionsByName, typeFieldsByName))
            .ToList();

        return module with { Declarations = declarations };
    }

    private static AstNode RewriteDeclaration(
        AstNode decl,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        // A function's body and checks emit INTO the module's functions class,
        // where a bare call already resolves; every other declaration emits into
        // a type of its own, where it does not.
        _qualifyLocalCalls = decl is not FunctionDecl;
        try
        {
            return decl switch
            {
                FunctionDecl func => RewriteFunctionDecl(func, functionsByName, typeFieldsByName),
                ShapeDecl shape => RewriteShapeDecl(shape, functionsByName, typeFieldsByName),
                EntityDecl entity => RewriteEntityDecl(entity, functionsByName, typeFieldsByName),
                ProjectionDecl projection => RewriteProjectionDecl(projection, functionsByName, typeFieldsByName),
                TypeAliasDecl alias => RewriteTypeAliasDecl(alias, functionsByName, typeFieldsByName),
                _ => decl,
            };
        }
        finally
        {
            _qualifyLocalCalls = false;
        }
    }

    private static Dictionary<string, TypeRef> NewScope() =>
        new(StringComparer.Ordinal);

    private static Dictionary<string, TypeRef> CopyScope(IReadOnlyDictionary<string, TypeRef> scope)
    {
        var copy = new Dictionary<string, TypeRef>(scope.Count, StringComparer.Ordinal);
        foreach (var kv in scope)
            copy[kv.Key] = kv.Value;
        return copy;
    }

    private static Dictionary<string, TypeRef> ScopeFromParams(IEnumerable<ParamDecl> parameters)
    {
        var scope = NewScope();
        foreach (var param in parameters)
            scope[param.Name] = param.Type;
        return scope;
    }

    private static FunctionDecl RewriteFunctionDecl(
        FunctionDecl func,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var paramScope = ScopeFromParams(func.Params);

        var body = func.Body is null
            ? null
            : RewriteBlock(func.Body, new Dictionary<string, TypeRef>(paramScope, StringComparer.Ordinal), functionsByName, typeFieldsByName);

        var checks = func.Checks
            .Select(c => RewriteCheckClause(c, paramScope, functionsByName, typeFieldsByName))
            .ToList();

        // A Result-returning function's verify subject is its unwrapped success
        // type (the manifest binds `__value = __result.Value`), so seed the
        // predicate scope from that type rather than the `Result` wrapper.
        var verifySubjectScope = BuildSubjectScope(ExternContracts.GetSuccessType(func), typeFieldsByName);
        var verifyBlocks = func.VerifyBlocks
            .Select(vb => RewriteVerifyBlock(vb, verifySubjectScope, functionsByName, typeFieldsByName))
            .ToList();

        var proofBlocks = func.ProofBlocks
            .Select(pb => RewriteProofBlock(pb, func, functionsByName, typeFieldsByName))
            .ToList();

        var conjectureBlocks = func.ConjectureBlocks
            .Select(cb => RewriteConjectureBlock(cb, func, functionsByName, typeFieldsByName))
            .ToList();

        return func with
        {
            Body = body,
            Checks = checks,
            VerifyBlocks = verifyBlocks,
            ProofBlocks = proofBlocks,
            ConjectureBlocks = conjectureBlocks,
        };
    }

    private static ProofBlock RewriteProofBlock(
        ProofBlock proof,
        FunctionDecl enclosingFunction,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = BuildBindingScope(proof.Bindings, enclosingFunction);
        var where = proof.Where is null
            ? null
            : RewriteExpr(proof.Where, scope, functionsByName, typeFieldsByName);
        var assertions = proof.Assertions
            .Select(a => RewriteVerifyAssertion(a, scope, functionsByName, typeFieldsByName))
            .ToList();
        return proof with { Where = where, Assertions = assertions };
    }

    private static ConjectureBlock RewriteConjectureBlock(
        ConjectureBlock conjecture,
        FunctionDecl enclosingFunction,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = BuildBindingScope(conjecture.Bindings, enclosingFunction);
        var where = conjecture.Where is null
            ? null
            : RewriteExpr(conjecture.Where, scope, functionsByName, typeFieldsByName);
        var assertions = conjecture.Assertions
            .Select(a => RewriteVerifyAssertion(a, scope, functionsByName, typeFieldsByName))
            .ToList();
        return conjecture with { Where = where, Assertions = assertions };
    }

    /// <summary>
    /// Forall bindings carry an optional <c>: Type</c>; when absent the
    /// binding inherits the enclosing function parameter that shares its
    /// name (per <c>ForallBinding</c> docs). The resolved scope is what
    /// UFCS lowering needs to pick a receiver type for a chained call like
    /// <c>n.Double()</c> in a proof body.
    /// </summary>
    private static Dictionary<string, TypeRef> BuildBindingScope(
        IReadOnlyList<ForallBinding> bindings, FunctionDecl enclosingFunction)
    {
        var scope = NewScope();
        foreach (var binding in bindings)
        {
            var type = binding.Type ?? enclosingFunction.Params
                .FirstOrDefault(p => p.Name == binding.Name)?.Type;
            if (type is not null) scope[binding.Name] = type;
        }
        return scope;
    }

    /// <summary>
    /// Rewrites a verify block's assertions under <paramref name="subjectScope"/>
    /// — the field-name → type map of the verify subject. Seeding it lets UFCS
    /// lowering pick a receiver for a call on a bare subject field (e.g.
    /// <c>Amount.IsPositive()</c> -&gt; <c>IsPositive(Amount)</c>); without it the
    /// call stays a member access and the emitted manifest, after rooting to
    /// <c>__value.Amount.IsPositive()</c>, fails to compile on a primitive field.
    /// The subject is the function's result, the transition's host shape, or the
    /// projection's state shape, so this is shared across all three contexts.
    /// </summary>
    private static VerifyBlock RewriteVerifyBlock(
        VerifyBlock block,
        IReadOnlyDictionary<string, TypeRef> subjectScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var assertions = block.Assertions
            .Select(a => RewriteVerifyAssertion(a, CopyScope(subjectScope), functionsByName, typeFieldsByName))
            .ToList();
        return block with { Assertions = assertions };
    }

    /// <summary>
    /// Field name -&gt; type scope for a verify subject (a shape/entity/trait
    /// return type). Empty when the type has no known fields, leaving bare
    /// identifiers unresolved exactly as before.
    /// </summary>
    private static Dictionary<string, TypeRef> BuildSubjectScope(
        TypeRef? subjectType,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = NewScope();
        if (subjectType is not null && typeFieldsByName.TryGetValue(subjectType.Name, out var fields))
            foreach (var f in fields)
                scope[f.Name] = f.Type;
        return scope;
    }

    private static VerifyAssertion RewriteVerifyAssertion(
        VerifyAssertion assertion,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        // Verify assertion inputs and expectations have no named scope —
        // they're standalone expressions. UFCS lowering still applies when
        // the receiver type is statically resolvable (e.g. nested CallExpr,
        // ConstructExpr, qualified example reference). Proof / conjecture
        // bodies pass a populated `scope` so UFCS calls receiving a forall
        // binding (e.g. `n.Double()`) can lower too.
        var inputs = assertion.Inputs
            .Select(i => RewriteExpr(i, scope, functionsByName, typeFieldsByName))
            .ToList();
        var expected = RewriteVerifyExpectation(assertion.Expected, scope, functionsByName, typeFieldsByName);
        return assertion with { Inputs = inputs, Expected = expected };
    }

    private static VerifyExpectation RewriteVerifyExpectation(
        VerifyExpectation expected,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        return expected with
        {
            EqualityValue = expected.EqualityValue is null
                ? null
                : RewriteExpr(expected.EqualityValue, scope, functionsByName, typeFieldsByName),
            PatternItems = expected.PatternItems?
                .Select(item => item.Field is not null
                    ? item with { Field = (FieldAssignment)RewriteExpr(item.Field, scope, functionsByName, typeFieldsByName) }
                    : item with { Predicate = RewriteExpr(item.Predicate!, scope, functionsByName, typeFieldsByName) })
                .ToList(),
            RejectsValue = expected.RejectsValue is null
                ? null
                : RewriteExpr(expected.RejectsValue, scope, functionsByName, typeFieldsByName),
            EmitsValues = expected.EmitsValues?
                .Select(e => RewriteExpr(e, scope, functionsByName, typeFieldsByName))
                .ToList(),
        };
    }

    private static ShapeDecl RewriteShapeDecl(
        ShapeDecl shape,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        // Shape checks and transition arrow checks reference fields by bare
        // name (e.g. `check amount == Total ...`), so the field set forms
        // the implicit scope.
        var fieldScope = NewScope();
        foreach (var field in shape.Fields)
            fieldScope[field.Name] = field.Type;

        var checks = shape.Checks
            .Select(c => RewriteCheckClause(c, fieldScope, functionsByName, typeFieldsByName))
            .ToList();

        var examples = shape.Examples
            .Select(e => RewriteExampleBlock(e, functionsByName, typeFieldsByName))
            .ToList();

        var transitions = shape.Transitions is null
            ? null
            : RewriteTransitionsBlock(shape.Transitions, fieldScope, functionsByName, typeFieldsByName);

        return shape with
        {
            Checks = checks,
            Examples = examples,
            Transitions = transitions,
        };
    }

    private static EntityDecl RewriteEntityDecl(
        EntityDecl entity,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var fieldScope = NewScope();
        foreach (var field in entity.Fields)
            fieldScope[field.Name] = field.Type;

        var checks = entity.Checks
            .Select(c => RewriteCheckClause(c, fieldScope, functionsByName, typeFieldsByName))
            .ToList();

        var examples = entity.Examples
            .Select(e => RewriteExampleBlock(e, functionsByName, typeFieldsByName))
            .ToList();

        var transitions = entity.Transitions is null
            ? null
            : RewriteTransitionsBlock(entity.Transitions, fieldScope, functionsByName, typeFieldsByName);

        return entity with
        {
            Checks = checks,
            Examples = examples,
            Transitions = transitions,
        };
    }

    private static CheckClause RewriteCheckClause(
        CheckClause check,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var localScope = CopyScope(scope);
        return check with
        {
            Condition = RewriteExpr(check.Condition, localScope, functionsByName, typeFieldsByName),
            RejectsExpr = RewriteExpr(check.RejectsExpr, localScope, functionsByName, typeFieldsByName),
        };
    }

    private static ExampleBlock RewriteExampleBlock(
        ExampleBlock example,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var emptyScope = NewScope();
        var assignments = example.Assignments
            .Select(a => (FieldAssignment)RewriteExpr(a, emptyScope, functionsByName, typeFieldsByName))
            .ToList();
        return example with { Assignments = assignments };
    }

    private static TransitionsBlock RewriteTransitionsBlock(
        TransitionsBlock transitions,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var entries = transitions.Entries
            .Select(e => RewriteTransitionEntry(e, shapeFieldScope, functionsByName, typeFieldsByName))
            .ToList();
        // A transition's verify subject is the host shape, so its fields seed
        // the predicate scope (e.g. `Amount.IsPositive()` lowers the same way
        // it does for a function verify).
        var verifyBlocks = transitions.VerifyBlocks
            .Select(vb => RewriteVerifyBlock(vb, shapeFieldScope, functionsByName, typeFieldsByName))
            .ToList();
        return transitions with { Entries = entries, VerifyBlocks = verifyBlocks };
    }

    private static TransitionEntry RewriteTransitionEntry(
        TransitionEntry entry,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = CopyScope(shapeFieldScope);
        foreach (var param in entry.Params)
            scope[param.Name] = param.Type;

        // Inside a transition, an unqualified shape-field reference must be
        // rewritten to `self.<field>` for code gen. Transition parameters
        // shadow fields and stay unqualified.
        var prevFieldRefs = _transitionFieldRefs;
        if (_codeGenPath)
        {
            var paramNames = new HashSet<string>(entry.Params.Select(p => p.Name), StringComparer.Ordinal);
            _transitionFieldRefs = new HashSet<string>(
                shapeFieldScope.Keys.Where(k => !paramNames.Contains(k)), StringComparer.Ordinal);
        }

        var arrows = entry.Arrows
            .Select(a => RewriteTransitionArrow(a, scope, functionsByName, typeFieldsByName))
            .ToList();

        _transitionFieldRefs = prevFieldRefs;
        return entry with { Arrows = arrows };
    }

    private static TransitionArrow RewriteTransitionArrow(
        TransitionArrow arrow,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var checks = arrow.Checks
            .Select(c => RewriteCheckClause(c, scope, functionsByName, typeFieldsByName))
            .ToList();

        var withUpdates = arrow.WithUpdates
            .Select(w => (FieldAssignment)RewriteExpr(w, CopyScope(scope), functionsByName, typeFieldsByName))
            .ToList();

        return arrow with { Checks = checks, WithUpdates = withUpdates };
    }

    private static ProjectionDecl RewriteProjectionDecl(
        ProjectionDecl projection,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var initBlock = RewriteBlock(projection.InitBlock, NewScope(), functionsByName, typeFieldsByName);
        var handlers = projection.Handlers
            .Select(h => RewriteWhenHandler(h, projection, functionsByName, typeFieldsByName))
            .ToList();
        // A projection's verify subject is its state, held in a shape that
        // shares the projection's name by convention, so its fields seed the
        // predicate scope (e.g. `Count.IsPositive()` lowers to `IsPositive(Count)`).
        var subjectScope = BuildSubjectScope(TypeRef.Simple(projection.Name), typeFieldsByName);
        var verifyBlocks = projection.VerifyBlocks
            .Select(vb => RewriteVerifyBlock(vb, subjectScope, functionsByName, typeFieldsByName))
            .ToList();
        return projection with { InitBlock = initBlock, Handlers = handlers, VerifyBlocks = verifyBlocks };
    }

    /// <summary>
    /// The value scope a <c>when</c> handler body sees — the same scope
    /// <c>Binding.CodeRootEnumerator</c> and <c>TransitionAnalyzer.ProjectionScope</c>
    /// already bind: the implicit <c>state</c> accumulator, typed by the
    /// projection's state shape (which shares the projection's name by
    /// convention), plus the event-payload binding.
    /// <para>
    /// A variant is not a declared type, so its payload fields are absent from
    /// the module's shape/entity/trait field index and a member access on the
    /// binding could not be typed (#595). The binding is therefore typed
    /// OWNER-QUALIFIED as <c>Union.Variants.Variant</c> — the binder's spelling —
    /// and that key overlaid onto the field index for the duration of the
    /// handler. Qualifying it keeps a same-named variant of another union out
    /// and can never shadow a declared type, whose names are always undotted.
    /// Without a resolvable subject type a bare variant pattern in a
    /// <c>match</c> over either spelling stayed bare and the emitted C# named
    /// nothing (CS0103).
    /// </para>
    /// </summary>
    private static WhenHandler RewriteWhenHandler(
        WhenHandler handler,
        ProjectionDecl projection,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = NewScope();
        scope["state"] = TypeRef.Simple(projection.Name);

        var payload = LookupVariantFields(projection.EventUnion.Name, handler.EventVariantName);
        if (payload is null)
        {
            // The event union is not visible here — an unresolved `handles`
            // target, or one whose module this rewrite was not given. Fall back
            // to the bare variant name: nothing can resolve through it, which is
            // the same conservative pass-through as before.
            scope[handler.BindingName] = TypeRef.Simple(handler.EventVariantName);
            return handler with
            {
                Body = RewriteBlock(handler.Body, scope, functionsByName, typeFieldsByName),
            };
        }

        var bindingTypeName = $"{projection.EventUnion.Name}.Variants.{handler.EventVariantName}";
        scope[handler.BindingName] = TypeRef.Simple(bindingTypeName);

        var handlerTypeFields = new Dictionary<string, IReadOnlyList<FieldDecl>>(
            typeFieldsByName.Count + 1, StringComparer.Ordinal);
        foreach (var kv in typeFieldsByName)
            handlerTypeFields[kv.Key] = kv.Value;
        handlerTypeFields[bindingTypeName] = payload;

        return handler with
        {
            Body = RewriteBlock(handler.Body, scope, functionsByName, handlerTypeFields),
        };
    }

    /// <summary>
    /// The declared payload fields of <paramref name="variantName"/> in
    /// <paramref name="unionName"/>, or null when the union or the variant is
    /// not visible. A projection's <c>handles</c> target is a single type
    /// identifier — <c>handles L.Events</c> does not parse (TRULIC1001) — so the
    /// name is always undotted and matches the index's key directly.
    /// </summary>
    private static IReadOnlyList<FieldDecl>? LookupVariantFields(string unionName, string variantName)
        => _variantDomains?.DomainOf(unionName)?.PayloadOf(variantName);

    /// <summary>
    /// A refined alias's <c>check</c> clauses range over the implicit subject
    /// <c>value</c>, typed by the alias's base — the same scope
    /// <c>TransitionAnalyzer.CheckGovernedFieldWrites</c> and
    /// <c>CodeRootEnumerator</c> already bind. Leaving it empty was the same
    /// defect as #595's projection handler: over a union-based alias a bare
    /// variant pattern in <c>check match value { … }</c> had no subject type to
    /// qualify against and emitted an unqualified name (CS0103).
    /// </summary>
    private static TypeAliasDecl RewriteTypeAliasDecl(
        TypeAliasDecl alias,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = NewScope();
        scope["value"] = alias.BaseType;
        var checks = alias.Checks
            .Select(c => RewriteCheckClause(c, scope, functionsByName, typeFieldsByName))
            .ToList();
        return alias with { Checks = checks };
    }

    private static Block RewriteBlock(
        Block block,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var statements = new List<AstNode>(block.Statements.Count);
        foreach (var statement in block.Statements)
            statements.Add(RewriteStatement(statement, scope, functionsByName, typeFieldsByName));

        var trailingExpr = block.TrailingExpr is null
            ? null
            : RewriteExpr(block.TrailingExpr, scope, functionsByName, typeFieldsByName);

        return block with { Statements = statements, TrailingExpr = trailingExpr };
    }

    private static AstNode RewriteStatement(
        AstNode statement,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (statement)
        {
            case LetStatement let:
            {
                var value = RewriteExpr(let.Value, scope, functionsByName, typeFieldsByName);
                var rewritten = let with { Value = value };
                var inferredType = let.TypeAnnotation ?? TryResolveExprType(value, scope, functionsByName, typeFieldsByName);
                if (inferredType is not null)
                    scope[let.Name] = inferredType;
                return rewritten;
            }
            case ReturnStatement ret:
                return ret with { Value = RewriteExpr(ret.Value, scope, functionsByName, typeFieldsByName) };
            case RejectStatement reject:
                return reject with { Error = RewriteExpr(reject.Error, scope, functionsByName, typeFieldsByName) };
            case EmitStatement emit:
                return emit with { Event = RewriteExpr(emit.Event, scope, functionsByName, typeFieldsByName) };
            case ExprStatement expr:
                return expr with { Expression = RewriteExpr(expr.Expression, scope, functionsByName, typeFieldsByName) };
            case IfStatement ifs:
                return ifs with
                {
                    Condition = RewriteExpr(ifs.Condition, scope, functionsByName, typeFieldsByName),
                    ThenBlock = RewriteBlock(ifs.ThenBlock, CopyScope(scope), functionsByName, typeFieldsByName),
                    ElseBlock = ifs.ElseBlock is null
                        ? null
                        : RewriteBlock(ifs.ElseBlock, CopyScope(scope), functionsByName, typeFieldsByName),
                };
            default:
                return statement;
        }
    }

    private static AstNode RewriteExpr(
        AstNode expr,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (expr)
        {
            case IdentifierExpr fieldId
                when _transitionFieldRefs is not null && _transitionFieldRefs.Contains(fieldId.Name):
                return new MemberAccessExpr(
                    new IdentifierExpr("self", fieldId.Location), fieldId.Name, fieldId.Location);

            case CallExpr call:
            {
                var target = RewriteExpr(call.Target, scope, functionsByName, typeFieldsByName);
                var arguments = call.Arguments
                    .Select(arg => RewriteExpr(arg, scope, functionsByName, typeFieldsByName))
                    .ToList();

                if (target is MemberAccessExpr memberAccess &&
                    TryRewriteUfcsCall(memberAccess, arguments, scope, functionsByName, typeFieldsByName, out var rewrittenCall))
                {
                    return rewrittenCall is CallExpr ufcsCall ? QualifyCrossModuleCall(ufcsCall) : rewrittenCall;
                }

                // A bare-identifier receiver parses as a qualified call target
                // (`Amount.IsPositive()` -> CallExpr(QualifiedIdentifierExpr)),
                // not a member access. Treat a two-part target whose head is a
                // scoped value as the same UFCS form; the receiver-type guard in
                // TryRewriteUfcsCall keeps module/type qualifiers (whose head is
                // not a value) from lowering.
                if (target is QualifiedIdentifierExpr { Parts.Count: 2 } qualifiedTarget)
                {
                    // The receiver is TYPED from the raw identifier — scope is
                    // keyed by the source name — but EMITTED through the
                    // expression walk. Inside a transition an unqualified shape
                    // field must reach the generated method's `self`, and
                    // lowering `V.BigEnough()` straight to `BigEnough(V)`
                    // skipped that rewrite, emitting a receiver the transitions
                    // class has no name for (CS0103). The member-access spelling
                    // never had this hole: its receiver arrives already
                    // rewritten.
                    var receiver = new IdentifierExpr(qualifiedTarget.Parts[0], qualifiedTarget.Location);
                    if (TryRewriteUfcsCall(
                            new MemberAccessExpr(receiver, qualifiedTarget.Parts[1], qualifiedTarget.Location),
                            arguments, scope, functionsByName, typeFieldsByName, out var qualifiedUfcs))
                    {
                        if (qualifiedUfcs is not CallExpr qufcsCall)
                            return qualifiedUfcs;
                        var loweredArguments = new List<AstNode>(qufcsCall.Arguments);
                        loweredArguments[0] = RewriteExpr(receiver, scope, functionsByName, typeFieldsByName);
                        return QualifyCrossModuleCall(qufcsCall with { Arguments = loweredArguments });
                    }
                }

                return QualifyCrossModuleCall(call with { Target = target, Arguments = arguments });
            }
            case MemberAccessExpr member:
                return member with { Object = RewriteExpr(member.Object, scope, functionsByName, typeFieldsByName) };
            case IndexExpr index:
                return index with
                {
                    Collection = RewriteExpr(index.Collection, scope, functionsByName, typeFieldsByName),
                    Index = RewriteExpr(index.Index, scope, functionsByName, typeFieldsByName),
                };
            case BinaryExpr binary:
            {
                var left = RewriteExpr(binary.Left, scope, functionsByName, typeFieldsByName);
                var right = RewriteExpr(binary.Right, scope, functionsByName, typeFieldsByName);
                (left, right) = UnwrapAliasComparisonOperands(
                    binary, left, right, scope, functionsByName, typeFieldsByName);
                return binary with { Left = left, Right = right };
            }
            case UnaryExpr unary:
                return unary with { Operand = RewriteExpr(unary.Operand, scope, functionsByName, typeFieldsByName) };
            case WithExpr withExpr:
                return withExpr with
                {
                    Base = RewriteExpr(withExpr.Base, scope, functionsByName, typeFieldsByName),
                    Assignments = withExpr.Assignments
                        .Select(a => RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };
            case FieldAssignment field:
                return field with { Value = RewriteExpr(field.Value, scope, functionsByName, typeFieldsByName) };
            case IndexedFieldAssignment indexed:
                return indexed with
                {
                    Segments = indexed.Segments
                        .Select(segment => segment.Index is null
                            ? segment
                            : segment with { Index = RewriteExpr(segment.Index, scope, functionsByName, typeFieldsByName) })
                        .ToList(),
                    Value = RewriteExpr(indexed.Value, scope, functionsByName, typeFieldsByName),
                };
            case SomeExpr some:
                return some with { Value = RewriteExpr(some.Value, scope, functionsByName, typeFieldsByName) };
            case IfExpr ifExpr:
                return ifExpr with
                {
                    Condition = RewriteExpr(ifExpr.Condition, scope, functionsByName, typeFieldsByName),
                    ThenBranch = RewriteExpr(ifExpr.ThenBranch, scope, functionsByName, typeFieldsByName),
                    ElseBranch = RewriteExpr(ifExpr.ElseBranch, scope, functionsByName, typeFieldsByName),
                };
            case MatchExpr match:
            {
                var subjectType = TryResolveExprType(match.Subject, scope, functionsByName, typeFieldsByName);
                // A subject typed by an ALIAS over a union denotes that union's
                // variants (#620): the alias renames the union, so `Draft` is
                // as much a pattern of `type SA: Status` as it is of `Status`.
                var domain = ResolveVariantDomain(subjectType);
                var arms = match.Arms
                    .Select(arm =>
                    {
                        // The arm's own bindings shadow the host shape's
                        // fields across BOTH the guard and the body — a
                        // guard reads the payload the pattern bound just as
                        // the body does.
                        var shadowed = ShadowTransitionFields([arm.Pattern]);
                        // The pattern's payload bindings enter the guard/body
                        // scope, typed from the subject's variant domain (#664)
                        // — this is what lets a NESTED match over a payload
                        // binding resolve its own union and qualify its arms.
                        // An unresolvable binding is REMOVED, never left bound
                        // to an outer (shadowed) type.
                        var armScope = ArmScope(scope, arm.Pattern, domain);
                        try
                        {
                            return arm with
                            {
                                Pattern = QualifyVariantPattern(
                                    arm.Pattern, domain?.UnionName, domain?.Variants,
                                    domain?.DeclaringModule),
                                Guard = arm.Guard is null ? null : RewriteExpr(arm.Guard, armScope, functionsByName, typeFieldsByName),
                                Body = RewriteExpr(arm.Body, armScope, functionsByName, typeFieldsByName),
                            };
                        }
                        finally
                        {
                            RestoreShadowedTransitionFields(shadowed);
                        }
                    })
                    .ToList();
                return match with
                {
                    Subject = RewriteMatchSubject(
                        match, subjectType, domain, arms, scope, functionsByName, typeFieldsByName),
                    Arms = arms,
                };
            }
            case TableExpr table:
            {
                // A bare variant name in a table row (e.g. `Refused` in a
                // column whose input is a union) needs the same
                // `Union.Variants.Name` qualification a match arm gets —
                // resolved per column, since each input var has its own type.
                // An alias-typed column resolves through its chain to the union
                // it renames (#620), exactly as a match subject does. The
                // column's own `.Value` unwrap is already unconditional in
                // RewriteTableInputVar, so only the qualification was missing.
                var columns = table.InputVars
                    .Select(v => ResolveVariantDomain(
                        TryResolveExprType(v, scope, functionsByName, typeFieldsByName)))
                    .ToList();
                return table with
                {
                    InputVars = table.InputVars
                        .Select(v => RewriteTableInputVar(v, scope))
                        .ToList(),
                    Rows = table.Rows
                        .Select(row =>
                        {
                            // Every column's bindings are in scope for the row
                            // RESULT, so they shadow the host shape's fields
                            // across the whole row — including the patterns
                            // themselves, since an unqualified pattern falls
                            // through to the expression walk below.
                            var shadowed = ShadowTransitionFields(row.Patterns);
                            // Each column pattern's payload bindings enter the
                            // row RESULT's scope, typed from that column's own
                            // domain (#664) — folded left-to-right so a name
                            // repeated across columns takes its LAST column's
                            // type, matching the emitted single-tuple pattern.
                            var rowScope = scope;
                            for (var i = 0; i < row.Patterns.Count; i++)
                                rowScope = ArmScope(
                                    rowScope, row.Patterns[i], i < columns.Count ? columns[i] : null);
                            try
                            {
                                return row with
                                {
                                    Patterns = row.Patterns
                                        .Select((p, i) =>
                                        {
                                            var qualified = i < columns.Count
                                                ? QualifyVariantPattern(
                                                    p, columns[i]?.UnionName, columns[i]?.Variants,
                                                    columns[i]?.DeclaringModule)
                                                : p;
                                            return ReferenceEquals(qualified, p)
                                                ? RewriteExpr(p, scope, functionsByName, typeFieldsByName)
                                                : qualified;
                                        })
                                        .ToList(),
                                    Result = RewriteExpr(row.Result, rowScope, functionsByName, typeFieldsByName),
                                };
                            }
                            finally
                            {
                                RestoreShadowedTransitionFields(shadowed);
                            }
                        })
                        .ToList(),
                };
            }
            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => RewriteExpr(e, scope, functionsByName, typeFieldsByName)).ToList() };
            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };
            case LambdaExpr lambda:
            {
                var nestedScope = CopyScope(scope);
                nestedScope[lambda.Parameter] = UnknownLambdaParameterType;
                // A lambda parameter that shares a shape-field name must
                // shadow the field for the duration of the body — without
                // this the inner reference is silently retargeted from the
                // lambda's argument to the surrounding shape.
                var wasField = _transitionFieldRefs?.Remove(lambda.Parameter) ?? false;
                try
                {
                    return lambda with { Body = RewriteExpr(lambda.Body, nestedScope, functionsByName, typeFieldsByName) };
                }
                finally
                {
                    if (wasField) _transitionFieldRefs!.Add(lambda.Parameter);
                }
            }
            // A match arm body is never a bare expression: the parser wraps it
            // as a BLOCK or as a STATEMENT node (`ParseMatchArmBody` ->
            // `ParseStandaloneStatement`, so even `X => 1` arrives as an
            // ExprStatement). Falling through to the default therefore left the
            // contents of EVERY arm body un-rewritten — a nested match kept its
            // bare patterns, a UFCS call stayed a member access, an alias
            // comparison kept its #371 footgun, and a bare shape-field reference
            // inside a transition never became `self.<field>`. The scope is
            // copied so a `let` in one arm cannot leak into its siblings.
            case Block armBlock:
                return RewriteBlock(armBlock, CopyScope(scope), functionsByName, typeFieldsByName);
            case LetStatement or ReturnStatement or RejectStatement
                or EmitStatement or ExprStatement or IfStatement:
                return RewriteStatement(expr, CopyScope(scope), functionsByName, typeFieldsByName);
            case RoundedDivisionExpr rounded:
                return rounded with
                {
                    Left = RewriteExpr(rounded.Left, scope, functionsByName, typeFieldsByName),
                    Right = RewriteExpr(rounded.Right, scope, functionsByName, typeFieldsByName),
                };
            default:
                return expr;
        }
    }

    private static bool TryRewriteUfcsCall(
        MemberAccessExpr memberAccess,
        List<AstNode> arguments,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        out AstNode rewritten)
    {
        rewritten = memberAccess;

        if (IntrinsicMemberCalls.IsReserved(memberAccess.MemberName))
            return false;

        if (!functionsByName.TryGetValue(memberAccess.MemberName, out var function) ||
            function.Params.Count == 0)
        {
            return false;
        }

        var receiverType = TryResolveExprType(memberAccess.Object, scope, functionsByName, typeFieldsByName);
        if (receiverType is null || !TypeMatches(receiverType, function.Params[0].Type))
            return false;

        var rewrittenArguments = new List<AstNode>(arguments.Count + 1) { memberAccess.Object };
        rewrittenArguments.AddRange(arguments);
        rewritten = new CallExpr(new IdentifierExpr(function.Name, memberAccess.Location), rewrittenArguments, memberAccess.Location);
        return true;
    }

    private static TypeRef? TryResolveExprType(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (expr)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var type) ? type : null;
            case ConstructExpr construct:
                return construct.Type;
            case WithExpr withExpr:
                return TryResolveExprType(withExpr.Base, scope, functionsByName, typeFieldsByName);
            case MemberAccessExpr member:
            {
                var objectType = TryResolveExprType(member.Object, scope, functionsByName, typeFieldsByName);
                if (objectType is null || !typeFieldsByName.TryGetValue(objectType.Name, out var fields))
                    return null;

                return fields.FirstOrDefault(f => f.Name == member.MemberName)?.Type;
            }
            case QualifiedIdentifierExpr vqid:
                // A nullary variant VALUE (`Channel.RowFailure`) denotes a
                // value of the UNION, so an un-annotated `let` bound from one
                // types — and a `match` over that binding resolves its variant
                // domain. Mirrors the binder (ExpressionTypes.VariantValueUnion)
                // with the same positive-or-decline rule; the helper declines
                // whenever the head carries any competing claim.
                return VariantValueUnionType(vqid.Parts, scope, functionsByName, typeFieldsByName);
            case CallExpr call when call.Target is IdentifierExpr id && functionsByName.TryGetValue(id.Name, out var function):
                return function.ReturnType;
            case CallExpr call when call.Target is QualifiedIdentifierExpr qid:
            {
                // Qualified function call (e.g. Shared.Clamp(...)) parses to
                // CallExpr(QualifiedIdentifierExpr). Resolve via the joined
                // alias-qualified name first, then fall back to the bare name
                // for the common case where only the unqualified key is in
                // functionsByName.
                var qualifiedName = string.Join(".", qid.Parts);
                if (functionsByName.TryGetValue(qualifiedName, out var qFunction))
                    return qFunction.ReturnType;
                // A payload variant CONSTRUCTION (`Status.Ready(1)`) types as
                // its UNION, exactly like the nullary value spelling. Checked
                // BEFORE the bare-name fallback: the fallback is a heuristic
                // over the last segment alone, and a sibling function that
                // happens to share the variant's name must not re-type a
                // construction the union positively owns.
                if (VariantValueUnionType(qid.Parts, scope, functionsByName, typeFieldsByName) is { } constructedUnion)
                    return constructedUnion;
                if (functionsByName.TryGetValue(qid.Parts[^1], out var lastPartFunction))
                    return lastPartFunction.ReturnType;
                return null;
            }
            case IfExpr ifExpr:
            {
                var thenType = TryResolveExprType(ifExpr.ThenBranch, scope, functionsByName, typeFieldsByName);
                var elseType = TryResolveExprType(ifExpr.ElseBranch, scope, functionsByName, typeFieldsByName);
                return thenType is not null && elseType is not null && TypeMatches(thenType, elseType)
                    ? thenType
                    : null;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// The union/error type a two-segment variant VALUE
    /// (<c>Channel.RowFailure</c>) or variant CONSTRUCTION target
    /// (<c>Status.Ready(…)</c>) denotes, or null — the rewriter's mirror of
    /// <c>Binding.ExpressionTypes.VariantValueUnion</c>, read from the
    /// variant-domain owner (#613) so both paths agree. Positive determination
    /// only; every competing claim on the head declines:
    /// <list type="bullet">
    ///   <item>the head is a VALUE in scope (a param, let, lambda param, or an
    ///   arm binding — including one whose payload type did not resolve, which
    ///   the arm scope binds to an opaque sentinel precisely so it still reads
    ///   as a value here);</item>
    ///   <item>the pair spells a module-qualified TYPE reference
    ///   (<see cref="_importBindings"/> binds it);</item>
    ///   <item>the head names a visible shape/entity/trait (whose dotted
    ///   members are example references), a declared function, or (on the
    ///   code-gen path) a constrained alias.</item>
    /// </list>
    /// Anything longer than two segments declines exactly as before.
    /// </summary>
    private static TypeRef? VariantValueUnionType(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (parts.Count != 2) return null;
        var union = parts[0];
        if (scope.ContainsKey(union)) return null;
        var domain = _variantDomains?.DomainOf(union);
        if (domain is null || !domain.Declares(parts[1])) return null;
        if (_importBindings?.Bind(union, parts[1]) is not null) return null;
        if (typeFieldsByName.ContainsKey(union)
            || functionsByName.ContainsKey(union)
            || (_aliasBaseByName is not null && _aliasBaseByName.ContainsKey(union)))
        {
            return null;
        }
        return TypeRef.Simple(union);
    }

    /// <summary>
    /// Rewrites a variant pattern that names a variant of the match subject's
    /// union into the qualified C# type pattern that reaches the variant's
    /// backing record inside its nested <c>Variants</c> holder (#402):
    /// <list type="bullet">
    ///   <item>bare <c>Draft</c> → <c>OrderStatus.Variants.Draft</c>;</item>
    ///   <item>user-written qualified <c>OrderStatus.Draft</c> →
    ///   <c>OrderStatus.Variants.Draft</c> (#465) — without this the emitter
    ///   renders the static factory member, a value, which is not a valid type
    ///   pattern (CS0150);</item>
    ///   <item>alias- or module-qualified <c>L.OrderStatus.Draft</c> →
    ///   <c>OrderStatus.Variants.Draft</c> — the prefix is a Trulic-level name
    ///   with no C# counterpart and was spliced verbatim (CS0103).</item>
    /// </list>
    /// The wildcard <c>_</c> and patterns already routed through the
    /// <c>Variants</c> holder are left untouched (idempotent).
    /// </summary>
    private static AstNode QualifyVariantPattern(
        AstNode pattern, string? unionName, HashSet<string>? variants, string? declaringModule)
    {
        if (unionName is null || variants is null)
            return pattern;
        if (pattern is IdentifierExpr id && id.Name != "_" && variants.Contains(id.Name))
            return new QualifiedIdentifierExpr([unionName, "Variants", id.Name], id.Location);
        // Only the segment immediately BEFORE the variant names its owner, and
        // it must be the subject's own union — a pattern naming some other type
        // is a semantic error (TRULIC2098) that must surface as such, not be
        // silently re-rooted under the wrong Variants holder. Anything further
        // left is an import alias or a module path (`L.Ev.Stopped`,
        // `Alpha.Lib.Ev.Stopped`): Trulic-level names with no C# counterpart,
        // which the emitter spliced verbatim into a type pattern (CS0103). They
        // are dropped, because the emitted file carries a `using` for the
        // imported module's namespace — so `Union.Variants.Variant` is the form
        // that resolves, exactly as it already does for the bare spelling. This
        // is the owner rule the named-record branch below applies too.
        //
        // The prefix must itself name a module this one can SEE — its own name,
        // an imported module path, or an import alias. Accepting any prefix
        // would re-root `Gamma.Other.Ev.Started`, naming a union of a module
        // that was never imported, onto the subject's own `Ev`: the emitted C#
        // would then compile clean and match `Beta.Main.Ev.Started`, silently
        // answering a question the source did not ask.
        // `Union.Variants.Variant` is left alone: its owner segment is
        // `Variants`, never a union name, so the rewrite stays idempotent.
        if (pattern is QualifiedIdentifierExpr { Parts.Count: >= 2 } qid
            && qid.Parts[^2] == unionName
            && variants.Contains(qid.Parts[^1])
            && QualifierNamesOwner(qid, unionName, declaringModule))
            return new QualifiedIdentifierExpr([unionName, "Variants", qid.Parts[^1]], qid.Location);
        // Named-record destructuring pattern `Variant { … }` / `Union.Variant { … }`
        // (ADR-0013): qualify the construct type to the backing record
        // `Union.Variants.Variant` so it emits as a C# property pattern. The
        // owner rule is the same one applied above, visibility included — a
        // pattern like `Other.Rect { … }` over `Shape` must not be silently
        // re-rooted under `Shape.Variants`, and neither must
        // `Gamma.Other.Shape.Rect { … }` naming a module that was never
        // imported.
        if (pattern is ConstructExpr ctor)
        {
            var parts = ctor.Type.Name.Split('.');
            var variant = parts[^1];
            var ownerMatches = parts.Length < 2
                || (parts[^2] == unionName && QualifierNamesOwner(ctor, unionName, declaringModule));
            if (ownerMatches && variants.Contains(variant))
                return ctor with { Type = ctor.Type with { Name = $"{unionName}.Variants.{variant}" } };
        }
        // Positional destructuring pattern `Variant(binding)` /
        // `Union.Variant(binding)` (#586): qualify the TARGET by the same rules,
        // so the emitter reads the owner off the pattern instead of guessing it
        // from a bare-name registry. Without this a variant name shared by two
        // unions resolved to whichever was declared first, and a match on the
        // other union emitted a type pattern the host rejects (CS8121) — while
        // the bare spelling of the same pattern was already correct here.
        // Arguments are left untouched: they are sub-patterns, not variants of
        // the subject's union.
        if (pattern is CallExpr call)
        {
            var qualifiedTarget = QualifyVariantPattern(
                call.Target, unionName, variants, declaringModule);
            if (!ReferenceEquals(qualifiedTarget, call.Target))
                return call with { Target = qualifiedTarget };
        }
        return pattern;
    }

    /// <summary>
    /// The variant domain a subject / table-column type denotes, following
    /// alias chains through the single owner
    /// (<see cref="VariantDomains.ResolveThroughAliases"/>): the name itself
    /// when it is a union or error, otherwise the domain at the end of its
    /// alias chain (#620). <c>AliasHops</c> is how many <c>.Value</c> unwraps
    /// the emitted subject needs to reach that domain — zero for a direct union
    /// subject, one per alias hop otherwise.
    /// <para>
    /// A union name is preferred over an alias of the same name at every hop,
    /// which keeps the walk consistent with <see cref="_unionVariants"/>'s own
    /// first-wins order; a program declaring both is already TRULIC2003.
    /// Returns null off the code-gen path, where
    /// <see cref="_unionVariants"/> is not built and pattern qualification is
    /// a no-op.
    /// </para>
    /// </summary>
    private static VariantSubjectDomain? ResolveVariantDomain(TypeRef? type)
    {
        if (type is null || _unionVariants is null)
            return null;

        // The owner picks the lookup per hop: `stepAtHome` while still in the
        // CONSUMING module's own visible scope, `stepInDeclaringModule` once the
        // chain has left it. The DOMAIN half is properly scoped either way; the
        // ALIAS half reads `_aliasBaseByName`, which is unscoped — the known
        // #643 defect documented at its construction, and the reason the foreign
        // step is supplied at all rather than left null.
        var resolved = VariantDomains.ResolveThroughAliases<VariantSubjectDomain>(
            type.Name,
            _consumingModuleName,
            stepAtHome: name => StepIn(null, name),
            stepInDeclaringModule: (name, scopeModule) => StepIn(scopeModule, name),
            out var aliasHops);

        return resolved is null ? null : resolved with { AliasHops = aliasHops };
    }

    /// <summary>One hop of the subject-domain walk inside
    /// <paramref name="scopeModule"/> — or the consuming module when null.</summary>
    private static (VariantSubjectDomain? Domain, TypeRef? AliasBase, string? DeclaringModule) StepIn(
        string? scopeModule, string name)
    {
        var domain = LookupDomain(scopeModule, name);
        if (domain is not null)
            return (domain, null, null);
        if (_aliasBaseByName is null || !_aliasBaseByName.TryGetValue(name, out var alias))
            return (null, null, null);
        return (null, alias.Base, alias.DeclaringModule);
    }

    /// <summary>
    /// The variant domain <paramref name="name"/> denotes inside
    /// <paramref name="scopeModule"/> — or inside the module being rewritten
    /// when that is null.
    /// </summary>
    private static VariantSubjectDomain? LookupDomain(string? scopeModule, string name)
    {
        if (scopeModule is null)
        {
            if (!_unionVariants!.TryGetValue(name, out var vs))
                return null;
            var owner = _variantDomains?.DomainOf(name);
            return new VariantSubjectDomain(name, vs, 0, owner?.DeclaringModule, owner);
        }

        var index = DomainsVisibleIn(scopeModule);
        var found = index?.DomainOf(name);
        return found is null
            ? null
            : new VariantSubjectDomain(
                found.Name,
                new HashSet<string>(found.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal),
                0,
                found.DeclaringModule,
                found);
    }

    /// <summary>The variant domains visible inside <paramref name="moduleName"/>,
    /// built once per rewrite and cached.</summary>
    private static VariantDomainIndex? DomainsVisibleIn(string moduleName)
    {
        if (_domainsByModule is null || _moduleLookup is null)
            return null;
        if (_domainsByModule.TryGetValue(moduleName, out var cached))
            return cached;
        if (!_moduleLookup.TryGetValue(moduleName, out var declaring))
            return null;
        var built = VariantDomains.BuildIndex(declaring, null, _moduleLookup);
        _domainsByModule[moduleName] = built;
        return built;
    }

    /// <summary>The union a match subject / table column denotes, its variant
    /// names, the number of alias <c>.Value</c> unwraps between the two, and
    /// the resolved <see cref="VariantDomain"/> (#613's owner) — the payload
    /// source for typing arm bindings (#664). <see cref="Owner"/> is null only
    /// when the owner index is unavailable; every consumer must decline
    /// (bind nothing) rather than guess.</summary>
    private sealed record VariantSubjectDomain(
        string UnionName, HashSet<string> Variants, int AliasHops, string? DeclaringModule,
        VariantDomain? Owner = null);

    /// <summary>
    /// The scope a match arm's guard/body (or a table row's result) see: the
    /// outer scope with the pattern's payload bindings threaded in (#664),
    /// mirroring the binder's <see cref="Binding.ExpressionTypes.ExtendWithArmBindings"/>.
    /// A positional binding takes the matched variant's i-th declared payload
    /// field type, a named binding that field's declared type — both read from
    /// the subject's variant domain (#613's owner), never guessed. A binding
    /// whose type cannot be positively resolved (unknown subject domain, a
    /// NESTED binder position, a wrong-arity extra) is bound to the opaque
    /// <see cref="UnresolvedArmBindingType"/> sentinel rather than left bound
    /// to an outer shadowed type: downstream resolution declines honestly
    /// (nothing resolves through the sentinel) while the name still reads as
    /// a value, so a binding named like a visible union cannot be re-bound to
    /// the union by <see cref="VariantValueUnionType"/>. Returns
    /// <paramref name="scope"/> itself when the pattern binds nothing.
    /// </summary>
    private static Dictionary<string, TypeRef> ArmScope(
        Dictionary<string, TypeRef> scope, AstNode pattern, VariantSubjectDomain? domain)
    {
        var bindsAnything = false;
        foreach (var _ in Binding.ExpressionTypes.ArmBoundNames(pattern))
        {
            bindsAnything = true;
            break;
        }
        if (!bindsAnything)
            return scope;

        var armScope = CopyScope(scope);
        var variantName = MatchArmSubsumption.VariantName(pattern);
        var payload = variantName is null ? null : domain?.Owner?.PayloadOf(variantName);

        void Bind(string name, TypeRef? type)
        {
            if (name == "_") return;
            armScope[name] = type ?? UnresolvedArmBindingType;
        }

        // A nested binder (`Holds(Box(r))`) rebinds its name like a top-level
        // one, but typing it needs the INNER variant's payload, which this
        // reader does not resolve — bind the sentinel (the honest-refuse
        // residual: nothing resolves through it, but the name stays a value).
        void BindNested(AstNode subPattern)
        {
            foreach (var nested in Binding.ExpressionTypes.ArmBoundNames(subPattern))
                Bind(nested, null);
        }

        switch (pattern)
        {
            case CallExpr call:
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    if (call.Arguments[i] is IdentifierExpr id)
                        Bind(id.Name, payload is not null && i < payload.Count ? payload[i].Type : null);
                    else
                        BindNested(call.Arguments[i]);
                }
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment is FieldAssignment { Path.Count: 1 } fa && fa.Value is IdentifierExpr id)
                        Bind(id.Name, payload?.FirstOrDefault(f => f.Name == fa.Path[0])?.Type);
                    else if (assignment is FieldAssignment nested)
                        BindNested(nested.Value);
                }
                break;
        }
        return armScope;
    }

    /// <summary>
    /// Rewrites a match subject, unwrapping a constrained-alias subject to its
    /// <c>.Value</c> in the two cases the emitted C# needs it:
    /// <list type="bullet">
    ///   <item>any arm uses a comparison or literal pattern (#289) — C# permits
    ///   relational and constant patterns only over primitives, so a
    ///   predicate-dispatch match over an alias (e.g. <c>Money</c>) must switch
    ///   on the base value, the same rewrite a decision-table input receives;</item>
    ///   <item>the subject is an alias over a UNION and an arm names one of its
    ///   variants (#620). The alias emits as a <c>readonly record struct</c>
    ///   wrapping the union, and a C# type pattern does not see through the
    ///   implicit conversion — so an unwrapped subject produced CS8121 for a
    ///   positional arm, CS9135 for a qualified one, and (with the pattern left
    ///   bare for want of a resolved union) CS0103 for a nullary one.</item>
    /// </list>
    /// The two are disjoint: an alias whose chain ends in a union carries no
    /// primitive to compare against, and one ending in a primitive names no
    /// variants. <paramref name="qualifiedArms"/> are the arms AFTER
    /// qualification, so "an arm names a variant" is read off the rewritten
    /// pattern rather than guessed from the source spelling.
    /// </summary>
    private static AstNode RewriteMatchSubject(
        MatchExpr match,
        TypeRef? subjectType,
        VariantSubjectDomain? domain,
        IReadOnlyList<MatchArm> qualifiedArms,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var rewritten = RewriteExpr(match.Subject, scope, functionsByName, typeFieldsByName);
        if (!_codeGenPath)
            return rewritten;

        if (domain is { AliasHops: > 0 } aliased
            && qualifiedArms.Any(a => NamesVariantOf(a.Pattern, aliased.UnionName)))
        {
            return UnwrapAlias(rewritten, aliased.AliasHops, match.Subject.Location);
        }

        if (_aliasBaseByName is not null
            && subjectType is not null && _aliasBaseByName.ContainsKey(subjectType.Name)
            && match.Arms.Any(a => PatternNeedsPrimitiveSubject(a.Pattern)))
        {
            return UnwrapAlias(rewritten, AliasUnwrapDepth(subjectType.Name), match.Subject.Location);
        }

        return rewritten;
    }

    /// <summary>
    /// Whether an ALREADY-QUALIFIED pattern names a variant of
    /// <paramref name="unionName"/> — the <c>Union.Variants.Variant</c> form
    /// <see cref="QualifyVariantPattern"/> produces, in its identifier,
    /// named-record and positional spellings. Reading the qualified pattern
    /// rather than the source one means a pattern the qualifier declined (a
    /// wildcard, a literal, a foreign qualifier left verbatim) does not drag
    /// the subject through an unwrap the emitted arm would then not match.
    /// </summary>
    private static bool NamesVariantOf(AstNode pattern, string unionName) => pattern switch
    {
        QualifiedIdentifierExpr { Parts.Count: 3 } qid =>
            qid.Parts[0] == unionName && qid.Parts[1] == "Variants",
        ConstructExpr ctor => ctor.Type.Name.StartsWith($"{unionName}.Variants.", StringComparison.Ordinal),
        CallExpr call => NamesVariantOf(call.Target, unionName),
        _ => false,
    };

    /// <summary>
    /// The number of <c>.Value</c> unwraps needed to reach the underlying
    /// primitive of <paramref name="typeName"/>: 1 for an alias directly over a
    /// primitive, more when the alias's base is itself an alias
    /// (<c>type Cents: Integer; type Amount: Cents</c>). Relational and constant
    /// C# patterns only apply to the primitive, so an alias-typed match/table
    /// subject must be unwrapped the full chain depth or the emitted switch is
    /// uncompilable. A <c>visited</c> set bounds the walk to the number of
    /// distinct aliases so a cyclic alias (a semantic error reported elsewhere)
    /// terminates rather than inflating into a pathological access chain.
    /// </summary>
    private static int AliasUnwrapDepth(string typeName)
    {
        if (_aliasBaseByName is null)
            return 0;
        // The SAME walk that resolves a variant domain, asked only for its hop
        // count: the step never yields a domain, so it runs to the end of the
        // chain. Keeping a second loop here meant two termination rules for one
        // question — this one stopped on a `visited` set, the other on a depth
        // cap — and at the boundary they disagreed, unwrapping a subject whose
        // patterns had gone unqualified.
        //
        // Both lookups are the SAME unscoped index, which is not the owner's
        // scope rule being waived but #643 showing through: `_aliasBaseByName`
        // is name-keyed across every visible module (documented, probed, and
        // being replaced by #638's scoped index). Supplying the foreign step
        // keeps the hop COUNT — the number of `.Value` unwraps the emitted C#
        // needs — identical to what `ResolveVariantDomain` above walks, and the
        // two disagreeing is precisely the miscompile shape this walk exists to
        // avoid. When #643's index is scoped, this becomes a genuine per-scope
        // lookup with no change here beyond what the index answers.
        var index = _aliasBaseByName;
        (object? Domain, TypeRef? AliasBase, string? DeclaringModule) Step(string name) =>
            index.TryGetValue(name, out var alias)
                ? (null, alias.Base, alias.DeclaringModule)
                : (null, null, null);

        VariantDomains.ResolveThroughAliases<object>(
            typeName,
            _consumingModuleName,
            stepAtHome: Step,
            stepInDeclaringModule: (name, _) => Step(name),
            out var depth);
        return depth;
    }

    /// <summary>Wraps <paramref name="subject"/> in <paramref name="depth"/>
    /// nested <c>.Value</c> accesses to reach an alias chain's primitive.</summary>
    private static AstNode UnwrapAlias(AstNode subject, int depth, SourceLocation location)
    {
        for (var i = 0; i < depth; i++)
            subject = new MemberAccessExpr(subject, "Value", location);
        return subject;
    }

    private static bool IsComparisonOperator(string op) =>
        op is "==" or "!=" or "<" or "<=" or ">" or ">=";

    /// <summary>
    /// For a comparison against a constrained alias, unwrap the alias operand to
    /// its primitive (<c>.Value</c>) so the comparison runs in the base domain
    /// rather than forcing the other operand through the validating
    /// <c>base → alias</c> conversion (#371) — which throws for any value outside
    /// the alias's domain (e.g. a <c>q != 0</c> guard on a positive-only
    /// quantity). Two operands of the same alias are left alone: alias-to-alias
    /// equality and ordering compare directly without constructing anything.
    /// Scoped to C# source emission (<see cref="_csharpEmissionPath"/>): the SMT
    /// VC encoding and logic hash compare aliases mathematically and must not see
    /// this codegen-only lowering.
    /// </summary>
    private static (AstNode Left, AstNode Right) UnwrapAliasComparisonOperands(
        BinaryExpr binary,
        AstNode left,
        AstNode right,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (!_csharpEmissionPath || _aliasBaseByName is null || !IsComparisonOperator(binary.Operator))
            return (left, right);

        // Resolve types from the rewritten operands, not binary.Left/Right: a
        // UFCS call (`q.Abs() != 0`) parses as a CallExpr with a MemberAccessExpr
        // target, which TryResolveExprType cannot type, but its rewritten form
        // (`Abs(q)`) resolves to the function's return type. Typing the pre-rewrite
        // operand would leave such alias operands un-lowered and reintroduce the
        // #371 footgun.
        var leftType = TryResolveExprType(left, scope, functionsByName, typeFieldsByName);
        var rightType = TryResolveExprType(right, scope, functionsByName, typeFieldsByName);
        var leftAlias = leftType is not null && _aliasBaseByName.ContainsKey(leftType.Name);
        var rightAlias = rightType is not null && _aliasBaseByName.ContainsKey(rightType.Name);

        // Same alias on both sides: compare directly (no construction involved).
        if (leftAlias && rightAlias
            && string.Equals(leftType!.Name, rightType!.Name, StringComparison.Ordinal))
            return (left, right);

        if (leftAlias)
            left = UnwrapAlias(left, AliasUnwrapDepth(leftType!.Name), left.Location);
        if (rightAlias)
            right = UnwrapAlias(right, AliasUnwrapDepth(rightType!.Name), right.Location);
        return (left, right);
    }

    /// <summary>A comparison-predicate (<c>&gt;= 100.00</c>), literal, or
    /// negated-literal (<c>-10.00</c>, parsed as a <c>UnaryExpr</c>) pattern —
    /// the pattern shapes C# only permits over primitive subjects.</summary>
    private static bool PatternNeedsPrimitiveSubject(AstNode pattern) =>
        ComparisonPatterns.IsLeadingOperatorPattern(pattern)
        || pattern is LiteralExpr
        || pattern is UnaryExpr { Operand: LiteralExpr };

    /// <summary>
    /// Rewrites a decision-table input variable typed by a constrained alias
    /// into a <c>.Value</c> access on the alias's primitive base type, so the
    /// table's constant and relational patterns (which C# only permits over
    /// primitives) match. Non-alias variables are left untouched.
    /// </summary>
    private static AstNode RewriteTableInputVar(
        AstNode inputVar, Dictionary<string, TypeRef> scope)
    {
        if (!_codeGenPath || _aliasBaseByName is null)
            return inputVar;
        if (inputVar is IdentifierExpr id
            && scope.TryGetValue(id.Name, out var type)
            && _aliasBaseByName.ContainsKey(type.Name))
            return UnwrapAlias(id, AliasUnwrapDepth(type.Name), id.Location);
        return inputVar;
    }

    /// <summary>
    /// True when a qualified pattern's module prefix BINDS the module that
    /// DECLARED the subject's union — the one condition under which the pattern
    /// may be re-rooted to <c>Union.Variants.Variant</c>. An unqualified
    /// <c>Union.Variant</c> carries no prefix and is always fine.
    /// <para>
    /// Matching the prefix against a set of visible module NAMES was not
    /// enough, and the gap was silent rather than loud (#592 review). With
    /// <c>import Gamma.Other { Helper }</c> the string <c>Gamma.Other</c> is a
    /// real import, so <c>Gamma.Other.Ev.Started</c> passed — and since the
    /// owner segment was only compared to the subject union's NAME, a local
    /// <c>Ev</c> matched it. The pattern was re-rooted onto the local union:
    /// clean C#, no diagnostic, and the arm FIRED on a local value the author
    /// had spelled a foreign variant for. Measured by execution, not inference.
    /// </para>
    /// <para>
    /// Comparing declaring MODULES instead makes the prefix and the owner one
    /// question, and <see cref="ImportBindings"/> answers both halves — so the
    /// analyzer (TRULIC2098 / TRULIC2100) and this rewrite cannot disagree
    /// about which declaration a spelling names. A prefix that binds a
    /// different module, or nothing at all, leaves the pattern verbatim, which
    /// keeps the emitted C# as the thing that refuses it: <c>CS0029 Cannot
    /// implicitly convert type 'Gamma.Other.Ev' to 'Beta.Main.Ev'</c>.
    /// </para>
    /// </summary>
    private static bool QualifierNamesOwner(
        AstNode pattern, string unionName, string? declaringModule) =>
        _importBindings is not null
        && _importBindings.PrefixNames(
            Binding.ExpressionTypes.PatternOwnerPrefix(pattern), unionName, declaringModule);

    /// <summary>
    /// The value names a <c>match</c> arm or <c>table</c> row pattern binds:
    /// the identifier sub-patterns of a positional pattern
    /// (<c>Wrapped(V)</c>) and the assigned values of a named-record pattern
    /// (<c>Rect { Width: w }</c>). The wildcard binds nothing, and literal or
    /// comparison sub-patterns are not bindings.
    /// <para>
    /// Sub-patterns NEST — <c>Wrap(Box(V))</c>, <c>Rect { Corner: Point(X) }</c>
    /// — and a nested binder shadows an enclosing shape field exactly as a
    /// top-level one does, so the walk recurses through every sub-pattern
    /// position instead of reading one level. Field names are uppercase and
    /// <c>let</c>/lambda parameters are lowercase-only, which makes a nested
    /// positional binder the one binder that can collide with a field.
    /// </para>
    /// </summary>
    private static void CollectPatternBindings(AstNode pattern, List<string> into)
    {
        switch (pattern)
        {
            case CallExpr call:
                foreach (var argument in call.Arguments)
                {
                    if (argument is IdentifierExpr { Name: not "_" } positional)
                        into.Add(positional.Name);
                    else
                        CollectPatternBindings(argument, into);
                }
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment.Value is IdentifierExpr { Name: not "_" } named)
                        into.Add(named.Name);
                    else
                        CollectPatternBindings(assignment.Value, into);
                }
                break;
        }
    }

    /// <summary>
    /// Removes the names <paramref name="patterns"/> bind from the transition
    /// field set for the extent of the arm/row they govern, returning what was
    /// removed so <see cref="RestoreShadowedTransitionFields"/> can put it back.
    /// <para>
    /// Inside a transition an unqualified shape-field reference is rewritten to
    /// <c>self.&lt;field&gt;</c>, and that rewrite runs BEFORE scope is
    /// consulted. A pattern binding sharing a field's name must therefore
    /// shadow the field exactly as a lambda parameter does — otherwise
    /// <c>Wrapped(V) =&gt; V &gt; 100</c> over a shape that also has a field
    /// <c>V</c> emits <c>self.V &gt; 100</c> and silently reads the shape
    /// instead of the payload the pattern bound. Both spellings compile, so
    /// only executing the verify catches it.
    /// </para>
    /// </summary>
    private static List<string>? ShadowTransitionFields(IEnumerable<AstNode> patterns)
    {
        if (_transitionFieldRefs is null)
            return null;

        var bindings = new List<string>();
        foreach (var pattern in patterns)
            CollectPatternBindings(pattern, bindings);

        List<string>? removed = null;
        foreach (var name in bindings)
            if (_transitionFieldRefs.Remove(name))
                (removed ??= []).Add(name);
        return removed;
    }

    private static void RestoreShadowedTransitionFields(List<string>? removed)
    {
        if (removed is null)
            return;
        foreach (var name in removed)
            _transitionFieldRefs!.Add(name);
    }

    private static bool TypeMatches(TypeRef left, TypeRef right) =>
        TypeRef.StructurallyEquals(left, right);

    /// <summary>
    /// Qualifies a bare call target with the C# static class the called function
    /// is emitted into, so the emitted call names something that exists at the
    /// site it is emitted at.
    /// <list type="bullet">
    ///   <item>An IMPORTED function: <c>Clamp(...)</c> →
    ///   <c>SharedFunctions.Clamp(...)</c>, and the alias-qualified
    ///   <c>Shared.Clamp(...)</c> the same way. Without this the emitted call
    ///   references a name absent from the consuming module's namespace.</item>
    ///   <item>A function of THIS module, when the emit target is not this
    ///   module's own functions class (<see cref="_qualifyLocalCalls"/>):
    ///   <c>Validate(value)</c> → <c>OrdersFunctions.Validate(value)</c>. UFCS
    ///   lowering turns a member access into a bare call, and a bare call
    ///   resolves only inside the functions class — inside an alias struct,
    ///   a shape/entity record, a transitions class or a projection it named
    ///   nothing (CS0103), or, worse, bound to a same-named member of the
    ///   emitted type itself: an alias's own generated
    ///   <c>static bool Validate(TBase)</c> swallowed a lowered call to a
    ///   user function named <c>Validate</c> and recursed until the stack
    ///   overflowed.</item>
    /// </list>
    /// Calls to union-variant constructors (always qualified by their union) are
    /// untouched. A no-op when no emission context is active (semantic analysis,
    /// SMT VC generation, logic hashing, test emitter), so neither name
    /// resolution nor the verification encoding sees the qualifier.
    /// </summary>
    private static CallExpr QualifyCrossModuleCall(CallExpr call)
    {
        switch (call.Target)
        {
            case IdentifierExpr id
                when _importedFunctionClasses is not null
                    && _importedFunctionClasses.TryGetValue(id.Name, out var functionsClass):
                return call with
                {
                    Target = new QualifiedIdentifierExpr([functionsClass, id.Name], id.Location),
                };

            case IdentifierExpr localId
                when _qualifyLocalCalls
                    && _localFunctionClass is not null
                    && _localFunctionNames is not null
                    && _localFunctionNames.Contains(localId.Name):
                return call with
                {
                    Target = new QualifiedIdentifierExpr(
                        [_localFunctionClass, localId.Name], localId.Location),
                };

            case QualifiedIdentifierExpr qid
                when qid.Parts.Count == 2
                    && _aliasQualifiedFunctionClasses is not null
                    && _aliasQualifiedFunctionClasses.TryGetValue(
                        (qid.Parts[0], qid.Parts[1]), out var aliasedClass):
                return call with
                {
                    Target = new QualifiedIdentifierExpr([aliasedClass, qid.Parts[1]], qid.Location),
                };

            default:
                return call;
        }
    }
}
