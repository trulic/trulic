using System.Globalization;
using System.Numerics;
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
    /// The consuming module's import bindings, built once per analysis context —
    /// the one object that answers "does this module prefix name that module",
    /// shared with <c>ForeignVariantPatternAnalyzer</c> and the emitter's
    /// re-rooting check so the three cannot disagree about a spelling.
    /// </summary>
    [ThreadStatic]
    private static ImportBindings? _importBindings;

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
        private readonly ImportBindings? _previousBindings;

        internal AliasContext(IReadOnlyDictionary<string, ModuleDecl>? lookup, string? consumingModule)
        {
            _previousLookup = _moduleLookup;
            _previousModule = _consumingModule;
            _previousBindings = _importBindings;
            _moduleLookup = lookup;
            _consumingModule = consumingModule;
            _importBindings = null;
        }

        public void Dispose()
        {
            _moduleLookup = _previousLookup;
            _consumingModule = _previousModule;
            _importBindings = _previousBindings;
        }
    }

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDecl shape, SymbolTable symbols) =>
        CheckExhaustivenessCore("shape", shape.Name, shape.Fields, shape.Transitions, symbols);

    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        EntityDecl entity, SymbolTable symbols) =>
        CheckExhaustivenessCore("entity", entity.Name, entity.Fields, entity.Transitions, symbols);

    private static List<Diagnostic> CheckExhaustivenessCore(
        string declKind,
        string declName,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        SymbolTable symbols)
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

        // Find the field the transitions block targets. #463: a missing field,
        // a non-union field, or a union reached only through an alias used to
        // silently disable the whole analysis — and codegen derives the emitted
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

        // #463: every variant an arrow names — source and target — must be
        // declared on the union. A typo used to pass check and only fail as a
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
    /// consumer's table — which is how rounds 11-12 came to print "'Archived' is
    /// a variant of 'Status', not of 'Status'". Under the shared step a foreign
    /// same-named union is refused and the message stays plain, while an alias
    /// whose base IS the declaring module's own union resolves normally.
    /// </para>
    /// <para>
    /// Round 21 passed <c>null</c> here instead, which declines on every
    /// cross-module alias. Measured (round 22), that was over-conservative in a
    /// way the reasoning missed: the collision case was checked and the ORDINARY
    /// case — an unfiltered import where the base union is plainly visible and
    /// nothing is ambiguous — was not. It cost the message its union name there
    /// too, and "which is not a union" reads as a contradiction of this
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
        FunctionDecl func, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        var scope = TypeScope(func.Params.Select(p => (p.Name, p.Type)));
        foreach (var root in FunctionCodeRoots(func))
            CollectGovernedWrites(root, scope, symbols, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// #365 for a projection's <c>init</c> block and <c>when</c> handler bodies:
    /// the implicit <c>state</c> accumulator is typed by the projection's state
    /// shape, so <c>state with { Status: … }</c> on a governed shape is flagged
    /// exactly as in a function body.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        ProjectionDecl projection, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        CollectGovernedWrites(projection.InitBlock, ProjectionTypeScope(projection, null), symbols, diagnostics);
        foreach (var handler in projection.Handlers)
            CollectGovernedWrites(handler.Body, ProjectionTypeScope(projection, handler), symbols, diagnostics);
        return diagnostics;
    }

    /// <summary>The typed value scope of a projection root: the implicit
    /// <c>state</c> accumulator, typed by the projection's state shape. A
    /// handler's event-payload binding is a variant value with no
    /// <see cref="TypeRef"/> of its own, so it stays unbound (and un-binds a
    /// colliding <c>state</c> name honestly).</summary>
    private static Dictionary<string, TypeRef> ProjectionTypeScope(ProjectionDecl projection, WhenHandler? handler)
    {
        var scope = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
        {
            ["state"] = TypeRef.Simple(projection.Name),
        };
        if (handler is not null)
            scope.Remove(handler.BindingName);
        return scope;
    }

    /// <summary>
    /// #365 for declaration-level <c>check</c> clauses (shape / entity):
    /// <paramref name="fields"/> seeds the scope so a bare field reference used
    /// as a <c>with</c> base resolves to its declared type.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        IReadOnlyList<CheckClause> checks, IReadOnlyList<FieldDecl> fields, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        var scope = TypeScope(fields.Select(f => (f.Name, f.Type)));
        foreach (var root in CheckClauseRoots(checks))
            CollectGovernedWrites(root, scope, symbols, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// #365 for a refined alias's <c>check</c> clauses — executable code roots
    /// like any other (CodeRootEnumerator's contract). The scope binds
    /// <c>value</c> to the alias's base type.
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(
        TypeAliasDecl alias, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        var scope = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
        {
            ["value"] = alias.BaseType,
        };
        foreach (var root in CheckClauseRoots(alias.Checks))
            CollectGovernedWrites(root, scope, symbols, diagnostics);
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
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(ShapeDecl shape, SymbolTable symbols) =>
        GovernedWritesForDecl(shape.Fields, shape.Checks, shape.Transitions, symbols);

    /// <summary>#365 for a whole entity — see the shape overload.</summary>
    public static IReadOnlyList<Diagnostic> CheckGovernedFieldWrites(EntityDecl entity, SymbolTable symbols) =>
        GovernedWritesForDecl(entity.Fields, entity.Checks, entity.Transitions, symbols);

    private static List<Diagnostic> GovernedWritesForDecl(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions,
        SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        var fieldScope = TypeScope(fields.Select(f => (f.Name, f.Type)));
        foreach (var root in CheckClauseRoots(checks))
            CollectGovernedWrites(root, fieldScope, symbols, diagnostics);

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
                    CollectGovernedWrites(check.Condition, scope, symbols, diagnostics);
                    CollectGovernedWrites(check.RejectsExpr, scope, symbols, diagnostics);
                }
                CollectGovernedWrites(arrow.TargetVariant, scope, symbols, diagnostics);
                foreach (var update in arrow.WithUpdates)
                    CollectGovernedWrites(update.Value, scope, symbols, diagnostics);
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
        List<Diagnostic> diagnostics)
    {
        switch (node)
        {
            case Block block:
            {
                // `let` bindings are visible to later statements of THIS block
                // only, so thread a copy.
                var blockScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal);
                foreach (var stmt in block.Statements)
                {
                    CollectGovernedWrites(stmt, blockScope, symbols, diagnostics);
                    if (stmt is LetStatement let)
                    {
                        var letType = let.TypeAnnotation
                            ?? ResolveValueType(let.Value, blockScope, symbols);
                        if (letType is not null)
                            blockScope[let.Name] = letType;
                        else
                            blockScope.Remove(let.Name);
                    }
                }
                if (block.TrailingExpr is not null)
                    CollectGovernedWrites(block.TrailingExpr, blockScope, symbols, diagnostics);
                return;
            }
            case MatchExpr match:
            {
                CollectGovernedWrites(match.Subject, scope, symbols, diagnostics);
                var subjectType = ResolveValueType(match.Subject, scope, symbols);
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
                        CollectGovernedWrites(arm.Guard, armScope, symbols, diagnostics);
                    CollectGovernedWrites(arm.Body, armScope, symbols, diagnostics);
                }
                return;
            }
            case CallExpr { Target: MemberAccessExpr member } call
                when call.Arguments.Any(a => a is LambdaExpr):
            {
                // A collection method taking a lambda: a UNARY lambda passed to
                // an element method binds its parameter to the receiver's
                // element type (`c.Items.map(o => …)` with `Items: List<Order>`
                // binds `o: Order`). A curried lambda (fold's `acc => x => …`)
                // is not element-typed and shadows instead.
                CollectGovernedWrites(member.Object, scope, symbols, diagnostics);
                var element = LambdaElementType(member, scope, symbols);
                foreach (var argument in call.Arguments)
                {
                    if (argument is LambdaExpr lambda)
                    {
                        var lambdaScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal);
                        if (element is not null && lambda.Body is not LambdaExpr)
                            lambdaScope[lambda.Parameter] = element;
                        else
                            lambdaScope.Remove(lambda.Parameter);
                        CollectGovernedWrites(lambda.Body, lambdaScope, symbols, diagnostics);
                    }
                    else
                    {
                        CollectGovernedWrites(argument, scope, symbols, diagnostics);
                    }
                }
                return;
            }
            case LambdaExpr lambda:
            {
                // A lambda outside the element-method context has no type
                // source for its parameter — shadow it honestly.
                var lambdaScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal);
                lambdaScope.Remove(lambda.Parameter);
                CollectGovernedWrites(lambda.Body, lambdaScope, symbols, diagnostics);
                return;
            }
            case WithExpr with:
            {
                var baseType = ResolveValueType(with.Base, scope, symbols);
                if (baseType is not null)
                {
                    foreach (var assignment in with.Assignments)
                        CheckGovernedAssignment(baseType.Name, assignment, symbols, diagnostics);
                }
                break; // fall through: base and assignment VALUES may nest more
            }
        }

        foreach (var child in AstWalk.Children(node))
            CollectGovernedWrites(child, scope, symbols, diagnostics);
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
        AstNode node, Dictionary<string, TypeRef> scope, SymbolTable symbols)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var bound) ? bound : null;
            case MemberAccessExpr member:
            {
                var objectType = ResolveValueType(member.Object, scope, symbols);
                return objectType is null ? null : MemberStep(objectType, member.MemberName, symbols);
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
                var collectionType = ResolveValueType(index.Collection, scope, symbols);
                return collectionType is null ? null : ElementTypeRef(collectionType);
            }
            case IfExpr ifExpr:
            {
                // Attribute only when both branches agree — a diverging branch
                // pair cannot be pinned to one declaration.
                var thenType = ResolveValueType(ifExpr.ThenBranch, scope, symbols);
                var elseType = ResolveValueType(ifExpr.ElseBranch, scope, symbols);
                return thenType is not null && elseType is not null
                    && string.Equals(thenType.Name, elseType.Name, StringComparison.Ordinal)
                    ? thenType
                    : null;
            }
            case Block { Statements.Count: 0, TrailingExpr: not null } block:
                // An if-expression branch is a statement-less block whose value
                // is its trailing expression. A block WITH statements may bind
                // lets this scope doesn't carry — leave it unresolved.
                return ResolveValueType(block.TrailingExpr, scope, symbols);
            case WithExpr with:
                return ResolveValueType(with.Base, scope, symbols);
            case ConstructExpr construct:
                return construct.Type;
            case CallExpr call:
                return CalleeReturnType(call, scope, symbols);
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
    /// Intrinsic member calls whose result type equals the receiver's type
    /// (<c>filter</c>/<c>sort</c> return the same list, <c>add</c>/<c>set</c>
    /// the same collection), so a chain like
    /// <c>Items.filter(p).map(…)</c> keeps its element type. <c>map</c> is
    /// deliberately absent — its result element is the lambda's result type,
    /// which this walk does not model (the honest residual).
    /// </summary>
    private static readonly HashSet<string> SameShapeIntrinsics =
        new(StringComparer.Ordinal) { "filter", "sort", "add", "set" };

    /// <summary>
    /// The declared return type of a user-function call — <c>MakeOrder()</c>,
    /// or <c>Shared.MakeOrder()</c> via the joined alias-qualified name the
    /// import registered — or the receiver's own type for a same-shape
    /// intrinsic chain (<c>Items.filter(p)</c>). No bare-last-segment
    /// fallback: <c>Extra.Cancelled("x")</c> is a variant construction, and
    /// falling back to a user function that happens to share the variant's
    /// name would misattribute the value's type (#365 review).
    /// </summary>
    private static TypeRef? CalleeReturnType(
        CallExpr call, Dictionary<string, TypeRef> scope, SymbolTable symbols)
    {
        switch (call.Target)
        {
            case IdentifierExpr id:
                return (symbols.ResolveFunction(id.Name)?.Declaration as FunctionDecl)?.ReturnType;
            case QualifiedIdentifierExpr q:
                return (symbols.ResolveFunction(string.Join(".", q.Parts))?.Declaration as FunctionDecl)
                    ?.ReturnType;
            case MemberAccessExpr member when SameShapeIntrinsics.Contains(member.MemberName):
                return ResolveValueType(member.Object, scope, symbols);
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

    /// <summary>
    /// Intrinsic member calls whose unary lambda argument ranges over the
    /// receiver's ELEMENT — <c>map</c>/<c>filter</c>/<c>sort</c> and the
    /// predicate quantifiers. <c>fold</c>/<c>reduce</c> take a curried
    /// accumulator lambda, which the caller already excludes (a curried
    /// lambda's body is itself a lambda).
    /// </summary>
    private static readonly HashSet<string> ElementLambdaIntrinsics =
        new(StringComparer.Ordinal)
        {
            "map", "filter", "sort", "any", "exists", "some", "all", "forall", "every",
        };

    /// <summary>
    /// The element type a unary lambda parameter binds to when passed to a
    /// collection element method — the receiver's <c>List&lt;T&gt;</c> element
    /// (or <c>Map&lt;K, V&gt;</c> value) for an
    /// <see cref="ElementLambdaIntrinsics"/> call; null for any other method
    /// or an unresolvable receiver.
    /// </summary>
    private static TypeRef? LambdaElementType(
        MemberAccessExpr member, Dictionary<string, TypeRef> scope, SymbolTable symbols)
    {
        if (!ElementLambdaIntrinsics.Contains(member.MemberName))
            return null;
        var receiver = ResolveValueType(member.Object, scope, symbols);
        return receiver is null ? null : ElementTypeRef(receiver);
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
        IReadOnlyList<(string Field, bool Indexed)> segments;
        SourceLocation location;
        switch (assignment)
        {
            case FieldAssignment fa:
                segments = fa.Path.Select(p => (p, false)).ToList();
                location = fa.Location;
                break;
            case IndexedFieldAssignment ifa:
                segments = ifa.Segments.Select(s => (s.FieldName, s.Index is not null)).ToList();
                location = ifa.Location;
                break;
            default:
                return;
        }

        var containerType = baseTypeName;
        for (var i = 0; i < segments.Count; i++)
        {
            var (field, indexed) = segments[i];
            var governed = GovernedBy(containerType, field, symbols);
            if (governed is not null)
            {
                var (declKind, declName) = governed.Value;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TransitionGovernedFieldWrite,
                    $"Field '{field}' of {declKind} '{declName}' is governed by its " +
                    $"'transitions on {field}' block and cannot be assigned in a 'with' update; " +
                    "state changes must go through a declared transition — only construction " +
                    $"('{declName} {{ … }}') may set the initial state",
                    DiagnosticSeverity.Error,
                    location));
                return; // one diagnostic per assignment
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

    /// <summary>The element type an indexed path segment steps into:
    /// <c>List&lt;T&gt;</c> → <c>T</c>, <c>Map&lt;K, V&gt;</c> → <c>V</c>.</summary>
    private static TypeRef? ElementTypeRef(TypeRef collection) => collection switch
    {
        { Name: "List", TypeArgs.Count: 1 } => collection.TypeArgs[0],
        { Name: "Map", TypeArgs.Count: 2 } => collection.TypeArgs[1],
        _ => null,
    };

    // -----------------------------------------------------------------------
    // Match expression exhaustiveness analysis
    // -----------------------------------------------------------------------

    /// <summary>
    /// Match exhaustiveness / reachability over <b>every</b> code root a module's
    /// declarations lower, enumerated by
    /// <see cref="Binding.CodeRootEnumerator"/> — the single owner of "where does
    /// executable code live, and what is in scope there". This is the entry point
    /// <c>SemanticAnalyzer</c> uses.
    /// <para>
    /// #587: the per-declaration overloads below reach function bodies +
    /// function/shape/entity <c>check</c> clauses and projection bodies, but not
    /// refined-alias checks or transition-arrow checks / target payloads /
    /// <c>with</c>-update values. A <c>match</c> with a guarded closing arm in one
    /// of those positions shipped with no diagnostic and threw at runtime exactly
    /// like the function-body case. Routing through the enumerator closes them all
    /// at once and keeps future roots covered by construction rather than by a
    /// second list of positions maintained here.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Diagnostic> CheckMatchExhaustiveness(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl>? allModules = null)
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

        var roots = Binding.CodeRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0) return diagnostics;

        // #603: the binder owns scope and typing, so the subject of a match is
        // typed by ExpressionTypes over the scope BoundSites threads (`let`
        // locals, lambda params, arm payload bindings) rather than by the flat
        // root scope this walk carries. Built once per module. Without the
        // analysis set the binder still runs, over the module alone — correct
        // but blind across the import boundary, exactly like the alias walk.
        var analysis = ModuleAnalysis.Build(module, allModules ?? [module]);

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
            var binderScopes = new Dictionary<MatchExpr, IReadOnlyDictionary<string, string>>(
                MatchReferenceComparer.Instance);
            foreach (var site in sites)
                binderScopes[(MatchExpr)site.Node] = site.Scope;

            CheckMatchesIn(sites[0].Root, root.Scope, symbols, diagnostics, analysis, binderScopes);
        }
        return diagnostics;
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
    /// function body.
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
        Dictionary<MatchExpr, IReadOnlyDictionary<string, string>>? binderScopes = null)
    {
        foreach (var match in FindMatches(root))
        {
            IReadOnlyDictionary<string, string>? binderScope = null;
            binderScopes?.TryGetValue(match, out binderScope);
            CheckMatch(match, paramTypes, symbols, diagnostics, analysis, binderScope);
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
    /// The value scope visible inside a projection handler (or its <c>init</c>
    /// block when <paramref name="handler"/> is null): the implicit <c>state</c>
    /// accumulator, typed by the projection's state shape, plus the handler's
    /// event-payload binding, typed by the event variant name.
    /// </summary>
    private static Dictionary<string, string> ProjectionScope(ProjectionDecl projection, WhenHandler? handler)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["state"] = projection.Name,
        };
        if (handler is not null)
            scope[handler.BindingName] = handler.EventVariantName;
        return scope;
    }

    /// <summary>
    /// Every per-match rule, in two layers. The inner <see cref="CheckMatchRules"/>
    /// runs the rules that each own a specific shape (comparison patterns,
    /// variant cover, guarded arms) and hands back the memoized THUNK that
    /// resolves the subject's domain; the RESIDUAL rule (TRULIC2102, #599) then
    /// fires only for a match <b>nothing above said anything about</b>. The
    /// thunk rather than the value, so a wildcard-closed match with no literal
    /// arm never pays for resolution.
    /// <para>
    /// The residual is measured, not enumerated: "did anything already report
    /// this match" is answered by comparing <c>diagnostics.Count</c> across the
    /// inner call, so a rule added later suppresses the residual without an
    /// edit here. An enumerated list of owning codes goes stale, and going
    /// stale here means double-reporting one defect in two vocabularies.
    /// </para>
    /// <para>
    /// The question is "any diagnostic", NOT "any totality diagnostic" — the
    /// reachability and collision codes suppress it too; see
    /// <see cref="CheckUnclosedOpenDomainMatch"/> for why.
    /// </para>
    /// </summary>
    private static void CheckMatch(
        MatchExpr match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis = null,
        IReadOnlyDictionary<string, string>? binderScope = null)
    {
        var diagnosticsBefore = diagnostics.Count;
        var domain = CheckMatchRules(match, paramTypes, symbols, diagnostics, analysis, binderScope);
        CheckUnclosedOpenDomainMatch(match, domain, diagnostics, diagnosticsBefore);
    }

    private static Func<SubjectDomain?> CheckMatchRules(
        MatchExpr match,
        IReadOnlyDictionary<string, string> paramTypes,
        SymbolTable symbols,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, string>? binderScope)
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
        // otherwise make every `_`-terminated match pay for that scan — a
        // compile-time regression against main, where the return came first.
        //
        // An unguarded wildcard settles both consumers without the subject: it
        // closes the match for the totality check (which returns on the arms
        // alone) and it short-circuits the TRULIC2077 variant loop below. So a
        // `_`-terminated match never pays for resolution, including the
        // idiomatic `… _ when p => …; _ => …` shape (Copilot, PR #598).
        var subject = hasUnguardedWildcard
            ? null
            : ResolveMatchSubject(match, paramTypes, symbols);

        // The subject's domain, resolved AT MOST ONCE and shared by every rule
        // below plus the residual — as a THUNK, so a rule that does not need it
        // never pays. The two consumers need it in different shapes: TRULIC2101
        // reads the terminal whether or not a wildcard closes the match
        // (`match n { true  false  _ }` is #642's repro and it HAS a wildcard),
        // while the residual needs it only on an unclosed match.
        //
        // This method returns the thunk unforced and the residual asks the
        // totality owner before forcing, so the `_`-terminated fast path holds
        // end to end. `subject` is null on that path by construction, costing
        // only the pinned-union shortcut — and the pinned union answers a
        // question (variant cover) the literal check declines on anyway.
        SubjectDomain? domain = null;
        var domainResolved = false;
        SubjectDomain? Domain()
        {
            if (!domainResolved)
            {
                domainResolved = true;
                domain = ResolveSubjectDomain(
                    match, subject, paramTypes, symbols, analysis, binderScope);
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
        // here (#598 review). Now the owner decides, and the duplicate guard
        // governs only what it actually owns.
        CheckGuardedArmTotality(match, Domain, diagnostics);

        // #642: an arm's literal pattern that cannot ever match the subject.
        // Runs on both sides of the wildcard return — the defect is the ARM's
        // type, and a catch-all does nothing to repair it.
        CheckLiteralPatternTyping(match, Domain, analysis, symbols, diagnostics);

        if (hasUnguardedWildcard)
            return Domain;

        if (subject is null) return Domain;

        // A variant is structurally covered only when at least one arm
        // names it AND that arm is unguarded. A guarded arm `Active when c`
        // may fail to fire whenever `c` is false, so it cannot stand in for
        // an exhaustive cover of `Active`. Two guarded arms for the same
        // variant whose guards are jointly total still trip TRULIC2030 —
        // the user adds an unguarded fallback or rewrites the guards into
        // an `if`/match shape that exposes the full domain. This is the
        // same trade-off the module-VC under-guards claim makes for
        // primitive subjects (integer / decimal).
        var coveredVariants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is not null) continue;
            var name = ExtractPatternVariantName(arm.Pattern);
            if (name is not null)
                coveredVariants.Add(name);
        }

        foreach (var variant in subject.EffectiveVariants)
        {
            if (!coveredVariants.Contains(variant.Name))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveVariantMatch,
                    $"Match on '{subject.Name}' does not cover variant '{variant.Name}'",
                    DiagnosticSeverity.Warning,
                    match.Location));
            }
        }

        return Domain;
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
    /// division, an un-typeable <c>let</c> initializer, a lambda parameter.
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
    /// chosen (#598 review, #603).
    /// </para>
    /// <para>
    /// The residual gap is narrower but real: a genuinely non-total match whose
    /// subject STILL will not type — a generic-returning call, a division, a
    /// lambda parameter — goes undiagnosed and throws at run time, exactly as
    /// before #587. It stays skipped rather than guessed at.
    /// </para>
    /// <para>
    /// Reaches every position <see cref="Binding.CodeRootEnumerator"/> enumerates.
    /// <c>verify</c> block bodies are NOT among them, so a guarded closing arm
    /// inside a verify row still passes <c>compile check</c> and surfaces only as
    /// an <c>Unverified</c> row at run time — #587's reported symptom, tracked
    /// separately as #600 because adding that root moves VC enumeration for every
    /// consumer of the enumerator, not just this check.
    /// </para>
    /// </summary>
    private static void CheckGuardedArmTotality(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        List<Diagnostic> diagnostics)
    {
        // Every arm, not ReachablePrefix: the prefix boundary is an unguarded
        // wildcard, and that same wildcard closes the match, so the owner below
        // has already returned true before any arm past it could matter. Walking
        // the prefix here would be dead logic dressed as caution (#598 review).
        var guardedArms = match.Arms
            .Select((arm, index) => (Arm: arm, Index: index))
            .Where(a => a.Arm.Guard is not null)
            .ToList();
        if (guardedArms.Count == 0)
            return;

        // An unguarded `_` closes the match whatever the subject's domain is, so
        // ask the owner before paying for domain resolution. This keeps the
        // owner authoritative — its `_` closer is what decides, and is now the
        // branch that short-circuits — while skipping a resolution whose answer
        // cannot change the outcome (Copilot, PR #598).
        if (MatchArmSubsumption.ClosedByUnguardedArms(match, null, subjectIsBoolean: false))
            return;

        // The subject must be POSITIVELY typed. When it is not, there is no
        // sound answer available and the check is skipped entirely — see the
        // remarks on this method.
        var domain = resolveDomain();
        if (domain is null)
            return;

        if (MatchArmSubsumption.ClosedByUnguardedArms(
                match, domain.VariantNames, domain.IsBoolean))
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
    /// #642: emits TRULIC2101 for a match arm whose literal pattern can never
    /// match the subject — <c>match n { true =&gt; … }</c> over an
    /// <c>Integer</c>, or <c>256</c> over a <c>Byte</c>. Without it the program
    /// passes <c>compile check</c> and fails as a Roslyn conversion error over
    /// generated C#.
    /// <para>
    /// Two questions, asked in order. CLASS: both sides reduce to a
    /// <c>ScalarClass</c> through the dogfooded <c>MatchPatternPolicy</c> table,
    /// which answers <c>Undetermined</c> whenever either side is outside its
    /// vocabulary — so widening that vocabulary can only turn a decline into an
    /// answer, never flip one. REPRESENTABILITY: when the classes agree, the
    /// subject's host type may still not hold the value, which is a separate
    /// question and gets a separate answer rather than per-width scalar classes
    /// (<see cref="LiteralOutsideHostRange"/>).
    /// </para>
    /// <para>
    /// Both sides are DETERMINED: the subject contributes the terminal its alias
    /// chain ends at, the arm its lexed <see cref="LiteralKind"/>. An untypable
    /// subject is skipped, never guessed at.
    /// </para>
    /// <para>
    /// The <c>Opaque</c> domains (<c>Date</c>, <c>Time</c>, <c>DateTime</c>,
    /// <c>Uuid</c>, <c>Bytes</c>) are HANDLED, not declined:
    /// every classified literal over one is refused, with advice naming a guard
    /// or a wildcard rather than a literal type the language cannot spell — the
    /// two remedies measured to compile for such a subject.
    /// What is declined is a union-typed subject and the built-in names with no
    /// scalar ABI row; the policy table states each decline and its reason.
    /// </para>
    /// <para>
    /// SCOPE IS THE EMISSION BOUNDARY — the arms
    /// <see cref="MatchArmSubsumption.LiveArms"/> keeps, not the diagnostic
    /// boundary <see cref="MatchArmSubsumption.ReachablePrefix"/>. This code
    /// replaces a Roslyn error over an emitted <c>case</c> label, so an arm
    /// codegen drops has no error to replace and refusing it would spend a
    /// non-overridable error on a pattern the output does not contain. The two
    /// boundaries differ: the emitter also drops past the Boolean closer and
    /// past a covered variant, which <c>ReachablePrefix</c> does not.
    /// Pinned by <c>ValueMatchExhaustivenessTests.DeadArm_IsNotTypeChecked</c>
    /// and the dead-arm axis of <c>LiteralPatternTypingGridTests</c>.
    /// </para>
    /// </summary>
    private static void CheckLiteralPatternTyping(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        ModuleAnalysis? analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics)
    {
        // Asked before the domain resolves, so a `_`-terminated variant match
        // pays nothing. Over ALL arms rather than the live ones: the live set
        // needs the subject's Boolean answer, which resolution is what produces,
        // so narrowing here would spend the fast path to save it.
        var anyLiteral = false;
        for (var i = 0; i < match.Arms.Count && !anyLiteral; i++)
            anyLiteral = PatternCarriesALiteral(match.Arms[i].Pattern);
        if (!anyLiteral)
            return;

        var domain = resolveDomain();
        var subjectText = DescribeSubject(match.Subject);

        // The arms codegen retains. The subject's typing is handed to the owner
        // rather than left to the rewriter's annotation, which this entry point
        // runs before — otherwise the two entry points disagree about the
        // Boolean closer and this one reports an arm the emitter drops.
        foreach (var (arm, i) in MatchArmSubsumption.LiveArms(
                     match, domain?.IsBoolean ?? false))
        {
            var sites = new List<(AstNode Node, SubjectDomain? Domain, string? Describes)>();
            CollectLiteralSites(arm.Pattern, domain, null, analysis, symbols, sites);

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
                // The classes agree; the subject's host type may still not hold
                // the value. Same claim, same code: the arm can never match.
                if (fit is MatchPatternPolicy.LiteralPatternFit.Variants.Compatible
                    && LiteralOutsideHostRange(terminal, node, out var range))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.LiteralPatternTypeMismatch,
                        $"Match arm {i + 1} uses a literal outside the range of " +
                        $"'{describes ?? subjectText}', which has type {terminal} and holds " +
                        $"{range} — the arm can never match. " +
                        "Use a value in range, a comparison pattern, or a wildcard (_).",
                        DiagnosticSeverity.Error,
                        node.Location));
                }
                continue;
            }

            // The advice depends on the DOMAIN, not just the mismatch, and each
            // branch names only remedies MEASURED to compile for that domain.
            // An Opaque terminal has no literal spelling, so "use a literal of
            // type Date" is advice the language cannot follow — and a
            // comparison pattern is advice the EMITTER cannot follow: every
            // relational form over an Opaque subject lowers to a relational C#
            // pattern against a non-primitive and is CS9135, with or without a
            // closing wildcard. What compiles is a guard, which discriminates
            // through ordinary expression code, and a wildcard, which closes.
            // Destructuring compiles too and is deliberately NOT advised: it
            // only works through the unchecked built-in member access recorded
            // on #680, so advising it would spend a non-overridable error's
            // advice on an open gap.
            var advice = siteClass is MatchPatternPolicy.ScalarClass.Variants.Opaque
                ? $"{terminal} has no literal spelling — use a guard (_ when …) or a wildcard (_)."
                : $"Use a literal of type {terminal}, a comparison pattern, or a wildcard (_).";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.LiteralPatternTypeMismatch,
                $"Match arm {i + 1} uses a {kind} literal pattern, but " +
                $"'{describes ?? subjectText}' has type {terminal} — the arm can never " +
                $"match. {advice}",
                DiagnosticSeverity.Error,
                node.Location));
            }
        }
    }

    /// <summary>
    /// The subject's terminal type name together with the scalar class it
    /// denotes, or a null class when there is no terminal to read at all (the
    /// subject is a union, or did not positively type).
    /// <para>
    /// It makes NO decline of its own — <c>Unclassified</c> is returned as an
    /// answer, and each consumer asks the dogfooded policy what to do with it:
    /// <c>ClassifyLiteralPattern</c> yields <c>Undetermined</c>,
    /// <c>ClosableByWildcard</c> yields <c>false</c>. One owner per decline: a
    /// duplicate guard here masks both policy rows, and a masked row is an
    /// unpinned one.
    /// </para>
    /// <para>
    /// SHADOWING SPLITS INTO TWO SHAPES and only one needs the decline. An
    /// ALIAS over a built-in (<c>type Boolean: Integer</c>, #661) has a chain,
    /// walked to a terminal that really is the built-in, so classifying that
    /// terminal is correct. A NON-ALIAS declaration
    /// (<c>shape Money { X: Integer }</c>) has no chain — the declared name IS
    /// the terminal — so the spelling alone would read as the built-in and give
    /// a shape a scalar class. Asking that question of the SPELLING cannot
    /// separate the two, because both spell the same; asking the RESOLVER can.
    /// Pinned by <c>ValueMatchExhaustivenessTests.UserDeclarationShadowingABuiltIn_Declines</c>
    /// and <c>AliasOverABuiltIn_IsStillTypedByItsTerminal</c>.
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
    /// Whether any position in this pattern carries a literal — the cheap
    /// pre-scan, over the same shapes <see cref="CollectLiteralSites"/> descends
    /// into, so the fast path and the report can never disagree about whether
    /// there is anything to check.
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
    /// occupies. A literal is not only a top-level arm pattern: a destructuring
    /// arm carries one per payload field (<c>V { N: true }</c>,
    /// <c>V(true)</c>), nests (<c>V { N: Inner { M: true } }</c>), and a
    /// comparison pattern carries one as its operand. The emitter lowers all of
    /// them to constant patterns, so all of them are the conversion error this
    /// rule replaces.
    /// <para>
    /// Position types are READ from the binder's indexes, never re-derived from
    /// the pattern's shape, and WHICH index is chosen by the matched value's
    /// identity rather than by an order — see
    /// <see cref="NamedPositionType"/>. The domain threaded through the
    /// recursion is that identity, so a nested position is decided by the type
    /// of the value it destructures, not by the outermost subject. A position
    /// whose type the indexes cannot answer descends with a null domain, which
    /// <see cref="ScalarTerminal"/> turns into a decline, so an unresolvable
    /// field costs a diagnostic rather than producing a guess.
    /// </para>
    /// <para>
    /// A comparison operand takes the SUBJECT's domain: it is compared against
    /// the subject, not against a field.
    /// </para>
    /// <para>
    /// The position's declared type is resolved THROUGH its alias chain, which
    /// is what the language means and not what the emitter currently lowers: a
    /// refined alias keeps its wrapper at a subpattern position, so a
    /// class-matching literal there is CS9135 (#679, with
    /// <c>probes/679-alias-typed-subpattern</c>). Refusing those arms is not
    /// this rule's to do — measured by execution, the same literal matches the
    /// same alias at the SUBJECT position, so the claim "the arm can never
    /// match" would be false. The alias axis of
    /// <c>LiteralPatternTypingGridTests</c> carries the exemption, scoped to
    /// that one Roslyn code so it expires when the emitter unwraps.
    /// </para>
    /// <para>
    /// Decision-table rows are NOT here. <c>table (n) { (true) =&gt; … }</c> is a
    /// different construct with its own column resolution
    /// (<c>DecisionTableGenerator.ResolveColumn</c>), and this rule is a
    /// <c>match</c> rule. The same three sub-cases are open there and tracked as
    /// #678, with <c>probes/678-table-cell-literal-typing</c>.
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
        if (LiteralPatternKind(pattern) is not null)
        {
            sites.Add((pattern, domain, describes));
            return;
        }

        switch (pattern)
        {
            case BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } cmp:
                CollectLiteralSites(cmp.Right, domain, describes, analysis, symbols, sites);
                return;

            case CallExpr call:
            {
                var (_, head) = QualifiedVariant(call.Target);
                var owner = PositionOwner(domain, call, head, analysis);
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var declared = owner is { } o
                        ? PositionalPayloadType(o, head, i, analysis!)
                        : null;
                    CollectLiteralSites(
                        call.Arguments[i],
                        PositionDomain(owner, declared, symbols),
                        declared is null ? null : $"{head}({i + 1})",
                        analysis, symbols, sites);
                }
                return;
            }

            case ConstructExpr ctor:
            {
                var (_, head) = QualifiedVariant(ctor.Type.Name);
                var owner = PositionOwner(domain, ctor, head, analysis);
                foreach (var assignment in ctor.Assignments)
                {
                    // A destructuring field is a single-segment path; a longer
                    // one is not a payload position this rule can read.
                    if (assignment is not FieldAssignment field || field.Path.Count != 1)
                        continue;

                    var declared = owner is { } o
                        ? NamedPositionType(o, head, field.Path[0], analysis!)
                        : null;
                    CollectLiteralSites(
                        field.Value,
                        PositionDomain(owner, declared, symbols),
                        declared is null ? null : $"{head}.{field.Path[0]}",
                        analysis, symbols, sites);
                }
                return;
            }
        }
    }

    /// <summary>
    /// The domain a position denotes, or null when any of
    /// <see cref="PositionOwner"/>'s conditions failed, the index had no answer,
    /// or the type name does not mean the same thing in both scopes — each of
    /// which declines rather than guessing.
    /// </summary>
    private static SubjectDomain? PositionDomain(
        (string Owner, bool IsUnion)? owner, string? declared, SymbolTable symbols) =>
        owner is not { } o || declared is null || !ResolvesTheSameInBothScopes(o.Owner, declared)
            ? null
            : DomainOfDeclaredType(declared, subject: null, symbols);

    /// <summary>
    /// The type owner a destructuring position belongs to, or null when the rule
    /// must decline — the ONE place the four preconditions on typing a
    /// subpattern position are asked, so no caller can satisfy three of them.
    /// <para>
    /// A subpattern position is typed only when all four hold:
    /// </para>
    /// <list type="number">
    ///   <item><description><b>Owner.</b> The matched value's identity is
    ///     positively resolved AND names its type — the union's own name, not
    ///     just its variant set. Two unions may declare the same variant name
    ///     with different payloads, so the extension does not identify the
    ///     declaration.</description></item>
    ///   <item><description><b>Head.</b> The pattern head positively agrees with
    ///     that identity, COMPLETE owner included: a variant of the owning union
    ///     or the aggregate itself, under an owner segment and a module prefix
    ///     that both name that same declaration. A head that disagrees cannot
    ///     match the subject at all, so typing its field against the subject's
    ///     reports the LITERAL as the reason an arm fails when the reason is the
    ///     head.</description></item>
    ///   <item><description><b>Key.</b> The lookup is owner-qualified, so an
    ///     ambiguity-poisoned bare key is never consulted. A poisoned key is not
    ///     an answer.</description></item>
    ///   <item><description><b>Scope.</b> The position's declared type resolves
    ///     to the same declaration from the owner's declaring module and from
    ///     the consuming one — see <see cref="ResolvesTheSameInBothScopes"/>.
    ///     </description></item>
    /// </list>
    /// <para>
    /// Anything short of all four declines. That direction is not a preference:
    /// a decline costs a true positive, while a positive answer here can be
    /// false, and this code is a non-overridable error. The coverage the
    /// conditions give up is real and is tracked as #680. Pinned by the owner,
    /// spelling and scope axes of <c>LiteralPatternTypingGridTests</c> and by
    /// <c>ValueMatchExhaustivenessTests</c>' decline tests.
    /// </para>
    /// </summary>
    private static (string Owner, bool IsUnion)? PositionOwner(
        SubjectDomain? matched, AstNode pattern, string? head, ModuleAnalysis? analysis)
    {
        if (analysis is null || head is null)
            return null;

        if (matched?.VariantNames is not null)
        {
            // Owner. An alias over a union reports the UNION's name, so the
            // index is keyed by the declaration rather than by the spelling.
            if (matched.UnionName is not { } union)
                return null;

            // Head, and the owner is the COMPLETE one — module prefix included.
            // An owner segment naming another union does not agree, and neither
            // does a prefix naming another module: `Gamma.Other.Ev.Started` and
            // a local `Ev.Started` agree on every segment but the prefix, while
            // naming different declarations with different payload types.
            //
            // Both halves are asked of the shared readers rather than re-split
            // here: `PatternUnionOwner` / `PatternOwnerPrefix` decompose the
            // spelling, and `ImportBindings.PrefixNames` decides whether the
            // prefix names the module that DECLARED the union — the same object
            // the foreign-variant rule and the emitter's re-rooting check ask,
            // so the three cannot disagree about a spelling. A prefix that binds
            // nothing is refused there, which is the answer this rule wants.
            //
            // The union's own membership is not asked separately: the
            // owner-qualified lookups read the SAME (union, variant) index, so a
            // head this union does not declare already has no answer there.
            var spelledOwner = Binding.ExpressionTypes.PatternUnionOwner(pattern);
            if (spelledOwner is not null
                && !string.Equals(spelledOwner, union, StringComparison.Ordinal))
            {
                return null;
            }

            return Bindings()?.PrefixNames(
                       Binding.ExpressionTypes.PatternOwnerPrefix(pattern),
                       union,
                       matched.UnionDeclaringModule) is false
                ? null
                : (union, true);
        }

        // An aggregate value: the head names the aggregate itself, and the
        // identity is the RESOLVED terminal so an alias-typed subject reads its
        // base's members.
        //
        // A QUALIFIED aggregate head declines outright. `PatternOwnerPrefix`
        // decomposes the union shape `Prefix.Owner.Variant`, so asking it about
        // `Gamma.Other.S` — where the whole prefix is the module and `S` is the
        // type — would split in the wrong place, and splitting it here instead
        // is the hand-rolled comparison the shared reader exists to prevent.
        // Only a bare head is positively determined, and the qualified spellings
        // measured are Roslyn errors about the HEAD (CS8121, CS0246), never
        // about the literal.
        return matched?.TerminalTypeName is { } aggregate
               && HeadIsBare(pattern)
               && string.Equals(head, aggregate, StringComparison.Ordinal)
            ? (aggregate, false)
            : null;
    }

    /// <summary>Whether a destructuring pattern's head is a single segment —
    /// the only spelling for which an aggregate owner is positively
    /// determined.</summary>
    private static bool HeadIsBare(AstNode pattern) => pattern switch
    {
        CallExpr { Target: { } target } => HeadIsBare(target),
        ConstructExpr ctor => !ctor.Type.Name.Contains('.'),
        QualifiedIdentifierExpr q => q.Parts.Count <= 1,
        _ => true,
    };

    /// <summary>The consuming module's import bindings, built once per analysis
    /// context. Null off the module path, where there are no imports to
    /// contradict a prefix and every prefix is therefore accepted.</summary>
    private static ImportBindings? Bindings()
    {
        if (_importBindings is not null)
            return _importBindings;
        if (_moduleLookup is null || _consumingModule is null
            || !_moduleLookup.TryGetValue(_consumingModule, out var consumer))
        {
            return null;
        }
        return _importBindings = ImportBindings.For(consumer, _moduleLookup);
    }

    /// <summary>
    /// The declared type of a NAMED destructuring position — <c>V { N: … }</c> —
    /// read from the index <paramref name="owner"/> identifies, owner-qualified
    /// so a bare key two declarations poison is never consulted.
    /// </summary>
    private static string? NamedPositionType(
        (string Owner, bool IsUnion) owner, string? head, string field, ModuleAnalysis analysis) =>
        owner.IsUnion
            ? analysis.VariantNamedFieldTypeName(owner.Owner, head!, field)
            : analysis.MemberDeclaredTypeName(owner.Owner, field);

    /// <summary>
    /// The declared type of a POSITIONAL destructuring position — <c>V(…)</c>.
    /// Only a union value carries positional payloads.
    /// </summary>
    private static string? PositionalPayloadType(
        (string Owner, bool IsUnion) owner, string? head, int index, ModuleAnalysis analysis) =>
        owner.IsUnion
            ? analysis.VariantPayloadTypeName(owner.Owner, head!, index)
            : null;

    /// <summary>
    /// Whether <paramref name="typeName"/> names the same declaration in the
    /// module that declared <paramref name="ownerTypeName"/> and in the module
    /// being analysed — the scope condition.
    /// <para>
    /// A payload's declared type is a name the LIBRARY author wrote, in the
    /// library's scope, and resolving it in the consumer's asks a different
    /// module what it means: a library-private <c>type Count: Integer</c> under a consumer
    /// that declares its own <c>type Count: String</c> would make
    /// <c>V { N: 1 }</c> — a legal program — report TRULIC2101, a
    /// non-overridable error, from a declaration in a different module. The same
    /// name merely absent from the consumer costs only a decline.
    /// </para>
    /// <para>
    /// Both sides come from one body (<c>VariantDomains.TypeDeclaringModule</c>,
    /// which honours selective import lists), so the two scopes cannot disagree
    /// about what "declares" means. A built-in binds in neither and agrees
    /// trivially, which is why the common case pays nothing.
    /// </para>
    /// </summary>
    private static bool ResolvesTheSameInBothScopes(string ownerTypeName, string typeName)
    {
        if (_moduleLookup is null || _consumingModule is null
            || !_moduleLookup.TryGetValue(_consumingModule, out var consumer))
        {
            // No module set: the consumer's table is the whole scope available
            // here, so there is no second scope for it to disagree with.
            return true;
        }

        // Where the owner is declared is where its fields' type names were
        // written. A scope that binds no such owner cannot be asked.
        var declaringOwner = VariantDomains.TypeDeclaringModule(
            consumer, ownerTypeName, _moduleLookup);
        if (declaringOwner is null)
            return true;

        return ReferenceEquals(
            VariantDomains.TypeDeclaringModule(declaringOwner, typeName, _moduleLookup),
            VariantDomains.TypeDeclaringModule(consumer, typeName, _moduleLookup));
    }

    /// <summary>The domain a payload or member position denotes, or null when
    /// its declared type could not be read — which declines rather than
    /// guesses.</summary>
    private static SubjectDomain? DomainOfPosition(string? declared, SymbolTable symbols) =>
        declared is null ? null : DomainOfDeclaredType(declared, subject: null, symbols);

    /// <summary>
    /// The qualifier and variant a destructuring pattern's head names — the
    /// qualifier being whatever the author wrote before the final segment, or
    /// null for a bare head.
    /// <para>
    /// TWO SPELLINGS REACH HERE and both must be read. The rewriter writes
    /// <c>Union.Variants.Variant</c>, but this analyzer runs BEFORE the
    /// rewriter, so the ordinary spelling is the author's own
    /// <c>Union.Variant</c>. Reading only the three-segment form left a foreign
    /// qualifier invisible: <c>A.V { N: true }</c> over a <c>B</c> subject was
    /// typed as <c>B.V</c> and reported the literal, when the pattern names a
    /// variant of a union the subject is not (measured: CS0426, and TRULIC2098
    /// already owns it).
    /// </para>
    /// <para>
    /// The qualifier is used only to ask whether the head AGREES with the
    /// subject's identity, never to key a lookup — so reading one where the
    /// author meant a module prefix costs a decline, not a wrong answer.
    /// </para>
    /// </summary>
    private static (string? Owner, string? Variant) QualifiedVariant(AstNode target) =>
        target switch
        {
            IdentifierExpr id when id.Name != "_" => (null, id.Name),
            QualifiedIdentifierExpr q when q.Parts.Count >= 1 => QualifiedVariant(q.Parts),
            CallExpr call => QualifiedVariant(call.Target),
            _ => (null, null),
        };

    private static (string? Owner, string? Variant) QualifiedVariant(string dotted) =>
        QualifiedVariant(dotted.Split('.'));

    private static (string? Owner, string? Variant) QualifiedVariant(IReadOnlyList<string> parts)
    {
        if (parts.Count == 0)
            return (null, null);

        var variant = parts[parts.Count - 1];
        if (parts.Count == 1)
            return (null, (string?)variant);

        // The rewriter's `Union.Variants.Variant` puts the owner one further
        // back; every other spelling has it immediately before the variant.
        var previous = parts[parts.Count - 2];
        return string.Equals(previous, "Variants", StringComparison.Ordinal)
            ? (parts.Count >= 3 ? (string?)parts[parts.Count - 3] : null, (string?)variant)
            : ((string?)previous, (string?)variant);
    }

    /// <summary>
    /// Whether the subject's host type cannot hold this literal's value, with
    /// the range for the message. False when the terminal has no bounded host
    /// type, when the pattern is not a numeric literal, or when the value fits.
    /// <para>
    /// Both sides are READ. The host type comes from the dogfooded ABI table
    /// (<c>TypeMappingPolicy.CsType</c>, the single owner of what a Trulic
    /// scalar lowers to) and the limits from that CLR type itself, so there is
    /// no second name list to drift from <c>ClassOfType</c>'s;
    /// <c>BuiltInScalarClassTests</c> asserts the two agree on which built-ins
    /// are numeric.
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
                // The sign is not passed on: decimal's range is symmetric, so it
                // cannot change representability. It is load-bearing only on
                // the integral branch, whose bounds are not (long.MinValue has
                // no positive twin).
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

    /// <summary>
    /// The integer a decimal or hexadecimal literal spelling denotes, or null
    /// when the kind is neither. Digit separators are the lexer's to remove and
    /// it removes them, so no spelling reaching here carries one.
    /// </summary>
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
    /// The <see cref="LiteralKind"/> a match-arm pattern is a literal of, or
    /// null when the pattern is not a literal. The sign is folded exactly as
    /// <see cref="AsCollidableLiteral"/> folds it, so <c>-1</c> is an Integer
    /// pattern and not an un-analysable unary expression.
    /// </summary>
    private static LiteralKind? LiteralPatternKind(AstNode pattern)
    {
        var node = pattern;
        if (node is UnaryExpr { Operator: "-" or "+" } u && u.Operand is LiteralExpr)
            node = u.Operand;
        return node is LiteralExpr lit ? lit.Kind : null;
    }

    /// <summary>
    /// #599: emits TRULIC2102 for a <c>match</c> that nothing closes and that no
    /// other rule already reported — an unguarded literal match over an open
    /// domain (<c>match n { 1 =&gt; …  2 =&gt; … }</c>) being the reported shape,
    /// and a Boolean subject missing one of its two values being the other.
    /// Both reach the fallback <c>ExpressionEmitter</c> synthesises and throw
    /// <c>InvalidOperationException("Non-exhaustive match")</c> at run time.
    /// <para>
    /// WARNING, band-2 OVERRIDABLE, deliberately mirroring TRULIC2030 rather
    /// than TRULIC2097: an author may know the domain is narrowed by an upstream
    /// <c>check</c>, and Trulic has no way to express that, so the required
    /// <c>_</c> arm would be genuinely dead code. A hard error would refuse such
    /// a program unsuppressably. TRULIC2030 already made this exact call for the
    /// comparison-pattern half of the same question (#599).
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
    /// "Any diagnostic" is WIDER than the totality rules, deliberately: the
    /// reachability and collision codes suppress it too. An arm set with a dead
    /// arm (TRULIC2049), a duplicate variant (TRULIC2086) or colliding literals
    /// (TRULIC2087) is one the author must edit anyway, and the edit may close
    /// the match — stacking a totality warning on top reports one repair as two
    /// defects. Pinned by
    /// <c>ValueMatchExhaustivenessTests.AReachabilityOrCollisionCode_AlsoSuppressesTheResidual</c>.
    /// </para>
    /// <para>
    /// SCOPE is the same positive typing TRULIC2097 requires: a subject the
    /// binder cannot type is skipped entirely. The residual gap is a genuinely
    /// non-total match whose subject will not type — a generic-returning call, a
    /// lambda parameter — which still throws at run time.
    /// </para>
    /// </summary>
    private static void CheckUnclosedOpenDomainMatch(
        MatchExpr match,
        Func<SubjectDomain?> resolveDomain,
        List<Diagnostic> diagnostics,
        int diagnosticsBefore)
    {
        // Another rule already spoke for this match. Includes the reachability
        // and collision codes deliberately: an arm set with a dead or colliding
        // arm is one the author must edit anyway, and stacking a totality
        // warning on top reports one edit as two defects.
        if (diagnostics.Count != diagnosticsBefore)
            return;

        // An unguarded `_` closes the match whatever the subject's domain is, so
        // ask the owner BEFORE paying for resolution — the same shortcut
        // CheckGuardedArmTotality takes, and sound for the same reason: the
        // owner's answer is monotone in what it is told, so withholding the
        // domain can only turn a `true` into a `false`, never the reverse.
        if (MatchArmSubsumption.ClosedByUnguardedArms(match, null, subjectIsBoolean: false))
            return;

        var domain = resolveDomain();
        if (domain is null)
            return;

        // The domain must be a SCALAR one this rule owns. A union is
        // TRULIC2077's; a generic instantiation is nobody's, and `Option<T>` is
        // the measured case — `match n { Some(b)  None }` is closed by arms this
        // rule cannot read, and calling it "specific values of Option" was a
        // wrong positive (probes/637-option-subject-match).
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
    /// populated: <paramref name="VariantNames"/> for a union (or an alias over
    /// one), <paramref name="TerminalTypeName"/> for everything else — the name
    /// the alias chain ends at (<c>Integer</c>, <c>String</c>, <c>Boolean</c>,
    /// …). <paramref name="IsBoolean"/> is a derived convenience over the
    /// terminal, kept because <see cref="MatchArmSubsumption.ClosedByUnguardedArms"/>
    /// takes it as its own parameter.
    /// <para>
    /// The terminal is carried rather than collapsed to a bool because two
    /// consumers need the NAME, not just "is it Boolean": the literal-pattern
    /// type check (TRULIC2101) compares it against each arm's literal kind, and
    /// the open-domain totality warning (TRULIC2102) prints it. Collapsing it
    /// was what made both questions unanswerable at this seam.
    /// </para>
    /// <para>
    /// <paramref name="TerminalIsBuiltIn"/> travels beside the name because the
    /// name alone is a SPELLING and both consumers read it as an identity. Only
    /// the resolver can tell them apart: a declaration shadows a same-named
    /// built-in, and in a foreign scope the answer belongs to that module.
    /// </para>
    /// <para>
    /// <paramref name="IsBoolean"/> is deliberately NOT gated on it. It feeds
    /// only <see cref="MatchArmSubsumption.ClosedByUnguardedArms"/>, so gating
    /// it would stop <c>shape Boolean</c>'s <c>true</c>/<c>false</c> arms
    /// closing a match and fire TRULIC2097 — a non-overridable error — on a
    /// program that already cannot compile (#661). Ungated it is a false
    /// negative on that same program, which is the cheaper way to be wrong.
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
        /// <summary>The non-union domain. <paramref name="terminalIsBuiltIn"/>
        /// is the resolver's answer, never re-derived from the spelling.</summary>
        public static SubjectDomain Terminal(string? terminalTypeName, bool terminalIsBuiltIn) =>
            new(VariantNames: null,
                IsBoolean: string.Equals(terminalTypeName, "Boolean", StringComparison.Ordinal),
                TerminalTypeName: terminalTypeName,
                TerminalIsBuiltIn: terminalIsBuiltIn);

        /// <summary>
        /// A union (or alias-over-union) domain. <paramref name="unionName"/> is
        /// the union's OWN name, not the alias's — the identity, where the
        /// variant set is only its extension. Two unions may declare the same
        /// variant name with different payloads, and then the variant set alone
        /// cannot say which declaration a pattern head denotes; the name can.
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
    /// <para>
    /// The alias chain is walked for the non-union domain too: it resolves the
    /// declared type to its base so a subject can be recognised as Boolean
    /// (<c>type Flag: Boolean</c>, whose <c>true</c>/<c>false</c> pair genuinely
    /// closes a match) or as some other closed/open domain, where only an
    /// unguarded wildcard closes.
    /// </para>
    /// <para>
    /// There is deliberately no third, inferential source. An earlier revision
    /// treated every visible union whose variants are a superset of the arm names
    /// as a candidate and closed the match if ANY was covered; that certified
    /// non-total matches as total, and made an unrelated bystander declaration
    /// change a match's diagnosis. It cannot be repaired by tightening the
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
        IReadOnlyDictionary<string, string>? binderScope)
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
        var declared = binderScope is not null && analysis is not null
            ? ResolveBinderSubjectTypeName(match.Subject, analysis, binderScope)
            : ResolveSubjectTypeName(match.Subject, paramTypes, symbols);
        if (declared is null)
            return null;

        // THE UNION HALF, through the shared resolver — which continues each
        // hop in the module that DECLARED the alias. Resolving downstream hops
        // in the CONSUMER's table meant `import A.Lib { SA }` over
        // `type SA: Status` failed at the `Status` hop (intentionally absent
        // from the consumer), so a guarded non-total match over `SA` missed
        // TRULIC2097 — while the emitter, which resolves that same subject in
        // `A.Lib`, emitted a switch that falls through and throws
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
            // Measured (#592 review round 24): `type Boolean: Integer` private to
            // a dependency, plus `type Flag: Boolean`, with `Boolean` hidden from
            // the consumer. The scoped walk correctly reaches `Integer`; the
            // restart resolved `Boolean` to the BUILT-IN, round 23's shadowing
            // check saw the dependency's own `Boolean` and declined the lot, and
            // the subject came back untyped. TRULIC2097 was lost ON THE PIPELINE
            // for an open guarded numeric match, so uncovered values reached the
            // generated non-exhaustive-match throw at run time — a false negative
            // in production, strictly worse than the false positive round 23 fixed.
            //
            // A terminal of null still means "could not follow", which declines.
            return DomainOfDeclaredType(declared, subject, symbols);
        }

        // NO MODULE SET: the consumer's table is the whole scope available, and
        // DECLINE, do not guess. A chain this path cannot follow to its end —
        // because it leaves the one module scope available here, or because it
        // cycles — leaves the subject NOT POSITIVELY TYPED, and the contract of
        // this method is to answer null there. Falling back to the name as
        // written was not the conservative direction it was documented as: an
        // alias name resolves to a TypeAliasDecl, `DomainOf` returns null, and
        // the terminal below reports an OPEN non-Boolean domain, which is what
        // makes TRULIC2097 fire.
        return DomainOfDeclaredType(declared, subject, symbols);
    }

    /// <summary>
    /// The domain a DECLARED TYPE NAME denotes — the tail of
    /// <see cref="ResolveSubjectDomain"/> once the subject expression has been
    /// typed, shared with the pattern-interior positions, whose types come from
    /// the binder's payload and member indexes rather than from an expression.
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
    /// It used to answer anyway. The step ignored the scope the owner threads it
    /// and resolved every hop in the consumer's table, and a same-named union
    /// reachable there — but not the one the chain actually renames — silently
    /// took over. That is not a spelling <c>SymbolTable</c> refuses: an
    /// intermediate module imports <c>Status</c> SELECTIVELY and does not
    /// re-export it (<c>AddImportedTypes</c> takes only the source's OWN
    /// declarations), so the consumer's unfiltered import of that module brings
    /// the alias chain and NOT its base, leaving room for an unrelated
    /// <c>Status</c> from a third module with no TRULIC2003/2082 collision to
    /// report. Measured at 2, 32, 33 and 64 hops — the divergence never depended
    /// on chain length — with both faces live:
    /// </para>
    /// <list type="table">
    ///   <item><term>real union wider</term><description>standalone and
    ///   module-without-<c>allModules</c> stayed silent while the module
    ///   pipeline reported TRULIC2097 — a MISSED refusal</description></item>
    ///   <item><term>consumer's union wider</term><description>both reported
    ///   TRULIC2097 while the pipeline accepted — a FALSE, non-overridable
    ///   refusal of legal code, from the diagnostic this PR added</description></item>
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
    /// It is ONE method because round 21 wrote the rule twice and the second
    /// copy was a bare <c>null</c> — a decline. That is safe (an
    /// under-approximation never asserts anything false) and it is not free: it
    /// silently cost the TRULIC2065 message its union name on EVERY cross-module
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
    /// Round 21 wrote this as a flat exemption on the reasoning that built-ins
    /// are not module-scoped. The names are not, but the BINDINGS are: a module
    /// may declare a type with a built-in's name — measured, <c>union Boolean
    /// { Yes No }</c> passes <c>compile check</c> — and <see cref="SymbolTable"/>
    /// only falls back to the built-in for a name its own table does not hold.
    /// So a consumer that never imported the shadowing union got the built-in,
    /// the exemption waved it through, and a legal union-exhaustive match over
    /// <c>type Flag: Boolean</c> took a false, non-overridable TRULIC2097 while
    /// the module pipeline accepted it (#592 review round 23).
    /// </para>
    /// <para>
    /// A blanket decline was NOT the answer, and the measurement is why: the
    /// pipeline falls through to this walk whenever a chain ends at a primitive
    /// (<see cref="VariantDomains.DomainThroughAliases"/> yields no domain
    /// there), so declining would have silently dropped the Boolean and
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
    /// the pipeline's, which is the ordering round 21 established.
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
    /// the offending thing so the author can find it; the previous
    /// <c>match subject</c> placeholder named nothing (#598 review).
    /// </summary>
    internal static string DescribeSubject(AstNode subject) => subject switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        // Only a path built entirely from names may be concatenated. Recursing
        // into an arbitrary object drops the parentheses its precedence needs —
        // `(x + y).Z` would render as `x + y.Z`, naming an expression the author
        // never wrote (#598 review). Anything else goes to the formatter, which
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
    /// Resolves the union declaration being matched using three strategies:
    /// 1. Subject is a bare identifier whose type is a function parameter of union type.
    /// 2. Arm patterns are qualified identifiers (e.g. <c>Status.Draft</c>).
    /// 3. Arm patterns are bare identifiers that are all variants of the same known union.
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
    /// Extracts a variant name from a match arm pattern, handling bare identifiers,
    /// qualified identifiers, and constructor calls (variants with fields).
    /// </summary>
    private static string? ExtractPatternVariantName(AstNode pattern)
    {
        return pattern switch
        {
            IdentifierExpr id when id.Name != "_" => id.Name,
            QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^1],
            CallExpr call => ExtractPatternVariantName(call.Target),
            // Named-record destructuring pattern `E.Variant { … }` (ADR-0013).
            ConstructExpr ctor => ctor.Type.Name.Split('.')[^1],
            _ => null
        };
    }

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
        // is not worth it for wording. Stated rather than implied, because a
        // comment promising precision the string does not deliver is the defect
        // this PR removed twice elsewhere (#602 review round 8).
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
            else if (arm.Guard is null && MatchArmSubsumption.IsTotalVariantPattern(arm.Pattern))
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
                    ? "String comparison is ordinal"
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
    /// #498: this walk was previously missing the <c>match</c>-arm and
    /// if-expression cases (and several others), so a decision table placed in a
    /// match-arm body or an if-expression branch escaped TRULIC2013/2014 that the
    /// identical table would trip in direct return position. It now mirrors
    /// <see cref="CollectMatches"/> so both analyses reach the same positions.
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
