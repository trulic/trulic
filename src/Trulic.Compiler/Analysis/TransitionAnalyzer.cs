using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Checks that transition blocks cover all variants of the target union type.
/// Emits warnings for uncovered variants.
/// </summary>
public static class TransitionAnalyzer
{
    /// <summary>
    /// The module set and the module being analysed, for the alias walk's
    /// declaring-scope hand-off. Held in thread-local state rather than threaded
    /// through twelve signatures — but ESTABLISHED PER CALL by
    /// <see cref="AliasContext"/>, never merely set.
    /// <para>
    /// Setting it in the module entry point alone left it populated afterwards,
    /// so a standalone-declaration analysis on the same thread read the PREVIOUS
    /// call's module set and could resolve an alias against stale ASTs — an
    /// analysis result that depends on call ORDER. That is the CLI-vs-LSP
    /// divergence class: the language server reuses threads and analyses
    /// standalone declarations constantly.
    /// </para>
    /// </summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<string, ModuleDecl>? _moduleLookup;

    [ThreadStatic]
    private static string? _consumingModule;

    /// <summary>
    /// The injection scope for <see cref="_moduleLookup"/>, built once per
    /// analysis. <c>InjectionScope.Build</c> walks every visible module to
    /// collect the functions and transition rejections an error union's
    /// effective variants depend on, so building it per <c>match</c> would make
    /// exhaustiveness O(matches × modules). Its input is the lookup, which is
    /// fixed for the context's lifetime, so one build answers every caller.
    /// </summary>
    [ThreadStatic]
    private static VariantDomains.InjectionScope? _injectionScope;

