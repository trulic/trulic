using Trulic.Compiler.Ast;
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
/// untagged field of a constructed shape/entity.</item>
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
    {
        var diagnostics = new List<Diagnostic>();
        var ctx = new TaintContext(module, symbols);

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
        private readonly SymbolTable _symbols;
        private readonly Dictionary<string, TagDecl> _tagDecls = new();
        private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _fieldTagsCache = new();

        public TaintContext(ModuleDecl module, SymbolTable symbols)
        {
            _symbols = symbols;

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

        public SymbolTable Symbols => _symbols;

        public bool IsPropagating(string tagName) =>
            _tagDecls.TryGetValue(tagName, out var decl) && decl.Propagates;

        public bool TryGetTag(string tagName, out TagDecl decl) =>
            _tagDecls.TryGetValue(tagName, out decl!);

        /// <summary>
        /// The tagged fields of the type referenced as <paramref name="typeName"/>
        /// (unqualified or alias-qualified), or null when the type is unknown or
        /// has no tagged fields. Results are cached per reference name.
        /// </summary>
        public Dictionary<string, HashSet<string>>? GetFieldTags(string typeName)
        {
            if (_fieldTagsCache.TryGetValue(typeName, out var cached))
                return cached.Count > 0 ? cached : null;

            var resolved = _symbols.ResolveType(typeName);
            var fieldTags = resolved?.Declaration switch
            {
                ShapeDecl shape => CollectFieldTags(shape.Fields),
                EntityDecl entity => CollectFieldTags(entity.Fields),
                _ => new Dictionary<string, HashSet<string>>(),
            };
            _fieldTagsCache[typeName] = fieldTags;
            return fieldTags.Count > 0 ? fieldTags : null;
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
        var inputTags = new HashSet<string>();
        foreach (var param in func.Params)
        {
            foreach (var tag in param.Tags)
            {
                if (ctx.IsPropagating(tag.Name))
                    inputTags.Add(tag.Name);
            }
        }

        // Check blocking: if any input tag blocks a capability used by the function
        CheckBlockingViolations(func, inputTags, ctx, diagnostics);

        if (func.Body is null)
            return;

        // Return-type tags on a bodied function are a checked contract; extern
        // functions never reach this point (no body) so their tags stay trusted.
        var declaredReturnTags = func.ReturnTags.Count > 0
            ? new HashSet<string>(func.ReturnTags.Select(t => t.Name))
            : null;

        // Let-bound locals carry inferred tags so rebinding can't launder taint.
        var locals = new Dictionary<string, HashSet<string>>();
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
    // Body walk: statement sequencing, let-binding taint, return-path contract
    // -------------------------------------------------------------------------

    /// <summary>
    /// Walk a statement block in order. <paramref name="isReturnPosition"/> is
    /// true for blocks whose trailing expression is a function return path
    /// (the function body and if-statement branches); match-arm blocks in
    /// expression position pass false because their trailing expression is the
    /// match's value, already covered when the enclosing expression is checked.
    /// </summary>
    private static void WalkBlock(
        Block block,
        bool isReturnPosition,
        FunctionDecl func,
        TaintContext ctx,
        Dictionary<string, HashSet<string>> locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        foreach (var stmt in block.Statements)
            WalkStatement(stmt, func, ctx, locals, declaredReturnTags, diagnostics);

        if (block.TrailingExpr is not null)
        {
            WalkExpression(block.TrailingExpr, func, ctx, locals, declaredReturnTags, diagnostics);
            if (isReturnPosition && declaredReturnTags is not null)
                CheckReturnPath(block.TrailingExpr, func, ctx, locals, declaredReturnTags, diagnostics);
        }
    }

    private static void WalkStatement(
        AstNode stmt,
        FunctionDecl func,
        TaintContext ctx,
        Dictionary<string, HashSet<string>> locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        switch (stmt)
        {
            case LetStatement let:
                WalkExpression(let.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                locals[let.Name] = InferExpressionTags(let.Value, func, ctx, locals);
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
                    new Dictionary<string, HashSet<string>>(locals), declaredReturnTags, diagnostics);
                if (ifs.ElseBlock is not null)
                    WalkBlock(ifs.ElseBlock, isReturnPosition: true, func, ctx,
                        new Dictionary<string, HashSet<string>>(locals), declaredReturnTags, diagnostics);
                break;

            // TODO(#117): RejectStatement, EmitStatement, and ExprStatement are
            // handled in the statement-propagation slice.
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
        Dictionary<string, HashSet<string>> locals,
        HashSet<string>? declaredReturnTags,
        List<Diagnostic> diagnostics)
    {
        switch (expr)
        {
            // Match arm bodies (and other expression-statement positions) wrap
            // the expression in an ExprStatement node — unwrap transparently.
            case ExprStatement exprStmt:
                WalkExpression(exprStmt.Expression, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case ConstructExpr construct:
                CheckConstructAssignments(construct, func, ctx, locals, diagnostics);
                foreach (var assignment in construct.Assignments)
                    WalkExpression(assignment.Value, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case BinaryExpr bin:
                WalkExpression(bin.Left, func, ctx, locals, declaredReturnTags, diagnostics);
                WalkExpression(bin.Right, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case UnaryExpr un:
                WalkExpression(un.Operand, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case CallExpr call:
                WalkExpression(call.Target, func, ctx, locals, declaredReturnTags, diagnostics);
                foreach (var arg in call.Arguments)
                    WalkExpression(arg, func, ctx, locals, declaredReturnTags, diagnostics);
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
                foreach (var assignment in with.Assignments)
                {
                    var value = assignment switch
                    {
                        FieldAssignment fa => fa.Value,
                        IndexedFieldAssignment ifa => ifa.Value,
                        _ => null,
                    };
                    if (value is not null)
                        WalkExpression(value, func, ctx, locals, declaredReturnTags, diagnostics);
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
                foreach (var arm in match.Arms)
                {
                    // Block-bodied arms contain statements; their return
                    // statements are function return paths, but their trailing
                    // expression is the match's value, not a return path.
                    if (arm.Body is Block armBlock)
                        WalkBlock(armBlock, isReturnPosition: false, func, ctx,
                            new Dictionary<string, HashSet<string>>(locals), declaredReturnTags, diagnostics);
                    else
                        WalkExpression(arm.Body, func, ctx, locals, declaredReturnTags, diagnostics);
                }
                break;

            case ListExpr list:
                foreach (var element in list.Elements)
                    WalkExpression(element, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case TableExpr table:
                foreach (var row in table.Rows)
                    WalkExpression(row.Result, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            case RoundedDivisionExpr div:
                WalkExpression(div.Left, func, ctx, locals, declaredReturnTags, diagnostics);
                WalkExpression(div.Right, func, ctx, locals, declaredReturnTags, diagnostics);
                break;

            default:
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Declassification contract (TRULIC2046)
    // -------------------------------------------------------------------------

    private static void CheckReturnPath(
        AstNode returned,
        FunctionDecl func,
        TaintContext ctx,
        Dictionary<string, HashSet<string>> locals,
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
    // Construct propagation (TRULIC2023)
    // -------------------------------------------------------------------------

    private static void CheckConstructAssignments(
        ConstructExpr construct,
        FunctionDecl func,
        TaintContext ctx,
        Dictionary<string, HashSet<string>> locals,
        List<Diagnostic> diagnostics)
    {
        var targetTypeName = construct.Type.Name;

        // Check if the target shape has field-level tag annotations
        var targetFieldTags = ctx.GetFieldTags(targetTypeName);

        foreach (var assignment in construct.Assignments)
        {
            var fieldName = assignment.Path.Count > 0 ? assignment.Path[0] : null;
            if (fieldName is null) continue;

            // Infer tags on the value being assigned
            var valueTags = InferExpressionTags(assignment.Value, func, ctx, locals);
            if (valueTags.Count == 0) continue;

            // If the target field doesn't have the same propagating tags, this is a violation
            var targetTags = targetFieldTags is not null &&
                             targetFieldTags.TryGetValue(fieldName, out var existing)
                ? existing : new HashSet<string>();

            foreach (var tag in valueTags.OrderBy(t => t, StringComparer.Ordinal))
            {
                if (!targetTags.Contains(tag))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagPropagationViolation,
                        $"Propagating tag '@{tag}' on data flows into field '{fieldName}' " +
                            $"of '{targetTypeName}' which is not tagged with '@{tag}'",
                        DiagnosticSeverity.Warning,
                        assignment.Location));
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
        Dictionary<string, HashSet<string>> locals)
    {
        var tags = new HashSet<string>();

        switch (expr)
        {
            // Expression-statement wrappers (match arm bodies) are transparent.
            case ExprStatement exprStmt:
                tags.UnionWith(InferExpressionTags(exprStmt.Expression, func, ctx, locals));
                break;

            case IdentifierExpr id:
                // Parameter with propagating tags
                var param = func.Params.FirstOrDefault(p => p.Name == id.Name);
                if (param is not null)
                {
                    foreach (var tag in param.Tags)
                        if (ctx.IsPropagating(tag.Name))
                            tags.Add(tag.Name);
                }
                // Let-bound local carrying inferred tags
                if (locals.TryGetValue(id.Name, out var localTags))
                    tags.UnionWith(localTags);
                break;

            case MemberAccessExpr member:
                // Accessing a tagged field of a shape-typed parameter,
                // e.g. user.Email where Email is @PII
                if (member.Object is IdentifierExpr targetId)
                {
                    var targetParam = func.Params.FirstOrDefault(p => p.Name == targetId.Name);
                    if (targetParam is not null)
                    {
                        var fieldTags = ctx.GetFieldTags(targetParam.Type.Name);
                        if (fieldTags is not null &&
                            fieldTags.TryGetValue(member.MemberName, out var fieldTagSet))
                        {
                            foreach (var tag in fieldTagSet)
                                if (ctx.IsPropagating(tag))
                                    tags.Add(tag);
                        }
                    }
                }
                // Also inherit the object's own taint
                tags.UnionWith(InferExpressionTags(member.Object, func, ctx, locals));
                break;

            case CallExpr call:
                // Calls propagate taint from their arguments and their receiver
                // (method-style calls like email.split("@") keep the receiver's
                // taint on the result).
                tags.UnionWith(InferExpressionTags(call.Target, func, ctx, locals));
                foreach (var arg in call.Arguments)
                    tags.UnionWith(InferExpressionTags(arg, func, ctx, locals));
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
                foreach (var arm in match.Arms)
                {
                    // A block-bodied arm's value is its trailing expression.
                    if (arm.Body is Block armBlock)
                    {
                        if (armBlock.TrailingExpr is not null)
                            tags.UnionWith(InferExpressionTags(armBlock.TrailingExpr, func, ctx, locals));
                    }
                    else
                    {
                        tags.UnionWith(InferExpressionTags(arm.Body, func, ctx, locals));
                    }
                }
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
                foreach (var row in table.Rows)
                    tags.UnionWith(InferExpressionTags(row.Result, func, ctx, locals));
                break;

            case RoundedDivisionExpr div:
                tags.UnionWith(InferExpressionTags(div.Left, func, ctx, locals));
                tags.UnionWith(InferExpressionTags(div.Right, func, ctx, locals));
                break;

            case ConstructExpr construct:
                // A constructed value carries the propagating tags its type
                // declares on fields: holding a User with a @PII Email field is
                // holding PII. (Leaks into untagged fields are TRULIC2023.)
                var constructFieldTags = ctx.GetFieldTags(construct.Type.Name);
                if (constructFieldTags is not null)
                {
                    foreach (var fieldTagSet in constructFieldTags.Values)
                        foreach (var tag in fieldTagSet)
                            if (ctx.IsPropagating(tag))
                                tags.Add(tag);
                }
                break;

            default:
                break;
        }

        return tags;
    }
}
