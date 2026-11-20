using System;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Runtime.Verification;
using RowSlotKind = Trulic.Compiler.Analysis.Binding.RowSlotKind;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits a per-module <c>__TrulicVerificationManifest</c> static class
/// whose <c>VerifyEntries</c> array is walked by the unified
/// verification runtime (ADR-0002, #264). Each verify assertion in the
/// source <c>.trulic</c> module produces one
/// <see cref="Trulic.Runtime.Verification.VerifyEntry"/>; the entry's
/// <c>Run</c> delegate calls the function under test and reports the
/// outcome through <c>IVerificationRunContext</c>.
/// <para>
/// Replaces xUnit emission per the 2026-05-27 grilling on #264 / #299
/// (ADR-0002 amendment). xUnit emission is being removed in this same
/// PR; until then the two emitters coexist.
/// </para>
/// </summary>
public static class ManifestEmitter
{
    /// <summary>
    /// Convenience overload that emits the manifest with no imported-module
    /// context. Equivalent to passing an empty list; rows of facts that fold
    /// cross-module event unions still emit but fall back to less precise
    /// variant resolution.
    /// </summary>
    /// <remarks>Alone, the module is the whole program, so a shape that
    /// decorates its union's graph (#744, Q5) emits the rows of the field
    /// machine it makes, as <see cref="CodeGenPipeline.EmitProject(IReadOnlyList{ModuleDecl}, IReadOnlyList{string}, TrulicProjectConfig?)"/> emits them.</remarks>
    public static IEnumerable<(string HintName, string SourceText)> Emit(ModuleDecl module) =>
        Emit(Analysis.TransitionDecoration.Expand([module])[0], Array.Empty<ModuleDecl>(), sourceFile: string.Empty);

    /// <summary>
    /// True when <paramref name="module"/> has any verify-bearing function,
    /// alias or transition — i.e. <see cref="Emit"/> will emit at least
    /// one <c>VerifyEntry</c>, which is the only thing that reads the Logic
    /// Hash map. Lets a whole-project caller
    /// (<see cref="CodeGenPipeline.EmitProject"/>) skip the O(declarations²)
    /// transitive Logic Hash computation entirely when no module in the project
    /// has a verify row — e.g. a domain-types-only project with no
    /// <c>verify</c> blocks, which paid nothing before that hoist.
    /// <para>
    /// Deliberately NOT the same question as "will <see cref="Emit"/> produce a
    /// manifest": a claim-only module emits one with an empty
    /// <c>VerifyEntries</c>, and a
    /// <see cref="Trulic.Runtime.Verification.ClaimDescriptor"/> carries no
    /// Logic Hash, so hashing such a project would be work nothing reads. The
    /// emission gate is the early-out inside <see cref="Emit"/>, which is
    /// wider.
    /// </para>
    /// </summary>
    internal static bool HasVerifyRows(ModuleDecl module) =>
        module.Declarations.OfType<FunctionDecl>().Any(f => f.VerifyBlocks.Count > 0)
        || module.Declarations.OfType<TypeAliasDecl>().Any(a => a.VerifyBlocks.Count > 0)
        || TransitionDeclsWithVerify(module).Any();

