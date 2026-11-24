using System;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Tracks tag propagation through function calls and enforces blocking rules.
/// v0.4: taint analysis, tag flow, declassification, blocking.
/// <para>
/// Three checks run per function (#117):
/// <list type="bullet">
/// <item>Blocking (TRULIC2024): a propagating input tag that blocks a
/// capability the function uses.</item>
/// <item>Propagation (TRULIC2023, warning): a tainted value flowing into an
/// untagged field of a constructed or updated shape/entity.</item>
/// <item>Declassification (TRULIC2046, error): a bodied function with
/// return-type tag annotations must keep every return path's inferred
/// propagating tags inside the declared set. Extern return tags are trusted —
/// the host implements the declassification.</item>
/// </list>
/// </para>
/// </summary>
public static class TaintAnalyzer
{
    /// <summary>
    /// Analyze tag propagation for all functions in the module.
    /// Returns diagnostics for propagation violations and blocking errors.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols)
        => Analyze(module, symbols, allModuleTables: null, new[] { module });

    /// <summary>
    /// Overload taking every module and symbol table so imported callees can be
    /// inferred against their <em>defining</em> module's visibility — a callee
    /// imported selectively (without the tags/shapes its body references) is
    /// otherwise under-inferred.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols,
        IReadOnlyDictionary<string, SymbolTable>? allModuleTables,
        IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        return AnalyzeCore(module, symbols, allModuleTables, ModuleAnalysis.Build(module, allModules), allModules);
    }

    internal static IReadOnlyList<Diagnostic> AnalyzeWithOwner(
        ModuleDecl module, SymbolTable symbols,
        IReadOnlyDictionary<string, SymbolTable>? allModuleTables, ModuleAnalysisSet owner)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        if (owner is null) throw new ArgumentNullException(nameof(owner));
        return AnalyzeCore(module, symbols, allModuleTables, owner.For(module), owner.Modules, owner);
    }

    private static List<Diagnostic> AnalyzeCore(
        ModuleDecl module, SymbolTable symbols,
        IReadOnlyDictionary<string, SymbolTable>? allModuleTables, ModuleAnalysis analysis,
        IReadOnlyList<ModuleDecl> allModules, ModuleAnalysisSet? owner = null)
    {
        var diagnostics = new List<Diagnostic>();
        var ctx = new TaintContext(module, symbols, allModuleTables, allModules, analysis, owner);
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver)
                     .Where(root => root.Kind == CodeRootKind.FunctionBody))
        foreach (var site in BoundSites.Collect(root, analysis, node => node is WithExpr))
        {
            var update = (WithExpr)site.Node;
            var target = ExpressionTypes.Read(
                update.Base, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
            if (target?.Identity is BoundTypeIdentity.Declared declared)
                ctx.UpdateTargets[(update.Location, update.End)] = (declared.ModuleName, declared.Name);
        }

        // A tag application naming no declared/imported tag silently disables
        // tracking, so every reference is validated first (TRULIC2047).
        CheckUnknownTagReferences(module, ctx, diagnostics);

        // Analyze each of the module's own functions. Imported declarations
        // participate in inference (via the context) but never produce
        // diagnostics here — those belong to their own module's analysis.
        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            AnalyzeFunction(func, ctx, diagnostics);
        }

        return diagnostics;
    }

    // -------------------------------------------------------------------------
    // Unknown tag references (TRULIC2047)
    // -------------------------------------------------------------------------

    private static void CheckUnknownTagReferences(
        ModuleDecl module,
        TaintContext ctx,
        List<Diagnostic> diagnostics)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl shape:
                    CheckTagList(shape.Tags, ctx, diagnostics);
                    foreach (var field in shape.Fields)
                        CheckTagList(field.Tags, ctx, diagnostics);
                    break;

                case EntityDecl entity:
                    CheckTagList(entity.Tags, ctx, diagnostics);
                    foreach (var field in entity.Fields)
                        CheckTagList(field.Tags, ctx, diagnostics);
                    break;

                case UnionDecl union:
                    foreach (var variant in union.Variants)
                        foreach (var field in variant.Fields)
                            CheckTagList(field.Tags, ctx, diagnostics);
                    break;

                case ErrorDecl error:
                    foreach (var variant in error.Variants)
                        foreach (var field in variant.Fields)
                            CheckTagList(field.Tags, ctx, diagnostics);
                    break;

                case FunctionDecl func:
                    foreach (var param in func.Params)
                        CheckTagList(param.Tags, ctx, diagnostics);
                    CheckTagList(func.ReturnTags, ctx, diagnostics);
                    foreach (var verify in func.VerifyBlocks)
                        foreach (var assertion in verify.Assertions)
                            if (assertion.Expected.TaggedWith is { } taggedWith)
                                CheckTagList(taggedWith, ctx, diagnostics);
                    break;
            }
        }
    }

    private static void CheckTagList(
        IReadOnlyList<TagApplication> tags,
        TaintContext ctx,
        List<Diagnostic> diagnostics)
    {
        foreach (var tag in tags)
        {
            if (ctx.TryGetTag(tag.Name, out _))
                continue;

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnknownTagReference,
                $"Unknown tag '@{tag.Name}': no tag named '{tag.Name}' is declared in this module or imported",
                DiagnosticSeverity.Warning,
                tag.Location));
        }
    }

    // -------------------------------------------------------------------------
    // Module-level inference context
    // -------------------------------------------------------------------------

    /// <summary>
    /// Tag declarations and tagged-field maps visible to inference: the
    /// module's own declarations plus everything imported through the symbol
    /// table, so cross-module shapes and tags participate in taint tracking.
    /// </summary>
    private sealed class TaintContext
    {
        public Dictionary<(SourceLocation, SourceLocation?), (string ModuleName, string Name)> UpdateTargets { get; } = new();

        /// <summary>
        /// The module's analysis. A local's type is the binder's
        /// <see cref="BoundType"/>, which keeps the module that declares it, so
        /// a call's result, a handling form's success value and a field or
        /// payload of either read their fields there, never through a
        /// same-named type of this module. Built on first use for the module of
        /// a callee whose body inference reads.
        /// </summary>
        public ModuleAnalysis? Analysis =>
            _analysis ??= _allModules.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, _moduleName, StringComparison.Ordinal)) is { } module
                ? _owner?.For(module) ?? ModuleAnalysis.Build(module, _allModules)
                : null;
        private ModuleAnalysis? _analysis;
        private readonly IReadOnlyList<ModuleDecl> _allModules;
        private readonly ModuleAnalysisSet? _owner;
        private VariantDomains.InjectionScope? _injectionScope;
        private readonly Dictionary<BoundTypeIdentity, Dictionary<string, HashSet<string>>> _boundFieldTagsCache = new();
        private readonly SymbolTable _symbols;
        private readonly string _moduleName;
        private readonly Dictionary<string, TagDecl> _tagDecls = new();
        private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _fieldTagsCache = new();
        private readonly Dictionary<string, HashSet<string>> _containmentTagsCache = new();

        // Session state, shared by every per-module context in one analysis run
        // so memoization and cycle detection work across module boundaries.
        private readonly IReadOnlyDictionary<string, SymbolTable>? _allTables;
        private readonly Dictionary<string, TaintContext> _moduleContexts;

        /// <summary>Memoized callee output tags, per analysis run.</summary>
        public Dictionary<FunctionDecl, HashSet<string>> OutputTagsCache { get; }

        /// <summary>Callees currently being inferred — breaks recursion/cycles.</summary>
        public HashSet<FunctionDecl> InProgress { get; }

        public TaintContext(
            ModuleDecl module, SymbolTable symbols,
            IReadOnlyDictionary<string, SymbolTable>? allModuleTables,
            IReadOnlyList<ModuleDecl> allModules, ModuleAnalysis analysis, ModuleAnalysisSet? owner)
        {
            _symbols = symbols;
            _allModules = allModules;
            _analysis = analysis;
            _owner = owner;
            _moduleName = module.Name;
            _allTables = allModuleTables;
            _moduleContexts = new Dictionary<string, TaintContext> { [module.Name] = this };
            OutputTagsCache = new Dictionary<FunctionDecl, HashSet<string>>();
            InProgress = new HashSet<FunctionDecl>();

            // Imported tags first, then the module's own declarations so they
            // take precedence (and cover callers passing an unregistered table).
            foreach (var entry in symbols.AllTypes)
            {
                if (entry.Declaration is TagDecl importedTag)
                    _tagDecls[importedTag.Name] = importedTag;
            }
            foreach (var decl in module.Declarations.OfType<TagDecl>())
                _tagDecls[decl.Name] = decl;

            // The module's own shapes/entities seed the field-tag cache; types
            // referenced by other names (imports, alias-qualified) are resolved
            // lazily through the symbol table.
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case ShapeDecl shape:
                        _fieldTagsCache[shape.Name] = CollectFieldTags(shape.Fields);
                        break;
                    case EntityDecl entity:
                        _fieldTagsCache[entity.Name] = CollectFieldTags(entity.Fields);
                        break;
                }
            }
        }

        /// <summary>
        /// Per-module context for a callee's defining module, sharing this
        /// run's memoization and cycle state. The table contains the module's
        /// own declarations (Register puts them there), so AllTypes-seeding
        /// covers tags and lazy resolution covers shapes/entities.
        /// </summary>
        private TaintContext(SymbolTable symbols, string moduleName, TaintContext sessionRoot)
        {
            _symbols = symbols;
            _moduleName = moduleName;
            _allTables = sessionRoot._allTables;
            _allModules = sessionRoot._allModules;
            _owner = sessionRoot._owner;
            _moduleContexts = sessionRoot._moduleContexts;
            OutputTagsCache = sessionRoot.OutputTagsCache;
            InProgress = sessionRoot.InProgress;

            foreach (var entry in symbols.AllTypes)
            {
                if (entry.Declaration is TagDecl tag)
                    _tagDecls[tag.Name] = tag;
            }
        }

        /// <summary>
        /// The context for the named module, or this context when no table for
        /// it is available (single-module analysis, builtins, unresolved).
        /// </summary>
        public TaintContext ContextForModule(string moduleName)
        {
            if (_moduleContexts.TryGetValue(moduleName, out var cached))
                return cached;
            if (_allTables is null || !_allTables.TryGetValue(moduleName, out var table))
                return this;

            var ctx = new TaintContext(table, moduleName, this);
            _moduleContexts[moduleName] = ctx;
            return ctx;
        }

        public SymbolTable Symbols => _symbols;

        /// <summary>The declaration a type name written in this module
        /// denotes, through this module's table.</summary>
        public SymbolEntry? ResolveTypeName(string typeName, bool includeErrorTypes = false) =>
            _symbols.ResolveType(typeName, includeErrorTypes);

        /// <summary>The binder's type for a written type, bound in the module
        /// that wrote it.</summary>
        public BoundType? Bind(TypeRef? type) =>
            type is null ? null : Analysis?.BindType(type);

        /// <summary>The variant domain a bound type reaches, read in the module
        /// that declares it; an alias reaches its base.</summary>
        public VariantDomain? VariantDomainOf(BoundType type) =>
            Analysis is { } analysis
                ? analysis.VariantDomainOf(type, _injectionScope ??= analysis.VariantInjectionScope())
                : null;

        public bool IsPropagating(string tagName) =>
            _tagDecls.TryGetValue(tagName, out var decl) && decl.Propagates;

        public bool TryGetTag(string tagName, out TagDecl decl) =>
            _tagDecls.TryGetValue(tagName, out decl!);

        /// <summary>
        /// The propagating tagged fields of the type referenced as
        /// <paramref name="typeName"/> (unqualified or alias-qualified), or
        /// null when the type is unknown or has no propagating tagged fields.
        /// Whether a field tag propagates is resolved in the type's
        /// <em>defining</em> module — a shape imported without its tag
        /// declaration keeps its taint. Results are cached per reference name.
        /// </summary>
        public Dictionary<string, HashSet<string>>? GetFieldTags(string typeName)
        {
            if (_fieldTagsCache.TryGetValue(typeName, out var cached))
                return cached.Count > 0 ? cached : null;

            var resolved = ResolveTypeName(typeName);
            var fieldTags = PropagatingFieldTags(resolved?.Declaration, resolved?.ModuleName);
            _fieldTagsCache[typeName] = fieldTags;
            return fieldTags.Count > 0 ? fieldTags : null;
        }

        /// <summary>
        /// The propagating tagged fields of a bound type, read in the module
        /// that declares it, or null when it has none. An alias reaches the
        /// shape or entity it names, and an inline case a pattern narrowed to
        /// (<c>Cash c</c>) has its payload's fields (#1241, D16).
        /// </summary>
        public Dictionary<string, HashSet<string>>? GetFieldTags(BoundType type)
        {
            if (_boundFieldTagsCache.TryGetValue(type.Identity, out var cached))
                return cached.Count > 0 ? cached : null;

            Dictionary<string, HashSet<string>> fieldTags;
            if (Analysis is { } analysis
                && type.Identity is BoundTypeIdentity.Case @case
                && analysis.UnionOfCase(type) is { } union)
            {
                var payload = analysis.VariantDomainOf(union, _injectionScope ??= analysis.VariantInjectionScope())
                    ?.PayloadOf(@case.CaseName);
                fieldTags = PropagatingFieldTags(
                    payload is null ? new Dictionary<string, HashSet<string>>() : CollectFieldTags(payload),
                    analysis.DeclaringModuleOf(union)?.Name);
            }
            else
            {
                var declaration = Analysis?.ResolvedDeclarationOf(type);
                fieldTags = PropagatingFieldTags(declaration?.Declaration, declaration?.Module.Name);
            }
            _boundFieldTagsCache[type.Identity] = fieldTags;
            return fieldTags.Count > 0 ? fieldTags : null;
        }

        private Dictionary<string, HashSet<string>> PropagatingFieldTags(
            AstNode? declaration, string? declaringModule) =>
            PropagatingFieldTags(
                declaration switch
                {
                    ShapeDecl shape => CollectFieldTags(shape.Fields),
                    EntityDecl entity => CollectFieldTags(entity.Fields),
                    _ => new Dictionary<string, HashSet<string>>(),
                },
                declaringModule);

        private Dictionary<string, HashSet<string>> PropagatingFieldTags(
            Dictionary<string, HashSet<string>> rawFieldTags, string? declaringModule)
        {

            // Filter to propagating tags, judged where the type is defined.
            var definingCtx = declaringModule is not null ? ContextForModule(declaringModule) : this;
            var fieldTags = new Dictionary<string, HashSet<string>>();
            foreach (var pair in rawFieldTags)
            {
                var propagating = new HashSet<string>();
                foreach (var tag in pair.Value)
                    if (definingCtx.IsPropagating(tag))
                        propagating.Add(tag);
                if (propagating.Count > 0)
                    fieldTags[pair.Key] = propagating;
            }
            return fieldTags;
        }

        /// <summary>
        /// The field list of a union/error variant referenced as
        /// <c>typeName.variantName</c>, or null when the type or variant is
        /// unknown. Resolution goes through the symbol table so imported and
        /// alias-qualified unions/errors participate.
        /// </summary>
        public IReadOnlyList<FieldDecl>? GetVariantFields(string typeName, string variantName)
        {
            // Via the variant-domain owner (#613): effective error variants
            // (extern faults) resolve their payload fields like declared ones.
            return VariantDomains
                .DomainOf(ResolveTypeName(typeName, includeErrorTypes: true), _symbols)
                ?.PayloadOf(variantName);
        }

        /// <summary>
        /// The union of propagating tags declared on the type's fields, cached
        /// per reference name. The returned set is shared — read-only by contract.
        /// </summary>
        public HashSet<string> GetContainmentTags(string typeName)
        {
            if (_containmentTagsCache.TryGetValue(typeName, out var cached))
                return cached;

            var tags = new HashSet<string>();
            var fieldTags = GetFieldTags(typeName);
            if (fieldTags is not null)
            {
                // Field tags are already filtered to propagating ones, judged
                // in the type's defining module.
                foreach (var fieldTagSet in fieldTags.Values)
                    tags.UnionWith(fieldTagSet);
            }
            _containmentTagsCache[typeName] = tags;
            return tags;
        }

        private static Dictionary<string, HashSet<string>> CollectFieldTags(
            IReadOnlyList<FieldDecl> fields)
        {
            var fieldTags = new Dictionary<string, HashSet<string>>();
            foreach (var field in fields)
            {
                if (field.Tags.Count > 0)
                    fieldTags[field.Name] = new HashSet<string>(field.Tags.Select(t => t.Name));
            }
            return fieldTags;
        }
    }

    // -------------------------------------------------------------------------
    // Per-function analysis
    // -------------------------------------------------------------------------

    private static void AnalyzeFunction(
        FunctionDecl func,
        TaintContext ctx,
        List<Diagnostic> diagnostics)
    {
        // Collect propagating tags from parameters
        var inputTags = PropagatingParamTags(func, ctx);

        // Check blocking: if any input tag blocks a capability used by the function
        CheckBlockingViolations(func, inputTags, ctx, diagnostics);

        // Verify tag assertions (TRULIC2048): a positive `tagged [@X]` claim is
        // impossible when @X can never flow to the function's output.
        CheckTagAssertions(func, ctx, diagnostics);

        if (func.Body is null)
            return;

        // Return-type tags on a bodied function are a checked contract; extern
        // functions never reach this point (no body) so their tags stay trusted.
        var declaredReturnTags = func.ReturnTags.Count > 0
            ? new HashSet<string>(func.ReturnTags.Select(t => t.Name))
            : null;

        // Let-bound locals carry inferred tags so rebinding can't launder taint.
        var locals = new LocalScope();
        WalkBlock(func.Body, isReturnPosition: true, func, ctx, locals, declaredReturnTags, diagnostics);
    }

    private static void CheckBlockingViolations(
        FunctionDecl func,
        HashSet<string> inputTags,
        TaintContext ctx,
        List<Diagnostic> diagnostics)
    {
        foreach (var tagName in inputTags)
        {
            if (!ctx.TryGetTag(tagName, out var tagDecl))
                continue;

            // Check if any blocked capability is used by this function
            foreach (var blockedCap in tagDecl.Blocks)
            {
                if (func.Capabilities.Contains(blockedCap))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagBlockingViolation,
                        $"Tag '@{tagName}' blocks capability '{blockedCap}' but function '{func.Name}' uses it",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }
        }
    }

    // -------------------------------------------------------------------------
    // Verify tag-assertion enforcement (TRULIC2048)
    // -------------------------------------------------------------------------

    /// <summary>
    /// A positive <c>tagged [@X]</c> assertion claims the function's output
    /// carries <c>@X</c>. The taint analysis computes an over-approximating
    /// may-set of output tags, so <c>@X</c> missing from it proves the claim
    /// can never hold. Negative <c>not tagged</c> assertions are not checked:
    /// proving presence would need a must-analysis.
    /// </summary>
    private static void CheckTagAssertions(
        FunctionDecl func,
        TaintContext ctx,
        List<Diagnostic> diagnostics)
    {
        HashSet<string>? outputTags = null;

        foreach (var verify in func.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                var expected = assertion.Expected;
                if (expected.TaggedWith is null || expected.NotTagged)
                    continue;

                foreach (var tag in expected.TaggedWith)
                {
                    // Only propagating tags participate in the flow model;
                    // marker/structured tags (e.g. @Owner) are declarative.
                    if (!ctx.IsPropagating(tag.Name))
                        continue;

                    outputTags ??= ExpandSummaryForSelf(InferCalleeOutputSummary(func, ctx), func, ctx);
                    if (outputTags.Contains(tag.Name))
                        continue;

                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagAssertionImpossible,
                        $"Verify '{verify.Name}' asserts the output of '{func.Name}' is " +
                            $"tagged '@{tag.Name}', but '@{tag.Name}' can never flow to its output",
                        DiagnosticSeverity.Error,
                        tag.Location));
                }
            }
        }
    }

    // -------------------------------------------------------------------------
    // Body walk: statement sequencing, let-binding taint, return-path contract
    // -------------------------------------------------------------------------

    /// <summary>
    /// Walk a statement block in order. <paramref name="isReturnPosition"/> is
    /// true for blocks whose trailing expression is a function return path.
    /// Per the emitter (EmitBlock wraps every block trailing expression in
    /// <c>return ...</c>), that is: the function body, if-statement branches
    /// (regardless of the if's position), and arm blocks of statement-position
    /// matches. Arm blocks of value-position matches pass false — their
    /// trailing expression is the match's value, already covered when the
    /// consuming expression (return / let / construct) is checked.
    /// </summary>
    private static void WalkBlock(
        Block block,
        bool isReturnPosition,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        foreach (var stmt in block.Statements)
            WalkStatement(stmt, func, ctx, locals, declaredReturnTags, diagnostics);

        if (block.TrailingExpr is null)
            return;

        // A statement-shaped trailing match lowers to a switch: its arm blocks
        // are the return paths (checked with precise per-arm locations), not
        // the match value itself. Everything else returns the trailing value.
        if (block.TrailingExpr is MatchExpr trailingMatch &&
            BlockReturnSemantics.IsStatementShaped(trailingMatch))
        {
            WalkMatchStatement(trailingMatch, isReturnPosition, func, ctx, locals, declaredReturnTags, diagnostics);
            return;
        }

        WalkExpression(block.TrailingExpr, func, ctx, locals, declaredReturnTags, diagnostics);
        if (isReturnPosition && declaredReturnTags is not null &&
            BlockReturnSemantics.TrailingExpressionReturns(block))
        {
            CheckReturnPath(block.TrailingExpr, func, ctx, locals, declaredReturnTags, diagnostics);
        }
    }

    /// <summary>
    /// Walk a statement-position (or statement-shaped trailing) match: its arm
    /// blocks are emitted through EmitBlock, so they are walked in the same
    /// return position as the enclosing block. A bare nested match arm and a
    /// bare <c>if</c> arm are statements as well, so their blocks are return
    /// paths too; <see cref="CollectMatchStatementReturnTags"/> reads the same
    /// arm kinds for the summary callers see.
    /// </summary>
    private static void WalkMatchStatement(
        MatchExpr match,
        bool isReturnPosition,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        WalkExpression(match.Subject, func, ctx, locals, declaredReturnTags, diagnostics);
        var subject = InferMatchSubject(match, func, ctx, locals);
        foreach (var arm in match.Arms)
        {
            // Pattern variables bind the destructured subject's taint (#467);
            // guards are part of the arm and must be checked in that scope too.
            var armScope = ArmScope(subject, arm, ctx, locals);
            if (arm.Guard is not null)
                WalkExpression(arm.Guard, func, ctx, armScope, declaredReturnTags, diagnostics);
            switch (arm.Body)
            {
                case Block armBlock:
                    WalkBlock(armBlock, isReturnPosition, func, ctx,
                        armScope, declaredReturnTags, diagnostics);
                    break;

                // A bare nested match or `if` arm is a statement too (#1355):
                // its own arm blocks and branches are return paths.
                case ExprStatement { Expression: MatchExpr nested }:
                    WalkMatchStatement(nested, isReturnPosition, func, ctx,
                        armScope, declaredReturnTags, diagnostics);
                    break;

                case IfStatement:
                    WalkStatement(arm.Body, func, ctx, armScope, declaredReturnTags, diagnostics);
                    break;

                default:
                    WalkExpression(arm.Body, func, ctx, armScope, declaredReturnTags, diagnostics);
                    break;
            }
        }
    }

    private static void WalkStatement(
        AstNode stmt,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        switch (stmt)
        {
            case LetStatement let:
                WalkExpression(let.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                locals.Bind(let.Name,
                    InferExpressionTags(let.Value, func, ctx, locals),
                    InferDirectTags(let.Value, func, ctx, locals),
                    LetType(let, func, ctx, locals));
                break;

            case ReturnStatement ret:
                WalkExpression(ret.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                if (declaredReturnTags is not null)
                    CheckReturnPath(ret.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case IfStatement ifs:
                WalkExpression(ifs.Condition, func, ctx, locals, declaredReturnTags, diagnostics);
                // Branch-local lets must not leak out: each branch walks a copy.
                WalkBlock(ifs.ThenBlock, isReturnPosition: true, func, ctx,
                    new LocalScope(locals), declaredReturnTags, diagnostics);
                if (ifs.ElseBlock is not null)
                    WalkBlock(ifs.ElseBlock, isReturnPosition: true, func, ctx,
                        new LocalScope(locals), declaredReturnTags, diagnostics);
                break;

            // Reject, emit, and bare-expression statements push data out of the
            // function boundary — their payloads get the same construct and
            // variant-field checks as returned values.
            case RejectStatement rejectStmt:
                WalkExpression(rejectStmt.Error, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case EmitStatement emitStmt:
                WalkExpression(emitStmt.Event, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            // A statement-position match lowers to a switch whose arm-block
            // trailing expressions are emitted as returns (EmitArmBody →
            // EmitBlock) — those blocks are walked in return position.
            case ExprStatement { Expression: MatchExpr stmtMatch }:
                WalkMatchStatement(stmtMatch, isReturnPosition: true, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case ExprStatement exprStmt:
                WalkExpression(exprStmt.Expression, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Recursively walk an expression: run the construct-propagation check on
    /// every <see cref="ConstructExpr"/> found, and walk block-bodied match
    /// arms (whose return statements are function return paths).
    /// </summary>
    private static void WalkExpression(
        AstNode expr,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        switch (expr)
        {
            // Match arm bodies (and other expression-statement positions) wrap
            // the expression in statement nodes — unwrap transparently. Reject,
            // emit, and return also appear as match-arm bodies.
            case ExprStatement exprStmt:
                WalkExpression(exprStmt.Expression, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case RejectStatement rejectStmt:
                WalkExpression(rejectStmt.Error, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case EmitStatement emitStmt:
                WalkExpression(emitStmt.Event, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            // `_ => return expr` — the arm exits the function: a real return path.
            case ReturnStatement returnStmt:
                WalkExpression(returnStmt.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                if (declaredReturnTags is not null)
                    CheckReturnPath(returnStmt.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case ConstructExpr construct:
                CheckFieldAssignments(construct.Type.Name, construct.Assignments,
                    func, ctx, locals, diagnostics);
                foreach (var assignment in construct.Assignments)
                    foreach (var child in AstWalk.EvaluatedChildren(assignment))
                        WalkExpression(child, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BinaryExpr bin:
                WalkExpression(bin.Left, func, ctx, locals, declaredReturnTags, diagnostics);
                WalkExpression(bin.Right, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case UnaryExpr un:
                WalkExpression(un.Operand, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case CallExpr call:
                // Union/error variant constructions (Type.Variant(args)) check
                // each argument against the variant field's declared tags.
                CheckVariantConstructionArgs(call, func, ctx, locals, diagnostics);
                WalkExpression(call.Target, func, ctx, locals, declaredReturnTags, diagnostics);
                // Any lambda argument gets its body walked so governance flows
                // captured or destructured inside it are checked (#497). For
                // member-style calls (collection pipelines like .map/.filter/
                // .fold) the parameter binds the receiver's element taint;
                // other calls bind it untagged. Computed lazily, once per call.
                HashSet<string>? receiverTags = null;
                foreach (var arg in call.Arguments)
                {
                    if (arg is LambdaExpr lambda)
                    {
                        receiverTags ??= ReceiverElementTags(call, func, ctx, locals);
                        WalkLambda(lambda, receiverTags,
                            func, ctx, locals, declaredReturnTags, diagnostics);
                    }
                    else
                    {
                        WalkExpression(arg, func, ctx, locals, declaredReturnTags, diagnostics);
                    }
                }
                break;

            case LambdaExpr standaloneLambda:
                // A lambda outside a recognized call receiver still gets its body
                // walked (parameter untagged — no receiver element taint to bind).
                WalkLambda(standaloneLambda, new HashSet<string>(),
                    func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case MemberAccessExpr member:
                WalkExpression(member.Object, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case IndexExpr index:
                WalkExpression(index.Collection, func, ctx, locals, declaredReturnTags, diagnostics);
                WalkExpression(index.Index, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case WithExpr with:
                WalkExpression(with.Base, func, ctx, locals, declaredReturnTags, diagnostics);
                if (ctx.UpdateTargets.TryGetValue((with.Location, with.End), out var target))
                    CheckFieldAssignments(target.Name, with.Assignments,
                        func, ctx, locals, diagnostics, ctx.ContextForModule(target.ModuleName));
                foreach (var assignment in with.Assignments)
                {
                    foreach (var child in AstWalk.EvaluatedChildren(assignment))
                        WalkExpression(child, func, ctx, locals, declaredReturnTags, diagnostics);
                }
                break;

            case SomeExpr some:
                WalkExpression(some.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case IfExpr ife:
                WalkExpression(ife.Condition, func, ctx, locals, declaredReturnTags, diagnostics);
                WalkExpression(ife.ThenBranch, func, ctx, locals, declaredReturnTags, diagnostics);
                WalkExpression(ife.ElseBranch, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case MatchExpr match:
                WalkExpression(match.Subject, func, ctx, locals, declaredReturnTags, diagnostics);
                var matchSubject = InferMatchSubject(match, func, ctx, locals);
                foreach (var arm in match.Arms)
                {
                    // Pattern variables bind the destructured subject's taint
                    // (#467); guards run in the same scope and are checked too.
                    var armScope = ArmScope(matchSubject, arm, ctx, locals);
                    if (arm.Guard is not null)
                        WalkExpression(arm.Guard, func, ctx, armScope, declaredReturnTags, diagnostics);
                    // Block-bodied arms contain statements; their return
                    // statements are function return paths, but their trailing
                    // expression is the match's value, not a return path.
                    if (arm.Body is Block armBlock)
                        WalkBlock(armBlock, isReturnPosition: false, func, ctx,
                            armScope, declaredReturnTags, diagnostics);
                    else
                        WalkExpression(arm.Body, func, ctx, armScope, declaredReturnTags, diagnostics);
                }
                break;

            case ListExpr list:
                foreach (var element in list.Elements)
                    WalkExpression(element, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case TableExpr table:
            {
                var columns = InferTableColumns(table, func, ctx, locals);
                foreach (var row in table.Rows)
                    WalkExpression(row.Result, func, ctx, RowScope(columns, row, ctx, locals),
                        declaredReturnTags, diagnostics);
                break;
            }

            case RoundedExpr rounded:
                WalkExpression(rounded.Operand, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            default:
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Match-arm pattern bindings (#467)
    // -------------------------------------------------------------------------

    /// <summary>
    /// A match subject's taint, inferred once per match and reused for every
    /// arm's pattern bindings.
    /// </summary>
    private readonly record struct MatchSubject(
        HashSet<string> Tags,
        HashSet<string> DirectTags,
        BoundType? Type,
        RejectionHandling? Handling = null,
        HashSet<string>? RejectionTags = null);

    /// <summary>Infer the subject's taint and declared type, once per match.</summary>
    private static MatchSubject InferMatchSubject(
        MatchExpr match,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals)
    {
        var handling = RejectionSites.HandlingOf(match);
        return new(InferExpressionTags(match.Subject, func, ctx, locals),
            InferDirectTags(match.Subject, func, ctx, locals),
            ResolveSubjectType(match.Subject, func, ctx, locals),
            handling,
            handling is null ? null : InferRejectionTags(match.Subject, func, ctx, locals));
    }

    /// <summary>
    /// The taint a rejection payload of the handling form inherits. The
    /// callee's output summary describes its success value only, so the
    /// payload does not take it. A payload can carry the call's inputs, so it
    /// takes the receiver's and the arguments' tags, as an unresolved call's
    /// result does. The payload fields add their declared tags on binding.
    /// </summary>
    private static HashSet<string> InferRejectionTags(
        AstNode subject,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals)
    {
        var tags = new HashSet<string>();
        if (subject is not CallExpr call)
            return tags;
        if (call.Target is MemberAccessExpr member)
            tags.UnionWith(InferExpressionTags(member.Object, func, ctx, locals));
        foreach (var argument in call.Arguments)
            tags.UnionWith(InferExpressionTags(argument, func, ctx, locals));
        return tags;
    }

    /// <summary>
    /// A match arm's local scope: the enclosing locals extended with the arm's
    /// pattern bindings, each carrying the destructured subject's taint (#467).
    /// Destructuring a tagged value through a pattern must not launder its tag.
    /// Over the handling form (language reference §4.2) the value binding takes
    /// the subject's tags and the success type, and a kind's payload resolves
    /// its fields through the error union, not the success type. The payload
    /// takes the call's input tags, not the success value's.
    /// </summary>
    private static LocalScope ArmScope(
        MatchSubject subject,
        MatchArm arm,
        TaintContext ctx,
        LocalScope locals)
    {
        var scope = new LocalScope(locals);
        if (subject.Handling is { } handling)
        {
            if (RejectionSites.ValueBinding(handling, arm.Pattern) is { } value)
                scope.Bind(value.Name,
                    new HashSet<string>(subject.Tags),
                    new HashSet<string>(subject.DirectTags),
                    subject.Type ?? ctx.Bind(handling.Success));
            else if (ExpressionTypes.CaseOf(arm.Pattern) is not IdentifierExpr)
            {
                // A kind followed by a name binds the rejection whole (D16).
                if (arm.Pattern is BindingPattern { Name: var kindValue })
                    scope.Bind(kindValue.Name,
                        new HashSet<string>(subject.RejectionTags ?? new HashSet<string>()),
                        new HashSet<string>(),
                        ctx.Bind(handling.Errors));
                BindVariantPattern(
                    ExpressionTypes.CaseOf(arm.Pattern), subject.RejectionTags ?? new HashSet<string>(),
                    ctx.Bind(handling.Errors), ctx, scope, ctx.Analysis?.ErrorDomainOf(handling));
            }
            return scope;
        }
        BindTopPattern(arm.Pattern, subject.Tags, subject.DirectTags, subject.Type, ctx, scope);
        return scope;
    }

    /// <summary>Infer each table column's taint and declared type, once per table.</summary>
    private static List<MatchSubject> InferTableColumns(
        TableExpr table,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals) =>
        table.InputVars
            .Select(column => new MatchSubject(
                InferExpressionTags(column, func, ctx, locals),
                InferDirectTags(column, func, ctx, locals),
                ResolveSubjectType(column, func, ctx, locals)))
            .ToList();

    /// <summary>
    /// A table row's local scope: each column pattern binds that column's
    /// taint exactly as a match arm binds its subject's. Columns bind left to
    /// right, so a name repeated across columns takes its last column.
    /// </summary>
    private static LocalScope RowScope(
        List<MatchSubject> columns,
        TableRow row,
        TaintContext ctx,
        LocalScope locals)
    {
        var scope = new LocalScope(locals);
        for (var i = 0; i < row.Patterns.Count && i < columns.Count; i++)
            BindTopPattern(row.Patterns[i], columns[i].Tags, columns[i].DirectTags, columns[i].Type, ctx, scope);
        return scope;
    }

    /// <summary>
    /// Bind a whole arm or cell pattern. A PascalCase name at the top is a
    /// case and binds nothing (§4.7.6, #611, #1241 D16), so a body that reads the same
    /// name reads the enclosing declaration and keeps its tags.
    /// </summary>
    private static void BindTopPattern(
        AstNode pattern,
        HashSet<string> subjectTags,
        HashSet<string> subjectDirect,
        BoundType? subjectType,
        TaintContext ctx,
        LocalScope scope)
    {
        if (pattern is not IdentifierExpr)
            BindArmPattern(pattern, subjectTags, subjectDirect, subjectType, ctx, scope);
    }

    /// <summary>
    /// The declared type of a match subject, when statically known: an
    /// identifier's declared type, a call's resolved callee return type, or a
    /// field projection's declared field type. Used to resolve bare variant
    /// patterns; unknown subjects return null (bindings then carry the
    /// subject's taint but no variant-field tags).
    /// </summary>
    private static BoundType? ResolveSubjectType(
        AstNode subject,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals)
    {
        switch (subject)
        {
            case IdentifierExpr id:
                return DeclaredTypeOf(id.Name, func, ctx, locals);

            // A call subject has the resolved callee's declared return type,
            // bound in the module that declares the callee.
            case CallExpr call when ResolveCallee(call.Target, ctx) is { Declaration: FunctionDecl callee }:
                return ctx.Bind(callee.ReturnType);

            // An update yields its base's type, so a chained `with` resolves.
            case WithExpr with:
                return ResolveSubjectType(with.Base, func, ctx, locals);

            // A payload construction, `C.Mark.Spot(w)` or
            // `C.Mark.Spot { Where: w }`, has the union its owner binds, as the
            // binder types it, unless a local takes the qualifier's name.
            case CallExpr or ConstructExpr when ctx.Analysis is { } analysis:
                return ExpressionTypes.Read(
                    subject, NoNames, NoTypes, null, analysis,
                    LeadingName(subject) is { } lead
                    && (locals.IsBound(lead) || func.Params.Any(p => p.Name == lead))
                        ? new HashSet<string>(StringComparer.Ordinal) { lead }
                        : null);

            // A field projection has the accessed field's declared type,
            // looked up through the object's type, at any depth.
            case MemberAccessExpr member when
                ResolveSubjectType(member.Object, func, ctx, locals) is { } objectType:
                return ctx.Analysis?.MemberTypeOf(objectType, member.MemberName);

            default:
                return null;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> NoNames =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, TypeRef> NoTypes =
        new Dictionary<string, TypeRef>(StringComparer.Ordinal);

    /// <summary>The first segment of a qualified call target or construction
    /// type, or null.</summary>
    private static string? LeadingName(AstNode node) => node switch
    {
        CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: > 0 } target } => target.Parts[0],
        ConstructExpr construct => construct.Type.Name.Split('.')[0],
        _ => null,
    };

    /// <summary>
    /// A <c>let</c>'s type: its annotation, or else the type of its value, so
    /// a local bound to a call's result reads its fields in the module that
    /// declares the result type.
    /// </summary>
    private static BoundType? LetType(
        LetStatement let, FunctionDecl func, TaintContext ctx, LocalScope locals) =>
        let.TypeAnnotation is not null
            ? ctx.Bind(let.TypeAnnotation)
            : ResolveSubjectType(let.Value, func, ctx, locals);

    /// <summary>The type of an arm's binder: the type the typing pass
    /// records for it, else <paramref name="fallback"/>, the type of the value
    /// the pattern position holds.</summary>
    private static BoundType? BinderType(AstNode binder, BoundType? fallback, TaintContext ctx) =>
        ctx.Analysis?.Typed.TypeOf(binder) ?? fallback;

    /// <summary>
    /// Bind the variables a match pattern introduces into <paramref name="scope"/>,
    /// recursing through nested patterns so no nesting depth launders taint.
    /// A bare name in a payload position binds the payload; <c>Some(p)</c> recurses
    /// into its payload pattern with the subject's taint; a variant pattern
    /// recurses into each payload position with the subject's taint plus that
    /// field's own declared propagating tags. Literal, comparison, wildcard,
    /// and <c>None</c> patterns bind nothing.
    /// </summary>
    private static void BindArmPattern(
        AstNode pattern,
        HashSet<string> subjectTags,
        HashSet<string> subjectDirect,
        BoundType? subjectType,
        TaintContext ctx,
        LocalScope scope)
    {
        switch (pattern)
        {
            // A name that binds the matched value whole: a lowercase name at
            // the top (the wildcard case) or after a case (#1241, D16). It
            // carries the subject's taint, and its case binds as it would alone.
            // The name holds the value its case narrows to: a type case's
            // value (`Card c` over a `Pay` is a `Card`), an inline case's
            // payload, as the typing pass records it (#1241, D8).
            case BindingPattern binding:
                scope.Bind(binding.Name.Name,
                    new HashSet<string>(subjectTags),
                    new HashSet<string>(subjectDirect),
                    BinderType(binding.Name, subjectType, ctx));
                BindArmPattern(binding.Case, subjectTags, subjectDirect, subjectType, ctx, scope);
                break;

            // A payload variable binds the matched value; its declared type,
            // when known, is carried through for precise member-access lookup.
            // A PascalCase name is a case and binds nothing (D16).
            case IdentifierExpr id when ExpressionTypes.IsBinder(id):
                scope.Bind(id.Name,
                    new HashSet<string>(subjectTags),
                    new HashSet<string>(subjectDirect),
                    BinderType(id, subjectType, ctx));
                break;

            // `Some(p)` — p matches the unwrapped payload, carrying the
            // subject's taint. Its element type is unknown (no generic-arg
            // tracking), so nested bare variants resolve no fields.
            case SomeExpr some:
                BindArmPattern(some.Value, subjectTags, subjectDirect, null, ctx, scope);
                break;

            // Variant destructuring: `Type.Variant(p, ...)` or bare `Variant(p, ...)`.
            case CallExpr call:
                BindVariantPattern(call, subjectTags, subjectType, ctx, scope);
                break;

            // The named-record spelling `Variant { Field: p, ... }` binds the
            // same payload positions by field name.
            case ConstructExpr ctor:
                BindVariantPattern(ctor, subjectTags, subjectType, ctx, scope);
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Bind a variant pattern's payload positions, positional or named. Each position carries the
    /// subject's taint together with the propagating tags declared on the
    /// corresponding variant field, so both a tagged subject and a tagged
    /// payload field flow into the binding; the recursion hands the field's
    /// declared type down so nested patterns keep resolving. The variant's
    /// fields are resolved by the qualified pattern name, or (for a bare
    /// variant) through the subject's declared type.
    /// </summary>
    /// <param name="errors">The error union of a handling form's kind arm,
    /// read in the module that declares it; its variant's fields answer in
    /// place of a lookup by name in this module.</param>
    private static void BindVariantPattern(
        AstNode pattern,
        HashSet<string> subjectTags,
        BoundType? subjectType,
        TaintContext ctx,
        LocalScope scope,
        VariantDomain? errors = null)
    {
        var variant = MatchArmSubsumption.VariantName(pattern);
        // A qualified pattern names the union its qualifier binds in this
        // module. A qualifier that binds nothing here, such as an import alias
        // whose list leaves the union out, names the subject's union when the
        // names agree, as analysis reads it.
        var owner = ExpressionTypes.PatternUnionOwner(pattern, ctx.Analysis) is { } written
            ? ctx.Analysis?.BindPatternQualifier(pattern)
              ?? (subjectType?.Identity is BoundTypeIdentity.Declared { Name: var subjectName }
                  && string.Equals(written, subjectName, StringComparison.Ordinal)
                      ? subjectType
                      : null)
            : subjectType;
        var domain = errors ?? (owner is not null ? ctx.VariantDomainOf(owner) : null);
        var fields = variant is not null ? domain?.PayloadOf(variant) : null;
        var declaringModule = domain?.DeclaringModule;
        // A named destructure of a type case reads the fields of the shape or
        // entity the case holds, and one of a shape-typed position the
        // fields of that shape (#1241, D8): the typing pass records the type
        // the head reads (`Card` in `Card { Number: n }` over a `Pay`), and
        // its declaration holds the fields, their tags and their module. The
        // case's stand-in in the union's domain declares no fields.
        if (errors is null
            && pattern is ConstructExpr { Type: var head }
            && ctx.Analysis?.Typed.TypeOf(head) is { } read
            && ctx.Analysis.ResolvedDeclarationOf(read) is { Declaration: ShapeDecl or EntityDecl } record)
        {
            fields = record.Declaration is ShapeDecl shape ? shape.Fields : ((EntityDecl)record.Declaration).Fields;
            declaringModule = record.Module.Name;
        }

        IEnumerable<(FieldDecl? Field, AstNode Pattern)> positions = pattern switch
        {
            CallExpr call => call.Arguments
                .Select((argument, i) => (
                    Field: fields is not null && i < fields.Count ? fields[i] : (FieldDecl?)null,
                    Pattern: argument)),
            ConstructExpr ctor => ctor.Assignments
                .Where(assignment => assignment.Path.Count == 1)
                .Select(assignment => (
                    Field: fields?.FirstOrDefault(f => string.Equals(f.Name, assignment.Path[0], StringComparison.Ordinal)),
                    Pattern: assignment.Value)),
            _ => Enumerable.Empty<(FieldDecl?, AstNode)>(),
        };

        // A field's tag propagates as its declaring module says, as a shape
        // field's does (GetFieldTags), and its type is bound there too.
        var tagContext = declaringModule is { } declaring ? ctx.ContextForModule(declaring) : ctx;
        foreach (var (field, subPattern) in positions)
        {
            var tags = subjectTags;
            BoundType? fieldType = null;
            if (field is not null)
            {
                fieldType = tagContext.Bind(field.Type);
                foreach (var tag in field.Tags)
                {
                    if (!tagContext.IsPropagating(tag.Name))
                        continue;
                    if (ReferenceEquals(tags, subjectTags))
                        tags = new HashSet<string>(subjectTags);
                    tags.Add(tag.Name);
                }
            }

            // The binding's taint is entirely inherited (subject ∪ field): its
            // direct taint equals its full taint — there is no structural
            // containment to strip, as with a fresh construct.
            BindArmPattern(subPattern, tags, tags, fieldType, ctx, scope);
        }
    }

    // -------------------------------------------------------------------------
    // Lambda bodies (#497)
    // -------------------------------------------------------------------------

    /// <summary>
    /// The taint a collection-pipeline lambda parameter inherits: the taint of
    /// the call's receiver (the object of a <c>receiver.method(lambda)</c>
    /// member call), so an element destructured from a tagged collection keeps
    /// the collection's taint. Non-member calls contribute nothing.
    /// </summary>
    private static HashSet<string> ReceiverElementTags(
        CallExpr call,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals) =>
        call.Target is MemberAccessExpr member
            ? InferExpressionTags(member.Object, func, ctx, locals)
            : new HashSet<string>();

    /// <summary>
    /// Walk a lambda body in a scope where its parameter carries
    /// <paramref name="parameterTags"/> (the receiver collection's element
    /// taint). The parameter and any captured tainted locals are then checked
    /// against the governance rules inside the body (#497).
    /// </summary>
    private static void WalkLambda(
        LambdaExpr lambda,
        HashSet<string> parameterTags,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        var scope = new LocalScope(locals);
        if (lambda.Parameter != "_")
        {
            // One set serves both maps — LocalScope never mutates stored sets.
            var tags = new HashSet<string>(parameterTags);
            scope.Bind(lambda.Parameter, tags, tags, null);
        }
        WalkExpression(lambda.Body, func, ctx, scope, declaredReturnTags, diagnostics);
    }

    // -------------------------------------------------------------------------
    // Declassification contract (TRULIC2046)
    // -------------------------------------------------------------------------

    private static void CheckReturnPath(
        AstNode returned,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string> declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        var inferred = InferExpressionTags(returned, func, ctx, locals);

        foreach (var tag in inferred.OrderBy(t => t, StringComparer.Ordinal))
        {
            if (declaredReturnTags.Contains(tag))
                continue;

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TagDeclassificationViolation,
                $"Propagating tag '@{tag}' on the returned value violates the " +
                    $"declassification contract of function '{func.Name}': " +
                    $"its return type is not annotated with '@{tag}'",
                DiagnosticSeverity.Error,
                returned.Location));
        }
    }

    // -------------------------------------------------------------------------
    // Field-assignment propagation (TRULIC2023)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Check the field assignments of a construction or of a <c>with</c>
    /// update. A propagating tag on an assigned value must also sit on the
    /// target field, or the flow is a TRULIC2023 at the assignment. Both
    /// spellings write the same field of the same type, so both ask this one
    /// question (#979).
    /// </summary>
    private static void CheckFieldAssignments(
        string targetTypeName,
        IReadOnlyList<AstNode> assignments,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        List<Diagnostic> diagnostics,
        TaintContext? targetContext = null)
    {
        // Check if the target shape has field-level tag annotations
        var targetFieldTags = (targetContext ?? ctx).GetFieldTags(targetTypeName);

        foreach (var assignment in assignments)
        {
            if (AssignedField(assignment) is not { } target) continue;

            // Infer tags on the value being assigned
            var valueTags = InferExpressionTags(target.Value, func, ctx, locals);
            if (valueTags.Count == 0) continue;

            foreach (var tag in valueTags.OrderBy(t => t, StringComparer.Ordinal))
            {
                // If the target field doesn't carry the same propagating tag,
                // this is a violation. Checked inline to avoid allocating an
                // empty set for every untagged field.
                var fieldIsTagged = targetFieldTags is not null &&
                                    targetFieldTags.TryGetValue(target.Field, out var targetTags) &&
                                    targetTags.Contains(tag);
                if (!fieldIsTagged)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagPropagationViolation,
                        $"Propagating tag '@{tag}' on data flows into field '{target.Field}' " +
                            $"of '{targetTypeName}' which is not tagged with '@{tag}'",
                        DiagnosticSeverity.Warning,
                        target.Location));
                }
            }
        }
    }

    /// <summary>
    /// The target field, the assigned value and the location of one
    /// assignment node, or null when the node names no field. A map entry
    /// computes a key instead of naming a field (<see cref="FieldAssignment.Key"/>),
    /// and a deep path answers with its first segment, which is the field of
    /// the type under check.
    /// </summary>
    private static (string Field, AstNode Value, SourceLocation Location)? AssignedField(
        AstNode assignment) =>
        assignment switch
        {
            FieldAssignment { Path.Count: > 0 } field =>
                (field.Path[0], field.Value, field.Location),
            IndexedFieldAssignment { Segments.Count: > 0 } indexed =>
                (indexed.Segments[0].FieldName, indexed.Value, indexed.Location),
            _ => null,
        };

    // -------------------------------------------------------------------------
    // Variant construction propagation (TRULIC2023 for events and errors)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Check a union/error variant construction (<c>Type.Variant(args)</c> or
    /// <c>Alias.Type.Variant(args)</c>): each argument's propagating tags must
    /// appear on the corresponding variant field, otherwise the emit/reject
    /// leaks tagged data out of the function boundary.
    /// </summary>
    private static void CheckVariantConstructionArgs(
        CallExpr call,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        List<Diagnostic> diagnostics)
    {
        if (call.Target is not QualifiedIdentifierExpr qid || qid.Parts.Count < 2)
            return;

        // Type.Variant(...) or Alias.Type.Variant(...)
        var typeName = string.Join(".", qid.Parts.Take(qid.Parts.Count - 1));
        var variantName = qid.Parts[qid.Parts.Count - 1];

        var variantFields = ctx.GetVariantFields(typeName, variantName);
        if (variantFields is null)
            return;

        var displayName = $"{typeName}.{variantName}";
        var argCount = Math.Min(call.Arguments.Count, variantFields.Count);
        for (var i = 0; i < argCount; i++)
        {
            // Variant constructions are positional — ParseCallArg never
            // produces named arguments.
            var value = call.Arguments[i];
            var field = variantFields[i];

            var valueTags = InferExpressionTags(value, func, ctx, locals);
            if (valueTags.Count == 0)
                continue;

            foreach (var tag in valueTags.OrderBy(t => t, StringComparer.Ordinal))
            {
                // Variant fields carry at most a couple of tags — a linear scan
                // beats allocating a set per argument.
                var fieldIsTagged = false;
                foreach (var fieldTag in field.Tags)
                {
                    if (fieldTag.Name == tag)
                    {
                        fieldIsTagged = true;
                        break;
                    }
                }
                if (!fieldIsTagged)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagPropagationViolation,
                        $"Propagating tag '@{tag}' on data flows into field '{field.Name}' " +
                            $"of '{displayName}' which is not tagged with '@{tag}'",
                        DiagnosticSeverity.Warning,
                        value.Location));
                }
            }
        }
    }

    // -------------------------------------------------------------------------
    // Expression tag inference
    // -------------------------------------------------------------------------

    /// <summary>
    /// Infer which propagating tags an expression carries. Expressions that
    /// structurally combine values (binary operators, branches, collections,
    /// updates) union the tags of their constituents — the union rule.
    /// </summary>
    private static HashSet<string> InferExpressionTags(
        AstNode expr,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals)
    {
        var tags = new HashSet<string>();

        switch (expr)
        {
            // Expression-statement wrappers (match arm bodies) are transparent.
            case ExprStatement exprStmt:
                tags.UnionWith(InferExpressionTags(exprStmt.Expression, func, ctx, locals));
                break;

            case IdentifierExpr id:
                // Locals shadow parameters: a let rebinding (or a transfer-mode
                // parameter marker) takes precedence over the declaration.
                if (locals.TryGetTags(id.Name, out var localTags))
                {
                    tags.UnionWith(localTags);
                    break;
                }

                // Parameter with propagating tags
                var param = func.Params.FirstOrDefault(p => p.Name == id.Name);
                if (param is not null)
                {
                    foreach (var tag in param.Tags)
                        if (ctx.IsPropagating(tag.Name))
                            tags.Add(tag.Name);

                    // Containment: a parameter whose type declares propagating
                    // tagged fields carries that data — returning or passing
                    // the whole value moves the tagged data with it, exactly
                    // like a freshly constructed value of the same type.
                    tags.UnionWith(ContainmentTags(param.Type.Name, ctx));
                }
                break;

            case MemberAccessExpr member:
                // Accessing a field of an object with a known type (a
                // parameter, a let, a call or a field of one): the field's own tags plus
                // the object's *direct* taint. The type's containment taint
                // (tags on *other* fields) does not project onto this field —
                // accessing an untagged field of a PII-carrying shape extracts
                // clean data — but a tag applied to the object itself (a @PII
                // parameter annotation) covers every projection of it.
                if (ResolveSubjectType(member.Object, func, ctx, locals) is { } objectType &&
                    ctx.GetFieldTags(objectType) is { } fieldTags)
                {
                    // Field tags are pre-filtered to propagating ones (judged
                    // in the type's defining module).
                    if (fieldTags.TryGetValue(member.MemberName, out var fieldTagSet))
                        tags.UnionWith(fieldTagSet);
                    // Direct taint, computed exactly from declarations — never
                    // by subtracting containment, which would erase a direct
                    // tag that shares its name with a field tag. A field of an
                    // inline case a pattern narrowed to (`Cash c => c.Note`)
                    // carries the subject's taint, as the same field bound by
                    // position (`Cash(note)`) does.
                    tags.UnionWith(objectType.Identity is BoundTypeIdentity.Case
                        ? InferExpressionTags(member.Object, func, ctx, locals)
                        : InferDirectTags(member.Object, func, ctx, locals));
                }
                else
                {
                    // Unknown object type or field map: conservative — inherit
                    // the object's full taint (direct + containment).
                    tags.UnionWith(InferExpressionTags(member.Object, func, ctx, locals));
                }
                break;

            case CallExpr call:
                // A resolvable callee contributes its output summary — the
                // declared ReturnTags when annotated (checked contract for
                // bodied functions, trusted for externs), or a parameter-to-
                // output transfer function when unannotated. Markers in the
                // summary expand to the actual arguments' tags, so taint
                // transfers through helpers. Inference runs against the
                // callee's defining module so selective imports can't hide
                // its tags/shapes.
                var calleeEntry = ResolveCallee(call.Target, ctx);
                if (calleeEntry?.Declaration is FunctionDecl callee)
                {
                    var summary = InferCalleeOutputSummary(callee, ctx.ContextForModule(calleeEntry.ModuleName));
                    tags.UnionWith(ExpandSummaryAtCallSite(summary, call, func, ctx, locals));
                }
                else
                {
                    // Unresolved or non-function callee: transparent — the
                    // union of the receiver's and the arguments' tags (so
                    // method-style calls like email.split("@") keep the
                    // receiver's taint on the result).
                    tags.UnionWith(InferExpressionTags(call.Target, func, ctx, locals));
                    foreach (var arg in call.Arguments)
                        tags.UnionWith(InferExpressionTags(arg, func, ctx, locals));
                }
                break;

            case BinaryExpr bin:
                // The union rule: `a + b` carries the tags of both operands.
                tags.UnionWith(InferExpressionTags(bin.Left, func, ctx, locals));
                tags.UnionWith(InferExpressionTags(bin.Right, func, ctx, locals));
                break;

            case UnaryExpr un:
                tags.UnionWith(InferExpressionTags(un.Operand, func, ctx, locals));
                break;

            case IfExpr ife:
                // Explicit flows only: the value comes from a branch, not the condition.
                tags.UnionWith(InferExpressionTags(ife.ThenBranch, func, ctx, locals));
                tags.UnionWith(InferExpressionTags(ife.ElseBranch, func, ctx, locals));
                break;

            case MatchExpr match:
                var matchSubject = InferMatchSubject(match, func, ctx, locals);
                foreach (var arm in match.Arms)
                {
                    // Pattern bindings carry the subject's taint into the arm's
                    // value, so a destructured tagged value stays tainted (#467).
                    var armScope = ArmScope(matchSubject, arm, ctx, locals);
                    // A block-bodied arm's value is its trailing expression.
                    if (arm.Body is Block armBlock)
                    {
                        if (armBlock.TrailingExpr is not null)
                            tags.UnionWith(InferExpressionTags(armBlock.TrailingExpr, func, ctx, armScope));
                    }
                    else
                    {
                        tags.UnionWith(InferExpressionTags(arm.Body, func, ctx, armScope));
                    }
                }
                break;

            case LambdaExpr lambda:
                // A lambda's value is its body's taint (its parameter is bound at
                // the walk site when the receiver collection is tagged).
                tags.UnionWith(InferExpressionTags(lambda.Body, func, ctx, locals));
                break;

            case WithExpr with:
                tags.UnionWith(InferExpressionTags(with.Base, func, ctx, locals));
                foreach (var assignment in with.Assignments)
                {
                    var value = assignment switch
                    {
                        FieldAssignment fa => fa.Value,
                        IndexedFieldAssignment ifa => ifa.Value,
                        _ => null,
                    };
                    if (value is not null)
                        tags.UnionWith(InferExpressionTags(value, func, ctx, locals));
                }
                break;

            case SomeExpr some:
                tags.UnionWith(InferExpressionTags(some.Value, func, ctx, locals));
                break;

            case IndexExpr index:
                tags.UnionWith(InferExpressionTags(index.Collection, func, ctx, locals));
                break;

            case ListExpr list:
                foreach (var element in list.Elements)
                    tags.UnionWith(InferExpressionTags(element, func, ctx, locals));
                break;

            case TableExpr table:
            {
                var columns = InferTableColumns(table, func, ctx, locals);
                foreach (var row in table.Rows)
                    tags.UnionWith(InferExpressionTags(row.Result, func, ctx, RowScope(columns, row, ctx, locals)));
                break;
            }

            case RoundedExpr rounded:
                tags.UnionWith(InferExpressionTags(rounded.Operand, func, ctx, locals));
                break;

            case ConstructExpr construct:
                // A constructed value carries the propagating tags its type
                // declares on fields (holding a User with a @PII Email field is
                // holding PII) AND the tags of the values assigned into it —
                // putting @PII data into an untagged field is a TRULIC2023
                // warning at the field, but the constructed value still
                // physically contains that data.
                tags.UnionWith(ContainmentTags(construct.Type.Name, ctx));
                foreach (var assignment in construct.Assignments)
                    tags.UnionWith(InferExpressionTags(assignment.Value, func, ctx, locals));
                break;

            default:
                break;
        }

        return tags;
    }

    /// <summary>
    /// The tags applied to a value itself, excluding its type's structural
    /// containment: a parameter's own <c>@Tag</c> annotations, a local's
    /// recorded direct tags, nothing for a fresh construct. Falls back to the
    /// full inference (conservative) for compound expressions.
    /// </summary>
    private static HashSet<string> InferDirectTags(
        AstNode expr,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals)
    {
        switch (expr)
        {
            case IdentifierExpr id:
                if (locals.IsBound(id.Name))
                    return new HashSet<string>(locals.GetDirectTags(id.Name));

                var directTags = new HashSet<string>();
                var param = func.Params.FirstOrDefault(p => p.Name == id.Name);
                if (param is not null)
                {
                    foreach (var tag in param.Tags)
                        if (ctx.IsPropagating(tag.Name))
                            directTags.Add(tag.Name);
                }
                return directTags;

            // A fresh construct's taint is entirely structural.
            case ConstructExpr:
                return new HashSet<string>();

            default:
                return InferExpressionTags(expr, func, ctx, locals);
        }
    }

    // -------------------------------------------------------------------------
    // Callee resolution and output-tag inference
    // -------------------------------------------------------------------------

    /// <summary>
    /// Resolve a call target to its symbol entry (declaration + defining
    /// module) through the symbol table: bare names (<c>Anonymize</c>) and
    /// qualified names (<c>Shared.Anonymize</c>). Method-style receivers
    /// (UFCS, pre-rewrite) and anything else stay unresolved → the caller
    /// falls back to the transparent argument union.
    /// </summary>
    private static SymbolEntry? ResolveCallee(AstNode target, TaintContext ctx)
    {
        var name = target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr q => string.Join(".", q.Parts),
            _ => null,
        };
        if (name is null)
            return null;

        return ctx.Symbols.ResolveFunction(name);
    }

    /// <summary>
    /// Synthetic tag marking "the taint of parameter i flows here" inside a
    /// callee's output summary. Expanded at every call site with the actual
    /// argument's tags — never visible outside summaries.
    /// </summary>
    private static string ParamMarker(int index) => "\u0001param:" + index;

    private static bool TryParseParamMarker(string tag, out int index)
    {
        index = -1;
        return tag.StartsWith("\u0001param:", StringComparison.Ordinal) &&
               int.TryParse(tag.Substring("\u0001param:".Length), out index);
    }

    /// <summary>
    /// The callee's output summary: a parameter-to-output transfer function.
    /// Real tags are constants (field accesses, constructs, nested-call
    /// constants); parameter markers stand for "whatever the actual argument
    /// carries". Memoized per analysis run; a visited-set breaks recursion.
    /// <list type="bullet">
    /// <item>annotated → declared ReturnTags (absolute — the checked/trusted contract)</item>
    /// <item>unannotated bodied → inferred from its return paths with parameters
    /// bound to markers, so argument taint transfers through the call</item>
    /// <item>body-less or cyclic → all-parameter markers ∪ declared propagating
    /// parameter tags (assume everything flows)</item>
    /// </list>
    /// </summary>
    private static HashSet<string> InferCalleeOutputSummary(FunctionDecl callee, TaintContext ctx)
    {
        if (ctx.OutputTagsCache.TryGetValue(callee, out var cached))
            return cached;

        // Cycle: conservative all-flows summary without caching, so the
        // outermost (non-cyclic) query still computes and caches the real one.
        if (!ctx.InProgress.Add(callee))
            return AllFlowsSummary(callee, ctx);

        try
        {
            HashSet<string> summary;
            if (callee.ReturnTags.Count > 0)
            {
                // The declared annotation is the callee's interface: checked
                // for bodied functions (TRULIC2046), trusted for externs.
                summary = new HashSet<string>();
                foreach (var tag in callee.ReturnTags)
                    if (ctx.IsPropagating(tag.Name))
                        summary.Add(tag.Name);
            }
            else if (callee.Body is not null)
            {
                // Unannotated: infer from the callee's actual return paths with
                // each parameter bound to its marker — the call site substitutes
                // the actual argument's tags.
                summary = new HashSet<string>();
                var locals = new LocalScope();
                for (var i = 0; i < callee.Params.Count; i++)
                    locals.Bind(callee.Params[i].Name,
                        new HashSet<string> { ParamMarker(i) },
                        new HashSet<string> { ParamMarker(i) },
                        ctx.Bind(callee.Params[i].Type));
                CollectReturnPathTags(callee.Body, isReturnPosition: true, callee, ctx, locals, summary);
            }
            else
            {
                // Unannotated and body-less (extern): the body is unknown —
                // assume every argument flows to the output.
                summary = AllFlowsSummary(callee, ctx);
            }

            ctx.OutputTagsCache[callee] = summary;
            return summary;
        }
        finally
        {
            ctx.InProgress.Remove(callee);
        }
    }

    /// <summary>All-parameter markers plus declared propagating parameter tags.</summary>
    private static HashSet<string> AllFlowsSummary(FunctionDecl callee, TaintContext ctx)
    {
        var summary = PropagatingParamTags(callee, ctx);
        for (var i = 0; i < callee.Params.Count; i++)
            summary.Add(ParamMarker(i));
        return summary;
    }

    /// <summary>
    /// Expand a callee summary at a call site: parameter markers become the
    /// actual arguments' inferred tags; constants pass through.
    /// </summary>
    private static HashSet<string> ExpandSummaryAtCallSite(
        HashSet<string> summary,
        CallExpr call,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals)
    {
        var tags = new HashSet<string>();
        foreach (var entry in summary)
        {
            if (TryParseParamMarker(entry, out var index))
            {
                if (index >= 0 && index < call.Arguments.Count)
                    tags.UnionWith(InferExpressionTags(call.Arguments[index], func, ctx, locals));
            }
            else
            {
                tags.Add(entry);
            }
        }
        return tags;
    }

    /// <summary>
    /// Expand a function's own summary against its declared parameters — used
    /// when checking the function's verify tag assertions: marker i becomes
    /// parameter i's declared propagating tags plus its type's containment tags.
    /// </summary>
    private static HashSet<string> ExpandSummaryForSelf(
        HashSet<string> summary,
        FunctionDecl func,
        TaintContext ctx)
    {
        var tags = new HashSet<string>();
        foreach (var entry in summary)
        {
            if (TryParseParamMarker(entry, out var index))
            {
                if (index < 0 || index >= func.Params.Count)
                    continue;
                var param = func.Params[index];
                foreach (var tag in param.Tags)
                    if (ctx.IsPropagating(tag.Name))
                        tags.Add(tag.Name);
                tags.UnionWith(ContainmentTags(param.Type.Name, ctx));
            }
            else
            {
                tags.Add(entry);
            }
        }
        return tags;
    }

    /// <summary>
    /// Accumulate the tags of every return path in a block: return statements
    /// (including those inside nested if-blocks and match-arm blocks) and the
    /// trailing expression of blocks in return position.
    /// </summary>
    private static void CollectReturnPathTags(
        Block block,
        bool isReturnPosition,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string> output)
    {
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case LetStatement let:
                    locals.Bind(let.Name,
                        InferExpressionTags(let.Value, func, ctx, locals),
                        InferDirectTags(let.Value, func, ctx, locals),
                        LetType(let, func, ctx, locals));
                    break;

                case ReturnStatement ret:
                    output.UnionWith(InferExpressionTags(ret.Value, func, ctx, locals));
                    break;

                case IfStatement ifs:
                    CollectReturnPathTags(ifs.ThenBlock, isReturnPosition, func, ctx,
                        new LocalScope(locals), output);
                    if (ifs.ElseBlock is not null)
                        CollectReturnPathTags(ifs.ElseBlock, isReturnPosition, func, ctx,
                            new LocalScope(locals), output);
                    break;

                case ExprStatement { Expression: MatchExpr match }:
                    CollectMatchStatementReturnTags(match, isReturnPosition: true, func, ctx, locals, output);
                    break;

                default:
                    break;
            }
        }

        if (block.TrailingExpr is null)
            return;

        // A statement-shaped trailing match returns through its arms, not as a
        // value; everything else returns the trailing value itself.
        if (block.TrailingExpr is MatchExpr trailingMatch &&
            BlockReturnSemantics.IsStatementShaped(trailingMatch))
        {
            CollectMatchStatementReturnTags(trailingMatch, isReturnPosition, func, ctx, locals, output);
            return;
        }

        if (isReturnPosition)
            output.UnionWith(InferExpressionTags(block.TrailingExpr, func, ctx, locals));
    }

    /// <summary>
    /// Collect the return-path tags of a statement-position (or statement-shaped
    /// trailing) match: block arms return via their statements and trailing
    /// expressions; <c>return</c>-statement arms return their value directly;
    /// a bare <c>if</c> arm returns through its branches and a bare nested
    /// match through its own arms (#1355), the same arm kinds
    /// <see cref="BlockReturnSemantics.ReturnedExpressions"/> reads.
    /// </summary>
    private static void CollectMatchStatementReturnTags(
        MatchExpr match,
        bool isReturnPosition,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals,
        HashSet<string> output)
    {
        var subject = InferMatchSubject(match, func, ctx, locals);
        foreach (var arm in match.Arms)
        {
            // Pattern bindings carry the subject's taint into the arm (#467), so
            // a value destructured and returned keeps its tag through summaries.
            var armScope = ArmScope(subject, arm, ctx, locals);
            switch (arm.Body)
            {
                case Block armBlock:
                    CollectReturnPathTags(armBlock, isReturnPosition, func, ctx,
                        armScope, output);
                    break;

                case ReturnStatement ret:
                    output.UnionWith(InferExpressionTags(ret.Value, func, ctx, armScope));
                    break;

                case IfStatement armIf:
                    CollectReturnPathTags(armIf.ThenBlock, isReturnPosition, func, ctx,
                        new LocalScope(armScope), output);
                    if (armIf.ElseBlock is not null)
                        CollectReturnPathTags(armIf.ElseBlock, isReturnPosition, func, ctx,
                            new LocalScope(armScope), output);
                    break;

                case ExprStatement { Expression: MatchExpr nested }:
                    CollectMatchStatementReturnTags(nested, isReturnPosition, func, ctx, armScope, output);
                    break;

                default:
                    break;
            }
        }
    }

    private static HashSet<string> PropagatingParamTags(FunctionDecl func, TaintContext ctx)
    {
        var tags = new HashSet<string>();
        foreach (var param in func.Params)
        {
            foreach (var tag in param.Tags)
            {
                if (ctx.IsPropagating(tag.Name))
                    tags.Add(tag.Name);
            }
        }
        return tags;
    }

    // -------------------------------------------------------------------------
    // Local bindings
    // -------------------------------------------------------------------------

    /// <summary>
    /// Let-bound locals in scope: each binding carries its inferred tags (so
    /// rebinding can't launder taint) and, when the let is type-annotated, its
    /// declared type name (so member access gets precise field-tag lookup).
    /// </summary>
    private sealed class LocalScope
    {
        private static readonly HashSet<string> Empty = new();

        private readonly Dictionary<string, HashSet<string>> _tags;
        private readonly Dictionary<string, HashSet<string>> _directTags;
        private readonly Dictionary<string, BoundType> _types;

        public LocalScope()
        {
            _tags = new Dictionary<string, HashSet<string>>();
            _directTags = new Dictionary<string, HashSet<string>>();
            _types = new Dictionary<string, BoundType>();
        }

        /// <summary>Branch-local copy: bindings added inside don't leak out.</summary>
        public LocalScope(LocalScope parent)
        {
            _tags = new Dictionary<string, HashSet<string>>(parent._tags);
            _directTags = new Dictionary<string, HashSet<string>>(parent._directTags);
            _types = new Dictionary<string, BoundType>(parent._types);
        }

        public void Bind(string name, HashSet<string> tags, HashSet<string> directTags, BoundType? declaredType)
        {
            _tags[name] = tags;
            _directTags[name] = directTags;
            if (declaredType is not null)
                _types[name] = declaredType;
            else
                _types.Remove(name);
        }

        public bool TryGetTags(string name, out HashSet<string> tags) =>
            _tags.TryGetValue(name, out tags!);

        public bool IsBound(string name) => _tags.ContainsKey(name);

        /// <summary>The binding's direct tags — read-only by contract.</summary>
        public HashSet<string> GetDirectTags(string name) =>
            _directTags.TryGetValue(name, out var direct) ? direct : Empty;

        public BoundType? GetDeclaredType(string name) =>
            _types.TryGetValue(name, out var type) ? type : null;
    }

    /// <summary>
    /// The declared type of an identifier, when known. Locals shadow
    /// parameters: a bound local resolves to its own annotation (null when
    /// unannotated — conservative path), never the shadowed parameter's type.
    /// </summary>
    private static BoundType? DeclaredTypeOf(
        string name, FunctionDecl func, TaintContext ctx, LocalScope locals) =>
        locals.IsBound(name)
            ? locals.GetDeclaredType(name)
            : ctx.Bind(func.Params.FirstOrDefault(p => p.Name == name)?.Type);

    /// <summary>
    /// The containment tags of a type: the union of propagating tags declared
    /// on its fields. A whole value of the type carries these; a projection of
    /// a single field does not. Cached per reference name on the context —
    /// callers must treat the returned set as read-only.
    /// </summary>
    private static HashSet<string> ContainmentTags(string typeName, TaintContext ctx) =>
        ctx.GetContainmentTags(typeName);
}