    /// <summary>
    /// Establishes the alias walk's context for one analysis and restores
    /// whatever was there before. EVERY public entry point that can reach
    /// <see cref="ResolveSubjectDomain"/> opens one — the module overload with
    /// its module set, the standalone overloads with none — so an entry point's
    /// answer never depends on what ran before it on this thread. Save/restore
    /// rather than clear, so nesting (a module analysis that reaches a
    /// per-declaration helper) cannot truncate the outer context.
    /// </summary>
    private readonly struct AliasContext : IDisposable
    {
        private readonly IReadOnlyDictionary<string, ModuleDecl>? _previousLookup;
        private readonly string? _previousModule;
        private readonly VariantDomains.InjectionScope? _previousScope;

        internal AliasContext(IReadOnlyDictionary<string, ModuleDecl>? lookup, string? consumingModule)
        {
            _previousLookup = _moduleLookup;
            _previousModule = _consumingModule;
            _previousScope = _injectionScope;
            _moduleLookup = lookup;
            _consumingModule = consumingModule;
            _injectionScope = null;
        }

        public void Dispose()
        {
            _moduleLookup = _previousLookup;
            _consumingModule = _previousModule;
            _injectionScope = _previousScope;
        }
    }

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDecl shape, SymbolTable symbols) =>
        CheckExhaustivenessCore(
            "shape", shape.Name, shape.TypeParams, shape.Fields, shape.Transitions, symbols,
            shape.Location);

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        EntityDecl entity, SymbolTable symbols) =>
        CheckExhaustivenessCore(
            "entity", entity.Name, entity.TypeParams, entity.Fields, entity.Transitions, symbols,
            entity.Location);

    private static List<Diagnostic> CheckExhaustivenessCore(
        string declKind,
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        SymbolTable symbols,
        SourceLocation declLocation)
    {
        var diagnostics = new List<Diagnostic>();

        if (transitions is null)
            return diagnostics;

        // #415: a block's helpers return a single typed Result<Shape, U>, so its
        // arrows may reject at most one domain error union. Mixing unions has no
        // single typed error channel — fail closed with a located diagnostic
        // rather than emitting C# that boxes or fails to compile.
        var rejectionUnions = TransitionRejections.BlockErrorUnions(transitions);
        if (rejectionUnions.Count > 1)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.MixedTransitionRejectionUnions,
                $"Transitions in {declKind} '{declName}' reject more than one error union " +
                $"({string.Join(", ", rejectionUnions)}); a transition block must reject a single " +
                "error union so its helpers share one typed error channel",
                DiagnosticSeverity.Error,
                transitions.Location));
        }

        // #415: the compiler injects a nullary InvalidState variant into every
        // transition-rejection union for the invalid-state fallback. A union
        // that declares its own InvalidState would have the injection silently
        // skipped (and, if the declared variant carries fields, the generated
        // nullary `<Union>.InvalidState` would fail to compile). Reserve the
        // name with a located diagnostic rather than emitting broken C#.
        foreach (var unionName in rejectionUnions)
        {
            var rejected = symbols.ResolveType(unionName, includeErrorTypes: true)?.Declaration;

            // #415: a built-in error type (ExternFault) has no
            // InvalidState member, and the compiler only injects the nullary
            // fallback into declared error unions — so the generated
            // `<BuiltIn>.InvalidState` would fail to compile. Reject it at
            // analysis time rather than emitting uncompilable C#.
            if (rejected is BuiltInMarker)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.BuiltInTransitionRejectionType,
                    $"Transition in {declKind} '{declName}' rejects built-in error type '{unionName}'; " +
                    "built-in error types cannot be transition rejection types because the compiler-injected " +
                    "'InvalidState' fallback cannot be added to them — reject a declared error union instead",
                    DiagnosticSeverity.Error,
                    transitions.Location));
                continue;
            }

            // TRULIC2103: every other resolved kind emits C#
            // that does not compile, because the fallback `U.InvalidState` is
            // injected only into a declared `error`.
            //
            // An UNRESOLVED name is skipped, and the reason is the MESSAGE,
            // not the build. This code asserts "X is not a declared error
            // union", which only a POSITIVE resolution to another kind
            // supports. On a null resolution the analyzer knows nothing about
            // X, and the sentence is false in the case that matters: a module
            // analysed on its own, which the language server does constantly,
            // reports it for a correctly declared `error` next door and tells
            // the author to re-declare what they already declared. A rejection
            // target that truly names nothing does emit broken C#, and no rule
            // reports that today — see
            // `TransitionAnalyzerTests.TransitionRejectingAnUnresolvedName_NoTRULIC2103`
            // and the baselined pipeline cell beside it. It needs an
            // unresolved-reference diagnostic, not this claim.
            if (rejected is not null and not ErrorDecl)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonErrorTransitionRejectionType,
                    $"Transition in {declKind} '{declName}' rejects '{unionName}', which is not a " +
                    $"declared error union; a transition's rejection type must be an 'error' " +
                    $"declaration, because the compiler injects the 'InvalidState' fallback only " +
                    $"into one — declare '{unionName}' as an 'error'",
                    DiagnosticSeverity.Error,
                    transitions.Location));
                continue;
            }

            if (rejected is not ErrorDecl rejectedError)
                continue;
            var clash = rejectedError.Variants
                .FirstOrDefault(v => string.Equals(v.Name, "InvalidState", StringComparison.Ordinal));
            if (clash is not null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ReservedInvalidStateVariant,
                    $"Error union '{unionName}' is used as a transition rejection type and declares its " +
                    "own 'InvalidState' variant; 'InvalidState' is reserved for the compiler-injected " +
                    "invalid-state fallback — rename the declared variant",
                    DiagnosticSeverity.Error,
                    clash.Location));
            }
        }

        // Find the field the transitions block targets. A missing field,
        // a non-union field, or a union reached only through an alias must not
        // silently disable the whole analysis — codegen derives the emitted
        // variant qualifier from the field's declared type name, so all three
        // produce uncompilable C#. Fail closed with a located error.
        var targetField = fields
            .FirstOrDefault(f => f.Name == transitions.TargetField);

        if (targetField is null)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionTargetField,
                $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}', " +
                $"but {declKind} '{declName}' declares no such field",
                DiagnosticSeverity.Error,
                transitions.Location));
            return diagnostics;
        }

        // BELOW the missing-field return on purpose. TRULIC2104's message names
        // the field the block reads its state name from, so running it above
        // reported "field 'X' is declared 'X'" for a field the diagnostic
        // directly above says does not exist. The state name is knowable only
        // once the field is.
        diagnostics.AddRange(
            CapturedEmittedTypeNames(
                declKind, declName, typeParams, targetField, transitions, declLocation));

        // Resolve the union type. An unresolvable type is already reported as
        // TRULIC2001 by the type checker, so only diagnose resolvable-but-wrong
        // field types here.
        var entry = symbols.ResolveType(targetField.Type.Name);
        if (entry?.Declaration is not UnionDecl unionDecl)
        {
            if (entry is not null)
            {
                var viaAlias = ResolveThroughAliases(targetField.Type.Name, symbols);
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidTransitionTargetField,
                    viaAlias is not null
                        ? $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}' " +
                          $"of type '{targetField.Type.Name}', which is an alias of union '{viaAlias.Name}'; " +
                          "transitions require the field to be declared with the union type directly"
                        : $"Transitions in {declKind} '{declName}' target field '{transitions.TargetField}' " +
                          $"of type '{targetField.Type.Name}', which is not a union; " +
                          "transitions require a union-typed field",
                    DiagnosticSeverity.Error,
                    transitions.Location));
            }
            return diagnostics;
        }

        // Collect all declared variants
        var allVariants = new HashSet<string>(
            unionDecl.Variants.Select(v => v.Name));

        // Every variant an arrow names — source and target — must be
        // declared on the union. A typo would otherwise fail only as a
        // Roslyn error inside the generated .g.cs; report it here, located at
        // the offending arrow, naming the variant and the union.
        void CheckVariantDeclared(string variantName, SourceLocation location)
        {
            if (allVariants.Contains(variantName))
                return;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' references variant '{variantName}', " +
                $"which is not declared on union '{unionDecl.Name}'",
                DiagnosticSeverity.Error,
                location));
        }

        // #597: an arrow target may also be QUALIFIED (`Draft => Other.Active`).
        // The name check above reads only the last segment, so a target whose
        // variant name happens to exist on the governed union passed while
        // naming a foreign union — and codegen splices the qualifier verbatim
        // into `self with { <field> = Other.Active }`, a raw Roslyn CS0029 over
        // C# the author never wrote. This is the transition-arrow face of the
        // foreign-variant defect (TRULIC2098 covers match/table patterns);
        // TRULIC2006 already owns "this arrow names a variant the governed union
        // does not have", so the qualifier answers to the same code.
        //
        // Reported only when the qualifier POSITIVELY resolves to a different
        // union that really declares the variant: a qualifier naming a shape, an
        // alias, or nothing at all is left exactly as it behaved before, and a
        // variant the named union does not declare either would make the
        // "is a variant of X" claim untrue.
        void CheckTargetOwner(AstNode target, string variantName)
        {
            // ONE defect, ONE diagnostic. When the name is not on the governed
            // union at all, CheckVariantDeclared has already reported the real
            // problem at this exact span under this exact code, and a second
            // message adds nothing — worse, it implies the name would be fine if
            // only it were qualified differently. The owner mismatch is new
            // information solely for a name that IS valid on the governed union
            // (`Draft => Other.Active` where `Governed` also declares `Active`),
            // which is the hole this check was added to close. The repo's
            // "report every error" rule is about INDEPENDENT errors; these two
            // are one.
            if (!allVariants.Contains(variantName))
                return;

            var qualifier = Binding.ExpressionTypes.PatternUnionOwner(target);
            if (qualifier is null)
                return;
            var owner = VariantDomains.DomainOf(symbols.ResolveType(qualifier, includeErrorTypes: true), symbols);
            if (owner is null
                || string.Equals(owner.Name, unionDecl.Name, StringComparison.Ordinal)
                || !owner.Declares(variantName))
            {
                return;
            }
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.InvalidTransitionState,
                $"Transition in {declKind} '{declName}' targets variant '{variantName}' qualified with " +
                $"union '{owner.Name}', but variant '{variantName}' must come from union " +
                $"'{unionDecl.Name}' — the type of the governed field '{transitions.TargetField}'",
                DiagnosticSeverity.Error,
                target.Location));
        }

        // Collect all source variants used in transition arrows
        var coveredVariants = new HashSet<string>();
        foreach (var transitionEntry in transitions.Entries)
        {
            foreach (var arrow in transitionEntry.Arrows)
            {
                foreach (var source in arrow.SourceVariants)
                {
                    CheckVariantDeclared(source, arrow.Location);
                    coveredVariants.Add(source);
                }

                var targetName = ExtractPatternVariantName(arrow.TargetVariant);
                if (targetName is not null)
                {
                    CheckVariantDeclared(targetName, arrow.TargetVariant.Location);
                    CheckTargetOwner(arrow.TargetVariant, targetName);
                }
            }
        }

        // Forbidden entries name variants too; a typo there silently disables
        // the forbidden-path enforcement it was written to provide.
        foreach (var forbidden in transitions.Forbidden)
        {
            foreach (var source in forbidden.SourceVariants)
                CheckVariantDeclared(source, forbidden.Location);
            CheckVariantDeclared(forbidden.TargetVariant, forbidden.Location);
        }

        // Warn about uncovered variants
        foreach (var variant in allVariants)
        {
            if (!coveredVariants.Contains(variant))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TransitionNotExhaustive,
                    $"Transition on '{transitions.TargetField}' in {declKind} '{declName}' does not cover variant '{variant}'",
                    DiagnosticSeverity.Warning,
                    transitions.Location));
            }
        }

        return diagnostics;
    }

    /// <summary>
    /// Follows a type-alias chain to the union declaration it renames, or null
    /// when the chain cannot be followed to one from here. Used only to enrich
    /// TRULIC2065's message: the transitions block is refused either way, and
    /// the union this finds decides whether the author reads "of type 'SA',
    /// which is an alias of union 'Status'" or the plain "which is not a union".
    /// <para>
    /// Naming a union is an OWNERSHIP CLAIM, so the walk shares
    /// <see cref="ScopedStep{T}"/> rather than resolving stray hops in the
    /// consumer's table — which prints "'Archived' is
    /// a variant of 'Status', not of 'Status'". Under the shared step a foreign
    /// same-named union is refused and the message stays plain, while an alias
    /// whose base IS the declaring module's own union resolves normally.
    /// </para>
    /// <para>
    /// Passing <c>null</c> here instead declines on every cross-module alias.
    /// Measured, that is over-conservative: it costs the message its union
    /// name in the ORDINARY case — an unfiltered import where the base union
    /// is plainly visible and nothing is ambiguous —
    /// and "which is not a union" reads as a contradiction of this
    /// compiler's own alias semantics, under which an alias of a union is
    /// exactly what TRULIC2097/2098/2100 and the emitter treat as union-typed.
    /// </para>
    /// </summary>
    private static UnionDecl? ResolveThroughAliases(string typeName, SymbolTable symbols)
    {
        var step = ScopedStep<UnionDecl>(symbols, (entry, _) => entry.Declaration as UnionDecl);
        return VariantDomains.ResolveThroughAliases<UnionDecl>(
            typeName,
            consumingModule: symbols.ModuleName,
            stepAtHome: name => step(name, null),
            stepInDeclaringModule: (name, scopeModule) => step(name, scopeModule),
            out _);
    }

    /// <summary>
    /// TRULIC2104: the two type names the emitted entry method spells in
    /// MEMBER position, and the names in the method's own scope that CAPTURE
    /// them. Both names are read exactly as <c>TransitionEmitter</c> derives
    /// them, so the rule and the emitter cannot disagree about a spelling.
    /// <para>
    /// A parameter whose declared type IS the name it takes is legal and must
    /// stay legal: C# §12.8.7.1, the "Color Color" rule, keeps
    /// <c>Name.StaticMember</c> resolving against the type. So the rule keys
    /// on the parameter's declared TYPE, not on its name alone. An alias of
    /// the captured type does not qualify — it emits as its own C# type,
    /// which carries no <c>Variants</c> member.
    /// </para>
    /// <para>
    /// A TYPE PARAMETER never qualifies: C# hides the type outright and offers
    /// no such escape (CS0704). It is reported only for an entry whose method
    /// spells it UNRENAMED — an entry that claims the name for a parameter
    /// gets the <c>__</c> re-spelling, and the parameter arm reports that
    /// entry instead.
    /// </para>
    /// <para>
    /// The declaring type is absent by measurement, not by omission: it is
    /// spelled only as a type argument and a parameter type, where a
    /// same-named local does not capture it.
    /// </para>
    /// </summary>
    private static IEnumerable<Diagnostic> CapturedEmittedTypeNames(
        string declKind,
        string declName,
        IReadOnlyList<string> typeParams,
        FieldDecl targetField,
        TransitionsBlock transitions,
        SourceLocation declLocation)
    {
        // The RESOLVED target field, never a fallback to the block's spelling
        // of it. Inventing a name for a field that does not exist is what let
        // this report contradict the missing-field diagnostic beside it.
        var stateUnion = targetField.Type.Name;

        // Each name maps to WHERE the block takes it from, never to what it is.
        // The claimant may be shadowing that name — a type parameter called
        // `Status` IS what `Stage: Status` resolves to — so calling it "the
        // state union" would assert something false about the very program
        // being reported.
        var spelled = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [stateUnion] = $"field '{targetField.Name}' is declared '{stateUnion}'",
        };
        var channel = TransitionRejections.BlockErrorType(transitions);
        spelled[channel] = $"the block returns rejections through '{channel}'";

        foreach (var typeParam in typeParams)
        {
            if (!spelled.TryGetValue(typeParam, out var whereForParam)) continue;
            // Only an entry PARAMETER can claim a type parameter away from the
            // emitter's `__` re-spelling: `self` and the capability references
            // are lower-case initial, and a type parameter always lexes as an
            // upper-case-initial TypeIdentifier.
            var unrenamedSomewhere = transitions.Entries
                .Any(e => !e.Params.Any(p => string.Equals(p.Name, typeParam, StringComparison.Ordinal)));
            if (!unrenamedSomewhere) continue;
            yield return new Diagnostic(
                DiagnosticCodes.TransitionNameCapturesEmittedType,
                $"Type parameter '{typeParam}' of {declKind} '{declName}' has a name the generated " +
                $"entry method reads members off ({whereForParam}); a type parameter hides that name " +
                "and C# offers no way past it, so the generated code does not compile — rename the " +
                $"type parameter, after which a field declared '{typeParam}' no longer refers to the " +
                "parameter",
                DiagnosticSeverity.Error,
                declLocation);
        }

        foreach (var entry in transitions.Entries)
            foreach (var p in entry.Params)
            {
                if (!spelled.TryGetValue(p.Name, out var where)) continue;
                if (IsColorColor(p, typeParams)) continue;
                // The Color Color escape is only an escape when the name is not
                // also a type parameter. There it would re-report identically,
                // and this code is not overridable, so offering it would leave
                // the author no exit at all.
                var orDeclare = typeParams.Contains(p.Name, StringComparer.Ordinal)
                    ? ""
                    : $", or declare it '{p.Name}: {p.Name}'";
                yield return new Diagnostic(
                    DiagnosticCodes.TransitionNameCapturesEmittedType,
                    $"Parameter '{p.Name}' of transition '{declName}.{entry.Name}' has a name the " +
                    $"generated entry method reads members off ({where}), and is not declared with " +
                    "that type; the parameter hides the name, so the generated code does not " +
                    $"compile — rename the parameter{orDeclare}",
                    DiagnosticSeverity.Error,
                    p.Location);
            }
    }

    /// <summary>
    /// Whether a parameter's declared type is the very type its name takes,
    /// which is what C#'s Color Color rule needs. Decided on the SPELLING, with
    /// no symbol lookup, so an unresolved name never becomes a positive claim —
    /// an imported channel spelled <c>Close(OrderError: OrderError)</c> stays
    /// legal in a module analysed on its own.
    /// <para>
    /// The spelling is sound for every kind the ANALYZER can resolve, because
    /// each of those emits under its source name. It is not sound for a trait,
    /// which emits as <c>I&lt;Name&gt;</c>: the emitter decides trait-ness from
    /// a compilation-wide name set rather than from this module's import
    /// closure, so a trait of the same name in an unrelated module makes the
    /// exemption emit a type nothing declares. That is a property of the
    /// emitter's trait set, not of this rule — the identical failure reaches a
    /// plain function parameter with no transition involved — so it is left to
    /// the owner of that set rather than guarded here.
    /// </para>
    /// </summary>
    private static bool IsColorColor(ParamDecl p, IReadOnlyList<string> typeParams) =>
        string.Equals(p.Type.Name, p.Name, StringComparison.Ordinal)
        && p.Type.TypeArgs.Count == 0
        // The parameter's type is the declaring type's PARAMETER, not the
        // captured type, and the emitter may re-spell it behind `__`.
        && !typeParams.Contains(p.Name, StringComparer.Ordinal);

    // -----------------------------------------------------------------------
    // Projection when-handler exhaustiveness
    // -----------------------------------------------------------------------

    public static IReadOnlyList<Diagnostic> CheckProjectionExhaustiveness(
        ProjectionDecl projection, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();

        var entry = symbols.ResolveType(projection.EventUnion.Name);
        if (entry?.Declaration is not UnionDecl unionDecl)
            return diagnostics;

        var coveredVariants = new HashSet<string>(projection.Handlers.Select(h => h.EventVariantName), StringComparer.Ordinal);

        foreach (var variant in unionDecl.Variants)
        {
            if (!coveredVariants.Contains(variant.Name))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveProjection,
                    $"Projection '{projection.Name}' does not handle variant '{variant.Name}' of '{projection.EventUnion.Name}'",
                    DiagnosticSeverity.Error,
                    projection.EventUnion.Location));
            }
        }

        return diagnostics;
    }

    // -----------------------------------------------------------------------
    // Decision table exhaustiveness and reachability analysis
    // -----------------------------------------------------------------------

    public static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(FunctionDecl func)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in FunctionCodeRoots(func))
            CheckTablesIn(root, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// #498: decision-table exhaustiveness/reachability for a projection's
    /// <c>init</c> block and every <c>when</c> handler body — positions the
    /// per-function phase never reached, so a shadowed or non-exhaustive table
    /// there shipped without a diagnostic.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(ProjectionDecl projection)
    {
        var diagnostics = new List<Diagnostic>();
        CheckTablesIn(projection.InitBlock, diagnostics);
        foreach (var handler in projection.Handlers)
            CheckTablesIn(handler.Body, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// #498: decision-table exhaustiveness/reachability inside declaration-level
    /// <c>check</c> clause expressions (shape / entity / alias). The condition and
    /// its rejection expression are both walked.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(IReadOnlyList<CheckClause> checks)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in CheckClauseRoots(checks))
            CheckTablesIn(root, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// The "ordinary code" positions of a function that codegen lowers: its body
    /// and the condition / rejection expressions of every <c>check</c> clause.
    /// </summary>
    private static IEnumerable<AstNode> FunctionCodeRoots(FunctionDecl func)
    {
        if (func.Body is not null)
            yield return func.Body;
        foreach (var root in CheckClauseRoots(func.Checks))
            yield return root;
    }

    private static IEnumerable<AstNode> CheckClauseRoots(IReadOnlyList<CheckClause> checks)
    {
        foreach (var check in checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
    }

    private static void CheckTablesIn(AstNode root, List<Diagnostic> diagnostics)
    {
        foreach (var table in FindTables(root))
            CheckTable(table, diagnostics);
    }

    private static void CheckTable(TableExpr table, List<Diagnostic> diagnostics)
    {
        var inputCount = table.InputVars.Count;

        // Check for shadowed rows: if a wildcard-only row appears before non-wildcard rows
        var wildcardRowIndex = -1;
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var isAllWildcard = table.Rows[i].Patterns.All(IsWildcard);
            if (isAllWildcard)
            {
                wildcardRowIndex = i;
                break;
            }
        }

        if (wildcardRowIndex >= 0 && wildcardRowIndex < table.Rows.Count - 1)
        {
            for (var i = wildcardRowIndex + 1; i < table.Rows.Count; i++)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnreachableTableRow,
                    $"Table row {i + 1} is unreachable because row {wildcardRowIndex + 1} matches all cases",
                    DiagnosticSeverity.Warning,
                    table.Rows[i].Location));
            }
        }

        // Boolean exhaustiveness check: if all inputs are boolean-typed
        // (we detect boolean domain by checking if patterns use true/false literals)
        var isBooleanDomain = DetectBooleanDomain(table, inputCount);
        if (isBooleanDomain)
        {
            CheckBooleanExhaustiveness(table, inputCount, diagnostics);
        }
        else if (wildcardRowIndex < 0)
        {
            // For non-boolean domains without a wildcard row, warn
            var hasComparisonPattern = table.Rows.Any(r =>
                r.Patterns.Any(p => p is BinaryExpr { Left: IdentifierExpr { Name: "_" } }));
            if (hasComparisonPattern)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveTable,
                    "Decision table with comparison patterns should include a wildcard (_) catch-all row",
                    DiagnosticSeverity.Warning,
                    table.Location));
            }
        }
    }

    private static bool DetectBooleanDomain(TableExpr table, int inputCount)
    {
        if (table.Rows.Count == 0) return false;

        // All non-wildcard patterns must be boolean literals for this to be a boolean domain
        var hasAnyBooleanPattern = false;
        foreach (var row in table.Rows)
        {
            foreach (var pattern in row.Patterns)
            {
                if (IsWildcard(pattern))
                    continue;

                if (pattern is LiteralExpr { Kind: LiteralKind.Boolean })
                {
                    hasAnyBooleanPattern = true;
                }
                else
                {
                    // Non-wildcard, non-boolean pattern → not a boolean domain
                    return false;
                }
            }
        }
        return hasAnyBooleanPattern;
    }

    private static void CheckBooleanExhaustiveness(TableExpr table, int inputCount, List<Diagnostic> diagnostics)
    {
        // Guard against overflow: 1 << n is only valid for n < 31
        if (inputCount > 20) return;

        // Generate all possible boolean combinations
        var totalCombinations = 1 << inputCount;
        var covered = new HashSet<string>();

        foreach (var row in table.Rows)
        {
            if (row.Patterns.All(IsWildcard))
            {
                // Wildcard covers everything
                return;
            }

            var combo = string.Join(",", row.Patterns.Select(p =>
            {
                if (IsWildcard(p)) return "*";
                if (p is LiteralExpr { Kind: LiteralKind.Boolean } lit)
                    return lit.RawValue;
                return "?";
            }));

            // Expand wildcards
            ExpandBooleanCombination(combo.Split(','), 0, new List<string>(), covered);
        }

        if (covered.Count < totalCombinations)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.NonExhaustiveTable,
                $"Decision table is not exhaustive; {totalCombinations - covered.Count} boolean combination(s) are not covered",
                DiagnosticSeverity.Warning,
                table.Location));
        }
    }

    private static void ExpandBooleanCombination(string[] parts, int index, List<string> current, HashSet<string> result)
    {
        if (index == parts.Length)
        {
            result.Add(string.Join(",", current));
            return;
        }

        if (parts[index] == "*")
        {
            current.Add("true");
            ExpandBooleanCombination(parts, index + 1, current, result);
            current[current.Count - 1] = "false";
            ExpandBooleanCombination(parts, index + 1, current, result);
            current.RemoveAt(current.Count - 1);
        }
        else
        {
            current.Add(parts[index]);
            ExpandBooleanCombination(parts, index + 1, current, result);
            current.RemoveAt(current.Count - 1);
        }
    }

    // -----------------------------------------------------------------------
    // #365 — direct writes to transitions-governed fields (TRULIC2092)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Flags every <c>with</c> assignment in a function's code roots (body and
    /// <c>check</c> clauses) that writes a field named in a <c>transitions on</c>
    /// block — directly or through a deep path (<c>Items[0].Status</c>). Such a
    /// write bypasses the transition graph (a <c>forbidden</c> edge becomes
    /// trivially re-enterable), so it is a hard error (#365): transition arrows
    /// are the only sanctioned mutation path, and construction — which creates
    /// initial state rather than traversing an edge — stays legal.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        FunctionDecl func, SymbolTable symbols) =>
        CheckGovernedFieldWrites(func, symbols, null);

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        FunctionDecl func, SymbolTable symbols, ModuleAnalysis? analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var scope = TypeScope(func.Params.Select(p => (p.Name, p.Type)));
        foreach (var root in FunctionCodeRoots(func))
            CollectGovernedWrites(root, scope, symbols, diagnostics, analysis);
        return diagnostics;
    }

    /// <summary>
    /// #365 for a projection's <c>when</c> handler bodies: the implicit
    /// <c>state</c> accumulator is typed by the projection's state shape, so
    /// <c>state with { Status: … }</c> on a governed shape is flagged exactly as
    /// in a function body. The <c>init</c> block is walked too, and it binds no
    /// accumulator — see <see cref="Binding.CodeRootKind.ProjectionInit"/>.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ProjectionDecl projection, SymbolTable symbols) =>
        CheckGovernedFieldWrites(projection, symbols, null);

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ProjectionDecl projection, SymbolTable symbols, ModuleAnalysis? analysis)
    {
        var diagnostics = new List<Diagnostic>();
        CollectGovernedWrites(
            projection.InitBlock, ProjectionTypeScope(projection, null), symbols, diagnostics, analysis);
        foreach (var handler in projection.Handlers)
            CollectGovernedWrites(
                handler.Body, ProjectionTypeScope(projection, handler), symbols, diagnostics, analysis);
        return diagnostics;
    }

    /// <summary>The typed value scope of a projection root: inside a
    /// <c>when</c> handler, the implicit <c>state</c> accumulator, typed by the
    /// projection's state shape. The <c>init</c> block
    /// (<paramref name="handler"/> null) binds nothing — see
    /// <see cref="Binding.CodeRootKind.ProjectionInit"/>. A handler's
    /// event-payload binding is a variant value with no <see cref="TypeRef"/> of
    /// its own, so it stays unbound (and un-binds a colliding <c>state</c> name
    /// honestly).</summary>
    private static Dictionary<string, TypeRef> ProjectionTypeScope(ProjectionDecl projection, WhenHandler? handler)
    {
        var scope = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        if (handler is null)
            return scope;
        scope["state"] = TypeRef.Simple(projection.Name);
        scope.Remove(handler.BindingName);
        return scope;
    }

    /// <summary>
    /// #365 for declaration-level <c>check</c> clauses (shape / entity):
    /// <paramref name="fields"/> seeds the scope so a bare field reference used
    /// as a <c>with</c> base resolves to its declared type.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields, SymbolTable symbols) =>
        CheckGovernedFieldWrites(checks, fields, symbols, null);

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields, SymbolTable symbols,
        ModuleAnalysis? analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var scope = TypeScope(fields.Select(f => (f.Name, f.Type)));
        foreach (var root in CheckClauseRoots(checks))
            CollectGovernedWrites(root, scope, symbols, diagnostics, analysis);
        return diagnostics;
    }

    /// <summary>
    /// #365 for a refined alias's <c>check</c> clauses — executable code roots
    /// like any other (CodeRootEnumerator's contract). The scope binds
    /// <c>value</c> to the alias's base type.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        TypeAliasDecl alias, SymbolTable symbols) =>
        CheckGovernedFieldWrites(alias, symbols, null);

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        TypeAliasDecl alias, SymbolTable symbols, ModuleAnalysis? analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var scope = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
        {
            ["value"] = alias.BaseType,
        };
        foreach (var root in CheckClauseRoots(alias.Checks))
            CollectGovernedWrites(root, scope, symbols, diagnostics, analysis);
        return diagnostics;
    }

    /// <summary>
    /// #365 for a whole shape: its <c>check</c> clauses plus the expression
    /// roots its transition arrows lower (check conditions, rejects payloads,
    /// target payloads, with-update values). An arrow's own with-updates are
    /// the sanctioned mutation path for THIS shape's governed field — they are
    /// <see cref="FieldAssignment"/>s applied by the transition, not
    /// <see cref="WithExpr"/>s — but a <c>with</c> nested inside one of those
    /// expressions can still write ANOTHER declaration's governed field and is
    /// flagged like any other write.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ShapeDecl shape, SymbolTable symbols) =>
        CheckGovernedFieldWrites(shape, symbols, null);

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ShapeDecl shape, SymbolTable symbols, ModuleAnalysis? analysis) =>
        GovernedWritesForDecl(shape.Fields, shape.Checks, shape.Transitions, symbols, analysis);

    /// <summary>#365 for a whole entity — see the shape overload.</summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        EntityDecl entity, SymbolTable symbols) =>
        CheckGovernedFieldWrites(entity, symbols, null);

    internal static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        EntityDecl entity, SymbolTable symbols, ModuleAnalysis? analysis) =>
        GovernedWritesForDecl(entity.Fields, entity.Checks, entity.Transitions, symbols, analysis);

    private static List<Diagnostic> GovernedWritesForDecl(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions,
        SymbolTable symbols,
        ModuleAnalysis? analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var fieldScope = TypeScope(fields.Select(f => (f.Name, f.Type)));
        foreach (var root in CheckClauseRoots(checks))
            CollectGovernedWrites(root, fieldScope, symbols, diagnostics, analysis);

        if (transitions is null)
            return diagnostics;
        foreach (var entry in transitions.Entries)
        {
            var scope = new Dictionary<string, TypeRef>(fieldScope, StringComparer.Ordinal);
            foreach (var p in entry.Params)
                scope[p.Name] = p.Type;
            foreach (var arrow in entry.Arrows)
            {
                foreach (var check in arrow.Checks)
                {
                    CollectGovernedWrites(check.Condition, scope, symbols, diagnostics, analysis);
                    CollectGovernedWrites(check.RejectsExpr, scope, symbols, diagnostics, analysis);
                }
                CollectGovernedWrites(arrow.TargetVariant, scope, symbols, diagnostics, analysis);
                foreach (var update in arrow.WithUpdates)
                    CollectGovernedWrites(update.Value, scope, symbols, diagnostics, analysis);
            }
        }
        return diagnostics;
    }

    /// <summary>
    /// The scope-threading walk behind the governed-write check: rides on
    /// <see cref="AstWalk.Children"/> for traversal, adding only the binding
    /// deltas it needs. The scope carries full <see cref="TypeRef"/>s (not bare
    /// type names) so generic instantiations survive — an <c>Option&lt;Order&gt;</c>
    /// subject types its <c>Some(o)</c> binding and a <c>List&lt;Order&gt;</c>
    /// receiver types a <c>map</c>/<c>filter</c> lambda parameter. <c>let</c>
    /// locals extend the block scope (typed by annotation or a resolvable
    /// initializer); match-arm payload bindings are typed from the matched
    /// variant's declared payload (or the built-in Option/Result type
    /// arguments); any binding whose type cannot be resolved is REMOVED so a
    /// stale outer type is never consulted. Default traversal is
    /// <see cref="AstWalk.Children"/>, which the binder convergence gate
    /// (<c>BindingWalkConvergenceTests</c>) pins — a new AST node kind fails
    /// that gate until AstWalk covers it, so this walk inherits traversal of
    /// new constructs automatically; only the scope-bearing kinds
    /// (Block / MatchExpr / CallExpr-with-lambda / LambdaExpr / WithExpr) are
    /// special-cased here.
    /// </summary>
    private static void CollectGovernedWrites(
        AstNode node,
        Dictionary<string, TypeRef> scope,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis)
    {
        if (analysis is not null)
        {
            var namedScope = scope.ToDictionary(
                pair => pair.Key, pair => pair.Value.Name, StringComparer.Ordinal);
            foreach (var site in BoundSites.Collect(
                         node,
                         namedScope,
                         analysis,
                         Array.Empty<PathGuard>(),
                         candidate => candidate is WithExpr,
                         baseTypes: scope))
            {
                var update = (WithExpr)site.Node;
                var baseType = ExpressionTypes.ResolveBoundType(
                    update.Base, site.Scope, site.Types, site.BoundTypes, analysis);
                if (baseType is null) continue;
                foreach (var assignment in update.Assignments)
                    CheckGovernedAssignment(baseType, assignment, analysis, diagnostics);
            }
            return;
        }

        switch (node)
        {
            case Block block:
            {
                // `let` bindings are visible to later statements of THIS block
                // only, so thread a copy.
                var blockScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal);
                foreach (var stmt in block.Statements)
                {
                    CollectGovernedWrites(stmt, blockScope, symbols, diagnostics, analysis);
                    if (stmt is LetStatement let)
                    {
                        var letType = let.TypeAnnotation
                            ?? ResolveValueType(let.Value, blockScope, symbols, analysis);
                        if (letType is not null)
                            blockScope[let.Name] = letType;
                        else
                            blockScope.Remove(let.Name);
                    }
                }
                if (block.TrailingExpr is not null)
                    CollectGovernedWrites(block.TrailingExpr, blockScope, symbols, diagnostics, analysis);
                return;
            }
            case MatchExpr match:
            {
                CollectGovernedWrites(match.Subject, scope, symbols, diagnostics, analysis);
                var subjectType = ResolveValueType(match.Subject, scope, symbols, analysis);
                foreach (var arm in match.Arms)
                {
                    var armScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal);
                    foreach (var (name, type) in ArmPayloadBindings(arm.Pattern, subjectType, symbols))
                    {
                        if (type is not null)
                            armScope[name] = type;
                        else
                            armScope.Remove(name);
                    }
                    if (arm.Guard is not null)
                        CollectGovernedWrites(arm.Guard, armScope, symbols, diagnostics, analysis);
                    CollectGovernedWrites(arm.Body, armScope, symbols, diagnostics, analysis);
                }
                return;
            }
            case LambdaExpr lambda:
            {
                // A lambda outside the element-method context has no type
                // source for its parameter — shadow it honestly.
                var lambdaScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal);
                lambdaScope.Remove(lambda.Parameter);
                CollectGovernedWrites(lambda.Body, lambdaScope, symbols, diagnostics, analysis);
                return;
            }
            case WithExpr with:
            {
                var baseType = ResolveValueType(with.Base, scope, symbols, analysis);
                if (baseType is not null)
                {
                    foreach (var assignment in with.Assignments)
                        CheckGovernedAssignment(baseType.Name, assignment, symbols, diagnostics);
                }
                break; // fall through: base and assignment VALUES may nest more
            }
        }

        foreach (var child in AstWalk.Children(node))
            CollectGovernedWrites(child, scope, symbols, diagnostics, analysis);
    }

    /// <summary>
    /// The declared type a <c>with</c> base (or <c>let</c> initializer)
    /// denotes, or null when unresolvable: a bare identifier via the scope, a
    /// member / qualified chain via shape/entity fields (with Option/Result
    /// <c>.Value</c> peeling), an indexed access via the collection's element
    /// type, a nested <c>with</c> via its own base (a with-update preserves
    /// the base's type), a construction via its constructed type, a call via
    /// the callee's declared return type (or the receiver's type for a
    /// same-shape intrinsic chain), and an if-expression when both branches
    /// agree.
    /// </summary>
    private static TypeRef? ResolveValueType(
        AstNode node, Dictionary<string, TypeRef> scope, SymbolTable symbols,
        ModuleAnalysis? analysis)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var bound) ? bound : null;
            case MemberAccessExpr member:
            {
                var objectType = ResolveValueType(member.Object, scope, symbols, analysis);
                return objectType is null
                    ? null
                    : MemberStep(objectType, member.MemberName, symbols);
            }
            case QualifiedIdentifierExpr { Parts.Count: >= 1 } qualified:
            {
                // An uppercase-rooted dotted chain (`W.Inner` in a check clause,
                // where fields are PascalCase) parses as a qualified identifier,
                // not a member access — walk it through the same field steps.
                if (!scope.TryGetValue(qualified.Parts[0], out var current))
                    return null;
                for (var i = 1; i < qualified.Parts.Count; i++)
                {
                    var next = MemberStep(current, qualified.Parts[i], symbols);
                    if (next is null)
                        return null;
                    current = next;
                }
                return current;
            }
            case IndexExpr index:
            {
                var collectionType = ResolveValueType(index.Collection, scope, symbols, analysis);
                return collectionType is null ? null : ElementTypeRef(collectionType);
            }
            case IfExpr ifExpr:
            {
                // Attribute only when both branches agree — a diverging branch
                // pair cannot be pinned to one declaration.
                var thenType = ResolveValueType(ifExpr.ThenBranch, scope, symbols, analysis);
                var elseType = ResolveValueType(ifExpr.ElseBranch, scope, symbols, analysis);
                return thenType is not null && elseType is not null
                    && string.Equals(thenType.Name, elseType.Name, StringComparison.Ordinal)
                    ? thenType
                    : null;
            }
            case Block { Statements.Count: 0, TrailingExpr: not null } block:
                // An if-expression branch is a statement-less block whose value
                // is its trailing expression. A block WITH statements may bind
                // lets this scope doesn't carry — leave it unresolved.
                return ResolveValueType(block.TrailingExpr, scope, symbols, analysis);
            case WithExpr with:
                return ResolveValueType(with.Base, scope, symbols, analysis);
            case ConstructExpr construct:
                return construct.Type;
            case CallExpr call:
                return CalleeReturnType(call, scope, symbols, analysis);
            default:
                return null;
        }
    }

    /// <summary>
    /// One member step of a base-type chain: the declared shape/entity field
    /// type, or — mirroring the binder's <c>.Value</c> peeling — the wrapped
    /// type for <c>.Value</c> on an <c>Option&lt;T&gt;</c> /
    /// <c>Result&lt;T, E&gt;</c> value.
    /// </summary>
    private static TypeRef? MemberStep(TypeRef objectType, string memberName, SymbolTable symbols)
    {
        var field = FieldTypeRef(objectType.Name, memberName, symbols);
        if (field is not null)
            return field;
        if (memberName == "Value"
            && objectType is { Name: "Option", TypeArgs.Count: 1 } or { Name: "Result", TypeArgs.Count: 2 })
            return objectType.TypeArgs[0];
        return null;
    }

    /// <summary>
    /// The declared return type of a user-function call — <c>MakeOrder()</c>,
    /// or <c>Shared.MakeOrder()</c> via the joined alias-qualified name the
    /// import registered — or the receiver's own type for a same-shape
    /// intrinsic chain (<c>Items.filter(p)</c>). No bare-last-segment
    /// fallback: <c>Extra.Cancelled("x")</c> is a variant construction, and
    /// falling back to a user function that happens to share the variant's
    /// name would misattribute the value's type.
    /// </summary>
    private static TypeRef? CalleeReturnType(
        CallExpr call, Dictionary<string, TypeRef> scope, SymbolTable symbols,
        ModuleAnalysis? analysis)
    {
        switch (call.Target)
        {
            case IdentifierExpr id:
                return (symbols.ResolveFunction(id.Name)?.Declaration as FunctionDecl)?.ReturnType;
            case QualifiedIdentifierExpr q:
                return (symbols.ResolveFunction(string.Join(".", q.Parts))?.Declaration as FunctionDecl)
                    ?.ReturnType;
            case MemberAccessExpr member:
                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// The value bindings a match-arm pattern introduces, typed where the type
    /// is statically declared: a built-in <c>Some(o)</c> payload from the
    /// subject's <c>Option&lt;T&gt;</c> argument (likewise <c>Ok</c>/<c>Error</c>
    /// from <c>Result&lt;T, E&gt;</c>), and a declared union / error variant's
    /// positional or named payload from its field declarations. A binding whose
    /// type cannot be resolved is yielded with a null type so the caller
    /// removes it from scope (honest shadow, never a stale outer type).
    /// </summary>
    private static IEnumerable<(string Name, TypeRef? Type)> ArmPayloadBindings(
        AstNode pattern, TypeRef? subjectType, SymbolTable symbols)
    {
        // `Some(o)` parses as SomeExpr, not CallExpr — the payload is the
        // subject's Option type argument.
        if (pattern is SomeExpr { Value: IdentifierExpr someBinding })
        {
            if (someBinding.Name != "_")
            {
                yield return (someBinding.Name,
                    subjectType is { Name: "Option", TypeArgs.Count: 1 } ? subjectType.TypeArgs[0] : null);
            }
            yield break;
        }

        var variantName = ExtractPatternVariantName(pattern);
        if (variantName is null)
            yield break;

        var payloadFields = VariantPayloadFields(subjectType, variantName, symbols);
        switch (pattern)
        {
            case CallExpr callPattern:
            {
                // Positional destructuring — `Loaded(o)`, `Ok(v)`, `Error(e)`.
                for (var i = 0; i < callPattern.Arguments.Count; i++)
                {
                    if (callPattern.Arguments[i] is not IdentifierExpr { Name: not "_" } binding)
                        continue;
                    TypeRef? type = null;
                    if (subjectType is { Name: "Result", TypeArgs.Count: 2 } && i == 0)
                        type = variantName switch
                        {
                            "Ok" => subjectType.TypeArgs[0],
                            "Error" => subjectType.TypeArgs[1],
                            _ => null,
                        };
                    type ??= payloadFields is not null && i < payloadFields.Count
                        ? payloadFields[i].Type
                        : null;
                    yield return (binding.Name, type);
                }
                break;
            }
            case ConstructExpr ctorPattern:
            {
                // Named-record destructuring (ADR-0013) — `Loaded { Value: o }`.
                foreach (var assignment in ctorPattern.Assignments)
                {
                    if (assignment is not FieldAssignment { Path.Count: 1 } fa
                        || fa.Value is not IdentifierExpr { Name: not "_" } binding)
                        continue;
                    yield return (binding.Name,
                        payloadFields?.FirstOrDefault(f => f.Name == fa.Path[0])?.Type);
                }
                break;
            }
        }
    }

    /// <summary>The payload fields of <paramref name="variantName"/> on the
    /// subject's EFFECTIVE variant domain (extern faults and the injected
    /// <c>InvalidState</c> included, via the #613 owner), or null when the
    /// subject type or variant cannot be resolved.</summary>
    private static IReadOnlyList<FieldDecl>? VariantPayloadFields(
        TypeRef? subjectType, string variantName, SymbolTable symbols)
    {
        if (subjectType is null)
            return null;
        return VariantDomains
            .DomainOf(symbols.ResolveType(subjectType.Name, includeErrorTypes: true), symbols)
            ?.PayloadOf(variantName);
    }

    /// <summary>The typed value scope seeded from parameter / field
    /// declarations, keeping full <see cref="TypeRef"/>s so generic arguments
    /// survive into arm-binding and lambda-parameter typing.</summary>
    private static Dictionary<string, TypeRef> TypeScope(IEnumerable<(string Name, TypeRef Type)> bindings)
    {
        var scope = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var (name, type) in bindings)
            if (!scope.ContainsKey(name))
                scope[name] = type;
        return scope;
    }

    /// <summary>
    /// Walks one <c>with</c> assignment's path from the base type, flagging the
    /// first segment that names a transitions-governed field of its container.
    /// Intermediate segments resolve through shape/entity field types; an
    /// indexed segment (<c>Items[0]</c>) peels the collection's element type.
    /// An unresolvable step stays silent — the analyzer only flags writes it
    /// can attribute to a governed declaration.
    /// </summary>
    private static void CheckGovernedAssignment(
        string baseTypeName, AstNode assignment, SymbolTable symbols, List<Diagnostic> diagnostics)
    {
        if (AssignmentPath(assignment) is not { } path) return;
        var (segments, location) = path;

        var containerType = baseTypeName;
        for (var i = 0; i < segments.Count; i++)
        {
            var (field, indexed) = segments[i];
            var governed = GovernedBy(containerType, field, symbols);
            if (governed is not null)
            {
                AddGovernedDiagnostic(governed.Value, field, location, diagnostics);
                return;
            }

            if (i == segments.Count - 1)
                return;
            var next = FieldTypeRef(containerType, field, symbols);
            if (next is null)
                return;
            if (indexed)
            {
                next = ElementTypeRef(next);
                if (next is null)
                    return;
            }
            containerType = next.Name;
        }
    }

    private static void CheckGovernedAssignment(
        BoundType baseType,
        AstNode assignment,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (AssignmentPath(assignment) is not { } path) return;
        var (segments, location) = path;
        var containerType = baseType;
        for (var i = 0; i < segments.Count; i++)
        {
            var (field, indexed) = segments[i];
            var governed = GovernedBy(containerType, field, analysis);
            if (governed is not null)
            {
                AddGovernedDiagnostic(governed.Value, field, location, diagnostics);
                return;
            }
            if (i == segments.Count - 1) return;
            var next = analysis.MemberTypeOf(containerType, field);
            if (next is null) return;
            if (indexed)
            {
                next = analysis.ResolveBaseType(next)?.Base switch
                {
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                        TypeArguments.Count: 1,
                    } list => list.TypeArguments[0],
                    _ => null,
                };
                if (next is null) return;
            }
            containerType = next;
        }
    }

    private static (IReadOnlyList<(string Field, bool Indexed)> Segments, SourceLocation Location)?
        AssignmentPath(AstNode assignment) => assignment switch
        {
            FieldAssignment field =>
                (field.Path.Select(segment => (segment, false)).ToList(), field.Location),
            IndexedFieldAssignment indexed =>
                (indexed.Segments.Select(segment =>
                    (segment.FieldName, segment.Index is not null)).ToList(), indexed.Location),
            _ => null,
        };

    private static void AddGovernedDiagnostic(
        (string DeclKind, string DeclName) governed,
        string field,
        SourceLocation location,
        List<Diagnostic> diagnostics)
    {
        var (declKind, declName) = governed;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TransitionGovernedFieldWrite,
            $"Field '{field}' of {declKind} '{declName}' is governed by its " +
            $"'transitions on {field}' block and cannot be assigned in a 'with' update; " +
            "state changes must go through a declared transition — only construction " +
            $"('{declName} {{ … }}') may set the initial state",
            DiagnosticSeverity.Error,
            location));
    }

    /// <summary>The (kind, name) of the shape/entity whose <c>transitions on</c>
    /// block governs <paramref name="fieldName"/> on <paramref name="typeName"/>,
    /// or null when the field is not governed there.</summary>
    private static (string DeclKind, string DeclName)? GovernedBy(
        string typeName, string fieldName, SymbolTable symbols)
    {
        return symbols.ResolveType(typeName)?.Declaration switch
        {
            ShapeDecl s when s.Transitions is not null &&
                s.Transitions.TargetField == fieldName => ("shape", s.Name),
            EntityDecl e when e.Transitions is not null &&
                e.Transitions.TargetField == fieldName => ("entity", e.Name),
            _ => null,
        };
    }

    private static (string DeclKind, string DeclName)? GovernedBy(
        BoundType type, string fieldName, ModuleAnalysis analysis)
    {
        return analysis.ResolvedDeclarationOf(type)?.Declaration switch
        {
            ShapeDecl shape when shape.Transitions is not null
                                 && shape.Transitions.TargetField == fieldName =>
                ("shape", shape.Name),
            EntityDecl entity when entity.Transitions is not null
                                   && entity.Transitions.TargetField == fieldName =>
                ("entity", entity.Name),
            _ => null,
        };
    }

    /// <summary>The declared <see cref="TypeRef"/> of a shape/entity field, or
    /// null when the type or field cannot be resolved.</summary>
    private static TypeRef? FieldTypeRef(string typeName, string fieldName, SymbolTable symbols)
    {
        var fields = symbols.ResolveType(typeName)?.Declaration switch
        {
            ShapeDecl s => s.Fields,
            EntityDecl e => e.Fields,
            _ => null,
        };
        return fields?.FirstOrDefault(f => f.Name == fieldName)?.Type;
    }

    /// <summary>The element type an indexed List path segment steps into.</summary>
    private static TypeRef? ElementTypeRef(TypeRef collection) => collection switch
    {
        { Name: "List", TypeArgs.Count: 1 } => collection.TypeArgs[0],
        _ => null,
    };

    // -----------------------------------------------------------------------
    // Match expression exhaustiveness analysis
    // -----------------------------------------------------------------------

    /// <summary>
    /// Match exhaustiveness / reachability over <b>every</b> root an emitter
    /// lowers, enumerated by
    /// <see cref="Binding.ExpressionRootEnumerator.EmittedRoots"/>. This is the
    /// entry point <c>SemanticAnalyzer</c> uses.
    /// <para>
    /// #587: the per-declaration overloads below reach function bodies +
    /// function/shape/entity <c>check</c> clauses and projection bodies, but not
    /// refined-alias checks or transition-arrow checks / target payloads /
    /// <c>with</c>-update values. A <c>match</c> with a guarded closing arm in one
    /// of those positions shipped with no diagnostic and threw at runtime exactly
    /// like the function-body case. Routing through an enumerator closes them all
    /// at once and keeps future roots covered by construction rather than by a
    /// second list of positions maintained here.
    /// </para>
    /// <para>
    /// #600: the enumerator is the EMISSION boundary, not
    /// <see cref="Binding.CodeRootEnumerator"/>'s VC boundary. Every per-match
    /// rule replaces a host-compiler error or a run-time throw over lowered
    /// text, so its scope is whatever an emitter lowers — a <c>verify</c> row
    /// (<c>ManifestEmitter</c>), an <c>example</c> value
    /// (<c>ShapeEmitter</c>/<c>EntityEmitter</c>) and a <c>@Tag(…)</c> argument
    /// (<c>CommonEmitter</c>) included. Reading the VC roots left them blind in
    /// those positions, and the emitted C# failed Roslyn with CS0029 or threw an
    /// unhandled-match exception with no Trulic diagnostic on either side.
    /// <c>EmissionBoundaryMatchGridTests</c> crosses the rules against the
    /// positions and is where their number is measured.
    /// This moves no verification condition: the VC enumeration still reads
    /// <see cref="Binding.CodeRootEnumerator"/>.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules = null)
        => CheckMatchExhaustiveness(
            module, symbols, allModules,
            ModuleAnalysis.Build(module, allModules ?? [module]));

    internal static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        // The alias walk continues in the module that DECLARED each alias, so
        // it needs the module set. Absent it (single-module tooling) the walk
        // stops at the first hop it cannot resolve locally, which is the
        // behaviour it had before.
        using var context = allModules is null
            ? new AliasContext(null, null)
            : new AliasContext(UfcsRewriter.BuildModuleLookup(allModules), module.Name);

        var roots = Binding.ExpressionRootEnumerator.EmittedRoots(module).ToList();
        if (roots.Count == 0) return diagnostics;

        // #603: the binder owns scope and typing, so the subject of a match is
        // typed by ExpressionTypes over the scope BoundSites threads (`let`
        // locals, lambda params, arm payload bindings) rather than by the flat
        // root scope this walk carries. Built once per module. Without the
        // analysis set the binder still runs, over the module alone — correct
        // but blind across the import boundary, exactly like the alias walk.
        // Roots are disjoint by construction (a body, a check condition, a
        // rejects payload, a transition target are distinct subtrees), so no
        // match is visited twice.
        foreach (var root in roots)
        {
            var sites = Binding.BoundSites.Collect(root, analysis, static n => n is MatchExpr);
            if (sites.Count == 0)
            {
                // No match anywhere under this root, so there is nothing to
                // correlate. Still walked, so a FindMatches case that ever
                // outruns the binder's selector degrades to the pre-#603
                // flat-scope reader rather than being skipped silently.
                CheckMatchesIn(root.Node, root.Scope, symbols, diagnostics);
                continue;
            }

            // Walk the tree the BINDER walked, published on the site — NOT the
            // `root.Node` handed in. `BoundSites.Collect` may RECONSTRUCT the
            // tree (it normalizes the code-gen rewriter's `self.<field>` handle
            // before walking), and a reference-keyed lookup against the original
            // would then silently never match: the failure documented on
            // `BoundSite.Root`, where a consumer refused a whole root class with
            // no symptom. Taking the walked tree makes the correlation hold by
            // CONSTRUCTION rather than by a condition kept in sync by hand.
            var binderSites = new Dictionary<MatchExpr, Binding.BoundSite>(
                MatchReferenceComparer.Instance);
            foreach (var site in sites)
                binderSites[(MatchExpr)site.Node] = site;

            CheckMatchesIn(sites[0].Root, root.Scope, symbols, diagnostics, analysis, binderSites);
        }
        return diagnostics;
    }

    /// <summary>
    /// TRULIC2101 over decision-table INPUT CELLS (#678): a cell whose literal
    /// can never match its column.
    /// <para>
    /// The rule is the one <see cref="CheckLiteralPatternTyping"/> applies to a
    /// <c>match</c> arm — the same policy cross and the same host-range test
    /// through <see cref="ReportLiteralPatternTyping"/>. Only the SUBJECT
    /// differs: a cell answers to its column rather than to a match subject, and
    /// a column is a subject expression at a bound site, which
    /// <see cref="DomainAtBinderSite"/> already types. So the two constructs
    /// cannot classify one literal differently;
    /// <c>TableCellTypingGridTests</c> crosses them and asserts they agree.
    /// </para>
    /// <para>
    /// Scope is the EMISSION boundary
    /// (<see cref="Binding.ExpressionRootEnumerator.EmittedRoots"/>), because the
    /// code replaces a Roslyn error over a lowered constant or relational pattern
    /// (#600). Every row is in scope: <c>ExpressionEmitter.EmitTable</c> lowers
    /// each row verbatim and drops none, so a table has no live-row boundary of
    /// the kind <see cref="MatchArmSubsumption.LiveArms"/> gives a match.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckTableCellTyping(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules = null)
        => CheckTableCellTyping(
            module, symbols, allModules,
            ModuleAnalysis.Build(module, allModules ?? [module]));

    internal static IReadOnlyList<Diagnostic> CheckTableCellTyping(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules,
        ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        // The alias walk continues in the module that DECLARED each alias, so it
        // needs the module set — the same contract every other entry point that
        // can reach the domain resolver opens.
        using var context = allModules is null
            ? new AliasContext(null, null)
            : new AliasContext(UfcsRewriter.BuildModuleLookup(allModules), module.Name);

        foreach (var root in Binding.ExpressionRootEnumerator.EmittedRoots(module))
            foreach (var site in Binding.BoundSites.Collect(
                         root, analysis, static n => n is TableExpr))
                CheckTableCells((TableExpr)site.Node, site, symbols, analysis, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// Every cell of one decision table, typed against the column it sits in.
    /// The column's declared type is READ from the binder — the scope
    /// <see cref="Binding.BoundSites"/> threads to this table — so a column
    /// bound by a <c>let</c>, a lambda parameter or a match-arm payload is typed
    /// by what binds it rather than by the root's parameters.
    /// <c>TableColumnRouteSilenceTests</c> holds the route list and the routes a
    /// column cannot take.
    /// </summary>
    private static void CheckTableCells(
        TableExpr table,
        Binding.BoundSite site,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var anyLiteral = false;
        foreach (var row in table.Rows)
            foreach (var pattern in row.Patterns)
                anyLiteral |= PatternCarriesALiteral(pattern);
        if (!anyLiteral)
            return;

        // Once per column, not once per cell.
        var columns = new (SubjectDomain? Domain, string Text)[table.InputVars.Count];
        for (var col = 0; col < columns.Length; col++)
        {
            var input = table.InputVars[col];
            columns[col] = (
                DomainAtBinderSite(input, null, symbols, analysis, site),
                // The PEELED spelling: a refined-alias column arrives as the
                // rewriter's `x.Value` handle, and a message naming that quotes
                // text the author never wrote.
                DescribeSubject(
                    Binding.ExpressionTypes.PeelValueAccess(input, site.Scope, analysis)));
        }

        for (var row = 0; row < table.Rows.Count; row++)
        {
            var patterns = table.Rows[row].Patterns;
            // A row whose width differs from the column list carries no column
            // for its extra cells, and no rule owns that arity today; the cells
            // that DO have a column are still typed. Same bound as the
            // foreign-variant rule and the binder's own row walk.
            var width = System.Math.Min(patterns.Count, columns.Length);
            for (var col = 0; col < width; col++)
                ReportLiteralPatternTyping(
                    patterns[col], columns[col].Domain, columns[col].Text,
                    new PatternPosition($"Table row {row + 1}, column {col + 1}", "row"),
                    analysis, symbols, diagnostics);
        }
    }

    /// <summary>
    /// Checks match expressions in a function body for missing union variants.
    /// Emits a warning for each variant not covered when no wildcard arm is present.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        FunctionDecl func, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        // No module set: this overload analyses a standalone declaration, and
        // must answer the same whether or not a module analysis ran before it.
        using var context = new AliasContext(null, null);
        var paramTypes = FieldScope(func.Params.Select(p => (p.Name, p.Type.Name)));
        foreach (var root in FunctionCodeRoots(func))
            CheckMatchesIn(root, paramTypes, symbols, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// #498: match exhaustiveness/reachability for a projection's <c>init</c>
    /// block and <c>when</c> handler bodies. Each handler binds its event payload
    /// (<c>when Bump(evt)</c>) and the implicit <c>state</c> accumulator, so a
    /// non-exhaustive <c>match</c> in a handler is diagnosed exactly as in a
    /// function body. The <c>init</c> block binds neither — see
    /// <see cref="Binding.CodeRootKind.ProjectionInit"/>.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ProjectionDecl projection, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        // No module set: this overload analyses a standalone declaration, and
        // must answer the same whether or not a module analysis ran before it.
        using var context = new AliasContext(null, null);
        CheckMatchesIn(projection.InitBlock, ProjectionScope(projection, null), symbols, diagnostics);
        foreach (var handler in projection.Handlers)
            CheckMatchesIn(handler.Body, ProjectionScope(projection, handler), symbols, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// #498: match exhaustiveness/reachability inside declaration-level
    /// <c>check</c> clauses. <paramref name="fields"/> seeds the subject scope so
    /// a bare field reference (<c>check match Status { … }</c>) resolves to its
    /// declared union.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        // No module set: this overload analyses a standalone declaration, and
        // must answer the same whether or not a module analysis ran before it.
        using var context = new AliasContext(null, null);
        var fieldTypes = FieldScope(fields.Select(f => (f.Name, f.Type.Name)));
        foreach (var root in CheckClauseRoots(checks))
            CheckMatchesIn(root, fieldTypes, symbols, diagnostics);
        return diagnostics;
    }

    private static void CheckMatchesIn(
        AstNode root,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis = null,
        Dictionary<MatchExpr, Binding.BoundSite>? binderSites = null)
    {
        foreach (var match in FindMatches(root))
        {
            Binding.BoundSite? binderSite = null;
            if (binderSites is not null && binderSites.TryGetValue(match, out var found))
                binderSite = found;
            CheckMatch(match, paramTypes, symbols, diagnostics, analysis, binderSite);
        }
    }

    /// <summary>Reference identity for AST match nodes. <see cref="MatchExpr"/>
    /// is a record, so the default comparer is deep structural equality: it
    /// would conflate two identical matches AND pay an O(subtree) hash for every
    /// lookup.</summary>
    private sealed class MatchReferenceComparer : IEqualityComparer<MatchExpr>
    {
        public static readonly MatchReferenceComparer Instance = new();

        public bool Equals(MatchExpr? x, MatchExpr? y) => ReferenceEquals(x, y);

        public int GetHashCode(MatchExpr obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static Dictionary<string, string> FieldScope(IEnumerable<(string Name, string TypeName)> bindings)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, typeName) in bindings)
            if (!scope.ContainsKey(name))
                scope[name] = typeName;
        return scope;
    }

    /// <summary>
    /// The value scope visible inside a projection handler: the implicit
    /// <c>state</c> accumulator, typed by the projection's state shape, plus the
    /// handler's event-payload binding, typed by the event variant name. The
    /// <c>init</c> block (<paramref name="handler"/> null) binds nothing — see
    /// <see cref="Binding.CodeRootKind.ProjectionInit"/>.
    /// </summary>
    private static Dictionary<string, string> ProjectionScope(ProjectionDecl projection, WhenHandler? handler)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        if (handler is null)
            return scope;
        scope["state"] = projection.Name;
        scope[handler.BindingName] = handler.EventVariantName;
        return scope;
    }

    /// <summary>
    /// Every per-match rule, in two layers: the shape-owning rules, then the
    /// RESIDUAL (TRULIC2102) for a match nothing above reported.
    /// <para>
    /// "Did anything already report this match" is MEASURED by comparing
    /// <c>diagnostics.Count</c> across the inner call, so a rule added later
    /// suppresses the residual without an edit here. An enumerated list of
    /// owning codes would go stale, and going stale here means reporting one
    /// defect twice in two vocabularies.
    /// </para>
    /// </summary>
    private static void CheckMatch(
        MatchExpr match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis = null,
        Binding.BoundSite? binderSite = null)
    {
        var diagnosticsBefore = diagnostics.Count;
        var domain = CheckMatchRules(match, paramTypes, symbols, diagnostics, analysis, binderSite);
        CheckUnclosedOpenDomainMatch(match, domain, diagnostics, diagnosticsBefore);
    }

    private static Func<SubjectDomain?> CheckMatchRules(
        MatchExpr match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis,
        Binding.BoundSite? binderSite)
    {
        // Reachability runs first — it must fire even when an (early) unguarded
        // wildcard makes the match exhaustive, because that very wildcard is
        // what shadows the later arms.
        CheckMatchReachability(match, diagnostics);

        // Redundant-arm and literal-collision detection also run before the
        // wildcard early-return: a duplicate variant / colliding literal is a
        // reachability defect independent of whether the match is exhaustive.
        CheckDuplicateVariantArms(match, diagnostics);
        CheckLiteralPatternCollisions(match, diagnostics);

        // A wildcard arm makes the match trivially exhaustive only when it
        // has no guard — a guarded `_` can fail to fire (the guard may be
        // false for some inputs), so it does not cover the full domain. The
        // question belongs to MatchArmSubsumption.ClosedByUnguardedArms; asked
        // with no domain it answers on the `_` closer alone, which is all this
        // early return needs and keeps the totality atom in one place (#601).
        var hasUnguardedWildcard = MatchArmSubsumption.ClosedByUnguardedArms(
            match, subjectVariants: null, subjectIsBoolean: false);

        // #289: comparison-predicate dispatch (`>`, `>=`, `<`, `<=`) in
        // non-variant positions mirrors the decision-table catch-all rule
        // (TRULIC2014). The predicates partition an open numeric/string domain
        // the compiler cannot prove total, so an unguarded wildcard catch-all
        // arm is required — the same rule `table` already enforces, so authors
        // don't learn two.
        if (!hasUnguardedWildcard && HasComparisonPattern(match))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.NonExhaustiveMatch,
                "Match with comparison patterns should include an unguarded wildcard (_) catch-all arm",
                DiagnosticSeverity.Warning,
                match.Location));
        }

        // Resolve the subject only when something below actually needs it.
        // ResolveMatchSubject's third strategy scans `symbols.AllTypes`, and
        // moving the totality check above the wildcard return (below) would
        // otherwise make every `_`-terminated match pay for that scan.
        //
        // An unguarded wildcard settles both consumers without the subject: it
        // closes the match for the totality check (which returns on the arms
        // alone) and it short-circuits the TRULIC2077 variant loop below. So a
        // `_`-terminated match never pays for resolution, including the
        // idiomatic `… _ when p => …; _ => …` shape.
        var subject = hasUnguardedWildcard
            ? null
            : ResolveMatchSubject(match, paramTypes, symbols);

        // Resolved AT MOST ONCE, and handed on as a THUNK so the
        // `_`-terminated fast path never pays for it: the residual asks the
        // totality owner before forcing.
        SubjectDomain? domain = null;
        var domainResolved = false;
        SubjectDomain? Domain()
        {
            if (!domainResolved)
            {
                domainResolved = true;
                domain = ResolveSubjectDomain(
                    match, subject, paramTypes, symbols, analysis, binderSite);
            }
            return domain;
        }

        // #587: a guarded arm cannot close a match. Runs whether or not the
        // subject resolves to a union, because the defect is the guard, not the
        // subject: `match n { true => 1  _ when p => 0 }` over a Boolean has no
        // variant list to enumerate, yet falls through exactly the same way.
        //
        // Deliberately BEFORE the wildcard early-return below. That return is
        // this method's own shortcut for the TRULIC2077 variant loop; letting it
        // also skip the totality check would leave
        // MatchArmSubsumption.ClosedByUnguardedArms' `_` closer permanently
        // shadowed — an owner in name only, with the real decision duplicated
        // here. The owner decides, and the wildcard guard below
        // governs only what it actually owns.
        // The union this match is OVER, and the one answer both rules below
        // read — TRULIC2097 through the payload closures, TRULIC2077 through
        // the variant list and the name it prints. TRULIC2097 is an error and
        // TRULIC2077 a warning, so two answers here refuse a program the
        // coverage rule calls total, or report a variant of a union the match
        // never mentions.
        var modeledSubject = binderSite is { } ownedSite
                             && analysis is not null
                             && ModeledSubjectOf(match.Subject, ownedSite, analysis);
        var matchedUnion = MatchedUnion(subject, Domain, symbols, !modeledSubject);
        var payloadOf = PayloadDomains(matchedUnion);

        CheckGuardedArmTotality(match, Domain, payloadOf, diagnostics);

        // Runs on both sides of the wildcard return: the defect is the ARM's
        // type, which a catch-all does not repair.
        CheckLiteralPatternTyping(match, Domain, analysis, symbols, diagnostics);

        if (hasUnguardedWildcard)
            return Domain;

        if (matchedUnion() is not { } union) return Domain;

        // `VariantName` alone cannot separate a total pattern from a partial
        // one, so reading it credits `Rect { Width: 1, Height: 1 }` with every
        // `Rect` — coverage the emitted `switch` does not have. Coverage is
        // MatchArmSubsumption.CoveredVariants' question, over the arm SET:
        // arms that between them close one payload field cover the variant none
        // of them covers alone.
        var coveredVariants = MatchArmSubsumption.CoveredVariants(match, payloadOf);

        foreach (var variant in union.EffectiveVariants)
        {
            if (!coveredVariants.Contains(variant.Name))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveVariantMatch,
                    $"Match on '{union.Name}' does not cover variant '{variant.Name}'",
                    DiagnosticSeverity.Warning,
                    match.Location)
                {
                    Help = PartialCoverageHelp(match, variant.Name),
                });
            }
        }

        return Domain;
    }

    /// <summary>
    /// The union a match is over, resolved AT MOST ONCE: the one the BINDER
    /// named, and <see cref="ResolveMatchSubject"/>'s answer only where the
    /// binder named none — that one INFERS a union from the arm names, which
    /// two declarations may share.
    /// </summary>
    /// <remarks>
    /// The TWO coverage rules read this one answer, so neither can reason over a
    /// union the other rejects. Literal typing (TRULIC2101) does NOT: it types a
    /// payload field in the consuming scope, and moving it here would drop a
    /// refusal the emitter still needs — §4.7.6's "does not fix" row and #644
    /// state why. <c>PartialPatternCoverageTests</c>'
    /// <c>AnAliasSubjectBesideADecoyUnion_NamesNoForeignVariant</c> and
    /// <c>ANullGuessSubject_StillReportsThePartialArm</c> pin both directions.
    /// </remarks>
    private static Func<VariantDomain?> MatchedUnion(
        VariantDomain? subject,
        Func<SubjectDomain?> resolveDomain,
        SymbolTable symbols,
        bool allowLegacySubject)
    {
        VariantDomain? union = null;
        var resolved = false;

        return () =>
        {
            if (!resolved)
            {
                resolved = true;
                var bound = resolveDomain();
                union = bound?.UnionName is { Length: > 0 } named
                    ? BoundVariantDomain(named, bound.UnionDeclaringModule, symbols)
                    : allowLegacySubject ? subject : null;
            }

            return union;
        };
    }

    private static bool ModeledSubjectOf(
        AstNode subject,
        Binding.BoundSite site,
        ModuleAnalysis analysis)
    {
        var current = Binding.ExpressionTypes.PeelValueAccess(subject, site.Scope, analysis);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current is IdentifierExpr id
               && seen.Add(id.Name)
               && site.BindingInitializers.TryGetValue(id.Name, out var initializer))
        {
            current = Binding.ExpressionTypes.PeelValueAccess(initializer, site.Scope, analysis);
        }
        return Binding.ExpressionTypes.OwnsBoundResult(current, site.Scope);
    }

    /// <summary>
    /// The payload fields of each variant, with the closure form each field's
    /// declared type admits — the input
    /// <see cref="MatchArmSubsumption.CoveredVariants"/> needs to decide whether
    /// a set of arms closes a field between them.
    /// <para>
    /// POSITIVELY determined, never guessed: a field whose declared type is
    /// neither <c>Boolean</c> nor <c>Option</c> is
    /// <see cref="MatchArmSubsumption.PayloadFieldDomain.Undetermined"/>, and
    /// nothing but a binding closes it.
    /// </para>
    /// </summary>
    private static MatchArmSubsumption.PayloadResolver PayloadDomains(
        Func<VariantDomain?> matchedUnion) =>
        variant =>
        {
            var fields = matchedUnion()?.PayloadOf(variant);
            if (fields is not { Count: > 0 }) return null;

            var domains = new (string, MatchArmSubsumption.PayloadFieldDomain)[fields.Count];
            for (var i = 0; i < fields.Count; i++)
                domains[i] = (fields[i].Name, DomainOfFieldType(fields[i].Type));
            return domains;
        };

    /// <summary>
    /// The declared union of that name, with its payloads — the half
    /// <see cref="SubjectDomain"/> drops, since it carries variant names only.
    /// <para>
    /// The DECLARING module answers FIRST. A name is unique only within a
    /// module, so a consumer that declares its own <c>Status</c> beside a
    /// selectively imported alias of another one would otherwise supply the
    /// payload types of a different type than the binder named. A DECLARATION
    /// always wins, local or imported. A BUILT-IN union has none to read, so it
    /// answers only where the binder names the built-in sentinel or nothing
    /// declares that name: resolving an imported <c>type Weekday: DayOfWeek</c>
    /// by name would otherwise report a consumer's own <c>DayOfWeek</c>
    /// variants, and intercepting on the name would answer that consumer's
    /// declaration with the built-in's. The consumer's table answers where the
    /// binder named no owner at all, and
    /// probes/620-selective-alias-hidden-base states why a hidden declaration
    /// still answers: an import filter says what a consumer may SPELL and has
    /// no vote on how a visible type UNFOLDS. Declines when none reaches it.
    /// </para>
    /// </summary>
    private static VariantDomain? BoundVariantDomain(
        string name, string? declaringModule, SymbolTable symbols)
    {
        if (declaringModule is { Length: > 0 } owner
            && _moduleLookup is not null
            && _moduleLookup.TryGetValue(owner, out var module)
            && module.Declarations.FirstOrDefault(d =>
                (d is UnionDecl u && string.Equals(u.Name, name, StringComparison.Ordinal))
                || (d is ErrorDecl e && string.Equals(e.Name, name, StringComparison.Ordinal)))
                is { } declaration)
        {
            _injectionScope ??= VariantDomains.InjectionScope.Build([.. _moduleLookup.Values]);
            return VariantDomains.DomainOf(owner, declaration, _injectionScope);
        }

        // A BUILT-IN union has no module a declaration can be read out of, and
        // the binder says which case this is by naming the sentinel. The name
        // alone cannot: a consumer that DECLARES `union Locale` declares a
        // different type, and answering it with the built-in's variants makes a
        // partial match read as total.
        if (string.Equals(declaringModule, VariantDomains.BuiltInModule, StringComparison.Ordinal))
            return BuiltInDomain(name);

        return VariantDomains.DomainOf(symbols.ResolveType(name, includeErrorTypes: true), symbols)
            ?? AliasedVariantDomain(name, symbols)
            ?? BuiltInDomain(name);
    }

    /// <summary>
    /// The domain of the built-in union or error union of that name, or null.
    /// <c>ExternFault</c> is absent from both lists because its variants depend
    /// on the extern functions in scope.
    /// </summary>
    private static VariantDomain? BuiltInDomain(string name) =>
        VariantDomains.BuiltInUnionDomains
            .Concat(VariantDomains.BuiltInErrorDomains)
            .FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// The closure form a payload field's DECLARED type admits, by name and
    /// with no alias hop.
    /// <para>
    /// The credit follows what CODEGEN LOWERS, which is narrower than what the
    /// language means. A subject unwraps its alias before the match; a
    /// sub-pattern does not (probes/679-alias-typed-subpattern), so
    /// <c>type Yes: Boolean</c> lowers to a wrapper record struct and
    /// <c>{ V: true }</c> reaches Roslyn as CS9135. Crediting a closure the
    /// host cannot express would make <c>compile check</c> silent over a
    /// program that does not build — the same reason
    /// <see cref="MatchArmSubsumption.CoveredVariants"/> declines a nested
    /// union's variant set.
    /// </para>
    /// <para>
    /// Reading the name alone also answers in the union OWNER's scope, because
    /// the name comes from that module's own declaration. A walk through the
    /// consumer's table would let an import filter vote on coverage, which
    /// probes/620-selective-alias-hidden-base rules out.
    /// </para>
    /// </summary>
    private static MatchArmSubsumption.PayloadFieldDomain DomainOfFieldType(TypeRef type) =>
        type.Name switch
        {
            "Option" => MatchArmSubsumption.PayloadFieldDomain.Option,
            "Boolean" => MatchArmSubsumption.PayloadFieldDomain.Boolean,
            _ => MatchArmSubsumption.PayloadFieldDomain.Undetermined,
        };

    /// <summary>
    /// TRULIC2077's remedy. The two ways a variant goes uncovered need
    /// different advice, and the message alone cannot separate them: an author
    /// who wrote <c>Rect { Width: 1, Height: 1 }</c> reads "does not cover
    /// variant 'Rect'" beside an arm that plainly names <c>Rect</c>.
    /// <para>
    /// The gap comes from <see cref="MatchArmSubsumption.ArmCoverage"/> — the
    /// owner — so a closure form added there cannot leave this saying "because
    /// it constrains a field" about an arm uncovered for another reason.
    /// </para>
    /// <para>
    /// A GUARDED arm reads as a plain miss here. The guard is TRULIC2097's
    /// subject, and that code names the arm; describing it again would report
    /// one defect twice in two vocabularies.
    /// </para>
    /// <para>
    /// The WILDCARD is the only remedy offered for a constrained arm, and the
    /// narrowness is measured. A total arm added beside one is unreachable in
    /// the emitted C# whenever the constrained arms already exhaust the host
    /// type — <c>{ V: true }</c>, <c>{ V: false }</c>, <c>{ V: v }</c> reaches
    /// Roslyn as CS8510 — and the analyzer cannot see that, because the arm set
    /// the emitter keeps is <see cref="MatchArmSubsumption.LiveArms(MatchExpr)"/>'s
    /// per-arm reading. Advising an edit that breaks the build is worse than
    /// advising one remedy; probes/990-total-arm-after-an-exhaustive-pair
    /// records the shape.
    /// </para>
    /// </summary>
    private static string PartialCoverageHelp(MatchExpr match, string variantName)
    {
        for (var i = 0; i < match.Arms.Count; i++)
        {
            var (variant, gap) = MatchArmSubsumption.ArmCoverage(match.Arms[i]);
            if (gap != MatchArmSubsumption.CoverageGap.ConstrainedField) continue;
            if (!string.Equals(variant, variantName, StringComparison.Ordinal)) continue;

            return $"Arm {i + 1} matches only some '{variantName}' values because it constrains "
                + "a field. Add an unguarded wildcard (_) arm.";
        }

        return $"Add an arm for '{variantName}', or an unguarded wildcard (_) arm.";
    }

    /// <summary>
    /// #587: emits TRULIC2097 for every guarded arm of a <c>match</c> that
    /// nothing unguarded closes. A guard is an arbitrary runtime predicate, so a
    /// guarded arm — a guarded wildcard included — may fail to fire; when no
    /// unguarded arm covers the domain, all guards being false leaves no arm to
    /// run and the emitted <c>switch</c> falls into the fallback the emitter
    /// synthesises whenever the source has no unguarded <c>_</c>:
    /// <c>throw new InvalidOperationException("Non-exhaustive match")</c>. Both
    /// match shapes do this — the expression form as a trailing <c>_ =&gt;</c> arm
    /// and the statement form as a <c>default:</c> label (see
    /// <c>ExpressionEmitter.EmitMatch</c> / <c>EmitMatchStatement</c>) — so
    /// neither silently falls out of the block; both throw the same defined
    /// host exception, with no Trulic diagnostic behind it.
    /// <para>
    /// The totality question is delegated to
    /// <see cref="MatchArmSubsumption.ClosedByUnguardedArms"/>, the single owner
    /// of what closes a match, so the emitter's dead-arm drop, TRULIC2086, and
    /// this check all reason over one definition of "covers".
    /// </para>
    /// <para>
    /// A match with <b>no</b> guarded arm is left untouched: an open-domain
    /// literal match without a catch-all is a separate, pre-existing gap (#599),
    /// and tightening it here would change programs unrelated to #587.
    /// </para>
    /// <para>
    /// SCOPE: only matches whose subject the compiler can POSITIVELY type — but
    /// the binder now types considerably more of them (#603). A call result
    /// (<c>match StatusOf(n)</c>) types by the callee's declared return type, a
    /// computed subject (<c>match (x &gt; 0)</c>) by the Boolean every
    /// comparison / connective yields, and a <c>let</c> binding by the type
    /// <see cref="Binding.BoundSites"/> threaded from its initializer. What
    /// remains skipped is what genuinely has no declared type to read: an
    /// unresolvable or ambiguity-poisoned callee, a generic return type, a
    /// division, an un-typeable <c>let</c> initializer, or an unowned lambda parameter.
    /// </para>
    /// <para>
    /// The restriction that did NOT move is the one that matters: the type is
    /// DETERMINED, never inferred from the arm names. Proof — two modules
    /// identical but for one type name:
    /// <code>
    /// union Sm { Draft, Active }
    /// union Bg { Draft, Active, Cancelled }
    ///
    /// pure StatusOf(n: Integer): Sm      |  pure StatusOf(n: Integer): Bg
    /// match StatusOf(n) { Draft  Active  _ when urgent }
    /// </code>
    /// The left match is total; the right is not (<c>Cancelled</c> is reachable
    /// only through the guard). Both present identical arm names over an
    /// identical set of visible unions, so NO predicate over inferred candidates
    /// can accept one and reject the other. Any inferential rule therefore either
    /// refuses a total match — unsuppressably, since this code is
    /// non-overridable — or certifies a non-total one, and which of those it does
    /// can be flipped by an unrelated bystander declaration elsewhere in the
    /// module. Reading <c>StatusOf</c>'s declared return type separates the
    /// twins for the only reason that can separate them: the type is READ, not
    /// chosen (#603).
    /// </para>
    /// <para>
    /// The residual gap is narrower but real: a genuinely non-total match whose
    /// subject STILL will not type — a generic-returning call, a division, a
    /// unowned lambda parameter — goes undiagnosed and throws at run time. It stays
    /// skipped rather than guessed at.
    /// </para>
    /// <para>
    /// Reaches every position <see cref="Binding.CodeRootEnumerator"/> enumerates.
    /// <c>verify</c> block bodies are NOT among them, so a guarded closing arm
    /// inside a verify row still passes <c>compile check</c> and surfaces only as
    /// an <c>Unverified</c> row at run time — tracked
    /// separately as #600 because adding that root moves VC enumeration for every
    /// consumer of the enumerator, not just this check.
    /// </para>
    /// </summary>
    private static void CheckGuardedArmTotality(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        MatchArmSubsumption.PayloadResolver? payloadOf,
        List<Diagnostic> diagnostics)
    {
        // Every arm, not ReachablePrefix: the prefix boundary is an unguarded
        // wildcard, and that same wildcard closes the match, so the owner below
        // has already returned true before any arm past it could matter. Walking
        // the prefix here would be dead logic dressed as caution.
        var guardedArms = match.Arms
            .Select((arm, index) => (Arm: arm, Index: index))
            .Where(a => a.Arm.Guard is not null)
            .ToList();
        if (guardedArms.Count == 0)
            return;

        // An unguarded `_` closes the match whatever the subject's domain is, so
        // ask the owner before paying for domain resolution. This keeps the
        // owner authoritative — its `_` closer is what decides, and is the
        // branch that short-circuits — while skipping a resolution whose answer
        // cannot change the outcome.
        if (MatchArmSubsumption.ClosedByUnguardedArms(match, null, subjectIsBoolean: false))
            return;

        // The subject must be POSITIVELY typed. When it is not, there is no
        // sound answer available and the check is skipped entirely — see the
        // remarks on this method.
        var domain = resolveDomain();
        if (domain is null)
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, domain.VariantNames, domain.IsBoolean, payloadOf))
            return;

        var subjectText = DescribeSubject(match.Subject);
        foreach (var (arm, index) in guardedArms)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.GuardedArmCannotCloseMatch,
                $"Non-exhaustive match on '{subjectText}': arm {index + 1} carries a guard, " +
                "so it cannot close the match — when the guard is false no arm matches. " +
                "Add an unguarded wildcard (_) catch-all arm.",
                DiagnosticSeverity.Error,
                arm.Location));
        }
    }

    /// <summary>
    /// TRULIC2101 (#642): a literal arm that can never match its subject.
    /// <para>
    /// Scope is the EMISSION boundary — <see cref="MatchArmSubsumption.LiveArms"/>,
    /// not <see cref="MatchArmSubsumption.ReachablePrefix"/>. This code replaces
    /// a Roslyn error over an emitted <c>case</c> label, so an arm codegen drops
    /// has no error to replace. The two boundaries genuinely differ: the emitter
    /// also drops past the Boolean closer and past a covered variant.
    /// </para>
    /// <para>
    /// Agreement with Roslyn is asserted in both directions by
    /// <c>LiteralPatternTypingGridTests</c>.
    /// </para>
    /// </summary>
    private static void CheckLiteralPatternTyping(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        ModuleAnalysis? analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics)
    {
        // Over ALL arms, not the live ones: the live set needs the subject's
        // Boolean answer, which resolving is what produces.
        var anyLiteral = false;
        for (var i = 0; i < match.Arms.Count && !anyLiteral; i++)
            anyLiteral = PatternCarriesALiteral(match.Arms[i].Pattern);
        if (!anyLiteral)
            return;

        var domain = resolveDomain();
        var subjectText = DescribeSubject(match.Subject);

        // The caller supplies the Boolean typing rather than the rewriter's
        // annotation, which this entry point runs before.
        foreach (var (arm, i) in MatchArmSubsumption.LiveArms(
                     match, domain?.IsBoolean ?? false))
        {
            ReportLiteralPatternTyping(
                arm.Pattern, domain, subjectText,
                new PatternPosition($"Match arm {i + 1}", "arm"),
                analysis, symbols, diagnostics);
        }
    }

    /// <summary>
    /// Where a refused pattern sits, in the words its message uses: the label
    /// that opens the sentence and the noun for the branch that can never match.
    /// The construct is a message parameter rather than a second rule, so a
    /// <c>match</c> arm and a <c>table</c> cell cannot classify the same literal
    /// differently (#678).
    /// </summary>
    private readonly record struct PatternPosition(string Label, string Branch);

    /// <summary>
    /// Types every literal one pattern carries against the domain of the
    /// position that pattern matches, and reports TRULIC2101 for each literal
    /// that can never match it. The two questions are the policy's: the scalar
    /// CLASS cross (<c>MatchPatternPolicy.ClassifyLiteralPattern</c>) and, where
    /// the classes agree, the host type's RANGE
    /// (<see cref="LiteralOutsideHostRange"/>).
    /// <para>
    /// Construct-neutral. A <c>match</c> arm passes the subject's domain and a
    /// decision-table cell passes its COLUMN's, which is the only thing that
    /// differs between them.
    /// </para>
    /// </summary>
    private static void ReportLiteralPatternTyping(
        AstNode pattern,
        SubjectDomain? domain,
        string subjectText,
        PatternPosition position,
        ModuleAnalysis? analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics)
    {
        var sites = new List<(AstNode Node, SubjectDomain? Domain, string? Describes)>();
        CollectLiteralSites(pattern, domain, null, analysis, symbols, sites);

        foreach (var (node, siteDomain, describes) in sites)
        {
            if (LiteralPatternKind(node) is not { } kind)
                continue;

            var (terminal, siteClass) = ScalarTerminal(siteDomain);
            if (siteClass is null)
                continue;

            var fit = MatchPatternPolicy.MatchPatternPolicyFunctions.ClassifyLiteralPattern(
                MatchPatternPolicy.MatchPatternPolicyFunctions.ClassOfLiteral(kind.ToString()), siteClass);
            if (fit is not MatchPatternPolicy.LiteralPatternFit.Variants.Incompatible)
            {
                if (fit is MatchPatternPolicy.LiteralPatternFit.Variants.Compatible
                    && LiteralOutsideHostRange(terminal, node, out var range))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.LiteralPatternTypeMismatch,
                        $"{position.Label} uses a literal outside the range of " +
                        $"'{describes ?? subjectText}', which has type {terminal} and holds " +
                        $"{range} — the {position.Branch} can never match. " +
                        $"Use a value in range, {RemedyTail(siteClass)}",
                        DiagnosticSeverity.Error,
                        node.Location));
                }
                continue;
            }

            var advice = RemedyAdvice(siteClass, terminal);
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.LiteralPatternTypeMismatch,
                $"{position.Label} uses a {kind} literal pattern, but " +
                $"'{describes ?? subjectText}' has type {terminal} — the {position.Branch} " +
                $"can never match. {advice}",
                DiagnosticSeverity.Error,
                node.Location));
        }
    }

    /// <summary>
    /// The remedies a TRULIC2101 message may name, taken from
    /// <c>MatchPatternPolicy.RemediesFor</c> rather than decided here: which
    /// constructs actually compile is a property of the subject's scalar class,
    /// so it lives beside the classification.
    /// <para>
    /// Destructuring compiles for an Opaque subject and is deliberately not
    /// named: it works only through the unchecked built-in member access
    /// recorded on #680, and a non-overridable error must not point at a
    /// construct that depends on an open gap.
    /// </para>
    /// </summary>
    private static string RemedyAdvice(
        MatchPatternPolicy.ScalarClass siteClass, string terminal) =>
        MatchPatternPolicy.MatchPatternPolicyFunctions.RemediesFor(siteClass)
            is MatchPatternPolicy.LiteralRemedy.Variants.NoLiteral
            ? $"{terminal} has no literal spelling — use a guard (_ when …) or a wildcard (_)."
            : $"Use a literal of type {terminal}, {RemedyTail(siteClass)}";

    /// <summary>
    /// The tail shared by both messages: the remedies that are not a literal.
    /// A guard and a wildcard compile for every class; a comparison pattern
    /// only where the policy says so, because a relational C# pattern applies
    /// to ordered primitives alone (CS8781 over <c>bool</c>/<c>string</c>,
    /// CS9135 over an Opaque host type).
    /// </summary>
    private static string RemedyTail(MatchPatternPolicy.ScalarClass siteClass) =>
        MatchPatternPolicy.MatchPatternPolicyFunctions.RemediesFor(siteClass)
            is MatchPatternPolicy.LiteralRemedy.Variants.LiteralOrComparison
            ? "a comparison pattern, a guard (_ when …), or a wildcard (_)."
            : "a guard (_ when …), or a wildcard (_).";

    /// <summary>
    /// The subject's terminal type name and the scalar class it denotes.
    /// <para>
    /// Makes no decline of its own: <c>Unclassified</c> is an answer, and each
    /// consumer asks the policy what to do with it. A duplicate guard here
    /// would mask both policy rows, leaving them unpinned.
    /// </para>
    /// <para>
    /// Shadowing splits in two and only one half declines. An ALIAS over a
    /// built-in (<c>type Boolean: Integer</c>, #661) has a chain ending at the
    /// real built-in, so classifying its terminal is correct; a NON-ALIAS
    /// declaration (<c>shape Money { X: Integer }</c>) IS the terminal. The two
    /// spell the same, so the question goes to the resolver, never the
    /// spelling.
    /// </para>
    /// </summary>
    private static (string Terminal, MatchPatternPolicy.ScalarClass? Class) ScalarTerminal(
        SubjectDomain? domain)
    {
        if (domain?.TerminalTypeName is not { } terminal)
            return (string.Empty, null);

        // PROVENANCE, not spelling. The policy table is a vocabulary of BUILT-IN
        // names, and a module may declare any of them (`shape Money`,
        // `union Date`) — the declaration shadows the built-in everywhere else,
        // so reading the name as if it were the built-in is a re-binding. The
        // resolver already answered; this only refuses to overrule it.
        if (!domain.TerminalIsBuiltIn)
            return (terminal, null);

        return (terminal, MatchPatternPolicy.MatchPatternPolicyFunctions.ClassOfType(terminal));
    }

    /// <summary>
    /// The pre-scan. Must descend into the same shapes as
    /// <see cref="CollectLiteralSites"/>, or it silences the report. Both walks
    /// are private to this consumer and outside the binder convergence gate,
    /// which is #683.
    /// </summary>
    private static bool PatternCarriesALiteral(AstNode pattern)
    {
        if (LiteralPatternKind(pattern) is not null)
            return true;

        return pattern switch
        {
            BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } cmp
                => PatternCarriesALiteral(cmp.Right),
            CallExpr call => call.Arguments.Any(PatternCarriesALiteral),
            ConstructExpr ctor => ctor.Assignments.Any(
                a => a is FieldAssignment fa && PatternCarriesALiteral(fa.Value)),
            _ => false,
        };
    }

    /// <summary>
    /// Every literal in a pattern, paired with the domain of the POSITION it
    /// occupies — a payload field, a nested destructuring, a comparison operand.
    /// <para>
    /// Position types are READ from the binder's indexes, and WHICH index is
    /// chosen by the matched value's identity rather than by an order. The
    /// domain threaded through the recursion is that identity, so a nested
    /// position is decided by the value it destructures, not by the outermost
    /// subject. A position the indexes cannot answer descends with a null
    /// domain, which declines. A comparison operand takes the SUBJECT's domain.
    /// </para>
    /// <para>
    /// The position's declared type is resolved THROUGH its alias chain — what
    /// the language means, not what the emitter lowers, which leaves the
    /// wrapper on and makes a class-matching literal CS9135 (#679). Firing
    /// there would assert a falsehood: the same literal matches the same alias
    /// at the SUBJECT position. The alias axis of
    /// <c>LiteralPatternTypingGridTests</c> carries the exemption, scoped to
    /// that one Roslyn code so it expires when the emitter unwraps.
    /// </para>
    /// <para>
    /// Decision-table cells ride the same walk (#678). Their subject is the
    /// COLUMN, resolved at the table's bound site by
    /// <see cref="CheckTableCells"/>; everything below this point is identical
    /// for the two constructs.
    /// </para>
    /// </summary>
    private static void CollectLiteralSites(
        AstNode pattern,
        SubjectDomain? domain,
        string? describes,
        ModuleAnalysis? analysis,
        SymbolTable symbols,
        List<(AstNode Node, SubjectDomain? Domain, string? Describes)> sites)
    {
        // The walk, and the four conditions it asks at each destructuring
        // position, are `Binding/PatternSlots`'. This rule keeps only its own
        // stopping rule — a literal — and its own domain model.
        var slots = new List<PatternSlots<SubjectDomain>.Slot>();
        PatternSlots<SubjectDomain>.Collect(
            pattern,
            domain,
            describes,
            analysis,
            new SubjectDomainResolver(symbols),
            new PatternScope(_moduleLookup, _consumingModule),
            static node => LiteralPatternKind(node) is not null,
            slots);

        foreach (var slot in slots)
            sites.Add((slot.Node, slot.Subject, slot.Describes));
    }

    /// <summary>
    /// Adapts this rule's existing <see cref="DomainOfDeclaredType"/> to the
    /// shared walk's resolver seam. It ADAPTS an owner rather than deriving
    /// resolution — the domain model, alias walking and effective-variant
    /// enumeration all stay where they were, which is what makes the extraction
    /// behaviour-preserving by construction rather than by argument.
    /// <para>
    /// <b>It lives here, not in <c>Binding/</c>, on purpose.</b>
    /// <see cref="DomainOfDeclaredType"/> is private to this analyzer, and
    /// moving it would drag <see cref="SubjectDomain"/> and its 25 usages, the
    /// alias walk and the exhaustiveness model along with it — a change about
    /// slots putting a shipped exhaustiveness diagnostic in motion. Tidying
    /// this class into <c>Binding/</c> pulls that behind it.
    /// </para>
    /// </summary>
    private sealed class SubjectDomainResolver(SymbolTable symbols)
        : IPatternSubjectResolver<SubjectDomain>
    {
        public SubjectDomain? Resolve(string declaredTypeName) =>
            DomainOfDeclaredType(declaredTypeName, subject: null, symbols);

        public PatternSubjectIdentity IdentityOf(SubjectDomain subject) =>
            new(subject.VariantNames is not null,
                subject.UnionName,
                subject.UnionDeclaringModule,
                subject.TerminalTypeName);
    }

    /// <summary>
    /// Whether the subject's host type cannot hold this literal's value.
    /// <para>
    /// Both sides are READ: the host type from <c>TypeMappingPolicy.CsType</c>
    /// and the limits from that CLR type itself, so no second name list exists
    /// to drift. <c>BuiltInScalarClassTests</c> asserts the two agree.
    /// </para>
    /// <para>
    /// An integral literal is compared as a <see cref="BigInteger"/> — the
    /// values that matter are exactly the ones no fixed width holds — and a
    /// fractional one by asking <c>decimal</c> whether it can parse the
    /// spelling, which is the only instrument that agrees with Roslyn at the
    /// boundary: <c>79228162514264337593543950335.9</c> is three digits inside
    /// <c>decimal.MaxValue</c> and still unrepresentable.
    /// </para>
    /// <para>
    /// A hexadecimal literal over a fractional subject is compared as an
    /// integer, not handed to <c>decimal.TryParse</c>, which cannot read
    /// <c>0x</c>.
    /// </para>
    /// <para>
    /// GAP: an integer literal that decimal CAN hold but whose emitted form
    /// exceeds <c>ulong</c> (<c>20000000000000000000</c>) is left alone here and
    /// is CS1021 in the output — the emitter chooses an integer literal's suffix
    /// from its own magnitude rather than the target's, tracked as #676.
    /// Refusing it would be a false positive on a representable value.
    /// </para>
    /// </summary>
    private static bool LiteralOutsideHostRange(string terminal, AstNode pattern, out string range)
    {
        range = string.Empty;
        var described = string.Empty;

        var node = pattern;
        var negative = false;
        if (node is UnaryExpr { Operator: "-" or "+" } u && u.Operand is LiteralExpr)
        {
            negative = u.Operator == "-";
            node = u.Operand;
        }

        if (node is not LiteralExpr lit || lit.RawValue is not { Length: > 0 } raw)
            return false;

        switch (CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(terminal))
        {
            case "Byte":
            {
                var outside = OutsideIntegerBounds(byte.MinValue, byte.MaxValue);
                range = described;
                return outside;
            }
            case "int":
            {
                var outside = OutsideIntegerBounds(int.MinValue, int.MaxValue);
                range = described;
                return outside;
            }
            case "long":
            {
                var outside = OutsideIntegerBounds(long.MinValue, long.MaxValue);
                range = described;
                return outside;
            }
            case "decimal":
                described = $"{decimal.MinValue} to {decimal.MaxValue}";
                range = described;
                // Decimal's range is symmetric, so the sign cannot change
                // representability. It is load-bearing only on the integral
                // branch, whose bounds are asymmetric.
                return lit.Kind == LiteralKind.Decimal
                    ? !decimal.TryParse(
                        raw, NumberStyles.Number, CultureInfo.InvariantCulture, out _)
                    : OutsideIntegerBounds(
                        new BigInteger(decimal.MinValue), new BigInteger(decimal.MaxValue));
            default:
                return false;
        }

        bool OutsideIntegerBounds(BigInteger lo, BigInteger hi)
        {
            if (described.Length == 0)
                described = $"{lo} to {hi}";
            if (IntegerLiteralValue(lit, negative, raw) is not { } value)
                return false;
            return value < lo || value > hi;
        }
    }

    /// <summary>Digit separators are removed by the lexer, so no spelling
    /// reaching here carries one.</summary>
    private static BigInteger? IntegerLiteralValue(LiteralExpr lit, bool negative, string raw)
    {
        BigInteger value;
        if (lit.Kind == LiteralKind.HexByte)
        {
            // The leading zero keeps BigInteger's hex parse UNSIGNED: without it
            // `0xFF` reads as -1 and every hex literal with a high top bit
            // reports out of range.
            if (!raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !BigInteger.TryParse(
                    "0" + raw.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return null;
        }
        else if (lit.Kind == LiteralKind.Integer)
        {
            if (!BigInteger.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return null;
        }
        else
        {
            return null;
        }

        return negative ? -value : value;
    }

    /// <summary>
    /// The sign is folded exactly as <see cref="AsCollidableLiteral"/> folds it,
    /// so <c>-1</c> is an Integer pattern rather than a unary expression.
    /// </summary>
    private static LiteralKind? LiteralPatternKind(AstNode pattern)
    {
        var node = pattern;
        if (node is UnaryExpr { Operator: "-" or "+" } u && u.Operand is LiteralExpr)
            node = u.Operand;
        return node is LiteralExpr lit ? lit.Kind : null;
    }

    /// <summary>
    /// TRULIC2102 (#599): a <c>match</c> that nothing closes and that no other
    /// rule reported. The uncovered value reaches the fallback
    /// <c>ExpressionEmitter</c> synthesises and throws at run time — executed by
    /// <c>ValueMatchExhaustivenessE2ETests</c>.
    /// <para>
    /// WARNING, band-2 OVERRIDABLE, mirroring TRULIC2030: an author may know the
    /// domain is narrowed by an upstream <c>check</c>, which Trulic cannot
    /// express, so the required <c>_</c> arm would be genuinely dead code.
    /// </para>
    /// <para>
    /// A RESIDUAL, not a rule with its own scope: it fires only when
    /// <see cref="CheckMatchRules"/> added <b>no diagnostic at all</b> for this
    /// match. Not a list of owning codes — the suppression is MEASURED from the
    /// diagnostic list, so a rule added later joins it without an edit here, and
    /// an enumerated list would go stale exactly where going stale means
    /// reporting one defect twice in two vocabularies.
    /// </para>
    /// <para>
    /// SCOPE is the same positive typing TRULIC2097 requires. The residual gap
    /// is a non-total match whose subject will not type, which still throws at
    /// run time.
    /// </para>
    /// </summary>
    private static void CheckUnclosedOpenDomainMatch(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        List<Diagnostic> diagnostics,
        int diagnosticsBefore)
    {
        // Wider than the totality rules deliberately: an arm set with a dead
        // or colliding arm is one the author must edit anyway, and the edit may
        // close the match. Stacking a warning on top reports one repair as two.
        if (diagnostics.Count != diagnosticsBefore)
            return;

        // Asked before resolution is paid for. Sound because the owner's answer
        // is monotone in what it is told: withholding the domain can only turn
        // a `true` into a `false`, never the reverse.
        if (MatchArmSubsumption.ClosedByUnguardedArms(match, null, subjectIsBoolean: false))
            return;

        var domain = resolveDomain();
        if (domain is null)
            return;

        // A union is TRULIC2077's; a generic instantiation is nobody's.
        // `Option<T>` is closed by arms this rule cannot read
        // (probes/637-option-subject-match).
        var (terminal, subjectClass) = ScalarTerminal(domain);
        if (subjectClass is null
            || !MatchPatternPolicy.MatchPatternPolicyFunctions.ClosableByWildcard(subjectClass))
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, domain.VariantNames, domain.IsBoolean))
            return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NonExhaustiveValueMatch,
            $"Non-exhaustive match on '{DescribeSubject(match.Subject)}': the unguarded arms " +
            $"cover only specific values of {terminal}, and nothing closes the match — " +
            "an uncovered value throws InvalidOperationException(\"Non-exhaustive match\") " +
            "at run time. Add an unguarded wildcard (_) catch-all arm.",
            DiagnosticSeverity.Warning,
            match.Location));
    }

    /// <summary>
    /// The subject's domain, once positively typed. Exactly one half is
    /// populated: <paramref name="VariantNames"/> for a union,
    /// <paramref name="TerminalTypeName"/> for everything else.
    /// <para>
    /// <paramref name="TerminalIsBuiltIn"/> travels beside the name because the
    /// name alone is a SPELLING and both consumers read it as an identity. Only
    /// the resolver can tell them apart.
    /// </para>
    /// <para>
    /// <paramref name="IsBoolean"/> is deliberately NOT gated on it. Gating it
    /// would stop <c>shape Boolean</c>'s <c>true</c>/<c>false</c> arms closing a
    /// match and fire a non-overridable error on a program that already cannot
    /// compile (#661). Ungated it is a false negative on that same program,
    /// which is the cheaper way to be wrong.
    /// </para>
    /// </summary>
    private sealed record SubjectDomain(
        IReadOnlyCollection<string>? VariantNames,
        bool IsBoolean,
        string? TerminalTypeName = null,
        bool TerminalIsBuiltIn = false,
        string? UnionName = null,
        string? UnionDeclaringModule = null)
    {
        public static SubjectDomain Terminal(string? terminalTypeName, bool terminalIsBuiltIn) =>
            new(VariantNames: null,
                IsBoolean: string.Equals(terminalTypeName, "Boolean", StringComparison.Ordinal),
                TerminalTypeName: terminalTypeName,
                TerminalIsBuiltIn: terminalIsBuiltIn);

        public static SubjectDomain OwnedTerminal(
            string terminalTypeName, bool terminalIsBuiltIn, bool isBoolean) =>
            new(VariantNames: null,
                IsBoolean: isBoolean,
                TerminalTypeName: terminalTypeName,
                TerminalIsBuiltIn: terminalIsBuiltIn);

        /// <summary>
        /// <paramref name="unionName"/> is the union's OWN name, not the
        /// alias's. Two unions may declare the same variant name with different
        /// payloads, so the variant set alone cannot say which declaration a
        /// head denotes.
        /// </summary>
        public static SubjectDomain Union(
            string? unionName,
            IReadOnlyCollection<string> variantNames,
            string? declaringModule = null) =>
            new(variantNames, IsBoolean: false,
                UnionName: unionName, UnionDeclaringModule: declaringModule);
    }

    /// <summary>
    /// The subject's domain when the compiler can <b>positively</b> determine it,
    /// or null when it cannot — in which case TRULIC2097 is skipped rather than
    /// approximated.
    /// <para>
    /// Two sources for variants, both effective sets from the variant-domain
    /// owner: the union <see cref="ResolveMatchSubject"/> pinned from the
    /// subject's own declared type, and — since #620 made such subjects lower —
    /// the union reached by walking an alias chain (<c>type Doc: DocStatus</c>),
    /// which the alias renames.
    /// </para>
    /// <para>
    /// The alias chain is walked for the non-union domain too: it resolves the
    /// declared type to its base so a subject can be recognised as Boolean
    /// (<c>type Flag: Boolean</c>, whose <c>true</c>/<c>false</c> pair genuinely
    /// closes a match) or as some other closed/open domain, where only an
    /// unguarded wildcard closes.
    /// </para>
    /// <para>
    /// There is deliberately no third, inferential source. Treating every
    /// visible union whose variants are a superset of the arm names as a
    /// candidate and closing the match if ANY is covered certifies non-total
    /// matches as total, and lets an unrelated bystander declaration change a
    /// match's diagnosis. It cannot be repaired by tightening the
    /// predicate — see the method remarks on
    /// <see cref="CheckGuardedArmTotality"/>.
    /// </para>
    /// </summary>
    private static SubjectDomain? ResolveSubjectDomain(
        MatchExpr match,
        VariantDomain? subject,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        ModuleAnalysis? analysis,
        Binding.BoundSite? binderSite)
    {
        // The binder is the owner of "what type does this expression denote
        // here" (#603): it reaches a call's declared return type, a comparison's
        // Boolean, and a `let` binding's threaded type, none of which the flat
        // root scope can see. It also peels the `.Value` unwrap the code-gen
        // rewriter inserts for a refined-alias subject.
        //
        // When a binder scope is in hand it is AUTHORITATIVE — never a first
        // attempt with the flat reader behind it. The binder DROPS a name whose
        // binding does not type (`let t = Nowhere(n)` shadowing a parameter
        // `t: Status`), and falling back would then read the shadowed outer
        // parameter and reason over a domain the subject no longer has: the
        // exact wrong-domain failure the threaded scope exists to remove. The
        // flat reader serves only the per-declaration overloads, which have no
        // binder at all.
        if (binderSite is { } site && analysis is not null)
            return DomainAtBinderSite(match.Subject, subject, symbols, analysis, site);

        var declared = ResolveSubjectTypeName(match.Subject, paramTypes, symbols);
        if (declared is null)
            return null;

        // THE UNION HALF, through the shared resolver — which continues each
        // hop in the module that DECLARED the alias. Resolving downstream hops
        // in the CONSUMER's table fails `import A.Lib { SA }` over
        // `type SA: Status` at the `Status` hop (intentionally absent
        // from the consumer), so a guarded non-total match over `SA` misses
        // TRULIC2097 — while the emitter, which resolves that same subject in
        // `A.Lib`, emits a switch that falls through and throws
        // `InvalidOperationException("Non-exhaustive match")` at run time.
        // Measured by execution, not inferred.
        if (_moduleLookup is not null && _consumingModule is not null)
        {
            // NEVER RESTART A WALK A STRONGER SCOPE ALREADY FINISHED. The scoped
            // walk sees each hop in the module that DECLARED it; the consumer's
            // table cannot. When it reports a terminal, the chain resolved and
            // simply does not end at a union — that is an ANSWER, and re-deriving
            // it below would ask a weaker scope the same question.
            //
            // Measured: `type Boolean: Integer` private to
            // a dependency, plus `type Flag: Boolean`, with `Boolean` hidden from
            // the consumer. The scoped walk correctly reaches `Integer`; a
            // restart resolves `Boolean` to the BUILT-IN, the shadowing
            // check sees the dependency's own `Boolean` and declines the lot, and
            // the subject comes back untyped. TRULIC2097 is then lost ON THE
            // PIPELINE for an open guarded numeric match, so uncovered values
            // reach the generated non-exhaustive-match throw at run time — a
            // false negative in production, strictly worse than a false positive.
            //
            // A terminal of null still means "could not follow", which declines.
            return DomainOfDeclaredType(declared, subject, symbols);
        }

        // NO MODULE SET: the consumer's table is the whole scope available, and
        // DECLINE, do not guess. A chain this path cannot follow to its end —
        // because it leaves the one module scope available here, or because it
        // cycles — leaves the subject NOT POSITIVELY TYPED, and the contract of
        // this method is to answer null there. Falling back to the name as
        // written is not the conservative direction: an
        // alias name resolves to a TypeAliasDecl, `DomainOf` returns null, and
        // the terminal below reports an OPEN non-Boolean domain, which is what
        // makes TRULIC2097 fire.
        return DomainOfDeclaredType(declared, subject, symbols);
    }

    /// <summary>
    /// The domain a subject expression denotes at a BOUND SITE — the scope,
    /// declared TypeRefs and owned type facts <see cref="Binding.BoundSites"/>
    /// threads to that position.
    /// <para>
    /// A <c>match</c> subject and a decision-table COLUMN are the same question
    /// asked at the same kind of site, so both read this one answer (#678). The
    /// binder is AUTHORITATIVE here: see <see cref="ResolveSubjectDomain"/> for
    /// why no flat-scope reader stands behind it.
    /// </para>
    /// </summary>
    private static SubjectDomain? DomainAtBinderSite(
        AstNode subject,
        VariantDomain? subjectUnion,
        SymbolTable symbols,
        ModuleAnalysis analysis,
        Binding.BoundSite site)
    {
        var node = Binding.ExpressionTypes.PeelValueAccess(subject, site.Scope, analysis);
        var bound = Binding.ExpressionTypes.ResolveBoundType(
            node, site.Scope, site.Types, site.BoundTypes, analysis);
        if (bound is not null)
            return DomainOfBoundType(bound, analysis, symbols);

        if (_moduleLookup is not null)
            return null;

        var supplied = ResolveBinderSubjectTypeName(subject, analysis, site.Scope);
        return supplied is null
            ? null
            : DomainOfDeclaredType(supplied, subjectUnion, symbols);
    }

    private static SubjectDomain? DomainOfBoundType(
        BoundType bound,
        ModuleAnalysis analysis,
        SymbolTable symbols)
    {
        var resolved = analysis.ResolveBaseType(bound);
        if (resolved is null) return null;

        switch (resolved.Base.Identity)
        {
            case BoundTypeIdentity.TypeParameter:
                return null;

            case BoundTypeIdentity.BuiltIn builtIn:
            {
                var domain = BoundVariantDomain(
                    builtIn.Name, VariantDomains.BuiltInModule, symbols);
                return domain is null
                    ? SubjectDomain.OwnedTerminal(
                        builtIn.Name,
                        terminalIsBuiltIn: true,
                        isBoolean: string.Equals(
                            builtIn.Name, "Boolean", StringComparison.Ordinal))
                    : SubjectDomain.Union(
                        domain.Name,
                        domain.EffectiveVariants.Select(v => v.Name).ToList(),
                        VariantDomains.BuiltInModule);
            }

            case BoundTypeIdentity.Declared declared:
            {
                var declaration = analysis.DeclarationOf(resolved.Base)?.Declaration;
                if (declaration is UnionDecl or ErrorDecl)
                {
                    var domain = BoundVariantDomain(declared.Name, declared.ModuleName, symbols);
                    return domain is null
                        ? null
                        : SubjectDomain.Union(
                            domain.Name,
                            domain.EffectiveVariants.Select(v => v.Name).ToList(),
                            declared.ModuleName);
                }

                return declaration is null
                    ? null
                    : SubjectDomain.OwnedTerminal(
                        declared.Name, terminalIsBuiltIn: false, isBoolean: false);
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// The domain a DECLARED TYPE NAME denotes, shared by the subject and the
    /// pattern-interior positions so both walk one alias chain.
    /// </summary>
    private static SubjectDomain? DomainOfDeclaredType(
        string declared, VariantDomain? subject, SymbolTable symbols)
    {
        if (_moduleLookup is not null && _consumingModule is not null)
        {
            var viaOwner = VariantDomains.DomainThroughAliases(
                declared, symbols, _moduleLookup, _consumingModule, out var scopedTerminal);
            if (viaOwner is not null)
            {
                return SubjectDomain.Union(
                    viaOwner.Name,
                    viaOwner.EffectiveVariants.Select(v => v.Name).ToList(),
                    viaOwner.DeclaringModule);
            }

            return scopedTerminal is not { } scoped
                ? null
                : SubjectDomain.Terminal(scoped.Name, scoped.IsBuiltIn);
        }

        var baseName = ResolveAliasChain(declared, symbols);
        if (baseName is null)
            return null;

        // Prefer the pinned subject when it names this same type: it carries the
        // EFFECTIVE error variants (extern faults, the injected InvalidState),
        // which the raw declaration does not.
        if (subject is not null && string.Equals(subject.Name, baseName, StringComparison.Ordinal))
            return SubjectDomain.Union(
                subject.Name, subject.EffectiveVariants.Select(v => v.Name).ToList(),
                subject.DeclaringModule);

        var entry = symbols.ResolveType(baseName, includeErrorTypes: true);
        if (entry is null)
            return null;

        // A union/error reached by walking an ALIAS chain is enumerated HERE,
        // through the variant-domain owner (#613) so the EFFECTIVE set — extern
        // faults, the injected InvalidState — is what closes the match. Reading
        // `ErrorDecl.Variants` raw instead would under-report the domain and
        // conclude "total" for a match that is not. This branch also serves the
        // binder-typed subjects (#603) on the no-module-set paths: a call /
        // `let` / computed subject leaves the pinned `subject` null, and the
        // entry its declared type resolves to is enumerated here rather than
        // falling through to the open-domain answer below, which would treat a
        // fully covered union match as uncloseable and manufacture a
        // non-overridable error.
        //
        // This declined until #620. The recorded reason was that an alias-typed
        // union subject did not compile at all, so the source could only ever
        // answer about code Trulic cannot emit. #620 makes every alias-typed
        // subject spelling lower and execute, which spends that justification
        // and turns the decline into a live hole: measured, the alias twin of a
        // guarded-and-open match now compiles clean and throws at run time when
        // the guard is false, while its DIRECT union twin is refused here.
        if (VariantDomains.DomainOf(entry, symbols) is { } aliasedDomain)
        {
            return SubjectDomain.Union(
                aliasedDomain.Name,
                aliasedDomain.EffectiveVariants.Select(v => v.Name).ToList(),
                aliasedDomain.DeclaringModule);
        }

        // Same provenance, read from the entry already resolved: ResolveType
        // synthesises a BuiltInMarker only when NOTHING declares the name, so a
        // shadowing declaration arrives as itself.
        return SubjectDomain.Terminal(baseName, entry.Declaration is BuiltInMarker);
    }

    /// <summary>
    /// Walks a type name through its alias chain to the base, for the paths
    /// with no module set — the standalone overloads, and the module overload
    /// called without <c>allModules</c>. Those paths hold exactly ONE symbol
    /// table, so a hop that must be resolved in some OTHER module's scope is a
    /// question they cannot answer; returns null when the chain reaches one.
    /// <para>
    /// A step that ignores the scope the owner threads it and resolves every
    /// hop in the consumer's table lets a same-named union
    /// reachable there — but not the one the chain actually renames — silently
    /// take over. That is not a spelling <c>SymbolTable</c> refuses: an
    /// intermediate module imports <c>Status</c> SELECTIVELY and does not
    /// re-export it (<c>AddImportedTypes</c> takes only the source's OWN
    /// declarations), so the consumer's unfiltered import of that module brings
    /// the alias chain and NOT its base, leaving room for an unrelated
    /// <c>Status</c> from a third module with no TRULIC2003/2082 collision to
    /// report. Measured at 2, 32, 33 and 64 hops — the divergence does not
    /// depend on chain length — with both faces live:
    /// </para>
    /// <list type="table">
    ///   <item><term>real union wider</term><description>standalone and
    ///   module-without-<c>allModules</c> stay silent while the module
    ///   pipeline reports TRULIC2097 — a MISSED refusal</description></item>
    ///   <item><term>consumer's union wider</term><description>both report
    ///   TRULIC2097 while the pipeline accepts — a FALSE, non-overridable
    ///   refusal of legal code</description></item>
    /// </list>
    /// <para>
    /// The consumer's table CAN answer a foreign hop in one case, and it is not
    /// a guess: when the entry it binds was itself DECLARED in that module. A
    /// module's own declaration wins in its own scope (an import colliding with
    /// it is refused, TRULIC2003), so the two bindings provably agree.
    /// Anything else stops the walk. Built-ins are exempt because they are not
    /// module-scoped — <c>Integer</c> denotes the same thing in every module, and
    /// treating <c>type Flag: Boolean</c> in a dependency as unfollowable would
    /// lose the Boolean-domain terminal for no benefit.
    /// </para>
    /// <para>
    /// Termination is the owner's cycle detection, with no depth cap on either
    /// side; a cycle yields null and the caller declines.
    /// </para>
    /// </summary>
    private static string? ResolveAliasChain(string typeName, SymbolTable symbols)
    {
        var step = ScopedStep<string>(symbols, (_, name) => name);
        return VariantDomains.ResolveThroughAliases<string>(
            typeName,
            consumingModule: symbols.ModuleName,
            stepAtHome: name => step(name, null),
            stepInDeclaringModule: (name, scopeModule) => step(name, scopeModule),
            out _);
    }

    /// <summary>
    /// THE ONE SCOPE-VALIDATED HOP the no-module-set paths share. Both callers
    /// hold a single symbol table, so a hop that has left the consuming module
    /// is a question about another module's scope — and this table can answer it
    /// in exactly one case, which is not a guess: when the entry it binds was
    /// itself DECLARED in that module. A module's own declaration wins in its
    /// own scope (an import colliding with it is refused, TRULIC2003), so the
    /// two bindings provably agree. Every other case stops the walk.
    /// <para>
    /// Built-ins are exempt because they are not module-scoped: <c>Integer</c>
    /// denotes the same thing everywhere, and treating <c>type Flag: Boolean</c>
    /// in a dependency as unfollowable would lose the Boolean-domain terminal
    /// for nothing.
    /// </para>
    /// <para>
    /// It is ONE method because a second copy of the rule that is a bare
    /// <c>null</c> — a decline — is safe (an
    /// under-approximation never asserts anything false) and it is not free: it
    /// silently costs the TRULIC2065 message its union name on EVERY cross-module
    /// alias, including the ordinary unfiltered import where nothing whatsoever
    /// is ambiguous. Sharing the step makes the two sites agree by construction
    /// instead of by review.
    /// </para>
    /// <param name="terminal">What a non-alias destination yields — the name for
    /// the exhaustiveness fallback, the declaration for the message walk. Null
    /// means "not a destination I want", which ends the walk with no result.</param>
    /// </summary>
    private static Func<string, string?, (T? Terminal, TypeRef? AliasBase, string? DeclaringModule)>
        ScopedStep<T>(SymbolTable symbols, Func<SymbolEntry, string, T?> terminal)
        where T : class
    {
        return (name, scopeModule) =>
        {
            var entry = symbols.ResolveType(name, includeErrorTypes: true);
            if (entry is null)
                return (null, null, null);
            if (scopeModule is not null
                && !string.Equals(entry.ModuleName, scopeModule, StringComparison.Ordinal)
                && !BuiltInSurvivesIn(scopeModule, name, entry))
            {
                return (null, null, null);
            }
            return entry.Declaration is TypeAliasDecl alias
                ? (null, alias.BaseType, entry.ModuleName)
                : (terminal(entry, name), null, null);
        };
    }

    /// <summary>
    /// Whether a BUILT-IN entry the consumer's table synthesised may be taken at
    /// face value inside <paramref name="scopeModule"/> — the one exception to
    /// the declared-there rule, and only when it is POSITIVELY established.
    /// <para>
    /// A flat exemption on the reasoning that built-ins are not module-scoped
    /// is wrong. The names are not, but the BINDINGS are: a module
    /// may declare a type with a built-in's name — measured, <c>union Boolean
    /// { Yes No }</c> passes <c>compile check</c> — and <see cref="SymbolTable"/>
    /// only falls back to the built-in for a name its own table does not hold.
    /// So a consumer that never imported the shadowing union gets the built-in,
    /// a flat exemption waves it through, and a legal union-exhaustive match over
    /// <c>type Flag: Boolean</c> takes a false, non-overridable TRULIC2097 while
    /// the module pipeline accepts it.
    /// </para>
    /// <para>
    /// A blanket decline is NOT the answer either, and the measurement is why:
    /// the pipeline falls through to this walk whenever a chain ends at a
    /// primitive (<see cref="VariantDomains.DomainThroughAliases"/> yields no
    /// domain there), so declining would silently drop the Boolean and
    /// open-primitive domain terminals for every cross-module alias IN
    /// PRODUCTION — trading a rare false positive for a broad true-negative.
    /// </para>
    /// <para>
    /// Instead the two cases are DISTINGUISHED where the evidence exists. With
    /// the module set the declaring module's own declarations and imports settle
    /// it outright. Without it — the standalone overloads and the module
    /// overload called without <c>allModules</c> — nothing here can prove either
    /// way, so it declines, and those paths lose the primitive terminal for
    /// cross-module aliases. That is a deliberate under-approximation on paths
    /// production does not take, and it keeps the fallback's output a SUBSET of
    /// the pipeline's.
    /// </para>
    /// </summary>
    private static bool BuiltInSurvivesIn(string scopeModule, string name, SymbolEntry entry) =>
        string.Equals(entry.ModuleName, VariantDomains.BuiltInModule, StringComparison.Ordinal)
        && _moduleLookup is not null
        && _moduleLookup.TryGetValue(scopeModule, out var owner)
        && !VariantDomains.BindsTypeName(owner, name, _moduleLookup);

    /// <summary>
    /// The source text of a match subject for diagnostics: a bare name
    /// (<c>n</c>), a dotted member path (<c>order.Status</c>), or — for a
    /// computed subject — the expression rendered in canonical form via
    /// <see cref="Formatting.Formatter.FormatExpression"/>, the same renderer
    /// TRULIC6001 uses for its suggested <c>check</c>. A diagnostic has to name
    /// the offending thing so the author can find it; a
    /// <c>match subject</c> placeholder names nothing.
    /// </summary>
    internal static string DescribeSubject(AstNode subject) => subject switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        // Only a path built entirely from names may be concatenated. Recursing
        // into an arbitrary object drops the parentheses its precedence needs —
        // `(x + y).Z` would render as `x + y.Z`, naming an expression the author
        // never wrote. Anything else goes to the formatter, which
        // owns precedence.
        MemberAccessExpr m when IsNamePath(m.Object) =>
            $"{DescribeSubject(m.Object)}.{m.MemberName}",
        _ => Formatting.Formatter.FormatExpression(subject),
    };

    /// <summary>
    /// Whether an expression is a path of plain names (<c>a</c>, <c>a.b.c</c>) —
    /// the only shape that can be rendered by concatenation without parentheses.
    /// </summary>
    private static bool IsNamePath(AstNode node) => node switch
    {
        IdentifierExpr => true,
        QualifiedIdentifierExpr => true,
        MemberAccessExpr m => IsNamePath(m.Object),
        _ => false,
    };

    /// <summary>
    /// The variant domain an alias chain ends at, or null when it does not end
    /// at one. The scoped walk continues each hop in the module that DECLARED
    /// the alias when a module set is in hand, exactly as
    /// <see cref="DomainOfDeclaredType"/> does; the consumer's own table is the
    /// whole scope otherwise.
    /// </summary>
    private static VariantDomain? AliasedVariantDomain(string declaredTypeName, SymbolTable symbols)
    {
        if (_moduleLookup is not null && _consumingModule is not null)
            return VariantDomains.DomainThroughAliases(
                declaredTypeName, symbols, _moduleLookup, _consumingModule);

        var baseName = ResolveAliasChain(declaredTypeName, symbols);
        return baseName is null || string.Equals(baseName, declaredTypeName, StringComparison.Ordinal)
            ? null
            : VariantDomains.DomainOf(
                symbols.ResolveType(baseName, includeErrorTypes: true), symbols);
    }

    /// <summary>
    /// Resolves the union declaration being matched using three strategies:
    /// 1. Subject is a bare identifier whose type is a function parameter of union type.
    /// 2. Arm patterns are qualified identifiers (e.g. <c>Status.Draft</c>).
    /// 3. Arm patterns are bare identifiers that are all variants of the same known union.
    /// An alias of a union resolves through strategy 1's own alias hop.
    /// </summary>
    private static VariantDomain? ResolveMatchSubject(
        MatchExpr match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols)
    {
        // Strategy 1: resolve the subject's declared type. This covers a bare
        // parameter (`s`) and, per #470, a field/member access (`h.S`): the
        // declared type of the accessed field is consulted directly rather than
        // guessing a union whose variants happen to be a superset of the arm
        // names. When the subject resolves to a known non-union type we stop
        // here — falling through to the bare-name search would invent a union
        // the author never matched on (the #470 false positive).
        var declaredTypeName = ResolveSubjectTypeName(match.Subject, paramTypes, symbols);
        if (declaredTypeName is not null)
        {
            var entry = symbols.ResolveType(declaredTypeName, includeErrorTypes: true);
            var subject = VariantDomains.DomainOf(entry, symbols);
            if (subject is not null) return subject;

            // An ALIAS renames its union, so `type Doc: DocStatus` admits
            // exactly `DocStatus`'s variants. `DomainOf` answers null for an
            // alias declaration, so the chain is walked here — the same walk
            // TRULIC2097 and TRULIC2102 take (§4.7.6's alias row).
            var viaAlias = AliasedVariantDomain(declaredTypeName, symbols);
            if (viaAlias is not null) return viaAlias;

            if (entry is not null) return null;
        }

        // Strategy 2: arm patterns are qualified (e.g. Status.Draft or Status.Draft(x))
        var qualifier = match.Arms
            .Select(a => ExtractPatternQualifier(a.Pattern))
            .FirstOrDefault(q => q is not null);

        if (qualifier is not null)
        {
            var entry = symbols.ResolveType(qualifier);
            var subject = VariantDomains.DomainOf(entry, symbols);
            if (subject is not null) return subject;
        }

        // Strategy 3: bare/call patterns with an unresolvable subject type — find
        // a union/error whose variants are a superset of the arm names. #470: this
        // must not guess when more than one union qualifies. Guessing the
        // lexicographically smallest superset attributes the match to a union the
        // author never named and reports its extra variants as uncovered (a false
        // TRULIC2030). Only resolve when exactly one union is a superset, so the
        // choice is unambiguous; otherwise leave the subject unresolved and emit
        // nothing.
        var bareNames = new HashSet<string>(
            match.Arms
                .Select(a => ExtractPatternVariantName(a.Pattern))
                .Where(n => n is not null)
                .Select(n => n!),
            StringComparer.Ordinal);

        if (bareNames.Count > 0)
        {
            VariantDomain? onlyCandidate = null;
            foreach (var entry in symbols.AllTypes)
            {
                var candidate = VariantDomains.DomainOf(entry, symbols);
                if (candidate is null)
                    continue;
                var variantNames = new HashSet<string>(
                    candidate.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal);
                if (!bareNames.IsSubsetOf(variantNames))
                    continue;

                // A second distinct superset union makes the subject ambiguous —
                // suppress rather than pick one. `AllTypes` can yield the same
                // declaration twice (bare + alias-qualified name), which must
                // dedupe rather than read as ambiguity.
                //
                // `SameAs` (declaring module + name), not a name comparison:
                // two DIFFERENT declarations sharing a simple name must count
                // as ambiguous, so the inference declines instead of silently
                // attributing the match to a union the author never named.
                //
                // Behaviour is unchanged today, and for a reason specific to
                // this loop: BOTH compared domains come from the same
                // `symbols.AllTypes` — one module's own name table — where a
                // second same-named type is refused (TRULIC2003 against a local
                // declaration, TRULIC2082 between two imports). That is NOT the
                // pattern rule's situation, where the subject arrives from
                // another module's scope through an alias and the pair really
                // can straddle two declarations. So this states the intent
                // rather than fixing a live defect.
                if (onlyCandidate is not null && !onlyCandidate.SameAs(candidate))
                    return null;
                onlyCandidate = candidate;
            }
            return onlyCandidate;
        }

        return null;
    }

    /// <summary>
    /// The subject's declared type as the BINDER reads it (#603) — the single
    /// owner of scope and expression typing, so this check inherits every
    /// subject kind <see cref="Binding.ExpressionTypes.ResolveDeclaredType"/>
    /// can answer for (parameter, field, call result, comparison, <c>let</c>
    /// binding, arm payload binding) instead of maintaining a second, narrower
    /// reader. Null when the subject does not type, and the caller then
    /// DECLINES — a null here is the binder saying "this name is not bound to a
    /// type at this position", which is an answer, not a missing one.
    /// </summary>
    private static string? ResolveBinderSubjectTypeName(
        AstNode subject,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> binderScope)
    {
        var node = Binding.ExpressionTypes.PeelValueAccess(subject, binderScope, analysis);
        return Binding.ExpressionTypes.ResolveDeclaredType(node, binderScope, analysis);
    }

    /// <summary>
    /// Resolves the declared type name of a match subject: a bare parameter
    /// (via <paramref name="paramTypes"/>) or a field/member access chain
    /// (<c>h.S</c>, <c>a.b.c</c>) resolved through the accessed shape/entity's
    /// field declarations. Returns null when the subject is neither, leaving the
    /// bare-name superset search (strategy 3) to run. See #470.
    /// </summary>
    private static string? ResolveSubjectTypeName(
        AstNode subject,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols)
    {
        switch (subject)
        {
            case IdentifierExpr id:
                return paramTypes.TryGetValue(id.Name, out var typeName) ? typeName : null;
            case MemberAccessExpr member:
            {
                var objectTypeName = ResolveSubjectTypeName(member.Object, paramTypes, symbols);
                if (objectTypeName is null)
                    return null;
                var fields = symbols.ResolveType(objectTypeName)?.Declaration switch
                {
                    ShapeDecl s => s.Fields,
                    EntityDecl e => e.Fields,
                    _ => null
                };
                return fields?.FirstOrDefault(f => f.Name == member.MemberName)?.Type.Name;
            }
            default:
                return null;
        }
    }

    private static List<MatchExpr> FindMatches(AstNode node)
    {
        var results = new List<MatchExpr>();
        CollectMatches(node, results);
        return results;
    }

    private static void CollectMatches(AstNode node, List<MatchExpr> results)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    CollectMatches(stmt, results);
                if (block.TrailingExpr is not null)
                    CollectMatches(block.TrailingExpr, results);
                break;
            case ReturnStatement ret:
                CollectMatches(ret.Value, results);
                break;
            case LetStatement let:
                CollectMatches(let.Value, results);
                break;
            case IfStatement ifs:
                CollectMatches(ifs.Condition, results);
                CollectMatches(ifs.ThenBlock, results);
                if (ifs.ElseBlock is not null)
                    CollectMatches(ifs.ElseBlock, results);
                break;
            case ExprStatement expr:
                CollectMatches(expr.Expression, results);
                break;
            case RejectStatement reject:
                CollectMatches(reject.Error, results);
                break;
            case EmitStatement emit:
                CollectMatches(emit.Event, results);
                break;
            case MatchExpr match:
                CollectMatches(match.Subject, results);
                results.Add(match);
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null)
                        CollectMatches(arm.Guard, results);
                    CollectMatches(arm.Body, results);
                }
                break;
            case CallExpr call:
                CollectMatches(call.Target, results);
                foreach (var arg in call.Arguments)
                    CollectMatches(arg, results);
                break;
            case BinaryExpr bin:
                CollectMatches(bin.Left, results);
                CollectMatches(bin.Right, results);
                break;
            case UnaryExpr un:
                CollectMatches(un.Operand, results);
                break;
            case MemberAccessExpr ma:
                CollectMatches(ma.Object, results);
                break;
            case IndexExpr idx:
                CollectMatches(idx.Collection, results);
                CollectMatches(idx.Index, results);
                break;
            case WithExpr with:
                CollectMatches(with.Base, results);
                foreach (var assignment in with.Assignments)
                    CollectMatches(assignment, results);
                break;
            case ConstructExpr cons:
                foreach (var assign in cons.Assignments)
                    CollectMatches(assign, results);
                break;
            case FieldAssignment fa:
                CollectMatches(fa.Value, results);
                break;
            case IndexedFieldAssignment ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null)
                        CollectMatches(seg.Index, results);
                CollectMatches(ifa.Value, results);
                break;
            case IfExpr ife:
                CollectMatches(ife.Condition, results);
                CollectMatches(ife.ThenBranch, results);
                CollectMatches(ife.ElseBranch, results);
                break;
            case ListExpr list:
                foreach (var el in list.Elements)
                    CollectMatches(el, results);
                break;
            case SomeExpr some:
                CollectMatches(some.Value, results);
                break;
            case RoundedDivisionExpr rd:
                CollectMatches(rd.Left, results);
                CollectMatches(rd.Right, results);
                break;
            case TableExpr table:
                foreach (var row in table.Rows)
                    CollectMatches(row, results);
                break;
            case TableRow row:
                foreach (var pattern in row.Patterns)
                    CollectMatches(pattern, results);
                CollectMatches(row.Result, results);
                break;
        }
    }

    /// <summary>
    /// The variant name a match-arm pattern CONCERNS, from the one owner
    /// (<see cref="MatchArmSubsumption.VariantName"/>). Subject resolution and
    /// payload binding need it, and a partial pattern names its variant as well
    /// as a total one does.
    /// <para>
    /// It is not an answer about COVERAGE. Ask
    /// <see cref="MatchArmSubsumption.CoveredVariants"/> for that: reading this
    /// name instead credits <c>Rect { Width: 1, Height: 1 }</c> with every
    /// <c>Rect</c>.
    /// </para>
    /// </summary>
    private static string? ExtractPatternVariantName(AstNode pattern) =>
        MatchArmSubsumption.VariantName(pattern);

    /// <summary>
    /// Extracts the qualified union name from a match arm pattern (all segments
    /// except the last, e.g. <c>Shared.Status</c> from <c>Shared.Status.Draft</c>).
    /// Handles both <c>QualifiedIdentifierExpr</c> and <c>CallExpr</c> wrapping one.
    /// </summary>
    private static string? ExtractPatternQualifier(AstNode pattern)
    {
        return pattern switch
        {
            QualifiedIdentifierExpr q when q.Parts.Count >= 2 => string.Join(".", q.Parts.Take(q.Parts.Count - 1)),
            CallExpr call => ExtractPatternQualifier(call.Target),
            ConstructExpr ctor when ctor.Type.Name.Contains('.') =>
                ctor.Type.Name.Substring(0, ctor.Type.Name.LastIndexOf('.')),
            _ => null
        };
    }

    /// <summary>The wildcard pattern <c>_</c>. Delegates to
    /// <see cref="Binding.ExpressionTypes.IsWildcard"/> so the analyzer does not
    /// carry its own spelling of it (#601).</summary>
    private static bool IsWildcard(AstNode pattern) =>
        Binding.ExpressionTypes.IsWildcard(pattern);

    /// <summary>
    /// A comparison-predicate pattern (<c>&gt; 10.kg</c>, <c>&lt;= 100.00</c>):
    /// a binary whose left operand is the synthetic <c>_</c> placeholder the
    /// parser inserts for leading-operator patterns. Shared by <c>table</c> rows
    /// and (per #289) <c>match</c> arms.
    /// </summary>
    private static bool IsComparisonPattern(AstNode pattern) =>
        ComparisonPatterns.IsLeadingOperatorPattern(pattern);

    private static bool HasComparisonPattern(MatchExpr match) =>
        match.Arms.Any(a => IsComparisonPattern(a.Pattern));

    /// <summary>
    /// Flags <c>match</c> arms that nothing can reach because an earlier arm
    /// already closed the match — the arm-level analogue of the decision-table
    /// shadowing check (TRULIC2013). The boundary is
    /// <see cref="MatchArmSubsumption.ClosingArmIndex"/>, the same owner the
    /// emitter's dead-arm drop uses, so codegen never silently deletes an arm
    /// this check leaves unflagged. A guarded arm (<c>_ when c</c> included) can
    /// fail to fire, so it never closes anything.
    /// </summary>
    private static void CheckMatchReachability(MatchExpr match, List<Diagnostic> diagnostics)
    {
        var closingIndex = MatchArmSubsumption.ClosingArmIndex(match);
        if (closingIndex < 0)
            return;

        // Name the closer the author wrote, so the warning points at what to
        // delete. A wildcard names its own arm exactly. A Boolean pair names the
        // RANGE it completes in, not the two arms: the pair need not be
        // adjacent, and guarded arms can sit between them, so `arms 1-N` is the
        // span containing the cover rather than a pointer at the two literals.
        // Naming them individually would be better and is deliberately not done
        // here — the rendered text is snapshot-locked, and moving those goldens
        // is not worth it for wording.
        var reason = IsWildcard(match.Arms[closingIndex].Pattern)
            ? $"arm {closingIndex + 1} is a wildcard (_) that matches all values"
            : $"arms 1-{closingIndex + 1} already cover both Boolean values (true and false)";

        for (var i = closingIndex + 1; i < match.Arms.Count; i++)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnreachableMatchArm,
                $"Match arm {i + 1} is unreachable because {reason}",
                DiagnosticSeverity.Warning,
                match.Arms[i].Location));
        }
    }

    /// <summary>
    /// Flags a <c>match</c> arm that names a union variant already matched by an
    /// earlier <b>unguarded</b> arm (#377, TRULIC2086) — a redundant duplicate
    /// that can never fire. Only an unguarded earlier arm subsumes, so an earlier
    /// guarded arm (which may fail to fire) never triggers the warning, and a
    /// guarded duplicate is itself exempt (two arms on the same variant with
    /// distinct guards are not redundant). Warning severity, escalatable via
    /// <c>trulic.json</c>. Literal-value subsumption is out of scope
    /// (TRULIC2087, fail-closed); this is variant-only.
    /// </summary>
    private static void CheckDuplicateVariantArms(MatchExpr match, List<Diagnostic> diagnostics)
    {
        // Variant name → index of the earliest *unguarded* total arm covering it.
        // Subsumer side: only an unguarded total variant pattern (bare variant, or
        // a destructuring whose every field binds — no literal/relational
        // sub-pattern) matches the whole variant. A guarded total arm may fail to
        // fire, so it never covers; a partial destructuring (`Rect { Width: 1 }`)
        // constrains field values, so two of them are not redundant (field-value
        // subsumption is wave-2 territory).
        //
        // Flagged side: any later arm on that variant — guarded or not — is
        // unreachable once an unguarded total arm precedes it, and is flagged.
        // This is the analyzer half of the invariant that codegen must not drop an
        // arm without a diagnostic: the emitter's dead-arm drop uses the same
        // subsumption predicate (MatchArmSubsumption).
        // Scan only the reachable prefix (up to the first unguarded wildcard):
        // arms after it are already dead (TRULIC2049) and dropped by codegen, so
        // flagging them here would double-diagnose an already-unreachable arm.
        var coveredBy = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (arm, i) in MatchArmSubsumption.ReachablePrefix(match))
        {
            if (IsWildcard(arm.Pattern))
                continue;
            var name = MatchArmSubsumption.VariantName(arm.Pattern);
            if (name is null)
                continue;

            if (coveredBy.TryGetValue(name, out var firstIndex))
            {
                var advice = arm.Guard is not null
                    // A guard on the later arm cannot rescue it while the earlier
                    // unguarded arm stands: reorder or remove.
                    ? $"Move it above arm {firstIndex + 1} if it should take precedence, or remove it."
                    : $"Remove it, or guard arm {firstIndex + 1} if the earlier match was meant to be conditional.";
                var shape = arm.Guard is not null ? "guarded arm" : "arm";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.RedundantVariantMatchArm,
                    $"Match arm {i + 1} is redundant: the unguarded arm {firstIndex + 1} already " +
                    $"matches every '{name}', so this {shape} can never be reached. {advice}",
                    DiagnosticSeverity.Warning,
                    arm.Location));
            }
            else if (MatchArmSubsumption.FullyCoveredVariant(arm) is not null)
            {
                coveredBy[name] = i;
            }
        }
    }

    /// <summary>
    /// Refuses a <c>match</c> with duplicate literal arms (#377, TRULIC2087). A
    /// later <c>Decimal</c>/<c>String</c> literal arm whose value equals an
    /// earlier <b>unguarded</b> literal arm's is the <em>same pattern</em> — the
    /// equality semantics are decided: Decimal equality is value-based and
    /// scale-insignificant (#373, <c>1.0 == 1.00</c>), String comparison is
    /// ordinal (#375) — so the duplicate arm can never match. It also lowers to
    /// a C# constant pattern Roslyn rejects as unreachable (CS8510), so the
    /// match is refused with a located diagnostic rather than emitted as
    /// uncompilable C#. Only an earlier <b>unguarded</b> literal subsumes; two
    /// guarded value-equal literals coexist (guards keep both reachable) and
    /// are exempt.
    /// </summary>
    private static void CheckLiteralPatternCollisions(MatchExpr match, List<Diagnostic> diagnostics)
    {
        // Earlier unguarded literal patterns, kept in source order so the message
        // can name the first colliding partner. Only the reachable prefix (up to
        // the first unguarded wildcard) is scanned: a collision in an
        // already-unreachable post-wildcard arm is dead (TRULIC2049) and must not
        // be escalated into a fail-closed error that blocks compilation.
        var seenUnguarded = new List<(CollidableLiteral Lit, int Index)>();
        foreach (var (arm, j) in MatchArmSubsumption.ReachablePrefix(match))
        {
            var lit = AsCollidableLiteral(arm.Pattern);
            if (lit is null)
                continue;

            var partner = seenUnguarded.FirstOrDefault(s => LiteralsCollide(s.Lit, lit));
            if (partner.Lit is not null)
            {
                var kind = lit.IsString ? "String" : "Decimal";
                var rule = lit.IsString
                    ? "String equality is ordinal"
                    : "Decimal equality is value-based and scale-insignificant";
                // Guard-aware advice, mirroring TRULIC2086: a guarded duplicate
                // is rescued by moving it above the unguarded arm (its guard
                // then takes precedence); guarding the earlier arm instead
                // would not consult the later guard first.
                var advice = arm.Guard is not null
                    ? $"Move it above arm {partner.Index + 1} if its guard should take precedence, or remove it."
                    : $"Remove the duplicate arm, make the values distinct, or guard arm {partner.Index + 1} " +
                      "if the earlier match was meant to be conditional.";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.LiteralPatternHostCollision,
                    $"Match arms {partner.Index + 1} and {j + 1} use {kind} literal patterns " +
                    $"({partner.Lit.Display} and {lit.Display}) that denote the same value: {rule}, " +
                    $"so arm {j + 1} duplicates arm {partner.Index + 1} and can never match. {advice}",
                    DiagnosticSeverity.Error,
                    arm.Location));
            }

            if (arm.Guard is null)
                seenUnguarded.Add((lit, j));
        }
    }

    /// <summary>
    /// A match-arm literal pattern that lowers to a host constant pattern and
    /// compares under the decided equality rules: a <c>String</c> (ordinal,
    /// #375) or a possibly-signed <c>Decimal</c> (value-based and
    /// scale-insignificant, #373). The sign is folded into
    /// <see cref="DecimalValue"/> so <c>-1.0</c> collides with <c>-1.00</c> but
    /// not with <c>1.0</c>. <see cref="Display"/> is the source rendering used
    /// in the diagnostic message.
    /// </summary>
    private sealed record CollidableLiteral(bool IsString, string StringValue, decimal DecimalValue, string Display);

    /// <summary>
    /// Recognises a collidable literal pattern, unwrapping a unary sign on a
    /// decimal literal (<c>-1.0</c> / <c>+1.0</c> parse as
    /// <see cref="UnaryExpr"/> over a <see cref="LiteralExpr"/>). Integer literals
    /// have decided equality (wave-2), and a sign on a non-decimal is not a
    /// collidable pattern, so both return null.
    /// </summary>
    private static CollidableLiteral? AsCollidableLiteral(AstNode pattern)
    {
        var negate = false;
        var node = pattern;
        if (node is UnaryExpr { Operator: "-" or "+" } u && u.Operand is LiteralExpr)
        {
            negate = u.Operator == "-";
            node = u.Operand;
        }

        if (node is not LiteralExpr lit)
            return null;

        switch (lit.Kind)
        {
            case LiteralKind.String when node == pattern:
                // A string literal is never signed; a `-"a"` (if it ever parsed)
                // is not a collidable constant pattern.
                return new CollidableLiteral(true, lit.RawValue, 0m,
                    $"\"{CodeGen.CommonEmitter.EscapeStringLiteral(lit.RawValue)}\"");
            case LiteralKind.Decimal
                when decimal.TryParse(lit.RawValue, System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out var d):
                return new CollidableLiteral(false, "", negate ? -d : d,
                    (negate ? "-" : "") + lit.RawValue);
            default:
                return null;
        }
    }

    /// <summary>
    /// Whether two literal patterns denote the same value under Trulic's
    /// equality rules (which the host compiler shares): value-equal
    /// (scale-insignificant, sign-folded) decimals (#373) or ordinal-equal
    /// strings (#375). Only same-kind literals can collide.
    /// </summary>
    private static bool LiteralsCollide(CollidableLiteral a, CollidableLiteral b) =>
        a.IsString == b.IsString
        && (a.IsString
            ? string.Equals(a.StringValue, b.StringValue, StringComparison.Ordinal)
            : a.DecimalValue == b.DecimalValue);

    /// <summary>
    /// Yields every <see cref="TableExpr"/> reachable from <paramref name="node"/>.
    /// Mirrors <see cref="CollectMatches"/> so both analyses reach the same
    /// positions: a decision table placed in a match-arm body or an
    /// if-expression branch must trip the TRULIC2013/2014 the identical table
    /// trips in direct return position.
    /// </summary>
    private static IEnumerable<TableExpr> FindTables(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var t in FindTables(stmt))
                        yield return t;
                if (block.TrailingExpr is not null)
                    foreach (var t in FindTables(block.TrailingExpr))
                        yield return t;
                break;
            case ReturnStatement ret:
                foreach (var t in FindTables(ret.Value))
                    yield return t;
                break;
            case LetStatement let:
                foreach (var t in FindTables(let.Value))
                    yield return t;
                break;
            case IfStatement ifs:
                foreach (var t in FindTables(ifs.Condition))
                    yield return t;
                foreach (var t in FindTables(ifs.ThenBlock))
                    yield return t;
                if (ifs.ElseBlock is not null)
                    foreach (var t in FindTables(ifs.ElseBlock))
                        yield return t;
                break;
            case ExprStatement expr:
                foreach (var t in FindTables(expr.Expression))
                    yield return t;
                break;
            case RejectStatement reject:
                foreach (var t in FindTables(reject.Error))
                    yield return t;
                break;
            case EmitStatement emit:
                foreach (var t in FindTables(emit.Event))
                    yield return t;
                break;
            case MatchExpr match:
                foreach (var t in FindTables(match.Subject))
                    yield return t;
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null)
                        foreach (var t in FindTables(arm.Guard))
                            yield return t;
                    foreach (var t in FindTables(arm.Body))
                        yield return t;
                }
                break;
            case IfExpr ife:
                foreach (var t in FindTables(ife.Condition))
                    yield return t;
                foreach (var t in FindTables(ife.ThenBranch))
                    yield return t;
                foreach (var t in FindTables(ife.ElseBranch))
                    yield return t;
                break;
            case CallExpr call:
                foreach (var t in FindTables(call.Target))
                    yield return t;
                foreach (var arg in call.Arguments)
                    foreach (var t in FindTables(arg))
                        yield return t;
                break;
            case BinaryExpr bin:
                foreach (var t in FindTables(bin.Left))
                    yield return t;
                foreach (var t in FindTables(bin.Right))
                    yield return t;
                break;
            case UnaryExpr un:
                foreach (var t in FindTables(un.Operand))
                    yield return t;
                break;
            case MemberAccessExpr ma:
                foreach (var t in FindTables(ma.Object))
                    yield return t;
                break;
            case IndexExpr idx:
                foreach (var t in FindTables(idx.Collection))
                    yield return t;
                foreach (var t in FindTables(idx.Index))
                    yield return t;
                break;
            case WithExpr with:
                foreach (var t in FindTables(with.Base))
                    yield return t;
                foreach (var assignment in with.Assignments)
                    foreach (var t in FindTables(assignment))
                        yield return t;
                break;
            case ConstructExpr cons:
                foreach (var assign in cons.Assignments)
                    foreach (var t in FindTables(assign))
                        yield return t;
                break;
            case FieldAssignment fa:
                foreach (var t in FindTables(fa.Value))
                    yield return t;
                break;
            case IndexedFieldAssignment ifa:
                foreach (var seg in ifa.Segments)
                    if (seg.Index is not null)
                        foreach (var t in FindTables(seg.Index))
                            yield return t;
                foreach (var t in FindTables(ifa.Value))
                    yield return t;
                break;
            case ListExpr list:
                foreach (var el in list.Elements)
                    foreach (var t in FindTables(el))
                        yield return t;
                break;
            case SomeExpr some:
                foreach (var t in FindTables(some.Value))
                    yield return t;
                break;
            case RoundedDivisionExpr rd:
                foreach (var t in FindTables(rd.Left))
                    yield return t;
                foreach (var t in FindTables(rd.Right))
                    yield return t;
                break;
            case TableExpr table:
                yield return table;
                // A table's result cells can themselves contain tables (e.g. a
                // nested table in a row result), so keep walking.
                foreach (var row in table.Rows)
                {
                    foreach (var pattern in row.Patterns)
                        foreach (var t in FindTables(pattern))
                            yield return t;
                    foreach (var t in FindTables(row.Result))
                        yield return t;
                }
                break;
        }
    }
}
