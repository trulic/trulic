using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// #391 — diagnoses undefined function and value references (TRULIC2002)
/// during semantic analysis, and unknown member calls that are neither
/// intrinsics nor UFCS-resolvable functions. Previously a typo'd name passed
/// <c>compile check</c> and only failed as a Roslyn error inside generated
/// C#; TRULIC2002 existed but was emitted solely by the LSP move refactor.
/// Every diagnostic carries a Damerau-Levenshtein "did you mean?" suggestion
/// when a plausible candidate exists (reusing the parser's
/// <see cref="Suggestions"/> catalog).
///
/// Scope model, deliberately conservative (a false "undefined" on valid code
/// is worse than a missed typo):
/// <list type="bullet">
///   <item>Only bare <see cref="IdentifierExpr"/> value references and call
///   targets are validated. <see cref="QualifiedIdentifierExpr"/> forms
///   (types, variants, module-qualified calls, example references) resolve
///   through their own machinery and are skipped.</item>
///   <item>Member names are validated only in call position; property-style
///   access (<c>.length</c>) is untyped in v0.x and passes through.</item>
///   <item>Verify / proof / conjecture blocks have their own binding rules
///   (subject fields, forall bindings, example references) and are not
///   walked.</item>
/// </list>
/// </summary>
public static class UndefinedReferenceAnalyzer
{
    /// <summary>
    /// Common .NET/LINQ member names mapped to the Trulic intrinsic that does
    /// the same job — an edit-distance search can never bridge
    /// <c>Select</c> → <c>map</c>, so the newcomer's most likely habits get an
    /// explicit answer.
    /// </summary>
    private static readonly Dictionary<string, string> LinqSynonyms = new(StringComparer.Ordinal)
    {
        ["Select"] = "map",
        ["Where"] = "filter",
        ["Aggregate"] = "fold",
        ["First"] = "head",
        ["FirstOrDefault"] = "firstOrNone",
        ["OrderBy"] = "sort",
        ["Count"] = "length",
        ["Append"] = "add",
    };

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();

        // Extern module bodies are host-implemented; their declarations carry
        // no Trulic expressions to resolve.
        if (module.IsExtern)
            return diagnostics;