    /// <summary>
    /// True when <see cref="Emit"/> writes a manifest for
    /// <paramref name="module"/> in a program of <paramref name="modules"/>:
    /// it has a verify row (<see cref="HasVerifyRows"/>), a
    /// <c>verify … forall</c> claim (ADR-0024), or an example or seed the
    /// constant judge cannot decide, which the build reads in its row run
    /// (#751, plan H). The early-out inside <see cref="Emit"/> is this
    /// predicate, so <see cref="Analysis.EmitNamespaceCollisionAnalyzer"/>
    /// tracks the manifest class exactly when it is emitted and the runner
    /// knows exactly when a program carries something to run (#1276: the
    /// analyzer asked only about rows, so a claim-only module's manifest
    /// clashed as CS0101; and the early-out restated the rule with the
    /// judged values the predicate lacked, pass 8 N18).
    /// <paramref name="modules"/> resolves a record literal another module
    /// declares; the judge reads it only for a module with no row or claim.
    /// </summary>
    internal static bool EmitsManifest(ModuleDecl module, IReadOnlyList<ModuleDecl> modules) =>
        EmitsManifest(module, () => ModuleAnalysis.Build(
            module, [module, .. modules.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))]));

    private static bool EmitsManifest(ModuleDecl module, Func<ModuleAnalysis?> analysis) =>
        HasVerifyRows(module) || ClaimOwners(module).Any() || ValueJudgements(module, analysis).Any();

    /// <summary>
    /// The declarations carrying a <c>verify … forall</c> claim, in
    /// declaration order, each with the owner its claims are named and
    /// grouped under: a function, and the host of a transitions block (#744),
    /// whose claims group under the host as its verify rows do. This is the
    /// whole descriptor source.
    /// </summary>
    private static IEnumerable<(string Owner, IReadOnlyList<ForallBlock> Blocks)> ClaimOwners(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var (owner, blocks) = declaration switch
            {
                FunctionDecl f => (f.Name, f.ForallBlocks),
                ShapeDecl { Transitions: { } t } s => (s.Name, t.ForallBlocks),
                EntityDecl { Transitions: { } t } e => (e.Name, t.ForallBlocks),
                UnionDecl { Transitions: { } t } u => (u.Name, t.ForallBlocks),
                _ => (null, null),
            };
            if (owner is not null && blocks is { Count: > 0 })
                yield return (owner, blocks);
        }
    }

    /// <summary>
    /// Emits the per-module manifest. <paramref name="sourceFile"/> is
    /// stamped onto every <c>VerifyEntry</c> so failures can be located
    /// in the originating <c>.trulic</c> file. Callers that don't have a
    /// path (snapshot tests, benchmarks) may pass <c>string.Empty</c>.
    /// <paramref name="config"/> supplies the project-wide namespace prefix
    /// (#306) so the manifest's <c>using</c>/<c>namespace</c> lines agree
    /// with the domain code's resolved emit namespace.
    /// </summary>
    /// <param name="precomputedTargetHashes">
    /// The project-wide transitive Logic Hash map (#207). Computing it is
    /// O(declarations²) over the whole module set, so callers that emit every
    /// module in a project (<see cref="CodeGenPipeline.EmitProject"/>) compute
    /// it <b>once</b> and pass it here — otherwise it would be rebuilt for every
    /// module, turning whole-project emission super-linear. When null (snapshot
    /// tests, the single-module convenience overload) it is computed locally.
    /// </param>
    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile = "",
        TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes = null,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null) =>
        EnumerateWithOwnedContext(CommonEmitter.EnumerateWithOwnedContext(EmitCore(
            module, importedModules, sourceFile, config, precomputedTargetHashes, calleeEmits)));

    private static IEnumerable<(string HintName, string SourceText)> EmitCore(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits)
    {
        // The rewrite scope is the IMPORT CLOSURE, not this module alone.
        // Every other index below is built from `importedModules`, and the
        // rewrite is where two of the emitted verify rows' answers are
        // computed — the Boolean-subject annotation (through the visible-alias
        // index) and variant pattern qualification (through `_unionVariants`).
        // Starved of the closure, a row matching an imported Boolean alias
        // reaches CS9135/CS8510 and a row matching an imported union emits
        // bare patterns (CS0103) — both on programs analysis accepts.
        //
        // `module` is prepended when absent so the scope always contains the
        // module being rewritten: `BuildCalleeEmits` keys by declaring module,
        // and a set without this one leaves its own functions unanswered. When
        // there are no imports the scope is null, which is the single-module
        // behaviour.
        var rewriteScope = importedModules.Count == 0
            ? null
            : importedModules.Any(m => ReferenceEquals(m, module))
                ? importedModules
                : [module, .. importedModules];
        // One lookup over the rewrite scope, shared by the rewrite, the
        // qualifier registry, the callee-parameter registry and the emit
        // inference below.
        var importLookup = rewriteScope is null
            ? null
            : CSharpEmitter.BuildModuleLookup(rewriteScope);
        // A row may CALL an imported function, and an imported function emits
        // as a static method on the declaring module's functions class — so the
        // row's bare `Take(…)` needs the same cross-module qualification the
        // domain path applies. Without it the emitted manifest names a symbol
        // nothing binds (CS0103), which is why no verify row could call across
        // a module boundary at all.
        var (importedFunctionClasses, aliasQualifiedFunctionClasses) =
            CSharpEmitter.BuildCrossModuleFunctionContext(
                module, rewriteScope, importLookup, config);
        var sourceIntrinsicOperations = IntrinsicOperations.ForEmission(
            module, rewriteScope ?? [module]);
        var sourceAnalysis = ModuleAnalysis.Build(module, rewriteScope ?? [module]);
        var sourceExpressionTypes = Analysis.Binding.ExpressionTypes.ForEmission(module, sourceAnalysis);
        var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);
        // The verify subject keyword `it` (ADR-0012) lowers to a call on the
        // function under test, qualified to its emitted functions class:
        // `it(b, a)` becomes `{Functions}.{Name}(b, a)`. Lowered HERE, ahead of
        // the rewrite, so the rewrite types the lowered call — the phase a
        // resolver runs in must not change its answer (#651). The single owner
        // of the lowering is `SubjectApplicationLowerer`; nothing downstream
        // lowers `it` a second time.
        _authoredPredicates = AuthoredPredicates(module);
        _emittedCases = EmittedCases(module, sourceAnalysis, rewriteScope ?? [module]);
        module = UfcsRewriter.RewriteModule(
            SubjectApplicationLowerer.LowerModuleForEmission(module, functionsClass),
            allModules: rewriteScope,
            moduleLookup: importLookup,
            importedFunctionClasses: importedFunctionClasses,
            aliasQualifiedFunctionClasses: aliasQualifiedFunctionClasses,
            // The global name of a union the import list leaves out (#694).
            declaringNamespaces: (rewriteScope ?? [module])
                .GroupBy(scoped => scoped.Name, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => EmitNamespaceResolver.Resolve(group.First(), config),
                    StringComparer.Ordinal),
            // Precomputed by the whole-project orchestrator; the fallback runs
            // an InferEmits per module over the set, which is project-wide work
            // in a per-module method (ProjectWideWorkPlacementTests).
            calleeEmits: calleeEmits);

        // The manifest is its own emission entry point (the source generator, and
        // the verification pipeline the LSP drives), so it must establish the
        // expression-emitter thread state itself rather than inherit whatever a
        // previous CSharpEmitter run left: deterministic `__seqN` temps, and the
        // construct-field registry that coerces verify-input construct fields to
        // their declared types (#502).
        ExpressionEmitter.ResetSeqCounter();
        var emissionImports = importedModules
            .Where(candidate => !string.Equals(candidate.Name, module.Name, StringComparison.Ordinal))
            .ToList();
        // One variant-domain index per module, which is the granularity
        // `VariantDomains` states for a name-keyed build. Every position that
        // resolves a union or error member here reads it: an emitted event's
        // field types, a rejection's member, a rejection payload's field types.
        _names = RejectionScope.For(module, emissionImports);
        // The alias resolver a slot type is read through. It has to reach the
        // IMPORT CLOSURE: an error declared here can carry a field whose alias
        // another module declares, and a chain read from the emitter's own
        // registry stops at the module boundary.
        _aliases = ModuleAnalysis.Build(module, [module, .. emissionImports]);
        var emittedExpressionTypes = Analysis.Binding.ExpressionTypes.ForEmission(module, _aliases)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var pair in sourceExpressionTypes)
            if (Analysis.Binding.ConversionLattice.HasNumericComparisonValue(pair.Value, _aliases))
                emittedExpressionTypes[pair.Key] = pair.Value;
        ExpressionEmitter.SetExpressionTypes(_aliases, emittedExpressionTypes);
        ExpressionEmitter.SetAliasCalls(
            Analysis.Binding.ExpressionTypes.AliasCallsForEmission(module, _aliases));
        ExpressionEmitter.SetValueHeadedQualifiedNames(
            Analysis.Binding.ValueHeadedQualifiedNames.Collect(module, _aliases));
        ExpressionEmitter.SetBuiltInHeadedQualifiedNames(
            Analysis.Binding.BuiltInHeadedQualifiedNames.Collect(module, _aliases));
        var boundTypeNamespaces = emissionImports.Prepend(module)
            .GroupBy(scoped => scoped.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => EmitNamespaceResolver.Resolve(group.First(), config),
                StringComparer.Ordinal);
        CommonEmitter.SetTypeAnalysis(
            _aliases, boundTypeNamespaces, qualifyCurrentModuleTypes: true);
        var fieldRegistry = new Dictionary<string, IReadOnlyList<FieldDecl>>(StringComparer.Ordinal);
        foreach (var m in emissionImports.Prepend(module))
        {
            foreach (var d in m.Declarations)
            {
                var (owner, fields) = d switch
                {
                    ShapeDecl s => (s.Name, (IReadOnlyList<FieldDecl>?)s.Fields),
                    EntityDecl e => (e.Name, e.Fields),
                    _ => (null, null),
                };
                if (owner is not null && fields is not null && !fieldRegistry.ContainsKey(owner))
                    fieldRegistry[owner] = fields;
            }
        }
        ExpressionEmitter.SetConstructFieldTypes(fieldRegistry);
        // ADR-0029 and #794: a verify row lowers through the same
        // ExpressionEmitter as a function body. So it needs the same literal
        // spellings and target-typed operands.
        var (rowSpellings, rowOperands, rowTimeComponents, rowTimeRejections, rowBytesMembers, _) =
            Analysis.ScalarLiteralOperands.EmitMaps(module, [module, .. emissionImports]);
        ExpressionEmitter.SetScalarLiteralSpellings(rowSpellings);
        ExpressionEmitter.SetScalarLiteralOperandTypes(rowOperands);
        ExpressionEmitter.SetTemporalMemberShapes(rowTimeComponents);
        ExpressionEmitter.SetTemporalMemberRejections(rowTimeRejections);
        ExpressionEmitter.SetBytesMemberShapes(rowBytesMembers);
        ExpressionEmitter.SetIntrinsicOperations(sourceIntrinsicOperations);
        ExpressionEmitter.SetBoundTypeNamespaces(boundTypeNamespaces);
        // The question here is what the EMITTED C# resolves, so it asks who
        // owns the C# name. A `trait DayOfWeek` lands as `IDayOfWeek` and a
        // `tag DayOfWeek` as `DayOfWeekAttribute`, so neither owns it (#795).
        var ownedInCSharp =
            Analysis.VariantDomains.BuiltInNamesOwnedInCSharp(
                module, Analysis.UfcsRewriter.BuildModuleLookup([module, .. emissionImports]));
        ExpressionEmitter.SetBuiltInNamesOwnedInCSharp(ownedInCSharp);
        CommonEmitter.SetBuiltInNamesOwnedInCSharp(ownedInCSharp);
        // The one-hop aliases a row may LIFT an expectation into. Two scopes
        // meet here and neither is the caller's whole project set. The NAME is
        // read through `VisibleDeclarations`, the walk the field index and the
        // callee index below already ask, so an alias a module cannot see
        // cannot re-bind one it can. The CHAIN stays local, because a chain
        // resolved over the consumer's names re-binds an imported alias's
        // internal link (probes/602-alias-chain-intermediate-collision). A lift
        // that drops is a verify-row VERDICT rather than a compile error, so it
        // is pinned by
        // `BytesValueSemanticsE2ETests.AVerifyRowOverAnAliasANonImportedModuleAlsoNames_StillPasses`
        // and reproduced by probes/961-alias-name-collision-lift.
        var visibleAliases = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var declaredTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (decl, _) in
                 UfcsRewriter.VisibleDeclarations(module, rewriteScope, importLookup))
        {
            var declaredName = decl switch
            {
                TypeAliasDecl typeAlias => typeAlias.Name,
                ShapeDecl shape => shape.Name,
                EntityDecl entity => entity.Name,
                _ => null,
            };
            if (declaredName is not null
                && !declaredTypeNames.ContainsKey(declaredName))
            {
                declaredTypeNames[declaredName] = CommonEmitter.ResolveTypeName(declaredName);
            }
            if (decl is TypeAliasDecl alias && !visibleAliases.ContainsKey(alias.Name))
            {
                visibleAliases[alias.Name] = alias.BaseType;
            }
        }
        foreach (var aliasName in visibleAliases.Keys)
            CommonEmitter.AddAliasReachableDeclaredTypeNames(
                declaredTypeNames, TypeRef.Simple(aliasName));
        ExpressionEmitter.SetDeclaredTypeNames(declaredTypeNames);
        ExpressionEmitter.SetLiftableAliases(
            new HashSet<string>(
                visibleAliases
                    .Where(entry =>
                        _aliases.BindType(TypeRef.Simple(entry.Key)) is { } alias
                        && _aliases.ResolveBaseType(alias) is { AliasHops: 1 })
                    .Select(entry => entry.Key),
                StringComparer.Ordinal));
        // Declared parameter types of every VISIBLE callable, so a call NESTED
        // inside a verify input/expected expression coerces its own arguments
        // exactly as the row's top-level inputs are coerced (an
        // all-integer-literal list against a List<Decimal> parameter must pin
        // the declared element width, not EmitList's untargeted long).
        //
        // Through `VisibleDeclarations` — the one visibility walk behind the
        // field index, the alias scope and the imported-function index — and
        // NOT over the whole project. A project-wide
        // first-wins map by simple name answers for a declaration this module
        // cannot even call: two same-named functions in modules that are never
        // co-imported never collide and so never trip TRULIC2003, and the
        // arbitrary winner's parameter types then coerce a row's argument to
        // the wrong shape — measured, `TrulicList.Of<decimal>` against a
        // `List<Decimal>` parameter (CS1503). `CSharpEmitter` already asks this
        // walk for the same question; asking it here makes the two agree by
        // construction instead of by comment.
        ExpressionEmitter.SetCalleeParams(ExpressionEmitter.BuildCalleeParams(
            UfcsRewriter.VisibleDeclarations(module, rewriteScope, importLookup)
                .Select(v => v.Decl)
                .OfType<FunctionDecl>()));
        // ADR-0013: named-record variant construction lowers to the emitted
        // factory call; register every visible union/error variant — via the
        // variant-domain owner (#613), so an error's effective variants (with the
        // extern faults) resolve like declared ones.
        var variantIndex = ExpressionEmitter.SetVariantScope(
            VariantDomains.BuildIndex(module, rewriteScope ?? [module], importLookup),
            VariantDomains.BuildIndex(rewriteScope ?? [module]),
            [module, .. emissionImports]);
        ExpressionEmitter.SetVariantOwnerCSharpNames(
            ExpressionEmitter.BuildVariantOwnerCSharpNames(variantIndex));
        // #593: the import-qualifier registry, for the same reason — a verify
        // block's `rejects L.OrderError.NotFound` reaches the emitted type test
        // through this entry point, not CSharpEmitter's.
        ExpressionEmitter.SetImportedTypesByQualifier(
            ExpressionEmitter.BuildImportedTypesByQualifier(module, importLookup),
            ExpressionEmitter.BuildHiddenTypesByQualifier(module, importLookup));

        // Which functions return DomainOutcome<T> (they emit, directly or
        // transitively). The verify Run body must unwrap that wrapper before
        // checking a result equality/pattern — otherwise it compares the whole
        // outcome against the bare expected value and never matches, or emits
        // `(decimal)(__actual)` on a DomainOutcome and fails to compile (#501).
        // Computed on the (UFCS-rewritten) module + imports, matching how
        // CSharpEmitter/FunctionEmitter decide the emitted return shape.
        var inferredEmits = IntentInferrer.InferEmits(module, importedModules, importLookup);

        var functions = module.Declarations.OfType<FunctionDecl>()
            .Where(f => f.VerifyBlocks.Count > 0).ToList();

        var aliases = module.Declarations.OfType<TypeAliasDecl>()
            .Where(a => a.VerifyBlocks.Count > 0).ToList();

        var transitionsWithVerify = TransitionDeclsWithVerify(module).ToList();

        // ADR-0024: the claims the manifest DESCRIBES but cannot run. They gate
        // emission alongside the verify rows, so a module whose only
        // obligations are forall claims still emits a manifest that lists
        // them instead of an assembly with no verification surface.
        var claimOwners = ClaimOwners(module).ToList();

        // #751, plan H: the examples and seeds the constant judge cannot
        // decide, which the build reads in this run.
        var judgedValues = ValueJudgements(module, () => _aliases).ToList();

        if (!EmitsManifest(module, () => _aliases))
            yield break;

        var sb = new StringBuilder();
        EmitFileHeader(sb, module, importedModules, config);
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal static class {EmittedTypeNames.ManifestClass}");
        sb.AppendLine("{");
        // The bundled zone release these entries were generated against (#795,
        // ADR-0029). Purity closes the ambient-zone hole; it does not close the
        // data-version hole, so a discharged proof names the data behind it.
        sb.AppendLine("    /// <summary>The bundled time zone release this manifest was built");
        sb.AppendLine("    /// against (ADR-0029).</summary>");
        sb.AppendLine(
            "    public const string ZoneDataVersion = \""
            + Runtime.Tzdb.ZoneDatabase.Version + "\";");
        sb.AppendLine();
        sb.AppendLine($"    public static readonly {EmittedFrameworkTypeNames.IReadOnlyList}<{EmittedTypeNames.VerifyEntry}> VerifyEntries = new {EmittedTypeNames.VerifyEntry}[]");
        sb.AppendLine("    {");

        // #663: a verify row's input/expected expression can call a SIBLING
        // function, which only resolves in the emitted functions class — the
        // manifest is a separate static class. The qualifier rewrites such
        // calls, declining on any name a binding or a visible variant could
        // own (see SiblingCallQualifier), unless the typed table resolved the
        // call to the function (#744; Codex 4408706838 sweep).
        var siblingCalls = SiblingCallQualifier.Context.For(
            module, variantIndex, functionsClass, _aliases is { } typed ? Analysis.TransitionTargets.CallsBy(typed) : null);

        // The Logic Hash (#207) stamped on each entry: the transitive content
        // hash of the verified target, keyed module-qualified. Computed across
        // the full module set so cross-module callees fold in. When no module
        // context is supplied (snapshot/benchmark overload) the map is empty
        // and entries fall back to 0UL.
        var targetHashes = precomputedTargetHashes ?? LogicHasher.ComputeTargetHashes(importedModules);

        foreach (var func in functions)
        {
            EmitFunctionEntries(sb, func, module, importedModules, functionsClass, sourceFile, targetHashes, inferredEmits, siblingCalls);
        }

        foreach (var alias in aliases)
        {
            EmitAliasEntries(sb, alias, module, sourceFile, targetHashes, siblingCalls);
        }

        foreach (var (declName, transitions, unionParameters) in transitionsWithVerify)
        {
            EmitTransitionEntries(sb, declName, transitions, unionParameters, module, importedModules, sourceFile, targetHashes, siblingCalls);
        }

        foreach (var judged in judgedValues)
        {
            EmitValueJudgementEntry(sb, judged, module, sourceFile, targetHashes);
        }

        sb.AppendLine("    };");

        // The second public static field of the versioned manifest ABI
        // (ADR-0024). Additive: `VerifyEntries` above keeps its exact shape and
        // name, so a consumer built against the old manifest — ManifestLoader
        // reads `VerifyEntries` by name and knows nothing of this field — still
        // yields its verify rows unchanged.
        //
        // The list is emitted unconditionally, empty included: an absent field
        // and an empty one are the same to a reader who never looks, but a
        // consumer that DOES look must be able to tell "this module declares no
        // undischargeable claims" from "this manifest predates the field".
        sb.AppendLine();
        sb.AppendLine($"    public static readonly {EmittedFrameworkTypeNames.IReadOnlyList}<{EmittedTypeNames.ClaimDescriptor}> ClaimDescriptors = new {EmittedTypeNames.ClaimDescriptor}[]");
        sb.AppendLine("    {");
        foreach (var (owner, blocks) in claimOwners)
            EmitClaimDescriptors(sb, owner, blocks, module, sourceFile);
        sb.AppendLine("    };");
        sb.AppendLine("}");

        // Qualify the manifest hint with the full (dotted) module name. Module
        // names are unique, so this is injective — unlike Replace('.','_'), which
        // would map Acme.One and Acme_One to the same hint and crash AddSource.
        var hintName = $"{module.Name}.{EmittedTypeNames.ManifestClass}.g.cs";
        yield return (hintName, sb.ToString());
    }

    /// <summary>An example, or a block's <c>init { … }</c> seed (null
    /// <paramref name="Example"/>), that the build reads in its row run.</summary>
    private sealed record ValueJudgement(string OwnerName, ExampleBlock? Example, SourceLocation At);

    /// <summary>
    /// The examples and seeds of <paramref name="module"/> that the constant
    /// judge cannot decide (#751, plan H): every example is judged when the
    /// build runs, so each of these gets an entry that reads it, and the
    /// record's guard runs its checks there. <paramref name="analysis"/> is
    /// asked for only when a record has an example or a seed.
    /// </summary>
    private static IEnumerable<ValueJudgement> ValueJudgements(ModuleDecl module, Func<ModuleAnalysis?> analysis)
    {
        ModuleAnalysis? built = null;
        var asked = false;
        ModuleAnalysis? Analysis()
        {
            if (!asked)
            {
                built = analysis();
                asked = true;
            }
            return built;
        }

        foreach (var declaration in module.Declarations)
        {
            var (name, typeParams, examples, transitions) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.TypeParams, shape.Examples, shape.Transitions),
                EntityDecl entity => (entity.Name, entity.TypeParams, entity.Examples, entity.Transitions),
                _ => (null, null, null, null),
            };
            if (name is null || typeParams is null || examples is null)
                continue;
            foreach (var example in examples)
                if (LandingConstantJudge.NeedsRunJudgement(declaration, example.Assignments, Analysis()))
                    yield return new ValueJudgement(name, example, example.Location);
            // A generic owner's seed is built by no member, since its type
            // arguments are the host's to name: the landing gate proves it
            // instead (LandingProofGenerator.SeedSubjects).
            if (transitions?.InitRecord is { Count: > 0 } seed && typeParams.Count == 0
                && LandingConstantJudge.NeedsRunJudgement(declaration, seed, Analysis()))
                yield return new ValueJudgement(name, null, seed[0].Location);
        }
    }

    /// <summary>
    /// The entry that reads one example or seed: the value the host builds,
    /// whose guard runs the record's checks. A guard that fails throws its
    /// "Not a valid T" here, and the run reads it as a sure failure at the
    /// value (<c>VerifyRunner.LandingRunFailures</c>).
    /// </summary>
    private static void EmitValueJudgementEntry(
        StringBuilder sb, ValueJudgement judged, ModuleDecl module,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var target = $"{module.Name}.{judged.OwnerName}";
        var entryName = judged.Example is { } example
            ? VerifyEntryNaming.ExampleEntryName(judged.OwnerName, example.Name)
            : VerifyEntryNaming.SeedEntryName(judged.OwnerName);
        EmitVerifyEntry(
            sb, entryName, judged.Example is null ? "init" : "example", sourceFile,
            judged.At.Line, judged.At.Column, target, HashFor(targetHashes, target),
            () =>
            {
                if (judged.Example is { } read)
                {
                    var owner = CommonEmitter.ResolveDeclaredTypeName(module.Name, judged.OwnerName);
                    sb.AppendLine($"                    _ = {owner}.{CommonEmitter.EscapeCSharpIdentifier(read.Name)};");
                    sb.AppendLine("                    ctx.Pass();");
                }
                else
                {
                    var transitionsType = CommonEmitter.ResolveDeclaredTypeName(
                        module.Name, EmittedTypeNames.ForTransitions(judged.OwnerName));
                    sb.AppendLine($"                    _ = {transitionsType}.Initial;");
                    sb.AppendLine("                    ctx.Pass();");
                }
            });
    }

    /// <summary>The declarations whose transitions block holds verify rows,
    /// with a union's own type parameters (#744, C5): a generic union's row
    /// lowers a slot built over them at the instantiation its values pin.</summary>
    private static IEnumerable<(string Name, TransitionsBlock Transitions, IReadOnlyList<string> UnionParameters)> TransitionDeclsWithVerify(
        ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var (name, transitions, unionParameters) = decl switch
            {
                ShapeDecl s => (s.Name, s.Transitions, (IReadOnlyList<string>)[]),
                EntityDecl e => (e.Name, e.Transitions, []),
                UnionDecl u => (u.Name, u.Transitions, u.TypeParams),
                _ => (null, null, []),
            };
            if (name is not null && transitions is { VerifyBlocks.Count: > 0 })
                yield return (name, transitions, unionParameters);
        }
    }

    private static void EmitFileHeader(
        StringBuilder sb,
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        TrulicProjectConfig? config)
    {
        // The manifest lives next to the domain code it exercises, so both
        // the `using` and the `namespace` follow the resolved emit namespace
        // (#306) — not the raw module name.
        var emitNamespace = EmitNamespaceResolver.Resolve(module, config);
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        // A verify-row value lowers through the same ExpressionEmitter as a
        // function body, so a collection intrinsic in a row
        // (`[1, 2].map(x => x * 2)`) emits `.Select(...)` and needs the same
        // System.Linq the domain code imports. The domain block also carries
        sb.AppendLine("using System.Linq;");
        sb.AppendLine("using Trulic.Runtime;");
        sb.AppendLine("using Trulic.Runtime.Verification;");
        sb.AppendLine();
        sb.AppendLine($"namespace {emitNamespace}.{EmittedTypeNames.ManifestSubNamespace};");
        sb.AppendLine();
    }

    private static ulong HashFor(IReadOnlyDictionary<string, ulong> targetHashes, string targetFunction) =>
        targetHashes.TryGetValue(targetFunction, out var h) ? h : 0UL;

    private static void EmitFunctionEntries(
        StringBuilder sb, FunctionDecl func, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules, string functionsClass,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes,
        IReadOnlyDictionary<string, string> inferredEmits,
        SiblingCallQualifier.Context siblingCalls)
    {
        var targetFunction = $"{module.Name}.{func.Name}";
        var logicHash = HashFor(targetHashes, targetFunction);
        var emits = inferredEmits.ContainsKey(func.Name);

        foreach (var block in func.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = SiblingCallQualifier.RewriteRow(block.Assertions[i], siblingCalls);
                var entryName = VerifyEntryNaming.EntryName(func.Name, block.Name, i, block.Assertions.Count);

                EmitVerifyEntry(
                    sb,
                    entryName,
                    block.Name,
                    sourceFile,
                    // Use the assertion's own location so diagnostics for a
                    // failing row point at the row, not the block header.
                    assertion.Location.Line,
                    assertion.Location.Column,
                    // TargetFunction groups a function's rows for coverage
                    // and the outcome obligation. Use the fully-qualified
                    // name (module.Function) so two functions named the
                    // same in different modules don't collide.
                    targetFunction,
                    logicHash,
                    () => EmitFunctionRunBody(sb, func, assertion, module, importedModules, functionsClass, emits));
            }
        }
    }

    private static void EmitTransitionEntries(
        StringBuilder sb, string declName, TransitionsBlock transitions, IReadOnlyList<string> unionParameters, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes,
        SiblingCallQualifier.Context siblingCalls)
    {
        var targetFunction = $"{module.Name}.{declName}";
        var logicHash = HashFor(targetHashes, targetFunction);
        foreach (var block in transitions.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var sequence = TransitionFacts.SequenceOf(block.Assertions[i]) is not null;
                var assertion = sequence
                    ? SiblingCallQualifier.RewriteRow(block.Assertions[i], siblingCalls)
                    : SiblingCallQualifier.RewriteTransitionRow(block.Assertions[i], siblingCalls);
                var entryName = VerifyEntryNaming.EntryName(declName, block.Name, i, block.Assertions.Count);

                EmitVerifyEntry(
                    sb,
                    entryName,
                    block.Name,
                    sourceFile,
                    assertion.Location.Line,
                    assertion.Location.Column,
                    // Transition verifies group under the declaring shape/entity.
                    targetFunction,
                    logicHash,
                    () =>
                    {
                        if (sequence)
                            EmitFactSequenceRunBody(sb, declName, transitions, assertion, module, importedModules);
                        else
                            EmitTransitionRunBody(sb, declName, transitions, unionParameters, assertion, module, importedModules);
                    });
            }
        }
    }

    /// <summary>
    /// A row of facts (#744) folds its sequence through the block's
    /// <c>Replay(events)</c>, from its seed, or, when it names the state it
    /// starts <c>from</c>, through <c>Replay(state, events)</c> from that
    /// state (a field machine's seed record with its governed field set to
    /// it), and checks the state it ends in or, under the group's
    /// <c>rejects</c>, the first rejection.
    /// </summary>
    private static void EmitFactSequenceRunBody(
        StringBuilder sb, string declName, TransitionsBlock transitions, VerifyAssertion assertion,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var sequence = TransitionFacts.SequenceOf(assertion)!;
        var group = TransitionFacts.GroupOf(transitions, sequence, TransitionFacts.UnionsIn(module, importedModules))!;
        var transitionsType = CommonEmitter.ResolveDeclaredTypeName(module.Name, EmittedTypeNames.ForTransitions(declName));
        var eventType = ResolveDomainType(group.Union);
        var stateCs = CommonEmitter.ResolveTypeName(declName);
        var events = sequence.Elements.Select(evt => EmitFactEvent(evt, group.Union, module, importedModules));
        var eventArray = $"new {eventType}[] {{ {string.Join(", ", events)} }}";
        var replay = TransitionFacts.FromStateOf(assertion) is { } from
            ? transitions.TargetField is { } governed
                ? $"{transitionsType}.Replay({transitionsType}.Initial with {{ {CommonEmitter.EscapeCSharpIdentifier(governed)} = {EmitValue(from)} }}, {eventArray})"
                : $"{transitionsType}.Replay({EmitValue(from)}, {eventArray})"
            : $"{transitionsType}.Replay({eventArray})";
        // The group's error as the binder answers it, which the row's module
        // may not name.
        var error = TransitionRejections.FactError(group, _aliases!);
        var errorType = error is null ? null : TransitionEmitter.ErrorTypeName(error, _aliases!);
        var call = SubjectCall(new RowCall(replay, errorType is null
            ? stateCs
            : $"{EmittedTypeNames.Result}<{stateCs}, {errorType}>"), function: null);

        if (error is not null)
        {
            if (assertion.Expected.RejectsValue is not null)
            {
                EmitRejectsCheck(sb, call, assertion.Expected.RejectsValue, error.Name, module, importedModules,
                    channels: RejectionHeads.SingleChannel(error));
                return;
            }
            sb.AppendLine($"                    {call.Type} __outcome = {call.Expression};");
            sb.AppendLine("                    if (!__outcome.IsOk)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        ctx.Fail(__outcome.Error?.GetType().Name ?? \"<null>\", \"<folded state>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {stateCs} __state = __outcome.Value;");
        }
        else
        {
            sb.AppendLine($"                    {stateCs} __state = {call.Expression};");
        }

        var expected = assertion.Expected;
        if (expected.PatternItems is not null)
        {
            EmitPatternItems(sb, expected.PatternItems, "__state",
                TypeRef.Simple(declName, assertion.Location), module, importedModules);
        }
        else if (expected.EqualityValue is not null)
        {
            var owns = OwnsTypeCases(module, declName, transitions);
            var expectedType = owns ? stateCs : ExpressionEmitter.EmittedTypeOf(expected.EqualityValue);
            var expectedValue = owns
                ? ExpressionEmitter.EmitAtCheckedSlot(expected.EqualityValue, TypeRef.Simple(declName))
                : EmitValue(expected.EqualityValue);
            sb.AppendLine($"                    {expectedType} __expected = {expectedValue};");
            EmitComparisonOrEqualityCheck(sb, expected.ComparisonOp, castType: null, "__state", "__expected");
        }
        else
        {
            sb.AppendLine("                    ctx.Pass();");
        }
    }

    private static void EmitAliasEntries(
        StringBuilder sb, TypeAliasDecl alias, ModuleDecl module,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes,
        SiblingCallQualifier.Context siblingCalls)
    {
        var target = CheckOwners.CheckTarget(module.Name, alias.Name);
        var logicHash = HashFor(targetHashes, CheckOwners.DeclarationTarget(target));
        foreach (var block in alias.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = SiblingCallQualifier.RewriteRow(block.Assertions[i], siblingCalls);
                var entryName = VerifyEntryNaming.AliasEntryName(
                    alias.Name, block.Name, i, block.Assertions.Count);
                EmitVerifyEntry(
                    sb, entryName, block.Name, sourceFile,
                    assertion.Location.Line, assertion.Location.Column,
                    target, logicHash,
                    () => EmitAliasRunBody(sb, alias, assertion));
            }
        }
    }

    private static void EmitAliasRunBody(
        StringBuilder sb, TypeAliasDecl alias, VerifyAssertion assertion)
    {
        var input = ExpressionEmitter.EmitCoerced(assertion.Inputs[0], alias.BaseType);
        var aliasType = CommonEmitter.ResolveDeclaredTypeName(_aliases!.Module.Name, alias.Name);
        // The throwing conversion: Create returns the rejection as a value
        // (#751), and the row compares the identity the exception carries.
        var baseType = CommonEmitter.ResolveType(alias.BaseType);
        void BeginInput(string indent)
        {
            sb.AppendLine($"{indent}{baseType} __input = {input};");
            sb.AppendLine($"{indent}{EmittedTypeNames.VerificationContext}.BeginSubject(null);");
            sb.AppendLine($"{indent}{EmittedTypeNames.VerificationContext}.ReplayBegins();");
        }
        var call = $"{EmittedTypeNames.VerificationContext}.EndSubject<{aliasType}>(true, (({aliasType})(__input)))";
        if (assertion.Expected.RejectsValue is { } rejection)
        {
            var kind = CommonEmitter.ResolveVariantName(rejection);
            var identity = AliasRejectionKinds.RowIdentity(
                rejection, AliasRejectionKinds.ChainOf(alias, _aliases!.Module, _aliases), Names()) ?? kind;
            sb.AppendLine("                    try");
            sb.AppendLine("                    {");
            BeginInput("                        ");
            sb.AppendLine($"                        _ = {call};");
            sb.AppendLine($"                        ctx.Fail(\"<value>\", \"rejects {Escape(kind)}\");");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    catch ({EmittedTypeNames.AliasValidationException} __rejection)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        if (__rejection.RejectionKind == \"{Escape(identity)}\") ctx.Pass();");
            sb.AppendLine($"                        else ctx.Fail(\"rejects \" + __rejection.RejectionKind, \"rejects {Escape(identity)}\");");
            sb.AppendLine("                    }");
            return;
        }

        BeginInput("                    ");
        var expected = assertion.Expected.EqualityValue!;
        sb.AppendLine($"                    {baseType} __actual = {call}.Value;");
        sb.AppendLine($"                    {baseType} __expected = {ExpressionEmitter.EmitCoerced(expected, alias.BaseType)};");
        var castType = LiteralCastType(expected, alias.BaseType);
        EmitComparisonOrEqualityCheck(
            sb, "==", castType, "__actual", "__expected", alias.BaseType);
    }

    private static void EmitVerifyEntry(
        StringBuilder sb,
        string entryName,
        string blockTitle,
        string sourceFile,
        int line,
        int column,
        string targetFunction,
        ulong logicHash,
        Action emitRunBody)
    {
        sb.AppendLine($"        new {EmittedTypeNames.VerifyEntry}(");
        sb.AppendLine($"            Name: \"{Escape(entryName)}\",");
        sb.AppendLine($"            SourceFile: \"{Escape(sourceFile)}\",");
        sb.AppendLine($"            Line: {line},");
        sb.AppendLine($"            Column: {column},");
        sb.AppendLine($"            Block: \"{Escape(blockTitle)}\",");
        sb.AppendLine($"            LogicHash: {logicHash}UL,");
        sb.AppendLine($"            Run: ({EmittedTypeNames.VerificationRunContext} ctx) =>");
        sb.AppendLine("            {");
        sb.AppendLine($"                {EmittedTypeNames.VerificationContext}.SetCurrent(ctx);");
        sb.AppendLine("                try");
        sb.AppendLine("                {");
        emitRunBody();
        sb.AppendLine("                }");
            sb.AppendLine($"                catch ({EmittedFrameworkTypeNames.Exception} __ex) when (!{EmittedTypeNames.VerificationContext}.IsOperationalFailure(__ex))");
        sb.AppendLine("                {");
        sb.AppendLine("                    ctx.Unverified(__ex.Message);");
        sb.AppendLine("                }");
        sb.AppendLine("                finally");
        sb.AppendLine("                {");
        sb.AppendLine($"                    {EmittedTypeNames.VerificationContext}.SetCurrent(null);");
        sb.AppendLine("                }");
        sb.AppendLine("            },");
        sb.AppendLine($"            TargetFunction: \"{Escape(targetFunction)}\"),");
    }

    /// <summary>
    /// Emits one <see cref="Trulic.Runtime.Verification.ClaimDescriptor"/> per
    /// <c>verify … forall</c> block of <paramref name="owner"/> (a function, or
    /// the host of a transitions block)
    /// — the order <c>ProofConjectureDispatcher</c> walks them, so the
    /// descriptor list and the verifier's result list line up.
    /// <para>
    /// One descriptor per BLOCK, not per assertion: the discharge engine
    /// reports a claim block as a single row however many assertions it
    /// carries, and a descriptor naming a row the verifier never produces
    /// could not be reconciled with it.
    /// </para>
    /// </summary>
    private static void EmitClaimDescriptors(
        StringBuilder sb, string owner, IReadOnlyList<ForallBlock> blocks, ModuleDecl module, string sourceFile)
    {
        // Same fully-qualified grouping key the verify rows use, so a consumer
        // can group a declined claim with the rows it ran for that owner.
        var targetFunction = $"{module.Name}.{owner}";

        foreach (var block in blocks)
        {
            EmitClaimDescriptor(
                sb, ClaimKind.Forall, owner, block.Name, block.Location, sourceFile, targetFunction);
        }
    }

    /// <summary>
    /// One descriptor row. It carries no <c>Run</c> delegate — that absence is
    /// the point: the descriptor states a claim the manifest cannot discharge,
    /// which a consumer reports as an explicit skipped row naming
    /// <c>trulic compile</c> (ADR-0024).
    /// </summary>
    private static void EmitClaimDescriptor(
        StringBuilder sb,
        ClaimKind kind,
        string ownerName,
        string blockTitle,
        SourceLocation location,
        string sourceFile,
        string targetFunction)
    {
        // The claim block's own location — its `verify` keyword —
        // so an IDE can navigate straight to the declared claim, matching the
        // location the verifier stamps on the result for the same claim.
        sb.AppendLine($"        new {EmittedTypeNames.ClaimDescriptor}(");
        sb.AppendLine($"            Name: \"{Escape(VerifyEntryNaming.ClaimEntryName(kind, ownerName, blockTitle))}\",");
        sb.AppendLine($"            SourceFile: \"{Escape(sourceFile)}\",");
        sb.AppendLine($"            Line: {location.Line},");
        sb.AppendLine($"            Column: {location.Column},");
        sb.AppendLine($"            Block: \"{Escape(blockTitle)}\",");
        sb.AppendLine($"            Kind: {EmittedTypeNames.ClaimKind}.{kind},");
        sb.AppendLine($"            TargetFunction: \"{Escape(targetFunction)}\"),");
    }

    private static void EmitFunctionRunBody(
        StringBuilder sb, FunctionDecl func, VerifyAssertion assertion,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules, string functionsClass,
        bool emits)
    {
        var call = SubjectCall(new RowCall(
            BuildFunctionCall(sb, assertion, func, functionsClass),
            FunctionEmitter.ReturnTypeOf(func, emits, context: null, Domains(), module.Name)),
            $"{module.Name}.{func.Name}");
        var (returnsResult, successType) = ResolveResultShape(func);
        var expected = assertion.Expected;

        var channels = expected.RejectsValue is null ? null : FunctionEmitter.ChannelsOf(func, Domains());
        if (expected.RejectsValue is not null && channels is not null && NeedsChannelRow(channels))
        {
            EmitChannelRejectsCheck(sb, call, expected.RejectsValue, channels, module, importedModules);
        }
        else if (expected.RejectsValue is not null)
        {
            // The DomainOutcome wrapping lives inside the Result's success arm
            // (Result<DomainOutcome<T>, E>), so the error channel a rejects row
            // inspects is unchanged whether or not the function emits.
            EmitRejectsCheck(
                sb, call, expected.RejectsValue,
                ExternContracts.GetEffectiveRejects(func) is { } rejects
                    ? rejects.Format()
                    : null,
                module, importedModules, channels: channels);
        }
        else if (expected.EmitsValues is not null)
        {
            // emits-shape verifies must be checked BEFORE equality:
            // an emits verify may also carry an equality value (the result
            // payload alongside events), and the call returns DomainOutcome<T>
            // (or Result<DomainOutcome<T>, E>) — we need to unwrap before
            // checking equality. Match XUnitTestEmitter's dispatch order.
            EmitEmitsCheck(sb, call, expected, func, successType, returnsResult, module, importedModules);
        }
        else if (expected.EqualityValue is not null)
        {
            EmitEqualityCheck(sb, call, expected.EqualityValue, returnsResult, emits, successType, expected.ComparisonOp);
        }
        else if (expected.PatternItems is not null)
        {
            EmitPatternCheck(sb, call, expected.PatternItems, returnsResult, emits, successType, module, importedModules);
        }
        else
        {
            sb.AppendLine($"                    _ = {call.Expression};");
            sb.AppendLine("                    ctx.Pass();");
        }
    }

    /// <summary>A row's call and the C# type it returns.</summary>
    private sealed record RowCall(string Expression, string Type);

    /// <summary>
    /// The row's call, marked in the run as the row's subject (review B6):
    /// <c>EndSubject&lt;T&gt;(BeginSubject(f), call)</c>. C# evaluates the arguments
    /// in order, so the mark is set before the call's inputs are built and
    /// ended when the call returns, before the expected side runs. The run
    /// records which calls the subject made, and coverage credits only those:
    /// a call on the input or expected side credits nothing.
    /// <paramref name="function"/> is the function a function row calls, or
    /// null for a transition row, whose transition marks where it begins.
    /// </summary>
    private static RowCall SubjectCall(RowCall call, string? function)
    {
        const string vc = EmittedTypeNames.VerificationContext;
        var named = function is null ? "null" : $"\"{Escape(function)}\"";
        return call with { Expression = $"{vc}.EndSubject<{call.Type}>({vc}.BeginSubject({named}), {call.Expression})" };
    }

    /// <summary>
    /// Emits the prologue that binds <c>__actual</c> (or another
    /// <paramref name="subjectVar"/>) to a function's unwrapped success value,
    /// peeling the two independent wrappers an emitting/rejecting function's
    /// return type can carry: the <c>Result&lt;…, E&gt;</c> error arm (when
    /// <paramref name="returnsResult"/>) and the <c>DomainOutcome&lt;T&gt;</c>
    /// intent bag (when <paramref name="emits"/>). The four combinations map to
    /// <c>T</c>, <c>Result&lt;T,E&gt;.Value</c>, <c>DomainOutcome&lt;T&gt;.Result</c>,
    /// and <c>Result&lt;DomainOutcome&lt;T&gt;,E&gt;.Value.Result</c> respectively.
    /// A rejected Result short-circuits to <c>ctx.Fail</c> + <c>return</c>.
    /// </summary>
    private static void EmitUnwrapSuccessValue(
        StringBuilder sb, RowCall call, TypeRef successType, bool returnsResult, bool emits, string subjectVar)
    {
        sb.AppendLine($"                    {call.Type} __result = {call.Expression};");
        string inner;
        if (returnsResult)
        {
            sb.AppendLine("                    if (__result.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__result.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            inner = "__result.Value";
        }
        else
        {
            inner = "__result";
        }
        sb.AppendLine($"                    {CommonEmitter.ResolveType(successType)} {subjectVar} = {(emits ? $"{inner}.Result" : inner)};");
    }

    /// <summary>
    /// Emits-shape verify: the function returns <c>DomainOutcome&lt;T&gt;</c>
    /// (or <c>Result&lt;DomainOutcome&lt;T&gt;, E&gt;</c> when rejecting). Unwrap
    /// the DomainOutcome wrapper, then check the equality value (if any)
    /// against its Result property. Event count + per-event checking is a
    /// follow-on commit; for now this lifts the dispatch so result-equality
    /// works correctly on emits-bearing functions.
    /// </summary>
    private static void EmitEmitsCheck(
        StringBuilder sb, RowCall call, VerifyExpectation expected,
        FunctionDecl func, TypeRef successType, bool returnsResult, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules)
    {
        var successCs = CommonEmitter.ResolveType(successType);
        sb.AppendLine($"                    {call.Type} __outcome = {call.Expression};");
        if (returnsResult)
        {
            sb.AppendLine("                    if (__outcome.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__outcome.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {successCs} __actual = __outcome.Value.Result;");
        }
        else
        {
            sb.AppendLine($"                    {successCs} __actual = __outcome.Result;");
        }

        // Materialize the event list before any equality check so both
        // result-equality and event-list checks can share the same data.
        // System.Linq is imported by the manifest header, so OfType works.
        sb.AppendLine($"                    {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainEvent}> __events = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainEvent}>(");
        sb.AppendLine($"                        {(returnsResult ? "__outcome.Value.Events" : "__outcome.Events")});");

        if (expected.EqualityValue is not null)
        {
            var expectation = ExpectationOf(expected.EqualityValue, successType, "__expectedInput");
            var refusedFlag = EmitExpectationLocal(sb, "__expected", expectation);
            var actual = EmitComparisonActual(sb, "__actual", successType, expectation);
            var declaredType = expectation.ComparisonType?.Type ?? successType;
            var castType = expectation.ComparisonType is { } common
                ? CommonEmitter.ResolveType(common) : LiteralCastType(expected.EqualityValue, successType);
            var actualCast = castType is not null
                ? $"({castType})({ExpressionEmitter.EmitAliasHopsDown(actual, declaredType)})"
                : $"(object?){actual}";
            var expectedCast = castType is not null
                ? $"({castType})({ExpressionEmitter.EmitAliasHopsDown("__expected", declaredType)})"
                : "(object?)__expected";

            expectedCast = OrRaw(
                refusedFlag,
                expectedCast,
                castType is not null ? $"({castType})(__expectedRaw)" : "(object?)__expectedRaw");
            var expectedRender = OrRaw(
                refusedFlag,
                $"{CommonEmitter.RuntimeRender}.Describe(__expected)",
                $"{CommonEmitter.RuntimeRender}.Describe(__expectedRaw)");
            sb.AppendLine($"                    if (!{CommonEmitter.RuntimeEquality}.AreEqual<{castType ?? "object?"}>({actualCast}, {expectedCast}))");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail({CommonEmitter.RuntimeRender}.Describe(__actual) ?? \"null\", {expectedRender} ?? \"null\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
        }

        // Check event count + per-event variant + per-field equality.
        var emitsValues = expected.EmitsValues!;
        sb.AppendLine($"                    if (__events.Count != {emitsValues.Count})");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        ctx.Fail($\"events.Count = {{__events.Count}}\", \"events.Count = {emitsValues.Count}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        for (int i = 0; i < emitsValues.Count; i++)
        {
            var evt = emitsValues[i];
            // The case is the binder's, so a bare, a qualified and an aliased
            // spelling name one record. An event the run cannot compare leaves
            // the row unverified, with the reason, rather than unchecked.
            EmittedEvent? read = null;
            _emittedCases?.TryGetValue(evt.Location, out read);
            if (read is not { Case: { } emitted })
            {
                var declined = read?.Declined ?? "names no case";
                sb.AppendLine($"                    ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} {declined}")}\");");
                sb.AppendLine("                    return;");
                return;
            }
            var caseName = emitted.Case;
            if (ExpressionEmitter.CaseHoldingPattern(emitted.Union, caseName, $"__evt{i}") is not { } holding)
            {
                sb.AppendLine($"                    ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} names no case")}\");");
                sb.AppendLine("                    return;");
                return;
            }

            // Both slots name the MEMBER. The actual side reads a runtime type
            // name, so an expected side carrying the generated C# path would
            // spell one mismatch two ways — and the C# path is a name the author
            // never wrote. A wrapping union names its case by its `Case`.
            var unionType = CommonEmitter.ResolveType(emitted.Union);
            sb.AppendLine($"                    if (__events[{i}] is not {holding})");
            sb.AppendLine("                    {");
            sb.AppendLine(
                $"                        ctx.Fail("
                + (emitted.Wrapped
                    ? $"__events[{i}] is {unionType} __held{i} ? __held{i}.Case : __events[{i}].GetType().Name, "
                    : $"__events[{i}].GetType().Name, ")
                + $"\"{Escape(caseName)}\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");

            // A type case holds one value, which the expectation states whole.
            if (emitted.Held is { } held)
            {
                if (evt is not CallExpr { Arguments: [{ } whole] })
                {
                    sb.AppendLine($"                    ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} names a type case without the one value it holds")}\");");
                    sb.AppendLine("                    return;");
                    return;
                }
                EmitPayloadFieldCheck(
                    sb, $"__evt{i}", BindPayloadValue(whole, held, module), held,
                    $"__evtExp{i}_0", $"events[{i}]");
                continue;
            }

            var payload = emitted.Payload;
            // A named payload names its fields; a positional one takes them in
            // declaration order.
            var stated = evt switch
            {
                ConstructExpr construct => construct.Assignments
                    .Select(field => (field.Path, field.Value)).ToList(),
                CallExpr positional => positional.Arguments
                    .Take(payload.Count)
                    .Select((argument, index) => ((IReadOnlyList<string>)[payload[index].Name], argument)).ToList(),
                _ => [],
            };
            for (var f = 0; f < stated.Count; f++)
            {
                var (path, value) = stated[f];
                var fieldType = path.Count == 1
                    ? payload.FirstOrDefault(declared => declared.Name == path[0]).Type
                    : null;
                EmitPayloadFieldCheck(
                    sb,
                    AccessPath($"__evt{i}", path),
                    BindPayloadValue(value, fieldType, module),
                    fieldType,
                    $"__evtExp{i}_{f}",
                    $"events[{i}].{string.Join(".", path)}");
            }
        }

        sb.AppendLine("                    ctx.Pass();");
    }

    /// <summary>
    /// A payload value's BARE HEAD, resolved FROM THE SLOT (ADR-0030). One
    /// syntax spells three constructs here, and the slot separates them, so
    /// neither a name set nor a suppression predicate has to:
    /// <list type="bullet">
    ///   <item>a variant of the field's declared type carrying a payload —
    ///   <c>Wrap { Inner: Bump(7) }</c> where <c>Inner: Code</c> and
    ///   <c>Code</c> declares <c>Bump(By: Integer)</c>;</item>
    ///   <item>a FIELDLESS variant of that type, which is written as a bare
    ///   name and not as a call — <c>Wrap { Inner: Flat }</c>;</item>
    ///   <item>a call to a module function — <c>Bad(Bump(-2))</c> where the
    ///   slot is an <c>Integer</c> and <c>Bump</c> is a sibling.</item>
    /// </list>
    /// <para>
    /// A variant head takes its type as the qualifier, which is the spelling the
    /// expression emitter lowers; a function head takes the emitted functions
    /// class, which is where the manifest resolves it. The function fallback
    /// applies to a CALL only: a bare name is not a call, so a name the slot's
    /// type does not declare is left exactly as written.
    /// </para>
    /// </summary>
    private static AstNode BindPayloadValue(
        AstNode value, TypeRef? fieldType, ModuleDecl module)
    {
        var head = value switch
        {
            CallExpr { Target: IdentifierExpr callHead } => callHead,
            IdentifierExpr bare => bare,
            _ => null,
        };
        if (head is null)
            return value;

        AstNode Qualified(string qualifier)
        {
            var target = new QualifiedIdentifierExpr([qualifier, head.Name], head.Location);
            return value is CallExpr call ? call with { Target = target } : target;
        }

        // The slot is read at the END of its alias chain, over the module and
        // its import closure: a slot declared `type Kind: Code` IS the union
        // `Code`, whether `Kind` is declared here or in a module this one
        // imports.
        var slot = fieldType is null ? null : SlotBaseName(fieldType);
        if (slot is not null
            && Domains().DomainOf(slot) is { } slotDomain
            && slotDomain.Declares(head.Name))
        {
            return Qualified(slot);
        }

        return value is CallExpr
            && module.Declarations.OfType<FunctionDecl>().Any(f => f.Name == head.Name)
            ? Qualified(EmittedTypeNames.FunctionsClass(module.Name))
            : value;
    }

    /// <summary>
    /// One payload-field equality: compares <paramref name="fieldAccess"/>
    /// against the value the row wrote, and fails the row with the two rendered
    /// values plus <paramref name="label"/> as the site. Shared by the
    /// <c>emits</c> event check and the <c>rejects</c> payload check, so an
    /// event field and an error-variant field compare under one rule.
    /// <para>
    /// A PAYLOAD FIELD IS A TARGET-TYPED POSITION. The expectation local is
    /// declared at the field's DECLARED type and the written value is lowered
    /// into it by <see cref="ExpressionEmitter.EmitCoerced"/> — the same owner,
    /// at the same slot, that types a field of a body construction. So the
    /// conversions a slot takes (an alias's checking conversion, a temporal
    /// literal, a widening) are the language's, written once, rather than a
    /// cast this emitter chooses for the pair in front of it.
    /// </para>
    /// <para>
    /// The comparison is then <c>TrulicEquality.AreEqual&lt;T&gt;</c> over that
    /// same declared type — the runtime's own equality, which is where §3.7.5
    /// is implemented (<c>Bytes</c> by content, an entity by identity) — rather
    /// than a second statement of it over whatever type a cast happened to
    /// pick.
    /// </para>
    /// <para>
    /// A slot whose conversion THROWS — an alias whose <c>check</c> refuses the
    /// value — is caught, and the row declines: nothing was compared, so a
    /// verdict would be a claim. The guard is unconditional because WHICH slots
    /// can refuse is a property of the alias chain, and a chain resolved over
    /// the consuming module's names re-binds an imported alias's internal link
    /// (probes/602-alias-chain-intermediate-collision) — so this emitter cannot
    /// determine it, and guarding every slot is the answer that is never wrong.
    /// A slot the coercion owner cannot lower at all is a host error, and it is
    /// that owner's to widen (#969, #970).
    /// </para>
    /// </summary>
    private static void EmitPayloadFieldCheck(
        StringBuilder sb, string fieldAccess, AstNode value, TypeRef? fieldType,
        string expectationLocal, string label)
    {
        var slot = fieldType is null ? "object?" : CommonEmitter.ResolveType(fieldType);
        var coerced = ExpressionEmitter.EmitCoerced(value, fieldType, typeUntypedNone: true);

        sb.AppendLine($"                    {slot} {expectationLocal} = default!;");
        sb.AppendLine("                    try");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        {expectationLocal} = {coerced};");
        sb.AppendLine("                    }");
        sb.AppendLine($"                    catch ({EmittedFrameworkTypeNames.Exception} __refusal) "
            + $"when (!{EmittedTypeNames.VerificationContext}.IsOperationalFailure(__refusal))");
        sb.AppendLine("                    {");
        sb.AppendLine(
            $"                        ctx.Unverified(\"{Escape(label)} states a value the slot "
            + "refused: \" + __refusal.Message);");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        sb.AppendLine($"                    if (!{CommonEmitter.RuntimeEquality}.AreEqual<{slot}>({fieldAccess}, {expectationLocal}))");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        ctx.Fail({CommonEmitter.RuntimeRender}.Describe({fieldAccess}) ?? \"null\", {CommonEmitter.RuntimeRender}.Describe({expectationLocal}) ?? \"null\", \"{Escape(label)}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");
    }

    /// <summary>Variants emit as records under a nested <c>Variants</c> holder
    /// (#402); a type pattern names <c>Union.Variants.Name</c>.</summary>
    private static string VariantRecordType(string variantTypeName) =>
        CommonEmitter.VariantBackingType(variantTypeName);

    /// <summary>
    /// The variant domains visible to the module being emitted, built once at
    /// <see cref="Emit(ModuleDecl, IReadOnlyList{ModuleDecl}, string, TrulicProjectConfig, IReadOnlyDictionary{string, ulong}, IReadOnlyDictionary{ValueTuple{string, string}, bool})"/>.
    /// Thread-static for the same reason <c>ExpressionEmitter</c>'s registries
    /// are: the manifest is its own emission entry point.
    /// </summary>
    [System.ThreadStatic]
    private static RejectionScope? _names;

    /// <summary>The scope this emit established. Every emit helper is private
    /// and every path into one starts at <c>Emit</c>, which sets it, so a null
    /// here is a programming error rather than a scope to rebuild from — and a
    /// rebuild-on-null would hand a stale module's index to whatever reached
    /// past <c>Emit</c>.</summary>
    private static RejectionScope Names() =>
        _names ?? throw new InvalidOperationException(
            "the manifest emitter's name scope is established by Emit");

    /// <summary>The domain half of that scope, for the lookups that need no
    /// qualifier.</summary>
    private static VariantDomainIndex Domains() => Names().Domains;

    /// <summary>The alias resolver this emit established, over the module and
    /// its import closure.</summary>
    [System.ThreadStatic]
    private static ModuleAnalysis? _aliases;

    /// <summary>The type at the END of a slot's alias chain, resolved over the
    /// IMPORT CLOSURE — a local alias wins a name clash, which is the scoping
    /// the compiler's own name resolution uses.</summary>
    private static string SlotBaseName(TypeRef fieldType) =>
        _aliases is null
            ? fieldType.Name
            : _aliases.BaseTypeName(fieldType);

    /// <summary>Whether <paramref name="declName"/> is a union with type
    /// cases whose own block <paramref name="transitions"/> is: its state is
    /// the union value, and an expected value of a case's type (a row's
    /// <c>== Card { … }</c>) is that value at the union (#744 with #1241,
    /// D8), which the union converts.</summary>
    private static bool OwnsTypeCases(ModuleDecl module, string declName, TransitionsBlock transitions) =>
        transitions.TargetField is null
        && module.Declarations.OfType<UnionDecl>().Any(u => u.Name == declName && u.TypeCases.Count > 0);

    private static void EmitTransitionRunBody(
        StringBuilder sb, string declName, TransitionsBlock transitions, IReadOnlyList<string> unionParameters,
        VerifyAssertion assertion, ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        // A transition verify case is a call to {Decl}Transitions.{Name}(args)
        // returning Result<{Decl}, errorType>. Mirrors the (deleted) XUnit
        // emitter's transition test method shape.
        var call = (CallExpr)assertion.Inputs[0];
        var transitionName = ((IdentifierExpr)call.Target).Name;
        // The entry the row's arguments select among overloads of the name
        // (#744); one arity's overloads stay the host's to resolve.
        var entry = transitions.EntryCalledBy(call)
            ?? transitions.Entries.FirstOrDefault(e => e.Name == transitionName);
        var emittedArgs = new List<string>();
        // A generic union's row lowers a slot built over the union's
        // parameters (`xs: List<T>`) at the instantiation its values pin
        // (#744, C5): the declared `List<T>` names no C# type at the call.
        var providedCapabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positionalIndex = 0;
        var ownedCapabilityIndex = 0;
        foreach (var arg in call.Arguments)
        {
            if (arg is FieldAssignment fa)
            {
                emittedArgs.Add(
                    $"{CapabilityArgumentName(fa.Path[0])}: "
                    + CoerceOwnedCapabilityValue(
                        sb, fa.Value, CapabilityTypeRef(fa.Path[0]), ref ownedCapabilityIndex));
                providedCapabilities.Add(fa.Path[0]);
            }
            else
            {
                // The typing pass bound the row's slots (the table). It
                // declines an entry name two entries share, where the host
                // takes the first match, as this lowering does.
                var slot = RowSlotOf(arg)
                    ?? Analysis.Binding.Typer.PositionalRowSlot(declName, entry, transitions, positionalIndex);
                positionalIndex++;
                emittedArgs.Add(slot is { Kind: RowSlotKind.Capability }
                    ? CoerceOwnedCapabilityValue(sb, arg, slot.Value.Type, ref ownedCapabilityIndex)
                    : CoerceValue(arg, ExpressionEmitter.AtRowInstance(call, slot?.Type, unionParameters)));
                // A positional past the entity and the declared params consumes
                // a capability — track it so it is not double-forwarded from
                // ctx below.
                if (slot is { Kind: RowSlotKind.Capability } capability)
                    providedCapabilities.Add(capability.Name);
            }
        }
        // Forward IVerificationRunContext values (ctx.Now / ctx.CauseId) for
        // any declared capability the verify row didn't supply. Capability
        // parameters are required (ADR-0011), so the emitted call would not
        // compile without them; the frozen ctx values keep transition verifies
        // deterministic — mirrors BuildFunctionCall for contextual functions.
        foreach (var cap in transitions.Capabilities)
        {
            if (providedCapabilities.Contains(cap))
                continue;
            var ctxAccess = CapabilityContextAccess(cap);
            if (ctxAccess is null) continue;
            emittedArgs.Add($"{CommonEmitter.ToCamelCase(cap)}: {ctxAccess}");
        }
        var transitionsType = CommonEmitter.ResolveDeclaredTypeName(
            module.Name, EmittedTypeNames.ForTransitions(declName));
        // A generic host is the instantiation the row's subject spells.
        var ownerCs = ExpressionEmitter.EmittedTypeOf(call) is var typed and not ExpressionEmitter.UntypedFragment
            ? typed
            : CommonEmitter.ResolveTypeName(declName);
        var stateCs = TransitionEmitter.StateTypeOf(ownerCs, GovernedFields(module, declName), transitions.TargetField);
        // A generic union's row names the instantiation its values pin
        // (#744, C5): a creation entry takes no state to infer it from.
        var typeArguments = ExpressionEmitter.UnionTypeArgumentsOf(call) is { Count: > 0 } pinned
            ? $"<{string.Join(", ", pinned)}>"
            : "";
        var callExpr = SubjectCall(new RowCall(
            $"{transitionsType}.{transitionName}{typeArguments}({string.Join(", ", emittedArgs)})",
            $"{EmittedTypeNames.Result}<{ownerCs}, {TransitionEmitter.ChannelTypeOf(transitions, stateCs)}>"), function: null);

        var expected = assertion.Expected;
        if (expected.RejectsValue is { } rejectsValue && TransitionRejections.NamesNotAllowed(rejectsValue))
        {
            // The block's own refusal (#744): the transition lists no arrow
            // from the state the row starts in.
            sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
            sb.AppendLine("                    if (!__result.IsError || !__result.Error.IsNotAllowed)");
            sb.AppendLine("                    {");
            sb.AppendLine(
                "                        ctx.Fail(__result.IsError ? __result.Error.ToString() : \"<ok>\", "
                + $"\"{TransitionRejections.NotAllowed}\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine("                    ctx.Pass();");
        }
        else if (expected.RejectsValue is not null)
        {
            // An author member arrives wrapped in the block's channel; a
            // NotAllowed carries none, so the member test fails naming it.
            // The block's error as the binder answers it, which the row's
            // module may not name.
            var error = TransitionRejections.BlockError(transitions, _aliases!);
            EmitRejectsCheck(
                sb, callExpr, expected.RejectsValue,
                error?.Name,
                module, importedModules,
                errorAccess: "__result.Error.RejectedError",
                channels: error is null ? null : RejectionHeads.SingleChannel(error));
        }
        else if (expected.PatternItems is not null)
        {
            sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
            sb.AppendLine("                    if (__result.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__result.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {ownerCs} __value = __result.Value;");
            EmitPatternItems(
                sb, expected.PatternItems, "__value",
                TypeRef.Simple(declName, assertion.Location), module, importedModules);
        }
        else if (expected.EqualityValue is not null)
        {
            sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
            sb.AppendLine("                    if (__result.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__result.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {ownerCs} __actual = __result.Value;");
            // A type case's value lands at the union (#744 with #1241, D8),
            // spelled as the typed table reads it.
            var owns = OwnsTypeCases(module, declName, transitions);
            var expectedCode = owns
                ? ExpressionEmitter.EmitAtCheckedSlot(expected.EqualityValue, TypeRef.Simple(declName))
                : EmitValue(expected.EqualityValue);
            var expectedType = owns ? ownerCs : ExpressionEmitter.EmittedTypeOf(expected.EqualityValue);
            sb.AppendLine($"                    {expectedType} __expected = {expectedCode};");
            EmitComparisonOrEqualityCheck(sb, expected.ComparisonOp, castType: null, "__actual", "__expected");
        }
        else
        {
            // No expectation shape: a bare transition call counts as a smoke
            // test of the call itself — pass if it doesn't throw.
            sb.AppendLine($"                    _ = {callExpr.Expression};");
            sb.AppendLine("                    ctx.Pass();");
        }
    }

    /// <summary>
    /// The fields of the shape or entity a transitions block belongs to, or
    /// none for a union block, whose state is the union value itself (#744).
    /// </summary>
    private static IReadOnlyList<FieldDecl> GovernedFields(ModuleDecl module, string declName) =>
        module.Declarations.Select(d => d switch
        {
            ShapeDecl shape when shape.Name == declName => shape.Fields,
            EntityDecl entity when entity.Name == declName => entity.Fields,
            _ => null,
        }).FirstOrDefault(fields => fields is not null) ?? [];

    private static string BuildFunctionCall(
        StringBuilder sb, VerifyAssertion assertion, FunctionDecl func, string functionsClass)
    {
        var args = new List<string>();
        var capabilityArgs = new List<(string Name, string Value)>();
        var providedCapabilities = new HashSet<string>(StringComparer.Ordinal);
        var ownedCapabilityIndex = 0;
        var slots = _aliases?.Typed.WrittenRowSlotsOf(assertion) ?? [];
        foreach (var slot in slots)
        {
            switch (slot.Kind)
            {
                case RowSlotKind.Capability:
                    capabilityArgs.Add((slot.Name, CoerceOwnedCapabilityValue(
                        sb, slot.Input, slot.Declared, ref ownedCapabilityIndex)));
                    providedCapabilities.Add(slot.Name);
                    break;
                case RowSlotKind.Parameter:
                    args.Add(CoerceValue(slot.Input, slot.Declared));
                    break;
            }
        }

        // Forward IVerificationRunContext defaults (ctx.Now / ctx.CauseId)
        // for any declared capability the verify row didn't supply. The
        // capability parameters are now required (ADR-0011), so every declared
        // capability must be forwarded — the frozen ctx values keep contextual
        // verifies deterministic.
        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
            {
                if (providedCapabilities.Contains(cap))
                    continue;
                var ctxAccess = CapabilityContextAccess(cap);
                if (ctxAccess is null) continue;
                capabilityArgs.Add((cap, ctxAccess));
            }
        }

        var allArgs = new List<string>(args);
        foreach (var (name, value) in capabilityArgs)
            allArgs.Add($"{CapabilityArgumentName(name)}: {value}");

        var emittedFunctions = CommonEmitter.ResolveDeclaredTypeName(_aliases!.Module.Name, functionsClass);
        return $"{emittedFunctions}.{func.Name}({string.Join(", ", allArgs)})";
    }

    /// <summary>
    /// C# expression that pulls a capability default from the active
    /// <c>IVerificationRunContext</c>, or <c>null</c> for unknown
    /// capabilities (which fall back to the C# parameter default).
    /// </summary>
    internal static string? CapabilityContextAccess(string capability) => capability switch
    {
        "Moment" => "ctx.Now",
        "CauseId" => "ctx.CauseId",
        "Collation" => "ctx.Collation",
        // Seed is withdrawn (ADR-0017) and is not a forwardable capability.
        _ => null,
    };

    /// <summary>The slot the typing pass bound a row argument to
    /// (<see cref="Analysis.Binding.TypedModule.RowSlotOf"/>), as the declared
    /// type, name and kind the lowering coerces by; null where the table holds
    /// none.</summary>
    private static (TypeRef? Type, string Name, RowSlotKind Kind)? RowSlotOf(AstNode argument) =>
        _aliases?.Typed.RowSlotOf(argument) is { } slot ? (slot.Declared, slot.Name, slot.Kind) : null;

    /// <summary>
    /// The TypeRef a contextual capability's slot holds, from the one owner of
    /// the capability vocabulary (<c>Analysis.Capabilities</c>) — the same
    /// answer the typing pass types the row's input with, so the
    /// coercion emitted here cannot disagree with the slot analysis checked.
    /// Null for a name no capability answers to: the checker refuses one before
    /// codegen runs, and naming the slot after the spelling would state a type
    /// nothing declares.
    /// </summary>
    internal static TypeRef? CapabilityTypeRef(string capability) =>
        Analysis.Capabilities.DeclaredType(capability);

    /// <summary>
    /// The C# named-argument spelling for a capability input. The parameter was
    /// emitted from the DECLARED name (<c>CommonEmitter.CapabilityParameter</c>),
    /// so the row's own label is resolved to that name before camel-casing —
    /// camel-casing the label instead turned `MOMENT:` into the argument name
    /// `mOMENT`, which names no parameter.
    /// </summary>
    private static string CapabilityArgumentName(string written) =>
        CommonEmitter.ToCamelCase(Analysis.Capabilities.Resolve(written) ?? written);

    /// <summary>
    /// Resolves the success-value shape of a function for verify checking. A
    /// <c>rejects</c> clause means the emitted return is <c>Result&lt;T,E&gt;</c>
    /// with <c>T = ReturnType</c>; a declared <c>Result&lt;T,E&gt;</c> return
    /// type (the form externs use — #280) unwraps to its first type argument.
    /// Either way the equality check compares against the unwrapped success
    /// value. The declared-Result branch is extern-only by construction:
    /// semantic analysis rejects a non-extern function declaring a Result
    /// return (<see cref="Diagnostics.DiagnosticCodes.ResultReturnOnNonExtern"/>,
    /// TRULIC2044) before codegen runs.
    /// </summary>
    private static (bool ReturnsResult, TypeRef SuccessType) ResolveResultShape(FunctionDecl func)
    {
        if (ExternContracts.ReturnsResult(func))
            return (true, ExternContracts.GetSuccessType(func));
        return (false, func.ReturnType);
    }

    private static void EmitEqualityCheck(
        StringBuilder sb, RowCall callExpr, AstNode expectedValue, bool returnsResult, bool emits, TypeRef successType,
        string comparisonOp = "==")
    {
        EmitUnwrapSuccessValue(sb, callExpr, successType, returnsResult, emits, "__actual");

        var expectation = ExpectationOf(expectedValue, successType, "__expectedInput");
        var refusedFlag = EmitExpectationLocal(sb, "__expected", expectation);
        var actual = EmitComparisonActual(sb, "__actual", successType, expectation);

        // Match XUnitTestEmitter's cast-to-common-primitive — handles
        // constrained-alias equality (e.g. Money over Decimal) where boxed
        // equality on object fails even when underlying values match.
        var castType = expectation.ComparisonType is { } joined
            ? CommonEmitter.ResolveType(joined) : LiteralCastType(expectedValue, successType);
        EmitComparisonOrEqualityCheck(
            sb, comparisonOp, castType, actual, "__expected", expectation.ComparisonType?.Type ?? successType, refusedFlag);
    }

    private static string EmitComparisonActual(
        StringBuilder sb, string actual, TypeRef declaredType, Expectation expectation)
    {
        if (expectation.ComparisonType is not { } comparison || _aliases?.BindType(declaredType) is not { } actualType)
            return actual;
        var converted = ExpressionEmitter.ConvertComparisonValue(actual, actualType, comparison)
            ?? throw new InvalidOperationException("The numeric comparison join has no exact operand conversion.");
        sb.AppendLine($"                    {CommonEmitter.ResolveType(comparison)} __comparisonActual = {converted};");
        return "__comparisonActual";
    }

    /// <summary>
    /// Emits the conditional + pass/fail dispatch for a verify expectation.
    /// <paramref name="comparisonOp"/> selects the comparator:
    /// <c>==</c>/<c>!=</c> go through <see cref="Runtime.TrulicEquality"/>,
    /// the four ordering operators through <see cref="Runtime.TrulicOrdering"/>.
    /// <paramref name="castType"/> is the primitive both sides cast to, or
    /// <c>null</c> when the row states no literal to take one from. Both sides
    /// then box, and the comparison names <c>object?</c>: the runtime seams
    /// read the VALUES, so equality and ordering still answer.
    /// </summary>
    private static void EmitComparisonOrEqualityCheck(
        StringBuilder sb, string comparisonOp, string? castType, string actualVar, string expectedVar,
        TypeRef? declaredType = null, string? refusedFlag = null)
    {
        // Both sides carry the DECLARED type, so both take the same hops down
        // an alias chain before the cast to the primitive (#645) — one hop
        // converts implicitly, a chain does not.
        var actualHops = ExpressionEmitter.EmitAliasHopsDown(actualVar, declaredType);
        var expectedHops = ExpressionEmitter.EmitAliasHopsDown(expectedVar, declaredType);
        var actualCast = castType is not null ? $"({castType})({actualHops})" : $"(object?){actualVar}";
        var expectedCast = OrRaw(
            refusedFlag,
            castType is not null ? $"({castType})({expectedHops})" : $"(object?){expectedVar}",
            castType is not null ? $"({castType})({expectedVar}Raw)" : $"(object?){expectedVar}Raw");
        var expectedRender = OrRaw(
            refusedFlag,
            $"{CommonEmitter.RuntimeRender}.Describe({expectedVar})",
            $"{CommonEmitter.RuntimeRender}.Describe({expectedVar}Raw)");
        var cmpType = castType ?? "object?";

        string condition = comparisonOp switch
        {
            "==" => $"{CommonEmitter.RuntimeEquality}.AreEqual<{cmpType}>({actualCast}, {expectedCast})",
            "!=" => $"!{CommonEmitter.RuntimeEquality}.AreEqual<{cmpType}>({actualCast}, {expectedCast})",
            "<"  => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} < 0",
            "<=" => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} <= 0",
            ">"  => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} > 0",
            ">=" => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} >= 0",
            _    => throw new InvalidOperationException($"unsupported comparison operator `{comparisonOp}`"),
        };
        // The operator-prefixed form puts the rendering inside an INTERPOLATION
        // HOLE, and `global::` carries a colon, which opens a format specifier
        // there. Parenthesized, the colon is part of an expression instead.
        var failExpected = comparisonOp == "=="
            ? $"{expectedRender} ?? \"null\""
            : $"$\"{{\"{comparisonOp}\"}} {{({expectedRender} ?? \"null\")}}\"";

        sb.AppendLine($"                    if ({condition})");
        sb.AppendLine("                        ctx.Pass();");
        sb.AppendLine("                    else");
        sb.AppendLine($"                        ctx.Fail({CommonEmitter.RuntimeRender}.Describe({actualVar}) ?? \"null\", {failExpected});");
    }

    /// <summary>
    /// Picks the common primitive C# type to cast both sides of an
    /// equality comparison to, so a verify whose actual is a constrained
    /// alias (e.g. <c>Money</c> over <c>Decimal</c>) and expected is a
    /// literal (raw <c>decimal</c>) still equals. Mirrors
    /// <c>XUnitTestEmitter.EmitEqual</c>'s cast logic.
    /// </summary>
    private static string? LiteralCastType(AstNode expectedNode, TypeRef? targetType)
    {
        // A negated numeric literal (`== -2`) is still a numeric literal for
        // width purposes: without the cast the expected side boxes as `int`
        // while the actual is `long`, and the object-boxed equality fails a
        // row whose rendered actual and expected are identical.
        if (expectedNode is UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } negated })
            return LiteralCastType(negated, targetType);
        if (expectedNode is not LiteralExpr lit) return null;
        // A union with type cases holds the literal as a case (#1241, D8):
        // the expected value is built at the union through the typed
        // conversion, and the union's struct converts to no primitive, so
        // both sides compare as the union's values.
        if (HoldsTypeCases(targetType)) return null;
        return lit.Kind switch
        {
            LiteralKind.Decimal => CommonEmitter.MapType("Rational"),
            LiteralKind.Integer => CommonEmitter.MapType("Rational"),
            // A hex literal is a whole number too: boxed, `0xFF` is an `int`
            // and never equals the `long` an Integer result boxes as.
            LiteralKind.HexByte => CommonEmitter.MapType("Rational"),
            LiteralKind.Boolean => "bool",
            // A string literal spells a handful of scalars beside String. The
            // set and each host type come from CommonEmitter, the same table
            // ExpressionEmitter builds the value from. Anything else a string
            // literal reaches is text.
            // An alias over one of them takes its base's (#796).
            LiteralKind.String => CommonEmitter.StringLiteralHostType(targetType?.Name)
                ?? CommonEmitter.StringLiteralHostType(AliasBaseName(targetType))
                ?? "string",
            _ => null,
        };
    }

    /// <summary>Whether <paramref name="type"/> is, or is an alias over, a
    /// union that lists types as its cases.</summary>
    private static bool HoldsTypeCases(TypeRef? type) =>
        type is not null && _aliases?.BindType(type) is { } bound
        && _aliases.ResolveBaseType(bound)?.Base is { } resolved
        && _aliases.VariantDomainOf(resolved, _aliases.VariantInjectionScope()) is { HasTypeCases: true };

    /// <summary>The name of the built-in an alias resolves to, or null.</summary>
    private static string? AliasBaseName(TypeRef? type) =>
        type is not null && _aliases?.BindType(type) is { } bound
        && _aliases.ResolveBaseType(bound) is { AliasHops: > 0, Base: var resolved }
            ? resolved.Type.Name
            : null;

    /// <summary>
    /// A <c>rejects</c> row: the call must reject, with the member the row
    /// names, carrying the payload the row writes.
    /// <para>
    /// <see cref="RejectionForms.ResolveTarget"/> decides which DECLARATION the
    /// row names, so every spelling a row admits — bare, qualified, positional,
    /// braced — resolves here exactly as <see cref="RejectionRowAnalyzer"/>
    /// resolved it. A row that writes no payload states the member alone.
    /// </para>
    /// <para>
    /// Only a member of the DECLARED channel takes a type test. A member of
    /// another error type, or one the channel does not declare, is a claim the
    /// call can never meet, and a type test for it would be over a C# type the
    /// rejection's static type can never hold (CS8121) or that does not exist
    /// (CS0246). Analysis reports the unknown ones; a member of another visible
    /// error type is a false claim it allows, and a false claim fails the row
    /// rather than the build.
    /// </para>
    /// </summary>
    private static void EmitRejectsCheck(
        StringBuilder sb, RowCall callExpr, AstNode rejectsValue,
        string? declaredErrorType, ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules,
        string errorAccess = "__result.Error", ChannelSet? channels = null)
    {
        sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
        sb.AppendLine("                    if (!__result.IsError)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        ctx.Fail(\"<ok>\", \"<rejection>\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        var target = channels is not null
            ? RejectionForms.ResolveTarget(rejectsValue, channels, Names())
            : RejectionForms.ResolveTarget(rejectsValue, declaredErrorType, Names());

        // Two declines, and both return nothing: the row names no member, or
        // the subject's channel resolves to no domain, so which member arrived
        // is not a question this emitter can answer. A pass here would be a
        // claim.
        if (target.Kind is RejectionTargetKind.NoForm or RejectionTargetKind.UnknownChannel)
        {
            var reason = target.Kind == RejectionTargetKind.NoForm
                ? "the `rejects` expectation names no error member"
                : "the error this call rejects with names no declared type";
            sb.AppendLine($"                    ctx.Unverified(\"{Escape(reason)}\");");
            return;
        }

        if (!target.IsResolved)
        {
            EmitRejectsMemberFailure(sb, target, declaredErrorType, errorAccess);
            return;
        }

        var form = target.Form;
        var qualifiedVariant =
            $"{CommonEmitter.ResolveDeclaredTypeName(target.Domain!.DeclaringModule!, target.Domain.Name)}.{form.Variant}";
        var payload = PayloadItems(form, target.Domain);
        var binding = payload is { Count: > 0 } ? " __rejected" : string.Empty;
        EmitRejectsMemberTest(sb, qualifiedVariant, form.Variant, binding, errorAccess);

        if (payload is not null)
        {
            for (var i = 0; i < payload.Count; i++)
            {
                var (field, value) = payload[i];
                EmitPayloadFieldCheck(
                    sb,
                    $"__rejected.{field.Name}",
                    BindPayloadValue(value, field.Type, module),
                    field.Type,
                    $"__rejExp{i}",
                    $"{form.Variant}.{field.Name}");
            }
        }

        sb.AppendLine("                    ctx.Pass();");
    }

    /// <summary>
    /// Whether a row against <paramref name="channels"/> resolves through the
    /// channel set (#751): a clause that names a single member, an alias's own
    /// rejection, or more than one owner. A clause of one whole declared error
    /// keeps the path above.
    /// </summary>
    private static bool NeedsChannelRow(ChannelSet channels) =>
        channels.ListsChannels;

    /// <summary>
    /// A <c>rejects</c> row against a function whose clause lists channels
    /// (#751). The row's member resolves among the kinds the clause carries: a
    /// bare name to the one kind of that name, a qualified one to its owner's
    /// kind. Through a union the test reads the kind the union wraps.
    /// </summary>
    private static void EmitChannelRejectsCheck(
        StringBuilder sb, RowCall callExpr, AstNode rejectsValue, ChannelSet channels,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
        sb.AppendLine("                    if (!__result.IsError)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        ctx.Fail(\"<ok>\", \"<rejection>\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        if (RejectionForms.Resolve(rejectsValue) is not { } form)
        {
            sb.AppendLine($"                    ctx.Unverified(\"{Escape("the `rejects` expectation names no error member")}\");");
            return;
        }
        var errorAccess = channels.Groups.Count > 1 ? "__result.Error.Kind" : "__result.Error";
        var spelled = form.Spelling;
        var judged = RejectionHeads.Judge(form, channels, Names());
        var kind = judged.Verdict == HeadVerdict.Resolved ? judged.Kind : null;
        if (kind is null)
        {
            var message = $"{spelled} is not a rejection of {channels.Spelling}, the channels this call rejects with";
            sb.AppendLine(
                $"                    ctx.Fail(({ActualRejection("__result.Error")}), \"{Escape(spelled)}\", \"{Escape(message)}\");");
            return;
        }

        var payload = PayloadItems(form, kind.Group);
        var binding = payload is { Count: > 0 } ? " __rejected" : string.Empty;
        sb.AppendLine($"                    if ({errorAccess} is not {ExpressionEmitter.KindPatternType(kind)}{binding})");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        ctx.Fail(({errorAccess})?.GetType().Name ?? \"<null>\", \"{Escape(form.Variant)}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");
        if (payload is not null)
        {
            for (var i = 0; i < payload.Count; i++)
            {
                var (field, value) = payload[i];
                EmitPayloadFieldCheck(
                    sb,
                    $"__rejected.{field.Name}",
                    BindPayloadValue(value, field.Type, module),
                    field.Type,
                    $"__rejExp{i}",
                    $"{form.Variant}.{field.Name}");
            }
        }
        sb.AppendLine("                    ctx.Pass();");
    }

    /// <summary>The member check: the rejection is of the named member, or the
    /// row fails naming the member it got against the member it wanted. Both
    /// slots carry a MEMBER, never the generated C# path.</summary>
    private static void EmitRejectsMemberTest(
        StringBuilder sb, string qualifiedVariant, string variant, string binding, string errorAccess)
    {
        sb.AppendLine($"                    if ({errorAccess} is not {VariantRecordType(qualifiedVariant)}{binding})");
        sb.AppendLine("                    {");
        sb.AppendLine(
            $"                        ctx.Fail({ActualRejection(errorAccess)}, "
            + $"\"{Escape(variant)}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");
    }

    /// <summary>
    /// The member a failed row reports it got. Through a transitions channel
    /// (<paramref name="errorAccess"/> reads <c>RejectedError</c>) a
    /// <c>NotAllowed</c> carries no author member, so the report names the
    /// refusal itself.
    /// </summary>
    private static string ActualRejection(string errorAccess) =>
        errorAccess == "__result.Error"
            ? "__result.Error?.GetType().Name ?? \"<null>\""
            : $"{errorAccess}?.GetType().Name ?? __result.Error.ToString()";

    /// <summary>
    /// A row whose member the declared channel cannot produce. It is a located
    /// failure rather than a type test: the row states what it looked for, and
    /// the message names the channel the call rejects with.
    /// </summary>
    private static void EmitRejectsMemberFailure(
        StringBuilder sb, RejectionTarget target, string? declaredErrorType, string errorAccess)
    {
        var spelled = target.Form.Owner is null
            ? target.Form.Variant
            : $"{target.Form.Owner}.{target.Form.Variant}";
        var message = declaredErrorType is null
            ? $"{spelled} is not a member of the error this call rejects with"
            : $"{spelled} is not a member of {declaredErrorType}, the error this call rejects with";
        // Both slots carry a QUALIFIED member. The row exists for the case where
        // two error types share a member's name, so two bare names would read
        // identically and the report would say nothing.
        var actual = declaredErrorType is null
            ? $"({ActualRejection(errorAccess)})"
            : $"\"{Escape(declaredErrorType)}.\" + ({ActualRejection(errorAccess)})";
        sb.AppendLine(
            $"                    ctx.Fail({actual}, \"{Escape(spelled)}\", \"{Escape(message)}\");");
    }

    /// <summary>
    /// The payload fields a <c>rejects</c> form writes, paired with the value
    /// written for each. The parser admits TWO spellings for one payload: a
    /// positional form, which pairs by position, and a braced form, which pairs
    /// by name. A named argument inside a positional list is not a third —
    /// <c>rejects Bad(X: 1)</c> does not parse (`TRULIC1001`), because only a
    /// verify row's INPUT list has a <c>name:</c> production.
    /// <para>
    /// Returns null when the form writes no payload (the row states the member
    /// alone) and skips any item that names no declared field: the value is
    /// then unpairable, and this emitter is not the owner that reports it.
    /// </para>
    /// </summary>
    private static List<(FieldDecl Field, AstNode Value)>? PayloadItems(
        RejectionForm form, VariantDomain domain)
    {
        if (!form.HasPayload)
            return null;

        var fields = domain.PayloadOf(form.Variant) ?? [];
        var items = new List<(FieldDecl Field, AstNode Value)>();

        FieldDecl? ByName(IReadOnlyList<string> path) =>
            path.Count == 1
                ? fields.FirstOrDefault(f => string.Equals(f.Name, path[0], StringComparison.Ordinal))
                : null;

        foreach (var assignment in form.NamedPayload ?? [])
            if (ByName(assignment.Path) is { } named)
                items.Add((named, assignment.Value));

        var positional = form.PositionalPayload ?? [];
        for (var i = 0; i < positional.Count && i < fields.Count; i++)
            items.Add((fields[i], positional[i]));

        return items;
    }

    private static void EmitPatternCheck(
        StringBuilder sb, RowCall callExpr, IReadOnlyList<VerifyPatternItem> items,
        bool returnsResult, bool emits, TypeRef successType, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules)
    {
        EmitUnwrapSuccessValue(sb, callExpr, successType, returnsResult, emits, "__value");

        // For a Result-returning function the subject is the unwrapped success
        // type (`__value = __result.Value`), not the `Result` wrapper, so root
        // predicate members and resolve field types against `successType`.
        EmitPatternItems(sb, items, "__value", successType, module, importedModules);
    }

    /// <summary>
    /// Emits the <c>__mismatch</c> accumulator + pass/fail dispatch shared by
    /// function and transition <c>is { … }</c> pattern checks.
    /// Each item is either a <c>Path: Value</c> equality (compared via
    /// <see cref="System.Collections.Generic.EqualityComparer{T}"/> against
    /// <paramref name="subjectVar"/>.Path) or a Boolean predicate. Predicate
    /// items have their bare subject members rooted at <paramref name="subjectVar"/>
    /// so <c>Total &gt; 50.00</c> evaluates as <c>__value.Total &gt; 50.00m</c>;
    /// a failing predicate records its rendered form as the mismatch site —
    /// the formatter's rendering of the (post-rewrite) predicate, which for a
    /// UFCS or otherwise rewritten call can differ from the original source.
    /// </summary>
    private static void EmitPatternItems(
        StringBuilder sb, IReadOnlyList<VerifyPatternItem> items,
        string subjectVar, TypeRef subjectType,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var subjectTypeName = subjectType.Name;
        // Same-module functions are emitted into a separate static class, so a
        // bare call inside a predicate (`IsPositive(...)`) must be qualified to
        // resolve in the manifest. Imported-function calls are already qualified
        // upstream by UfcsRewriter, so only the declaring module's names apply.
        var localFunctions = new HashSet<string>(
            module.Declarations.OfType<FunctionDecl>().Select(f => f.Name), StringComparer.Ordinal);
        // The function's own module comes first, so it owns a type name
        // that an imported module also declares.
        var analysisModules = importedModules.Any(candidate => ReferenceEquals(candidate, module))
            ? importedModules
            : [module, .. importedModules];
        var analysis = ModuleAnalysis.Build(module, analysisModules);
        var subjectMembers = Analysis.Binding.SubjectMemberBindings.FieldTypes(subjectType, analysis);
        sb.AppendLine("                    string? __mismatch = null;");
        for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            var item = items[itemIndex];
            if (item.Field is not null)
            {
                var field = item.Field;
                var access = EmitPatternAccess(
                    subjectVar, subjectType, field, analysis);
                var label = string.Join(".", field.Path);
                // Resolve the declared field type (walking through nested paths
                // like Result.Items.Length) so string literals coerce correctly
                // into LocalDateTime/Uuid/etc. — matches what the equality check
                // does at the top level.
                var fieldType = ResolvePathType(module, subjectTypeName, field.Path);
                var expectation = ExpectationOf(
                    field.Value, fieldType, $"__patExp{itemIndex}Input");
                var expectedCode = expectation.Raw;
                string? patternRefused = null;
                if (expectation.Lifts)
                {
                    expectedCode = $"__patExp{itemIndex}";
                    patternRefused = EmitExpectationLocal(sb, expectedCode, expectation);
                }
                var castType = LiteralCastType(field.Value, fieldType);
                string actualCast, expectedCast;
                if (castType is not null)
                {
                    actualCast = $"({castType})({ExpressionEmitter.EmitAliasHopsDown(access, fieldType)})";
                    expectedCast = OrRaw(
                        patternRefused,
                        $"({castType})({ExpressionEmitter.EmitAliasHopsDown(expectedCode, fieldType)})",
                        $"({castType})({expectedCode}Raw)");
                }
                else
                {
                    actualCast = $"(object?){access}";
                    expectedCast = OrRaw(
                        patternRefused, $"(object?){expectedCode}", $"(object?){expectedCode}Raw");
                }
                var cmpType = castType ?? "object?";
                sb.AppendLine($"                    if (__mismatch is null && !{CommonEmitter.RuntimeEquality}.AreEqual<{cmpType}>({actualCast}, {expectedCast}))");
                sb.AppendLine($"                        __mismatch = \"{Escape(label)}\";");
            }
            else
            {
                var subjectBindings = Analysis.Binding.SubjectMemberBindings.Collect(
                    item.Predicate!, subjectMembers, analysis, analysis.Typed);
                var rewrite = new PredicateRewrite(
                    subjectVar,
                    localFunctions,
                    EmittedTypeNames.FunctionsClass(module.Name),
                    subjectBindings);
                var rooted = RootSubjectMembers(item.Predicate!, rewrite);
                var rootedScope = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [subjectVar] = subjectType.Name,
                };
                var rootedTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
                {
                    [subjectVar] = subjectType,
                };
                var rootedExpression = new Analysis.Binding.ExpressionRoot(
                    rooted, rootedScope, rootedTypes);
                ExpressionEmitter.AddExpressionTypes(
                    Analysis.Binding.ExpressionTypes.ForEmission(rootedExpression, analysis));
                ExpressionEmitter.AddTemporalMemberShapes(
                    Analysis.TemporalMembers.Collect(rootedExpression, analysis));
                // A member read off the subject itself (`Distinct.Length`
                // over a list result, #1353) is a member access only once
                // rooted, so the module's maps hold none of its operations.
                ExpressionEmitter.AddIntrinsicOperations(
                    Analysis.IntrinsicOperations.Collect(rootedExpression, analysis));
                ExpressionEmitter.AddBytesMemberShapes(
                    Analysis.BytesMembers.Collect(rootedExpression, analysis));
                var predicateCode = EmitValue(rooted);
                var label = TrulicExpressionFormatter.Format(
                    _authoredPredicates?.TryGetValue(item.Location, out var authored) == true ? authored : item.Predicate!);
                sb.AppendLine($"                    if (__mismatch is null && !({predicateCode}))");
                sb.AppendLine($"                        __mismatch = \"{Escape(label)}\";");
            }
        }
        sb.AppendLine("                    if (__mismatch is null) ctx.Pass();");
        sb.AppendLine("                    else ctx.Fail($\"mismatch at {__mismatch}\", \"<pattern>\");");
    }

    /// <summary>
    /// Context for the verify-predicate rewrite: the binder-selected subject
    /// members and the declaring module's function names plus emitted class.
    /// </summary>
    internal readonly record struct PredicateRewrite(
        string SubjectVar,
        ISet<string> LocalFunctions,
        string FunctionsClass,
        Analysis.Binding.SubjectMemberBindings SubjectBindings);

    /// <summary>
    /// The subject variable as the receiver of a rooted member. It spans no
    /// text, so the typing pass keys it apart from the predicate that starts
    /// at the same place (<c>Length &gt;= 2</c>): the emitter then reads the
    /// subject's own type, and <c>Length</c> of a list alias or a declared
    /// <c>Length</c> field lowers as that type's member (#1353).
    /// </summary>
    private static IdentifierExpr SubjectAt(string subjectVar, SourceLocation at) =>
        new(subjectVar, at) { End = at };

    /// <summary>
    /// Rewrites a verify predicate so that references rooted at a subject
    /// member become member accesses on the subject variable: a bare
    /// <c>Total</c> becomes <c>__value.Total</c> and <c>Items.contains(x)</c>
    /// becomes <c>__value.Items.contains(x)</c> (the intrinsic name mapping is
    /// then applied by the expression emitter). Qualified references whose head
    /// is not a subject field — variant and example references like
    /// <c>OrderStatus.Paid</c> or <c>LineItem.Standard</c> — are left intact.
    /// A multi-part head is rebuilt as a <see cref="MemberAccessExpr"/> chain
    /// (rather than a <see cref="QualifiedIdentifierExpr"/>) so intrinsic
    /// members such as <c>.Length</c> still map to their C# equivalents. Bare
    /// calls to the declaring module's own functions are qualified to the
    /// emitted functions class so they resolve in the separate manifest class.
    /// </summary>
    internal static AstNode RootSubjectMembers(AstNode node, PredicateRewrite ctx)
    {
        switch (node)
        {
            case IdentifierExpr id when IsSubjectMember(id, ctx):
                return new MemberAccessExpr(SubjectAt(ctx.SubjectVar, id.Location), id.Name, id.Location)
                {
                    End = id.End,
                };

            case QualifiedIdentifierExpr qid when qid.Parts.Count > 0 && IsSubjectMember(qid, ctx):
                // Each hop ends where its segment does in the source, so the
                // typing pass keys `Head` and `Head.Qty` apart: a declared
                // `Head` is then read as the field it is, not as the built-in
                // member of that name (#1249).
                AstNode rooted = SubjectAt(ctx.SubjectVar, qid.Location);
                var width = -1;
                for (var index = 0; index < qid.Parts.Count; index++)
                {
                    width += qid.Parts[index].Length + 1;
                    rooted = new MemberAccessExpr(rooted, qid.Parts[index], qid.Location)
                    {
                        End = (index == qid.Parts.Count - 1 ? qid.End : null)
                            ?? new SourceLocation(qid.Location.Line, qid.Location.Column + width),
                    };
                }
                return rooted;

            case BinaryExpr bin:
                return bin with
                {
                    Left = RootSubjectMembers(bin.Left, ctx),
                    Right = RootSubjectMembers(bin.Right, ctx),
                };

            case UnaryExpr un:
                return un with { Operand = RootSubjectMembers(un.Operand, ctx) };

            case CallExpr call:
                // A bare call to a same-module function is qualified to its
                // emitted class; the target is otherwise rewritten as usual
                // (UFCS/intrinsic member calls, subject-rooted receivers).
                var target = call.Target is IdentifierExpr fn && ctx.LocalFunctions.Contains(fn.Name)
                    ? new QualifiedIdentifierExpr([ctx.FunctionsClass, fn.Name], fn.Location)
                    : RootSubjectMembers(call.Target, ctx);
                return call with
                {
                    Target = target,
                    // A labelled argument is a capability a subject
                    // application passes (`SubjectApplicationLowerer`).
                    Arguments = call.Arguments.Select(RootAssignment).ToList(),
                };

            case MemberAccessExpr ma:
                return ma with { Object = RootSubjectMembers(ma.Object, ctx) };

            case IndexExpr idx:
                return idx with
                {
                    Collection = RootSubjectMembers(idx.Collection, ctx),
                    Index = RootSubjectMembers(idx.Index, ctx),
                };

            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => RootSubjectMembers(e, ctx)).ToList() };

            case SomeExpr some:
                return some with { Value = RootSubjectMembers(some.Value, ctx) };

            case IfExpr ife:
                return ife with
                {
                    Condition = RootSubjectMembers(ife.Condition, ctx),
                    ThenBranch = RootSubjectMembers(ife.ThenBranch, ctx),
                    ElseBranch = RootSubjectMembers(ife.ElseBranch, ctx),
                };

            case LambdaExpr lambda:
                // The lambda parameter shadows any subject field of the same
                // name within the body, so it must not be rooted.
                var bodyCtx = ShadowBindings(ctx, new[] { lambda.Parameter });
                return lambda with { Body = RootSubjectMembers(lambda.Body, bodyCtx) };

            case RoundedExpr rounded:
                return rounded with { Operand = RootSubjectMembers(rounded.Operand, ctx) };

            case WithExpr withExpr:
                return withExpr with
                {
                    Base = RootSubjectMembers(withExpr.Base, ctx),
                    Assignments = withExpr.Assignments.Select(RootAssignment).ToList(),
                };

            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RootAssignment(a)).ToList(),
                };

            case MatchExpr match:
                // Arm patterns bind/destructure and may reference variants or
                // examples (not subject fields), so only the subject, guards,
                // and bodies are rooted. A destructuring pattern (`Cancelled(Reason)`)
                // binds names that shadow a same-named subject field — or a
                // same-named local function — for that arm's guard and body, so
                // they are dropped from the rewrite sets there (mirroring the
                // lambda-parameter case). Bound names are read through the
                // binder's own reader (ExpressionTypes.ArmBoundNames), which
                // also reports NESTED binder positions.
                return match with
                {
                    Subject = RootSubjectMembers(match.Subject, ctx),
                    Arms = match.Arms.Select(arm =>
                    {
                        var armCtx = ShadowBindings(
                            ctx, Analysis.Binding.ExpressionTypes.ArmBoundNames(match, arm));
                        return arm with
                        {
                            Guard = arm.Guard is null ? null : RootSubjectMembers(arm.Guard, armCtx),
                            Body = RootSubjectMembers(arm.Body, armCtx),
                        };
                    }).ToList(),
                };

            case TableExpr table:
                // Row patterns match against the input variables; only the input
                // expressions and row results carry subject-field references.
                // A row pattern's payload bindings shadow same-named subject
                // fields / local functions for that row's RESULT, exactly as a
                // match arm's do for its body.
                return table with
                {
                    InputVars = table.InputVars.Select(v => RootSubjectMembers(v, ctx)).ToList(),
                    Rows = table.Rows.Select(row =>
                    {
                        var rowCtx = ShadowBindings(ctx, row.Patterns
                            .SelectMany(pattern => Analysis.Binding.ExpressionTypes.ArmBoundNames(pattern)));
                        return row with { Result = RootSubjectMembers(row.Result, rowCtx) };
                    }).ToList(),
                };

            // A match-arm body parses as a standalone statement: an expression
            // body reduces to an ExprStatement, and a `return` body to a
            // ReturnStatement — both rooted here. (Table-row results parse via
            // ParseExpr, so they arrive as plain expressions handled by the
            // cases above, never as statement wrappers.) The remaining
            // non-expression arm bodies — a brace block, or a bare
            // reject/if/let/emit — are rejected upstream by TRULIC2050 (a
            // predicate is an expression, so such a body never reaches a
            // well-formed predicate) and hit the throwing default below as a
            // fail-closed backstop.
            case ExprStatement exprStmt:
                return exprStmt with { Expression = RootSubjectMembers(exprStmt.Expression, ctx) };

            case ReturnStatement ret:
                return ret with { Value = RootSubjectMembers(ret.Value, ctx) };

            // Leaf nodes with no subject members to root: literals, None, and
            // any identifier / qualified identifier whose head is not a subject
            // field (a local binding, or a variant / example reference such as
            // `OrderStatus.Paid`). These intentionally pass through unchanged —
            // distinct from the throwing default, which fails closed (#340) on a
            // node that should never appear in a predicate. Without this split a
            // forgotten expression node would silently pass through unrooted,
            // emitting subtly wrong C# (the #334 ConstructExpr/MatchExpr class of
            // bug) instead of a loud failure.
            case LiteralExpr:
            case NoneExpr:
            case IdentifierExpr:
            case QualifiedIdentifierExpr:
            // `it` (ADR-0012) is the subject application and is lowered to a
            // concrete call before predicate rewriting; it carries no subject
            // member to root, so it passes through unchanged.
            case ItExpr:
                return node;

            default:
                throw new InvalidOperationException(
                    $"RootSubjectMembers cannot rewrite {node.GetType().Name} in a verify "
                    + "predicate; it is not a predicate-position expression node.");
        }

        // Roots the value position of an assignment, leaving the field path
        // (and any index expressions) to be handled per node kind.
        AstNode RootAssignment(AstNode assignment) => assignment switch
        {
            FieldAssignment fa => fa with { Value = RootSubjectMembers(fa.Value, ctx) },
            IndexedFieldAssignment ifa => ifa with
            {
                Segments = ifa.Segments.Select(s => s.Index is null
                    ? s
                    : s with { Index = RootSubjectMembers(s.Index, ctx) }).ToList(),
                Value = RootSubjectMembers(ifa.Value, ctx),
            },
            _ => RootSubjectMembers(assignment, ctx),
        };

        static bool IsSubjectMember(AstNode candidate, PredicateRewrite rewrite) =>
            rewrite.SubjectBindings.Contains(candidate);
    }

    private static IEnumerable<T> EnumerateWithOwnedContext<T>(IEnumerable<T> source)
    {
        try
        {
            foreach (var item in source)
                yield return item;
        }
        finally
        {
            ClearEmissionContext();
        }
    }

    internal static void ClearEmissionContext()
    {
        _names = null;
        _aliases = null;
        _authoredPredicates = null;
        _emittedCases = null;
    }

    internal static bool EmissionContextCleared =>
        _names is null && _aliases is null && _authoredPredicates is null && _emittedCases is null;

    /// <summary>
    /// The case each event a function's row expects names, by the event's
    /// location, read off the typed table before the emission rewrite respells
    /// the event (#1374). The union is the event's type, so an alias
    /// resolves to its union, a bare case takes the union the binder gave it,
    /// and a generic union keeps its instance. An event the run cannot compare
    /// carries why instead of a case: the table types it as no case, it calls
    /// a function rather than a case (a function of the name outranks a bare
    /// case), its union is no event union, whose cases no run emits, or it is a
    /// bare value of a type case, to which no slot gives a union.
    /// </summary>
    [System.ThreadStatic]
    private static Dictionary<SourceLocation, EmittedEvent>? _emittedCases;

    /// <summary>An expected event's union instance, its case, the case's
    /// payload fields typed at that instance in declaration order, the type of
    /// the value a type case holds, and whether the union wraps its case (a
    /// union with type cases, whose <c>Case</c> names a mismatch).</summary>
    private sealed record EmittedCase(
        BoundType Union, string Case, IReadOnlyList<(string Name, TypeRef Type)> Payload, TypeRef? Held, bool Wrapped);

    /// <summary>The case an expected event names, or why the run cannot
    /// compare it.</summary>
    private sealed record EmittedEvent(EmittedCase? Case, string? Declined);

    private static Dictionary<SourceLocation, EmittedEvent> EmittedCases(
        ModuleDecl module, ModuleAnalysis analysis, IReadOnlyList<ModuleDecl> scopeModules)
    {
        var cases = new Dictionary<SourceLocation, EmittedEvent>();
        var scope = analysis.VariantInjectionScope();
        var eventUnions = IntentInferrer.InferEventUnionNames(scopeModules);
        var domains = VariantDomains.BuildIndex(scopeModules).Domains;
        foreach (var emitted in module.Declarations.OfType<FunctionDecl>()
                     .SelectMany(function => function.VerifyBlocks)
                     .SelectMany(block => block.Assertions)
                     .SelectMany(assertion => assertion.Expected.EmitsValues ?? []))
        {
            if (emitted is CallExpr { Target: var called } && analysis.CallCallee(called) is { } function)
            {
                cases[emitted.Location] = new EmittedEvent(null,
                    $"calls the function '{function.Name}', whose value the run does not compare with an event");
                continue;
            }
            var caseName = emitted switch
            {
                ConstructExpr construct => construct.Type.Name.Split('.')[^1],
                CallExpr { Target: var head } => (analysis.Typed.SymbolOf(head) as Analysis.Binding.Symbol.Variant)?.Name,
                IdentifierExpr head => head.Name,
                QualifiedIdentifierExpr head => head.Parts[^1],
                _ => null,
            };
            var type = analysis.Typed.TypeOf(emitted);
            if (caseName is null
                || type is null
                || analysis.ResolveBaseType(type)?.Base is not { } union
                || analysis.VariantDomainOf(union, scope) is not { DeclaringModule: { } owner } domain
                || domain.PayloadOf(caseName) is not { } fields)
            {
                // A type case's value written alone takes no union (§3.5.3).
                // A holder's case is the value's type by identity, not by name,
                // and a holder from another module is named with its module.
                var holders = type is null
                    ? []
                    : domains
                        .Where(candidate => candidate.DeclaringModule is { } declaring
                            && eventUnions.Contains($"{declaring}.{candidate.Name}")
                            && candidate.TypeCaseOf(Analysis.UnionCases.NameOf(type.Type)) is not null
                            && analysis.CaseTypeOf(
                                new BoundType(TypeRef.Simple(candidate.Name),
                                    new BoundTypeIdentity.Declared(declaring, candidate.Name), []),
                                Analysis.UnionCases.NameOf(type.Type), scope) is { } held
                            && ModuleAnalysis.SameType(held, type))
                        .Select(candidate => string.Equals(candidate.DeclaringModule, module.Name, StringComparison.Ordinal)
                            ? $"'{candidate.Name}'"
                            : $"'{candidate.DeclaringModule}.{candidate.Name}'")
                        .ToList();
                cases[emitted.Location] = new EmittedEvent(null, holders.Count == 0
                    ? "names no case"
                    : $"is a value of a type case of {string.Join(" and ", holders)}, which the run does not "
                      + "compare: write the case through its union");
                continue;
            }
            if (!eventUnions.Contains($"{owner}.{domain.Name}"))
            {
                cases[emitted.Location] = new EmittedEvent(null,
                    $"names a case of '{domain.Name}', which no function emits");
                continue;
            }
            // As `ExpressionEmitter.FieldTypeAt` reads a generic union's payload.
            var generic = union.TypeArguments.Count > 0 && analysis.GenericUnionOf(union) is not null;
            var payload = fields
                .Select(field => (field.Name, generic && analysis.BindType(field.Type) is { } bound
                    ? analysis.Instantiated(bound, union).Type
                    : field.Type))
                .ToList();
            var held = domain.TypeCaseOf(caseName) is not null
                ? analysis.CaseTypeOf(union, caseName, scope)?.Type
                : null;
            cases[emitted.Location] = new EmittedEvent(
                new EmittedCase(union, caseName, payload, held, domain.HasTypeCases), null);
        }
        return cases;
    }

    /// <summary>
    /// Each <c>is { … }</c> predicate of a function's rows as the author wrote
    /// it, by the location of its item. A failing row names the predicate it
    /// missed, and the emitted one is lowered: its <c>it(1)</c> reads
    /// <c>Functions.One(1, Moment: None)</c> (<c>SubjectApplicationLowerer</c>).
    /// </summary>
    [System.ThreadStatic]
    private static Dictionary<SourceLocation, AstNode>? _authoredPredicates;

    private static Dictionary<SourceLocation, AstNode> AuthoredPredicates(ModuleDecl module)
    {
        var predicates = new Dictionary<SourceLocation, AstNode>();
        foreach (var item in module.Declarations.OfType<FunctionDecl>()
                     .SelectMany(function => function.VerifyBlocks)
                     .SelectMany(block => block.Assertions)
                     .SelectMany(assertion => assertion.Expected.PatternItems ?? []))
            if (item.Predicate is { } predicate)
                predicates[item.Location] = predicate;
        return predicates;
    }

    /// <summary>
    /// Drops bound names from the local-function set so a lexical binding named
    /// like a sibling function is not rebound to the emitted functions class.
    /// </summary>
    private static PredicateRewrite ShadowBindings(PredicateRewrite ctx, IEnumerable<string> boundNames)
    {
        var bound = boundNames as ICollection<string> ?? boundNames.ToList();
        var functions = ShadowSet(ctx.LocalFunctions, bound);
        if (ReferenceEquals(functions, ctx.LocalFunctions))
            return ctx;
        return ctx with { LocalFunctions = functions };
    }

    /// <summary>Removes <paramref name="boundNames"/> from <paramref name="set"/>,
    /// returning the original set (reference-equal) when nothing collides.</summary>
    private static ISet<string> ShadowSet(ISet<string> set, ICollection<string> boundNames)
    {
        var shadowed = new HashSet<string>(
            boundNames.Where(set.Contains), StringComparer.Ordinal);
        if (shadowed.Count == 0)
            return set;
        return new HashSet<string>(set.Where(n => !shadowed.Contains(n)), StringComparer.Ordinal);
    }

    /// <summary>
    /// Value emission for verify-block inputs and expectations. Delegates
    /// to <see cref="ExpressionEmitter.EmitCoerced"/> — the same code path
    /// the production C# emitter uses — so verify-side and runtime-side
    /// emission agree on construct / with-expression / list / capability
    /// shapes by construction.
    /// </summary>
    private static string EmitValue(AstNode node) => ExpressionEmitter.Emit(node);

    private static string CoerceValue(AstNode value, TypeRef? targetType) =>
        ExpressionEmitter.EmitCoerced(value, targetType);

    private static string CoerceOwnedCapabilityValue(
        StringBuilder sb, AstNode value, TypeRef? targetType, ref int index)
    {
        var emitted = CoerceValue(value, targetType);
        if (!string.Equals(targetType?.Name, "Collation", StringComparison.Ordinal))
            return emitted;
        var name = $"__collationInput{index++}";
        sb.AppendLine($"                    using {CommonEmitter.ResolveType(targetType!)} {name} = {emitted};");
        return name;
    }

    /// <summary>The expectation before the lift, and the lift's target when
    /// the target type takes one. <see cref="Lifts"/> tells the two apart.</summary>
    private readonly record struct Expectation(
        string Raw,
        string RawType,
        string? AliasType,
        string? Lift = null,
        IReadOnlyList<(string Type, string Expression)>? Inputs = null,
        BoundType? ComparisonType = null)
    {
        public bool Lifts => AliasType is not null;
    }

    /// <summary>
    /// The expectation split into the value the row wrote and the alias it is
    /// lifted into. Unlike an input or a construct field, the initializer is
    /// not target-typed, so an untyped `None` is spelled as a typed
    /// `default(T)` and a one-hop alias target takes the lift a target-typed
    /// position would take on its own — otherwise an alias-typed actual and a
    /// base-typed expected compare as two different types and no row over an
    /// alias can pass. The lift runs the alias's checking conversion, so an
    /// expectation the alias REFUSES throws while the row builds its expected
    /// value.
    /// <para>
    /// The split reaches the conversion the MANIFEST adds and no other. A chain
    /// longer than one hop, and a construct expectation's alias-typed field,
    /// are conversions <c>EmitCoerced</c> already wrote into
    /// <see cref="Expectation.Raw"/>: they run outside the guard below, and
    /// their refusal reports Unverified
    /// (<c>probes/961-construct-expectation-alias-field</c>).
    /// </para>
    /// </summary>
    private static Expectation ExpectationOf(
        AstNode value, TypeRef? targetType, string inputPrefix)
    {
        if (targetType is not null
            && value is ConstructExpr construct
            && ExpressionEmitter.StageConstructExpectation(
                construct, targetType, inputPrefix) is { } staged)
        {
            var rendered = TrulicExpressionFormatter.Format(value);
            return new Expectation(
                $"\"{CommonEmitter.EscapeStringLiteral(rendered)}\"",
                "string",
                CommonEmitter.ResolveType(targetType),
                staged.Lift,
                staged.Inputs);
        }
        if (targetType is not null
            && ExpressionEmitter.EmitAliasExpectation(value, targetType) is { } alias)
        {
            return new Expectation(alias.Raw, alias.RawType, alias.AliasType);
        }
        if (targetType is not null && _aliases is { } analysis
            && analysis.BindType(targetType) is { } target
            && (ExpressionEmitter.SourceTypeOf(value) ?? analysis.Typed.TypeOf(value)) is { } source
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(source, analysis)
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(target, analysis)
            && Analysis.Binding.ConversionLattice.ComparisonJoin(source, target, analysis) is { } common)
        {
            var converted = ExpressionEmitter.EmitComparisonValue(value, source, common, target)
                ?? throw new InvalidOperationException("The numeric comparison join has no exact expectation conversion.");
            return new Expectation(converted, CommonEmitter.ResolveType(common), null, ComparisonType: common);
        }
        var raw = ExpressionEmitter.EmitCoerced(value, targetType, typeUntypedNone: true);
        var lifted = ExpressionEmitter.EmitAliasLift(raw, targetType);
        return string.Equals(lifted, raw, StringComparison.Ordinal)
            ? new Expectation(raw, targetType is null || !ExpressionEmitter.FillsSlot(value, targetType)
                ? ExpressionEmitter.EmittedTypeOf(value)
                : CommonEmitter.ResolveType(targetType), null)
            : new Expectation(raw, ExpressionEmitter.EmittedTypeOf(value), CommonEmitter.ResolveType(targetType!));
    }

    /// <summary>
    /// Declares the expectation local, guarding the lift when the target type
    /// takes one. The lift VALIDATES, so a refused expectation would otherwise
    /// throw where a comparison answers. A refusal is not a verdict of its own:
    /// the row compares the RAW value the author wrote, which is what the
    /// comparison did before the lift existed, so every operator keeps its
    /// meaning — `==` reports the mismatch, `!=` passes, and an ordering
    /// answers over the values.
    /// <para>
    /// Operational failures escape the expectation guard and retain their loss
    /// classification through the executor. Domain refusals still compare the
    /// raw authored value. See <see cref="Trulic.Runtime.Verification.VerificationContext.IsOperationalFailure"/>.
    /// </para>
    /// </summary>
    /// <returns>The flag each comparison over this expectation reads, or null
    /// where no lift can refuse it.</returns>
    private static string? EmitExpectationLocal(
        StringBuilder sb, string local, Expectation expectation)
    {
        if (!expectation.Lifts)
        {
            sb.AppendLine($"                    {expectation.RawType} {local} = {expectation.Raw};");
            return null;
        }

        if (expectation.Inputs is not null)
        {
            for (var i = 0; i < expectation.Inputs.Count; i++)
                sb.AppendLine($"                    {expectation.Inputs[i].Type} {local}Input{i} = {expectation.Inputs[i].Expression};");
        }
        sb.AppendLine($"                    {expectation.RawType} {local}Raw = {expectation.Raw};");
        sb.AppendLine($"                    {expectation.AliasType} {local} = default!;");
        sb.AppendLine($"                    bool {local}Refused = false;");
        sb.AppendLine("                    try");
        sb.AppendLine("                    {");
        var lifted = expectation.Lift ?? $"({expectation.AliasType})({local}Raw)";
        sb.AppendLine($"                        {local} = {lifted};");
        sb.AppendLine("                    }");
        sb.AppendLine($"                    catch ({EmittedFrameworkTypeNames.Exception} __refusal) "
            + $"when (!{EmittedTypeNames.VerificationContext}.IsOperationalFailure(__refusal))");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        {local}Refused = true;");
        sb.AppendLine("                    }");
        return $"{local}Refused";
    }

    /// <summary>The expectation as ONE operand: the lifted value, or the raw
    /// one where the lift refused it. Both sides are already cast to the
    /// comparison's own type, so the choice is an expression and every operator
    /// reads it the same way.</summary>
    private static string OrRaw(string? refusedFlag, string lifted, string raw) =>
        refusedFlag is null ? lifted : $"({refusedFlag} ? {raw} : {lifted})";

    /// <summary>
    /// Emits the C# access expression for a verify expectation field path
    /// rooted at <paramref name="receiver"/> (e.g. <c>is { Items.Length: 3 }</c>).
    /// A trailing <c>Length</c> segment is the Trulic intrinsic and lowers
    /// through <c>TrulicString.Length</c> (#375) — code points for a string
    /// field, element count for a list — matching how
    /// <see cref="ExpressionEmitter"/> lowers <c>.Length</c> everywhere else.
    /// A trailing <c>Text</c> segment is the same shape for the explicit
    /// invariant rendering (#724), so an <c>is { … }</c> expectation over one
    /// reads the value the domain would build.
    /// </summary>
    private static string AccessPath(string receiver, IReadOnlyList<string> path)
    {
        // The first segment is a field the event declares, whatever it is
        // spelled: `is { Text: "a" }` reads a declared `Text` (#1249).
        if (path.Count > 1 && path[^1] == "Length")
        {
            var inner = string.Join(".", path.Take(path.Count - 1).Prepend(receiver));
            return $"{EmittedTypeNames.TrulicString}.Length({inner})";
        }
        if (path.Count > 1 && path[^1] == "Text")
        {
            var inner = string.Join(".", path.Take(path.Count - 1).Prepend(receiver));
            return $"{EmittedTypeNames.TrulicText}.Of({inner})";
        }
        return string.Join(".", path.Prepend(receiver));
    }

    private static string EmitPatternAccess(
        string subjectVar,
        TypeRef subjectType,
        FieldAssignment field,
        ModuleAnalysis analysis)
    {
        var path = new QualifiedIdentifierExpr(
            [subjectVar, .. field.Path], field.Location) { End = field.End };
        var root = new Analysis.Binding.ExpressionRoot(
            path,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [subjectVar] = subjectType.Name,
            },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal)
            {
                [subjectVar] = subjectType,
            });
        ExpressionEmitter.AddExpressionTypes(
            Analysis.Binding.ExpressionTypes.ForEmission(root, analysis));
        ExpressionEmitter.AddTemporalMemberShapes(Analysis.TemporalMembers.Collect(root, analysis));
        ExpressionEmitter.AddBytesMemberShapes(Analysis.BytesMembers.Collect(root, analysis));
        // The head is the subject's value, so each segment after it is a
        // member of that value: a built-in result reads `Length`, `Text` and
        // `Distinct` through their lowerings, not as members C# would look up.
        ExpressionEmitter.AddValueHeadedQualifiedName(
            new Analysis.Binding.ValueHeadedQualifiedNames.Site(path.Location, path.End, subjectVar));
        return ExpressionEmitter.Emit(path);
    }

    /// <summary>Resolves a shape or entity field's declared type within the module.</summary>
    private static TypeRef? ResolveFieldType(ModuleDecl module, string typeName, string fieldName)
    {
        foreach (var decl in module.Declarations)
        {
            var fields = decl switch
            {
                ShapeDecl s when s.Name == typeName => s.Fields,
                EntityDecl e when e.Name == typeName => e.Fields,
                TraitDecl t when t.Name == typeName => t.Fields,
                _ => null,
            };
            if (fields is not null)
                return fields.FirstOrDefault(f => f.Name == fieldName)?.Type;
        }
        return null;
    }

    /// <summary>
    /// Resolves the type of a (possibly nested) field path against a root
    /// shape/entity. Each segment must resolve; if any segment fails the
    /// caller falls back to uncoerced emission.
    /// </summary>
    private static TypeRef? ResolvePathType(
        ModuleDecl module, string rootTypeName, IReadOnlyList<string> path)
    {
        var currentType = rootTypeName;
        TypeRef? lastResolved = null;
        foreach (var segment in path)
        {
            lastResolved = ResolveFieldType(module, currentType, segment);
            if (lastResolved is null) return null;
            currentType = lastResolved.Name;
        }
        return lastResolved;
    }

    /// <summary>
    /// Escapes a string for safe embedding in a C# string literal.
    /// Delegates to <see cref="CommonEmitter.EscapeStringLiteral"/> so
    /// newlines / carriage returns / tabs in verify block titles (which
    /// the lexer stores as raw characters) become their escape forms.
    /// </summary>
    private static string Escape(string s) => CommonEmitter.EscapeStringLiteral(s);

    /// <summary>
    /// Emits an event value for a row of facts (#744). A braced event literal
    /// (<c>OrderEvent.OrderSubmitted { ... }</c>) is lowered to the union's
    /// positional factory, with each field ordered by its declaration and
    /// coerced to its declared type; other forms are emitted as written.
    /// The variant lookup walks the local module first, then falls back to
    /// imported modules so a cross-module event union still emits a valid
    /// factory call.
    /// </summary>
    private static string EmitFactEvent(
        AstNode evt, TypeRef union, ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        // A type case's value (#744 with #1241, D8) lands at the group's
        // union, spelled as the typed table reads it.
        if (evt is not ConstructExpr construct)
            return CoerceValue(evt, union);

        var sourceTypeName = ExpressionEmitter.StripImportQualifier(construct.Type.Name);
        var parts = sourceTypeName.Split('.');
        var variant = parts.Length >= 2
            ? ResolveVariantAcrossModules(module, importedModules, parts[0], parts[^1])
            : null;
        if (variant is null)
            return CoerceValue(evt, union);

        var typeName = $"{ResolveDomainType(TypeRef.Simple(parts[0]))}.{parts[^1]}";

        var byName = construct.Assignments
            .Where(a => a.Path.Count == 1)
            .ToDictionary(a => a.Path[0], a => a);
        var args = variant.Fields.Select(f =>
            byName.TryGetValue(f.Name, out var a)
                ? CoerceValue(a.Value, ExpressionEmitter.FieldTypeAt(construct, f.Name, f.Type))
                : "default");
        return $"{typeName}({string.Join(", ", args)})";
    }

    private static string ResolveDomainType(TypeRef type)
    {
        var sourceName = ExpressionEmitter.StripImportQualifier(type.Name);
        if (_names?.Domains.DomainOf(sourceName) is { DeclaringModule: { } owner } domain)
            return CommonEmitter.ResolveDeclaredTypeName(owner, domain.Name);
        return CommonEmitter.ResolveType(type);
    }

    private static UnionVariant? ResolveVariantAcrossModules(
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules,
        string unionName, string variantName)
    {
        // Via the variant-domain owner (#613): module first, then imports in
        // order (first owner wins), with effective error variants included.
        foreach (var domain in VariantDomains.BuildIndex([module, .. importedModules]).Domains)
            if (string.Equals(domain.Name, unionName, System.StringComparison.Ordinal)
                && domain.Variant(variantName) is { } variant)
                return variant;
        return null;
    }
}
