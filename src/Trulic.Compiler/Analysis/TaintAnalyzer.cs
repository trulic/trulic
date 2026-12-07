using System;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class TaintAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols)
        => Analyze(module, symbols, allModuleTables: null, new[] { module });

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

        CheckUnknownTagReferences(module, ctx, diagnostics);

        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            AnalyzeFunction(func, ctx, diagnostics);
        }

        return diagnostics;
    }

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

    private sealed class TaintContext
    {
        public Dictionary<(SourceLocation, SourceLocation?), (string ModuleName, string Name)> UpdateTargets { get; } = new();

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

        private readonly IReadOnlyDictionary<string, SymbolTable>? _allTables;
        private readonly Dictionary<string, TaintContext> _moduleContexts;

        public Dictionary<FunctionDecl, HashSet<string>> OutputTagsCache { get; }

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

            foreach (var entry in symbols.AllTypes)
            {
                if (entry.Declaration is TagDecl importedTag)
                    _tagDecls[importedTag.Name] = importedTag;
            }
            foreach (var decl in module.Declarations.OfType<TagDecl>())
                _tagDecls[decl.Name] = decl;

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

        public SymbolEntry? ResolveTypeName(string typeName, bool includeErrorTypes = false) =>
            _symbols.ResolveType(typeName, includeErrorTypes);

        public BoundType? Bind(TypeRef? type) =>
            type is null ? null : Analysis?.BindType(type);

        public VariantDomain? VariantDomainOf(BoundType type) =>
            Analysis is { } analysis
                ? analysis.VariantDomainOf(type, _injectionScope ??= analysis.VariantInjectionScope())
                : null;

        public bool IsPropagating(string tagName) =>
            _tagDecls.TryGetValue(tagName, out var decl) && decl.Propagates;

        public bool TryGetTag(string tagName, out TagDecl decl) =>
            _tagDecls.TryGetValue(tagName, out decl!);

        public Dictionary<string, HashSet<string>>? GetFieldTags(string typeName)
        {
            if (_fieldTagsCache.TryGetValue(typeName, out var cached))
                return cached.Count > 0 ? cached : null;

            var resolved = ResolveTypeName(typeName);
            var fieldTags = PropagatingFieldTags(resolved?.Declaration, resolved?.ModuleName);
            _fieldTagsCache[typeName] = fieldTags;
            return fieldTags.Count > 0 ? fieldTags : null;
        }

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

        public IReadOnlyList<FieldDecl>? GetVariantFields(string typeName, string variantName)
        {
            return VariantDomains
                .DomainOf(ResolveTypeName(typeName, includeErrorTypes: true), _symbols)
                ?.PayloadOf(variantName);
        }

        public HashSet<string> GetContainmentTags(string typeName)
        {
            if (_containmentTagsCache.TryGetValue(typeName, out var cached))
                return cached;

            var tags = new HashSet<string>();
            var fieldTags = GetFieldTags(typeName);
            if (fieldTags is not null)
            {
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

    private static void AnalyzeFunction(
        FunctionDecl func,
        TaintContext ctx,
        List<Diagnostic> diagnostics)
    {
        // Collect propagating tags from parameters
        var inputTags = PropagatingParamTags(func, ctx);

        // Check blocking: if any input tag blocks a capability used by the function
        CheckBlockingViolations(func, inputTags, ctx, diagnostics);

        CheckTagAssertions(func, ctx, diagnostics);

        if (func.Body is null)
            return;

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
            var armScope = ArmScope(subject, arm, ctx, locals);
            if (arm.Guard is not null)
                WalkExpression(arm.Guard, func, ctx, armScope, declaredReturnTags, diagnostics);
            switch (arm.Body)
            {
                case Block armBlock:
                    WalkBlock(armBlock, isReturnPosition, func, ctx,
                        armScope, declaredReturnTags, diagnostics);
                    break;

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

            case RejectStatement rejectStmt:
                WalkExpression(rejectStmt.Error, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case EmitStatement emitStmt:
                WalkExpression(emitStmt.Event, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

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
                CheckVariantConstructionArgs(call, func, ctx, locals, diagnostics);
                WalkExpression(call.Target, func, ctx, locals, declaredReturnTags, diagnostics);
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
                    var armScope = ArmScope(matchSubject, arm, ctx, locals);
                    if (arm.Guard is not null)
                        WalkExpression(arm.Guard, func, ctx, armScope, declaredReturnTags, diagnostics);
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

    private readonly record struct MatchSubject(
        HashSet<string> Tags,
        HashSet<string> DirectTags,
        BoundType? Type,
        RejectionHandling? Handling = null,
        HashSet<string>? RejectionTags = null);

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

            case CallExpr call when ResolveCallee(call.Target, ctx) is { Declaration: FunctionDecl callee }:
                return ctx.Bind(callee.ReturnType);

            // An update yields its base's type, so a chained `with` resolves.
            case WithExpr with:
                return ResolveSubjectType(with.Base, func, ctx, locals);

            case CallExpr or ConstructExpr when ctx.Analysis is { } analysis:
                return ExpressionTypes.Read(
                    subject, NoNames, NoTypes, null, analysis,
                    LeadingName(subject) is { } lead
                    && (locals.IsBound(lead) || func.Params.Any(p => p.Name == lead))
                        ? new HashSet<string>(StringComparer.Ordinal) { lead }
                        : null);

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

    private static string? LeadingName(AstNode node) => node switch
    {
        CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: > 0 } target } => target.Parts[0],
        ConstructExpr construct => construct.Type.Name.Split('.')[0],
        _ => null,
    };

    private static BoundType? LetType(
        LetStatement let, FunctionDecl func, TaintContext ctx, LocalScope locals) =>
        let.TypeAnnotation is not null
            ? ctx.Bind(let.TypeAnnotation)
            : ResolveSubjectType(let.Value, func, ctx, locals);

    private static BoundType? BinderType(AstNode binder, BoundType? fallback, TaintContext ctx) =>
        ctx.Analysis?.Typed.TypeOf(binder) ?? fallback;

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
            case BindingPattern binding:
                scope.Bind(binding.Name.Name,
                    new HashSet<string>(subjectTags),
                    new HashSet<string>(subjectDirect),
                    BinderType(binding.Name, subjectType, ctx));
                BindArmPattern(binding.Case, subjectTags, subjectDirect, subjectType, ctx, scope);
                break;

            case IdentifierExpr id when ExpressionTypes.IsBinder(id):
                scope.Bind(id.Name,
                    new HashSet<string>(subjectTags),
                    new HashSet<string>(subjectDirect),
                    BinderType(id, subjectType, ctx));
                break;

            case SomeExpr some:
                BindArmPattern(some.Value, subjectTags, subjectDirect, null, ctx, scope);
                break;

            // Variant destructuring: `Type.Variant(p, ...)` or bare `Variant(p, ...)`.
            case CallExpr call:
                BindVariantPattern(call, subjectTags, subjectType, ctx, scope);
                break;

            case ConstructExpr ctor:
                BindVariantPattern(ctor, subjectTags, subjectType, ctx, scope);
                break;

            default:
                break;
        }
    }

    private static void BindVariantPattern(
        AstNode pattern,
        HashSet<string> subjectTags,
        BoundType? subjectType,
        TaintContext ctx,
        LocalScope scope,
        VariantDomain? errors = null)
    {
        var variant = MatchArmSubsumption.VariantName(pattern);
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

            BindArmPattern(subPattern, tags, tags, fieldType, ctx, scope);
        }
    }

    private static HashSet<string> ReceiverElementTags(
        CallExpr call,
        FunctionDecl func,
        TaintContext ctx,
        LocalScope locals) =>
        call.Target is MemberAccessExpr member
            ? InferExpressionTags(member.Object, func, ctx, locals)
            : new HashSet<string>();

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
            var value = call.Arguments[i];
            var field = variantFields[i];

            var valueTags = InferExpressionTags(value, func, ctx, locals);
            if (valueTags.Count == 0)
                continue;

            foreach (var tag in valueTags.OrderBy(t => t, StringComparer.Ordinal))
            {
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

                    tags.UnionWith(ContainmentTags(param.Type.Name, ctx));
                }
                break;

            case MemberAccessExpr member:
                if (ResolveSubjectType(member.Object, func, ctx, locals) is { } objectType &&
                    ctx.GetFieldTags(objectType) is { } fieldTags)
                {
                    if (fieldTags.TryGetValue(member.MemberName, out var fieldTagSet))
                        tags.UnionWith(fieldTagSet);
                    tags.UnionWith(objectType.Identity is BoundTypeIdentity.Case
                        ? InferExpressionTags(member.Object, func, ctx, locals)
                        : InferDirectTags(member.Object, func, ctx, locals));
                }
                else
                {
                    tags.UnionWith(InferExpressionTags(member.Object, func, ctx, locals));
                }
                break;

            case CallExpr call:
                var calleeEntry = ResolveCallee(call.Target, ctx);
                if (calleeEntry?.Declaration is FunctionDecl callee)
                {
                    var summary = InferCalleeOutputSummary(callee, ctx.ContextForModule(calleeEntry.ModuleName));
                    tags.UnionWith(ExpandSummaryAtCallSite(summary, call, func, ctx, locals));
                }
                else
                {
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
                tags.UnionWith(ContainmentTags(construct.Type.Name, ctx));
                foreach (var assignment in construct.Assignments)
                    tags.UnionWith(InferExpressionTags(assignment.Value, func, ctx, locals));
                break;

            default:
                break;
        }

        return tags;
    }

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

    private static string ParamMarker(int index) => "\u0001param:" + index;

    private static bool TryParseParamMarker(string tag, out int index)
    {
        index = -1;
        return tag.StartsWith("\u0001param:", StringComparison.Ordinal) &&
               int.TryParse(tag.Substring("\u0001param:".Length), out index);
    }

    private static HashSet<string> InferCalleeOutputSummary(FunctionDecl callee, TaintContext ctx)
    {
        if (ctx.OutputTagsCache.TryGetValue(callee, out var cached))
            return cached;

        if (!ctx.InProgress.Add(callee))
            return AllFlowsSummary(callee, ctx);

        try
        {
            HashSet<string> summary;
            if (callee.ReturnTags.Count > 0)
            {
                summary = new HashSet<string>();
                foreach (var tag in callee.ReturnTags)
                    if (ctx.IsPropagating(tag.Name))
                        summary.Add(tag.Name);
            }
            else if (callee.Body is not null)
            {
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

    private static HashSet<string> AllFlowsSummary(FunctionDecl callee, TaintContext ctx)
    {
        var summary = PropagatingParamTags(callee, ctx);
        for (var i = 0; i < callee.Params.Count; i++)
            summary.Add(ParamMarker(i));
        return summary;
    }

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

        if (block.TrailingExpr is MatchExpr trailingMatch &&
            BlockReturnSemantics.IsStatementShaped(trailingMatch))
        {
            CollectMatchStatementReturnTags(trailingMatch, isReturnPosition, func, ctx, locals, output);
            return;
        }

        if (isReturnPosition)
            output.UnionWith(InferExpressionTags(block.TrailingExpr, func, ctx, locals));
    }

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

        public HashSet<string> GetDirectTags(string name) =>
            _directTags.TryGetValue(name, out var direct) ? direct : Empty;

        public BoundType? GetDeclaredType(string name) =>
            _types.TryGetValue(name, out var type) ? type : null;
    }

    private static BoundType? DeclaredTypeOf(
        string name, FunctionDecl func, TaintContext ctx, LocalScope locals) =>
        locals.IsBound(name)
            ? locals.GetDeclaredType(name)
            : ctx.Bind(func.Params.FirstOrDefault(p => p.Name == name)?.Type);

    private static HashSet<string> ContainmentTags(string typeName, TaintContext ctx) =>
        ctx.GetContainmentTags(typeName);
}