        var context = new Context(symbols, diagnostics);

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    AnalyzeFunction(func, context);
                    break;
                case ShapeDecl shape:
                    AnalyzeStructure(shape.Fields, shape.Checks, shape.Transitions, context);
                    break;
                case EntityDecl entity:
                    AnalyzeStructure(entity.Fields, entity.Checks, entity.Transitions, context);
                    break;
                case TypeAliasDecl alias:
                    // Alias checks bind the aliased value as `value`.
                    foreach (var check in alias.Checks)
                        WalkCheck(check, Scope(["value"]), context);
                    break;
                case ProjectionDecl projection:
                    AnalyzeProjection(projection, context);
                    break;
            }
        }

        return diagnostics;
    }

    private sealed record Context(SymbolTable Symbols, List<Diagnostic> Diagnostics)
    {
        private HashSet<string>? _variantNames;
        private List<string>? _functionNames;

        /// <summary>Variant names of every visible union/error declaration —
        /// bare variant constructor calls (e.g. an alias check's
        /// <c>InvalidUserId(...)</c>) resolve against these.</summary>
        public HashSet<string> VariantNames => _variantNames ??= CollectVariantNames(Symbols);

        public List<string> FunctionNames => _functionNames ??=
            Symbols.AllFunctions.Select(f => f.Name).Distinct(StringComparer.Ordinal).ToList();

        public bool IsFunction(string name) => Symbols.ResolveFunction(name) is not null;

        public bool IsTypeName(string name) =>
            Symbols.ResolveType(name, includeErrorTypes: true) is not null;

        private static HashSet<string> CollectVariantNames(SymbolTable symbols)
        {
            // Via the variant-domain owner (#613): the known-name set must be
            // the EFFECTIVE one — a name-resolution index missing an injected
            // or extern-fault variant answers "undefined" for a name the
            // emitted type really carries.
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in symbols.AllTypes)
            {
                var domain = VariantDomains.DomainOf(entry, symbols);
                if (domain is null)
                    continue;
                foreach (var v in domain.EffectiveVariants)
                    names.Add(v.Name);
            }
            return names;
        }
    }

    private static HashSet<string> Scope(IEnumerable<string> names) =>
        new(names, StringComparer.Ordinal);

    private static void AnalyzeFunction(FunctionDecl func, Context context)
    {
        if (func.Body is null && func.Checks.Count == 0)
            return;

        // Parameters and capability values (`Moment`, `CauseId`) are the
        // function's ambient bindings, visible in checks and the body alike.
        var scope = Scope(func.Params.Select(p => p.Name));
        scope.UnionWith(func.Capabilities);

        foreach (var check in func.Checks)
            WalkCheck(check, scope, context);

        if (func.Body is not null)
            WalkBlock(func.Body, scope, context);
    }

    private static void AnalyzeStructure(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions,
        Context context)
    {
        var fieldScope = Scope(fields.Select(f => f.Name));

        foreach (var check in checks)
            WalkCheck(check, fieldScope, context);

        if (transitions is null)
            return;

        foreach (var entry in transitions.Entries)
        {
            // Arrow checks and with-updates see the host's fields, the
            // transition's parameters, and the block's capabilities.
            var scope = Scope(fieldScope);
            scope.UnionWith(entry.Params.Select(p => p.Name));
            scope.UnionWith(transitions.Capabilities);

            foreach (var arrow in entry.Arrows)
            {
                foreach (var check in arrow.Checks)
                    WalkCheck(check, scope, context);
                foreach (var update in arrow.WithUpdates)
                    Walk(update.Value, scope, context);
                // The arrow's target variant is a state name, not a value
                // reference — #463's TRULIC2006 validates it.
            }
        }
    }

    private static void AnalyzeProjection(ProjectionDecl projection, Context context)
    {
        // `state` is the implicit accumulator in init and every handler; each
        // handler additionally binds its event payload.
        WalkBlock(projection.InitBlock, Scope(["state"]), context);
        foreach (var handler in projection.Handlers)
            WalkBlock(handler.Body, Scope(["state", handler.BindingName]), context);
    }

    private static void WalkCheck(CheckClause check, HashSet<string> scope, Context context)
    {
        Walk(check.Condition, Scope(scope), context);
        WalkRejection(check.RejectsExpr, Scope(scope), context);
    }

    /// <summary>
    /// A rejection expression's head names an error form, and Trulic
    /// conventionally allows it bare and undeclared (`rejects
    /// InvalidMoney("…")` with no error declaration appears in the repo's own
    /// examples and stdlib) — so the head is never validated here; only the
    /// payload arguments are ordinary value references.
    /// </summary>
    private static void WalkRejection(AstNode rejects, HashSet<string> scope, Context context)
    {
        switch (rejects)
        {
            case CallExpr call:
                foreach (var argument in call.Arguments)
                    Walk(argument, scope, context);
                break;
            case IdentifierExpr or QualifiedIdentifierExpr:
                break;
            default:
                Walk(rejects, scope, context);
                break;
        }
    }

    private static void WalkBlock(Block block, HashSet<string> outer, Context context)
    {
        // Copy: let-bindings introduced here must not leak to sibling blocks.
        var scope = Scope(outer);
        foreach (var statement in block.Statements)
            WalkStatement(statement, scope, context);
        if (block.TrailingExpr is not null)
            Walk(block.TrailingExpr, scope, context);
    }

    private static void WalkStatement(AstNode statement, HashSet<string> scope, Context context)
    {
        switch (statement)
        {
            case LetStatement let:
                Walk(let.Value, scope, context);
                scope.Add(let.Name);
                break;
            case ReturnStatement ret:
                Walk(ret.Value, scope, context);
                break;
            case RejectStatement reject:
                // Same convention as check rejections: the head names an
                // error form and may be bare/undeclared.
                WalkRejection(reject.Error, scope, context);
                break;
            case EmitStatement emit:
                Walk(emit.Event, scope, context);
                break;
            case ExprStatement expr:
                Walk(expr.Expression, scope, context);
                break;
            case IfStatement ifs:
                Walk(ifs.Condition, scope, context);
                WalkBlock(ifs.ThenBlock, scope, context);
                if (ifs.ElseBlock is not null)
                    WalkBlock(ifs.ElseBlock, scope, context);
                break;
        }
    }

    private static void Walk(AstNode node, HashSet<string> scope, Context context)
    {
        switch (node)
        {
            case IdentifierExpr id:
                CheckValueReference(id, scope, context);
                break;

            case QualifiedIdentifierExpr:
                // Type-, variant-, module-, or example-qualified — resolved by
                // their own machinery (type checker, extern contracts, verify
                // generation); never a bare value reference.
                break;

            case CallExpr call:
                WalkCall(call, scope, context);
                break;

            case MemberAccessExpr member:
                // Property-style access: validate only the root value; member
                // names outside call position are not checked (v0.x has no
                // per-type member model).
                Walk(member.Object, scope, context);
                break;

            case Block block:
                WalkBlock(block, scope, context);
                break;

            case LambdaExpr lambda:
            {
                var lambdaScope = Scope(scope);
                lambdaScope.Add(lambda.Parameter);
                Walk(lambda.Body, lambdaScope, context);
                break;
            }

            case MatchExpr match:
                Walk(match.Subject, scope, context);
                foreach (var arm in match.Arms)
                {
                    // Pattern names are variants (or bindings); payload
                    // bindings (`Ok(score)`) are visible in guard and body.
                    var armScope = Scope(scope);
                    AddPatternBindings(arm.Pattern, armScope);
                    if (arm.Guard is not null)
                        Walk(arm.Guard, armScope, context);
                    Walk(arm.Body, armScope, context);
                }
                break;

            case TableExpr table:
                foreach (var input in table.InputVars)
                    Walk(input, scope, context);
                foreach (var row in table.Rows)
                {
                    // A row pattern is usually a literal or comparison
                    // predicate over the input — no value reference. But a
                    // column dispatching on a union destructures exactly as a
                    // match arm does, and those payload bindings ARE visible in
                    // the row result (#586). Scope is per ROW and accumulates
                    // across the row's columns, mirroring the emitted tuple
                    // pattern: `(Circle(r), true) => r * 2` binds `r` for that
                    // row only, never for the next one.
                    var rowScope = Scope(scope);
                    foreach (var pattern in row.Patterns)
                        AddPayloadBindings(pattern, rowScope);
                    Walk(row.Result, rowScope, context);
                }
                break;

            case IfExpr ifExpr:
                Walk(ifExpr.Condition, scope, context);
                Walk(ifExpr.ThenBranch, scope, context);
                Walk(ifExpr.ElseBranch, scope, context);
                break;
            case BinaryExpr bin:
                Walk(bin.Left, scope, context);
                Walk(bin.Right, scope, context);
                break;
            case UnaryExpr un:
                Walk(un.Operand, scope, context);
                break;
            case IndexExpr index:
                Walk(index.Collection, scope, context);
                Walk(index.Index, scope, context);
                break;
            case WithExpr with:
                Walk(with.Base, scope, context);
                foreach (var assignment in with.Assignments)
                    Walk(assignment, scope, context);
                break;
            case FieldAssignment fieldAssignment:
                Walk(fieldAssignment.Value, scope, context);
                break;
            case IndexedFieldAssignment indexed:
                foreach (var segment in indexed.Segments)
                    if (segment.Index is not null)
                        Walk(segment.Index, scope, context);
                Walk(indexed.Value, scope, context);
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    Walk(assignment.Value, scope, context);
                break;
            case ListExpr list:
                foreach (var element in list.Elements)
                    Walk(element, scope, context);
                break;
            case SomeExpr some:
                Walk(some.Value, scope, context);
                break;
            case RoundedDivisionExpr rounded:
                Walk(rounded.Left, scope, context);
                Walk(rounded.Right, scope, context);
                break;
        }
    }

    private static void WalkCall(CallExpr call, HashSet<string> scope, Context context)
    {
        switch (call.Target)
        {
            case IdentifierExpr target:
                CheckCallTarget(target, scope, context);
                break;

            case MemberAccessExpr member:
                CheckMemberCall(member, context);
                Walk(member.Object, scope, context);
                break;

            default:
                Walk(call.Target, scope, context);
                break;
        }

        foreach (var argument in call.Arguments)
            Walk(argument, scope, context);
    }

    private static void CheckValueReference(IdentifierExpr id, HashSet<string> scope, Context context)
    {
        if (id.Name == "_" || scope.Contains(id.Name))
            return;
        // A bare name can also legitimately be: a function reference, a union/
        // error variant (bare variant forms appear in transition and match
        // contexts), or a type name (constructor/receiver positions).
        if (context.IsFunction(id.Name) || context.VariantNames.Contains(id.Name) || context.IsTypeName(id.Name))
            return;

        var candidates = new List<string>(scope);
        candidates.AddRange(context.FunctionNames);
        var suggestion = Suggestions.ClosestKeyword(id.Name, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Value '{id.Name}' is not defined"
                : $"Value '{id.Name}' is not defined; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            id.Location));
    }

    private static void CheckCallTarget(IdentifierExpr target, HashSet<string> scope, Context context)
    {
        // Known function, variant constructor, type constructor, or a scoped
        // binding (shadowing) — all legitimate call targets.
        if (scope.Contains(target.Name)
            || context.IsFunction(target.Name)
            || context.VariantNames.Contains(target.Name)
            || context.IsTypeName(target.Name))
            return;

        var candidates = new List<string>(context.FunctionNames);
        candidates.AddRange(context.VariantNames);
        var suggestion = Suggestions.ClosestKeyword(target.Name, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Function '{target.Name}' is not defined"
                : $"Function '{target.Name}' is not defined; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            target.Location));
    }

    private static void CheckMemberCall(MemberAccessExpr member, Context context)
    {
        // Intrinsic member calls and UFCS calls to known functions (which may
        // stay member-shaped when the receiver type can't be inferred) are the
        // two legitimate member-call forms.
        if (IntrinsicMemberCalls.IsReserved(member.MemberName) || context.IsFunction(member.MemberName))
            return;

        string? suggestion;
        if (LinqSynonyms.TryGetValue(member.MemberName, out var synonym))
        {
            suggestion = synonym;
        }
        else
        {
            var candidates = new List<string>(IntrinsicMemberCalls.All);
            candidates.AddRange(context.FunctionNames);
            suggestion = Suggestions.ClosestKeyword(member.MemberName, candidates);
        }

        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Member call '{member.MemberName}' is not a Trulic intrinsic or a known function"
                : $"Member call '{member.MemberName}' is not a Trulic intrinsic or a known function; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            member.Location));
    }

    /// <summary>
    /// Adds the value bindings a match-arm pattern introduces. The payload
    /// bindings come from the binder — <see cref="Binding.ExpressionTypes.ArmBoundNames"/>,
    /// the single owner of what an arm pattern binds — so BOTH destructuring
    /// spellings are covered: positional (<c>Ok(score)</c>) and ADR-0013's
    /// named record (<c>Rect { Width: w }</c>). Re-deriving them here covered
    /// only the positional form and raised a false TRULIC2002 on every use of a
    /// named-record binding (#586); extending the binder instead means every
    /// consumer inherits the fix.
    /// <para>
    /// A bare identifier pattern additionally binds its own name — that is
    /// binding-style arm scoping rather than payload destructuring, so it stays
    /// here (and stays conservative: it never yields a false "undefined" in an
    /// arm body).
    /// </para>
    /// </summary>
    private static void AddPatternBindings(AstNode pattern, HashSet<string> scope)
    {
        if (pattern is IdentifierExpr { Name: var name } && name != "_")
        {
            scope.Add(name);
            return;
        }
        AddPayloadBindings(pattern, scope);
    }

    /// <summary>
    /// Adds only the payload values a destructuring pattern binds, from the
    /// binder. Used for <c>table</c> row patterns, where — unlike a match arm —
    /// a bare identifier is a variant or constant, never a binding: the grammar
    /// has no binding-style row pattern. Taking only the payload keeps a row's
    /// scope exactly as wide as the emitted tuple pattern makes it, so a name
    /// the row did not bind still reports honestly.
    /// </summary>
    private static void AddPayloadBindings(AstNode pattern, HashSet<string> scope)
    {
        foreach (var bound in Binding.ExpressionTypes.ArmBoundNames(pattern))
            scope.Add(bound);
    }
}
