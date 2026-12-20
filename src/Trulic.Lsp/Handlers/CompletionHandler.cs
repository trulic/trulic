using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Handlers;

public record CompletionItem(string Label, CompletionItemKind Kind, string? Detail = null)
{
    /// <summary>The text the item writes, when it differs from <see cref="Label"/>.</summary>
    public string? InsertText { get; init; }

    /// <summary>The order of the item in the list (<see cref="CompletionRank"/>): a lower rank comes first, and items
    /// of one rank sort by label.</summary>
    public int Rank { get; init; } = CompletionRank.Other;
}

/// <summary>The order of the groups in a completion list.</summary>
public static class CompletionRank
{
    /// <summary>A value of the type the position expects, a rejection the subject declares, or a field of its
    /// result.</summary>
    public const int Expected = 0;

    /// <summary>A label of a parameter that no argument fills yet.</summary>
    public const int Label = 1;

    /// <summary>A local or parameter of another type.</summary>
    public const int Local = 2;

    public const int Other = 3;

    public const int Keyword = 4;
}

public enum CompletionItemKind
{
    Keyword,
    Type,
    Function,
    Field,
    Variable,
    EnumMember,
    Constant,
}

public static class CompletionProvider
{
    private static readonly string[] BuiltInTypeNames =
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: false)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static readonly string[] TopLevelKeywords =
    [
        "module", "import", "type", "shape", "entity", "union", "enum", "trait", "error",
        "pure", "contextual", "extern", "public", "private", "implement", "projection",
        "tag", "const", "verify", "example", "transitions", "rationale"
    ];

    private static readonly string[] BodyKeywords =
    [
        "let", "return", "reject", "emit", "if", "else", "match",
        "with", "check", "rejects", "because",
        "when", "where", "not", "is", "as",
        "rounded", "to", "by", "tagged", "it", "assert",
        "Some", "None", "true", "false",
        "forall"
    ];

    private static readonly string[] TransitionsKeywords =
    [
        "init", "never", "ever", "unchanged", "verify", "using", "check",
        "rejects", "with", "because", "fulfills", "NotAllowed", "when", "otherwise", "from"
    ];

    private static readonly string[] ValueKeywords = ["match", "not", "true", "false", "Some", "None"];

    public static IReadOnlyList<CompletionItem> GetCompletions(
        TrulicWorkspace workspace, string uri, int line, int column) =>
        GetCompletions(workspace, uri, line, column, CancellationToken.None);

    /// <summary>The items for the cursor at <paramref name="line"/> and <paramref name="column"/>, read from the
    /// client's latest text (<see cref="EditorDraft"/>). Throws <see cref="OperationCanceledException"/> when the
    /// request is cancelled or the text changes while it runs.</summary>
    internal static IReadOnlyList<CompletionItem> GetCompletions(
        TrulicWorkspace workspace, string uri, int line, int column, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var completions = new List<CompletionItem>();
        var draft = EditorDraft.At(workspace, uri, line, column, token);
        // Every step reads this one snapshot, so the tokens, the names and the typed module come from one version.
        var snapshot = draft?.Snapshot ?? workspace.Snapshot(uri);
        if (draft is not null)
            (line, column) = (draft.Start.Line, draft.Start.Column);
        var tokens = snapshot?.Tokens ?? [];
        var symbolTable = snapshot?.SymbolTable;
        var module = snapshot?.Module;
        var context = DetermineContext(tokens, line, column, module);

        if (context is not (CompletionContext.MemberAccess or CompletionContext.TransitionsBody or CompletionContext.EnumBody)
            && draft is { Hole: { } hole }
            && ValueCompletions(draft.Snapshot, hole) is { } values)
            return values;

        switch (context)
        {
            case CompletionContext.TypePosition:
                AddTypeCompletions(completions, symbolTable);
                break;

            case CompletionContext.MemberAccess:
                AddMemberCompletions(completions, snapshot, tokens, line, column);
                break;

            case CompletionContext.TransitionsBody:
                AddTransitionsCompletions(completions, module, symbolTable, line, column);
                break;

            case CompletionContext.EnumBody:
                break;

            case CompletionContext.FunctionBody:
                if (snapshot?.Hir is { } typed && ArmCases(typed, tokens, line, column) is { } cases)
                {
                    completions.AddRange(cases);
                    break;
                }
                AddBodyKeywords(completions);
                AddFunctionCompletions(completions, symbolTable);
                AddTypeCompletions(completions, symbolTable);
                break;

            default: // TopLevel
                AddTopLevelKeywords(completions);
                AddTypeCompletions(completions, symbolTable);
                AddFunctionCompletions(completions, symbolTable);
                break;
        }

        return completions;
    }

    private static List<CompletionItem>? ArmCases(
        BoundModule module, IReadOnlyList<Token> tokens, int line, int column)
    {
        var match = module.AllNodes().OfType<BoundMatch>()
            .Where(candidate => Within(candidate, line, column))
            .LastOrDefault();
        if (match?.Subject.End is not { } subjectEnd
            || line < subjectEnd.Line || (line == subjectEnd.Line && column <= subjectEnd.Column)
            || match.Arms.Any(arm => Within(arm.Body, line, column) || arm.Guard is not null && Within(arm.Guard, line, column)))
            return null;
        Token? previous = null;
        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof) continue;
            if (token.Line > line || (token.Line == line && token.Column >= column)) break;
            previous = token;
        }
        var atHead = previous is null || previous.Kind == TokenKind.LBrace || previous.Line < line;
        var analysis = module.Analysis;
        if (!atHead
            || HirBinder.Unwrap(match.Subject).Type is not { } subject
            || analysis.VariantDomainOf(subject, analysis.VariantInjectionScope()) is not { } domain)
            return null;
        if (SyntaxView.Of(match.Syntax) is not MatchExpressionSyntax written)
            return null;
        var covered = MatchArmSubsumption.CoveredVariants(written, payloadOf: null, analysis)
            .Select(domain.CaseName).ToHashSet(StringComparer.Ordinal);
        return domain.EffectiveVariants
            .Where(variant => !covered.Contains(variant.Name))
            .Select(variant => domain.TypeCaseOf(variant.Name) is not null
                ? new CompletionItem(variant.Name, CompletionItemKind.Type, $"type case of {domain.Name}")
                : new CompletionItem(variant.Name, CompletionItemKind.EnumMember, $"case of {domain.Name}"))
            .ToList();
    }

    /// <summary>The items for the blank of <paramref name="snapshot"/> at <paramref name="hole"/> when the binder reads
    /// it as a value: the labels a call or a row still takes, then values ranked by the type the position expects.
    /// Null when the blank is no value, such as a type.</summary>
    private static List<CompletionItem>? ValueCompletions(DocumentSnapshot snapshot, SourceLocation hole)
    {
        if (snapshot.Hir is not { } module
            || snapshot.Tree.FindToken(hole) is not { Value: EditorDraft.Blank, Parent: { } blankSyntax })
            return null;
        var items = new List<CompletionItem>();
        // The word at the cursor is the label of an input, so only another label fits there.
        if (blankSyntax.Kind == SyntaxKind.VerifyLabeledInput)
        {
            if (ActiveCall.At(snapshot, hole) is { } labelling)
                items.AddRange(LabelItems(labelling));
            return items;
        }
        if (module.Expression(blankSyntax) is not { } blank)
            return null;
        var parent = blankSyntax.Parent;
        var labelled = parent?.Kind == SyntaxKind.VerifyLabeledInput;
        var argument = labelled ? parent!.Parent : parent;
        BoundType? expected = null;
        if (argument?.Kind is SyntaxKind.ArgumentList or SyntaxKind.VerifyInputList
            && ActiveCall.At(snapshot, hole) is { } call)
        {
            if (!labelled)
            {
                items.AddRange(LabelItems(call));
                // A value cannot follow a label, so only labels fit there.
                if (!call.PositionalOpen)
                    return items;
            }
            if (call.Active is { } active && (labelled || !call.Parameters[active].IsCapability))
                expected = call.Parameters[active].Bound;
        }
        else if (ExpectedAt(module, blankSyntax) is { } site)
        {
            if (site.Rejections is { } rejections)
                return rejections;
            if (site.Fields is { } fields)
                items.AddRange(fields);
            expected = site.Type;
        }

        var analysis = module.Analysis;
        bool Fits(BoundType? type) =>
            expected is not null && type is not null && ConversionLattice.Between(type, expected, analysis) is not null;

        if (module.ScopeAt(blank) is { } scope)
            foreach (var (name, type) in scope.BoundTypes)
                if (name != EditorDraft.Blank)
                    items.Add(new CompletionItem(name, CompletionItemKind.Variable, type.Name.Format())
                    {
                        Rank = Fits(type) ? CompletionRank.Expected : CompletionRank.Local,
                    });

        if (expected is not null && analysis.VariantDomainOf(expected, analysis.VariantInjectionScope()) is { } domain)
            foreach (var variant in domain.EffectiveVariants)
                if (domain.PayloadOf(variant.Name) is not { Count: > 0 } && domain.TypeCaseOf(variant.Name) is null)
                    items.Add(new CompletionItem(variant.Name, CompletionItemKind.EnumMember, $"case of {domain.Name}")
                    {
                        Rank = CompletionRank.Expected,
                    });

        foreach (var entry in snapshot.SymbolTable?.AllFunctions ?? [])
            items.Add(new CompletionItem(
                entry.Name,
                entry.Syntax is ConstDeclarationSyntax ? CompletionItemKind.Constant : CompletionItemKind.Function,
                entry.ModuleName)
            {
                Rank = Fits(ResultOf(snapshot, entry)) ? CompletionRank.Expected : CompletionRank.Other,
            });

        var boolean = expected is not null
            && analysis.ResolveBaseType(expected) is { Base.Identity: BoundTypeIdentity.BuiltIn { Name: "Boolean" } };
        foreach (var keyword in ValueKeywords)
            items.Add(new CompletionItem(keyword, CompletionItemKind.Keyword)
            {
                Rank = boolean && keyword is "true" or "false" ? CompletionRank.Expected : CompletionRank.Keyword,
            });
        if (blankSyntax.FirstAncestor(SyntaxKind.VerifyBlock) is not null
            || blankSyntax.FirstAncestor(SyntaxKind.VerifyForallBlock) is not null)
            items.Add(new CompletionItem("it", CompletionItemKind.Keyword) { Rank = CompletionRank.Keyword });

        var types = new List<CompletionItem>();
        AddTypeCompletions(types, snapshot.SymbolTable);
        items.AddRange(types.Select(type => type with { Rank = CompletionRank.Other }));
        return items;
    }

    private static IEnumerable<CompletionItem> LabelItems(ActiveCall call) =>
        call.OpenLabels.Select(open => new CompletionItem(open.Name + ":", CompletionItemKind.Field, open.Type)
        {
            InsertText = open.Name + ": ",
            Rank = CompletionRank.Label,
        });

    /// <summary>What the position of a blank expects: a type, the fields of a row's result, or the rejections the
    /// subject or the function declares.</summary>
    private sealed record ExpectedSite(BoundType? Type, List<CompletionItem>? Fields, List<CompletionItem>? Rejections);

    private static ExpectedSite? ExpectedAt(BoundModule module, SyntaxNode blank)
    {
        var parent = blank.Parent;
        if (parent is null || blank.FirstAncestor(SyntaxKind.FunctionDeclaration) is not { } declaration
            || module.Node(declaration) is not BoundFunctionDecl function)
            return null;
        var result = module.SuccessTypeOf(function);
        return parent.Kind switch
        {
            SyntaxKind.ReturnStatement or SyntaxKind.EqualsExpectation => new ExpectedSite(result, null, null),
            SyntaxKind.RejectsExpectation or SyntaxKind.RejectStatement =>
                new ExpectedSite(null, null, Rejections(module, function)),
            // A bare item of `is { … }` states a field next; after a field's colon its value follows.
            SyntaxKind.FieldExpectation when result is not null && parent.ChildToken(TokenKind.Colon) is null
                && parent.Parent?.Kind == SyntaxKind.IsPatternExpectation =>
                new ExpectedSite(null, Fields(module, result, ExpectedFieldsWritten(parent.Parent)), null),
            SyntaxKind.FieldExpectation when result is not null
                && parent.ChildNode(SyntaxKind.FieldPath)?.ChildTokens().ToList() is [{ } field]
                && parent.Parent?.Kind == SyntaxKind.IsPatternExpectation =>
                new ExpectedSite(module.MemberTypeOf(result, field.Value), null, null),
            _ => null,
        };
    }

    private static HashSet<string> ExpectedFieldsWritten(SyntaxNode items) =>
        items.ChildNodes()
            .Select(item => item.ChildNode(SyntaxKind.FieldPath)?.ChildTokens().FirstOrDefault()?.Value)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Each field of the result that the <c>is { … }</c> does not state yet.</summary>
    private static List<CompletionItem> Fields(BoundModule module, BoundType result, HashSet<string> written) =>
        [.. MemberFieldNames(result, module.Analysis)
            .Where(name => !written.Contains(name))
            .Select(name => new CompletionItem(name + ":", CompletionItemKind.Field, module.MemberTypeOf(result, name)?.Name.Format())
            {
                InsertText = name + ": ",
                Rank = CompletionRank.Expected,
            })];

    /// <summary>Each case of each error the function declares in its <c>rejects</c> clause, written with its
    /// error.</summary>
    private static List<CompletionItem> Rejections(BoundModule module, BoundFunctionDecl function)
    {
        var items = new List<CompletionItem>();
        var analysis = module.Analysis;
        foreach (var channel in function.Rejects)
        {
            if (module.BindWritten(channel) is not { } error
                || analysis.VariantDomainOf(error, analysis.VariantInjectionScope()) is not { } domain)
                continue;
            foreach (var variant in domain.EffectiveVariants)
                items.Add(new CompletionItem($"{channel.Spelling}.{variant.Name}", CompletionItemKind.EnumMember, variant.Doc)
                {
                    Rank = CompletionRank.Expected,
                });
        }
        return items;
    }

    /// <summary>The type a call of the function <paramref name="entry"/> answers, bound in the module that declares
    /// it.</summary>
    private static BoundType? ResultOf(DocumentSnapshot snapshot, SymbolEntry entry)
    {
        if (entry.Syntax is null)
            return null;
        foreach (var scope in snapshot.Scope)
            if (scope.Bound is { } declaring && declaring.Analysis.Module.Name == entry.ModuleName
                && declaring.Node(entry.Syntax.Node) is BoundFunctionDecl function)
                return declaring.SuccessTypeOf(function);
        return null;
    }

    private static bool Within(BoundNode node, int line, int column)
    {
        if (node.End is not { } end) return false;
        var start = node.Location;
        return (line > start.Line || (line == start.Line && column >= start.Column))
            && (line < end.Line || (line == end.Line && column < end.Column));
    }

    private static CompletionContext DetermineContext(
        IReadOnlyList<Token> tokens, int line, int column, ModuleSyntax? module)
    {
        // Find the token immediately before the cursor
        Token? prevToken = null;
        var prevTokenIndex = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            if (token.Line > line || (token.Line == line && token.Column >= column))
                break;

            prevToken = token;
            prevTokenIndex = i;
        }

        if (prevToken is null)
            return CompletionContext.TopLevel;

        // Ternary `?` and `:` open expression branches even inside transition targets.
        if (prevToken.Kind == TokenKind.Question)
            return CompletionContext.FunctionBody;
        if (prevToken.Kind == TokenKind.Colon && IsTernaryColon(tokens, prevTokenIndex))
            return CompletionContext.FunctionBody;

        // Inside a transitions block a colon starts an arrow, not a type.
        if (module is not null && TransitionsAt(module, symbols: null, line, column) is not null
            && prevToken.Kind != TokenKind.Dot)
            return CompletionContext.TransitionsBody;

        if (prevToken.Kind == TokenKind.Colon)
            return CompletionContext.TypePosition;
        if (prevToken.Kind == TokenKind.Dot)
            return CompletionContext.MemberAccess;

        // Use AST to disambiguate context based on enclosing declaration
        if (module is not null)
        {
            var enclosing = DeclarationFinder.FindEnclosingDeclaration(module, line, column);
            if (enclosing is FunctionDeclarationSyntax { Body: { Location: var bodyLocation } }
                && (line > bodyLocation.Line
                    || (line == bodyLocation.Line && column >= bodyLocation.Column)))
                return CompletionContext.FunctionBody;
            if (enclosing is EnumDeclarationSyntax en && en.Location.Line < line
                && (line < en.End.Line || (line == en.End.Line && column <= en.End.Column)))
                return CompletionContext.EnumBody;
            if (enclosing is ShapeDeclarationSyntax or UnionDeclarationSyntax or TraitDeclarationSyntax)
                return CompletionContext.TypePosition;
        }

        // Fallback to token-based heuristic for remaining cases
        return prevToken.Kind switch
        {
            TokenKind.LBrace or TokenKind.Return or TokenKind.Let or
            TokenKind.If or TokenKind.Else or TokenKind.Emit or
            TokenKind.Reject or TokenKind.EqualEqual or TokenKind.NotEqual
                => CompletionContext.FunctionBody,
            _ => CompletionContext.TopLevel,
        };
    }

    private static bool IsTernaryColon(IReadOnlyList<Token> tokens, int colonTokenIndex)
    {
        var depth = 0;
        var pendingColons = 0;
        for (var i = colonTokenIndex - 1; i >= 0; i--)
        {
            var tok = tokens[i];
            if (tok.Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace)
            {
                depth++;
                continue;
            }
            if (tok.Kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace)
            {
                if (depth == 0)
                    return false;
                depth--;
                continue;
            }
            if (depth > 0)
                continue;
            if (tok.Kind == TokenKind.Colon)
            {
                pendingColons++;
                continue;
            }
            if (tok.Kind == TokenKind.Question)
            {
                if (pendingColons == 0)
                    return true;
                pendingColons--;
                continue;
            }
            if (tok.Kind is TokenKind.Arrow or TokenKind.Semicolon or TokenKind.Return or TokenKind.Let
                or TokenKind.Emit or TokenKind.Reject or TokenKind.Module or TokenKind.Import or TokenKind.Pure
                or TokenKind.Contextual or TokenKind.Extern or TokenKind.Shape or TokenKind.Entity
                or TokenKind.Union or TokenKind.Enum or TokenKind.Error or TokenKind.Trait
                or TokenKind.Type or TokenKind.Private or TokenKind.Public)
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>The transitions block at the position, with the name and the cases of the union whose states it
    /// moves between, when that union is known.</summary>
    private static (TransitionsBlockSyntax Block, (string Name, IReadOnlyList<string> Cases)? States)? TransitionsAt(
        ModuleSyntax module, SymbolTable? symbols, int line, int column)
    {
        foreach (var declaration in module.Declarations)
        {
            var (block, fields) = declaration switch
            {
                UnionDeclarationSyntax u => (u.Transitions, (IReadOnlyList<FieldDeclarationSyntax>)[]),
                RecordDeclarationSyntax record => (record.Transitions, record.Fields),
                _ => (null, []),
            };
            if (block is null || !Contains(block.Location, block.End, line, column))
                continue;
            (string Name, IReadOnlyList<string> Cases)? states = null;
            if (declaration is UnionDeclarationSyntax union)
                states = (union.Name ?? "", UnionCases.NamesOf(union));
            else if (fields.FirstOrDefault(f => f.Name == block.TargetField) is { } field
                     && symbols?.ResolveType(field.Type?.Name ?? "") is { UnionCaseNames: { } cases } entry)
                states = (entry.Name, cases);
            return (block, states);
        }
        return null;
    }

    private static bool Contains(SourceLocation start, SourceLocation end, int line, int column) =>
        (line > start.Line || (line == start.Line && column > start.Column))
        && (line < end.Line || (line == end.Line && column < end.Column));

    private static void AddTransitionsCompletions(
        List<CompletionItem> completions, ModuleSyntax? module, SymbolTable? symbols, int line, int column)
    {
        foreach (var kw in TransitionsKeywords)
            completions.Add(new CompletionItem(kw, CompletionItemKind.Keyword));
        if (module is null || TransitionsAt(module, symbols, line, column) is not { } at)
            return;
        var group = at.Block.Handles.FirstOrDefault(g => Contains(g.Location, g.End, line, column));
        if (group is not null && symbols?.ResolveType(group.Union?.Name ?? "") is { UnionCaseNames: { } members } facts)
            foreach (var member in members)
                completions.Add(new CompletionItem(member, CompletionItemKind.EnumMember, facts.Name));
        var entries = at.Block.Entries.Select(entry => ((SyntaxView)entry, entry.Arrows))
            .Concat(at.Block.Handles.SelectMany(g => g.Facts).Select(fact => ((SyntaxView)fact, fact.Arrows)));
        foreach (var (entry, arrows) in entries)
            foreach (var arrow in arrows.Where(arrow => line >= arrow.Location.Line && line <= arrow.End.Line))
                foreach (var name in TransitionPatterns.BindersAt(entry, arrow).Distinct(StringComparer.Ordinal))
                    completions.Add(new CompletionItem(name, CompletionItemKind.Variable, "pattern binding"));
        if (at.States is not { } states)
            return;
        foreach (var state in states.Cases)
            completions.Add(new CompletionItem(state, CompletionItemKind.EnumMember, states.Name));
    }

    private static void AddTopLevelKeywords(List<CompletionItem> completions)
    {
        foreach (var kw in TopLevelKeywords)
            completions.Add(new CompletionItem(kw, CompletionItemKind.Keyword));
    }

    private static void AddBodyKeywords(List<CompletionItem> completions)
    {
        foreach (var kw in BodyKeywords)
            completions.Add(new CompletionItem(kw, CompletionItemKind.Keyword));
    }

    private static void AddTypeCompletions(List<CompletionItem> completions, SymbolTable? symbolTable)
    {
        // Built-in types
        foreach (var name in BuiltInTypeNames)
            completions.Add(new CompletionItem(name, CompletionItemKind.Type, "built-in"));

        if (symbolTable is null)
            return;

        // User-defined types
        foreach (var entry in symbolTable.AllTypes)
        {
            if (!entry.IsBuiltIn)
                completions.Add(new CompletionItem(entry.Name, CompletionItemKind.Type, entry.ModuleName));
        }
    }

    private static void AddFunctionCompletions(List<CompletionItem> completions, SymbolTable? symbolTable)
    {
        if (symbolTable is null)
            return;

        foreach (var entry in symbolTable.AllFunctions)
            completions.Add(new CompletionItem(
                entry.Name,
                entry.Syntax is ConstDeclarationSyntax ? CompletionItemKind.Constant : CompletionItemKind.Function,
                entry.ModuleName));
    }

    private static void AddMemberCompletions(
        List<CompletionItem> completions,
        DocumentSnapshot? snapshot,
        IReadOnlyList<Token> tokens,
        int line,
        int column)
    {
        // Find the identifier before the dot to determine the type
        Token? identBeforeDot = null;
        Token? beforeIdent = null;
        Token? prevPrev = null;
        Token? prev = null;

        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            if (token.Line > line || (token.Line == line && token.Column >= column))
                break;

            beforeIdent = prevPrev;
            prevPrev = prev;
            prev = token;
        }

        // prev should be the Dot, prevPrev should be the identifier
        if (prev?.Kind == TokenKind.Dot && prevPrev is not null)
            identBeforeDot = prevPrev;

        if (identBeforeDot is null)
            return;

        if (snapshot?.SymbolTable is not { } symbolTable || snapshot.Hir is not { } hir)
            return;
        var analysis = hir.Analysis;

        BoundTypeRef? receiverType = null;

        var enclosingFunc = EnclosingFunction(hir, line, column);
        if (enclosingFunc is not null)
        {
            // Check parameters of the enclosing function only
            foreach (var param in enclosingFunc.Parameters)
            {
                if (param.Name == identBeforeDot.Value)
                {
                    receiverType = param.Type;
                    break;
                }
            }

            // Walk let bindings in the function body before the cursor
            if (receiverType is null && enclosingFunc.Body is not null)
            {
                foreach (var stmt in enclosingFunc.Body.Statements)
                {
                    if (stmt is BoundLet let
                        && let.Name == identBeforeDot.Value
                        && let.Annotation is not null
                        && (let.Location.Line < line
                            || (let.Location.Line == line && let.Location.Column < column)))
                    {
                        receiverType = let.Annotation;
                        break;
                    }
                }
            }
        }

        var typedReceiver = TypedReceiverAt(hir, prev!);
        var receiverBoundType = typedReceiver
            ?? ReceiverTypeAt(hir, identBeforeDot, line, column)
            ?? (receiverType is null ? null : hir.BindWritten(receiverType));
        var receiverHead = receiverBoundType?.Name.Head ?? receiverType?.Head;

        // A binding typed as the owner itself (`Zone: Zone`) still reaches the constructors, as in BuiltInConstructorAnalyzer.
        if (beforeIdent?.Kind != TokenKind.Dot
            && BuiltInConstructors.Of(identBeforeDot.Value) is { } owner
            && symbolTable.ResolveType(owner.Name) is null or { IsBuiltIn: true }
            && (receiverHead is null || receiverHead == owner.Name))
        {
            foreach (var constructor in owner.Constructors)
                completions.Add(constructor.IsValue
                    ? new CompletionItem(constructor.Name, CompletionItemKind.Field, owner.Name)
                    : new CompletionItem(constructor.Name + "()", CompletionItemKind.Function, owner.Name));
        }

        // Also check if it's a union (for variant access like Status.Draft)
        var typeEntry = typedReceiver is null ? symbolTable.ResolveType(identBeforeDot.Value) : null;
        if (typeEntry is { IsUnion: true } or { IsEnum: true })
        {
            foreach (var name in typeEntry.CaseNames)
                completions.Add(new CompletionItem(name, CompletionItemKind.EnumMember));
            return;
        }
        if (typeEntry?.OwnRejections is { } rejections)
        {
            var offered = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (variant, message) in rejections)
                if (offered.Add(variant))
                    completions.Add(new CompletionItem(variant, CompletionItemKind.EnumMember)
                    {
                        Detail = message,
                    });
            if (offered.Count > 0 && typeEntry.IsTypeAlias)
                return;
        }

        // Resolve shape fields
        if (receiverHead is not null)
        {
            foreach (var signature in receiverBoundType is null
                         ? Array.Empty<IntrinsicCallSignature>()
                         : IntrinsicCallSignatures.ForReceiver(receiverBoundType, analysis))
            {
                var value = signature.Arity == 0 && signature.AllowsProperty;
                completions.Add(new CompletionItem(
                    value ? signature.Name : signature.Name + "()",
                    value ? CompletionItemKind.Field : CompletionItemKind.Function,
                    signature.ReceiverType));
            }

            if (receiverBoundType is not null)
            {
                foreach (var name in MemberFieldNames(receiverBoundType, analysis))
                    completions.Add(new CompletionItem(name, CompletionItemKind.Field));
            }

            if (receiverBoundType is not null
                && analysis.ResolveBaseType(receiverBoundType)?.Base is { } receiverBase)
            {
                foreach (var name in MapEntry.FieldNames)
                {
                    if (MapEntry.FieldOf(receiverBase, name) is { } fieldType)
                        completions.Add(new CompletionItem(name, CompletionItemKind.Field, fieldType.Name.Format()));
                }
            }

            if (receiverBoundType is not null
                && analysis.ResolveBaseType(receiverBoundType)?.Base is { } builtIn
                && analysis.DeclarationOf(builtIn) is null)
            {
                var receiverName = builtIn.Name.Head;
                var offered = completions.Select(c => c.Label).ToHashSet(StringComparer.Ordinal);
                foreach (var name in IntrinsicReceivers.MembersOf(receiverName)
                             .Concat(IntrinsicMemberCalls.UniversalProjectionNames)
                             .Where(name => IntrinsicCallSignatures.Named(name).Count == 0)
                             .Distinct(StringComparer.Ordinal)
                             .Order(StringComparer.Ordinal))
                {
                    var value = IntrinsicMemberCalls.ZeroArgument(name)
                        || IntrinsicMemberCalls.UniversalProjection(name)
                        || TemporalMembers.Of(receiverName, name) is { Arity: 0 };
                    var label = value ? name : name + "()";
                    if (offered.Add(label))
                        completions.Add(new CompletionItem(
                            label, value ? CompletionItemKind.Field : CompletionItemKind.Function));
                }
            }
        }
    }

    private static IReadOnlyList<string> MemberFieldNames(BoundType type, ModuleAnalysis analysis)
    {
        if (type.Identity is BoundTypeIdentity.Case @case && analysis.UnionOfCase(type) is { } union)
            return analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.PayloadFieldNames(@case.CaseName) ?? [];
        return analysis.FieldNamesOf(type);
    }

    /// <summary>The function whose body holds the position, when it is the last declaration that starts before the
    /// position. The typed module has one declaration for each written one, in written order.</summary>
    private static BoundFunctionDecl? EnclosingFunction(BoundModule module, int line, int column)
    {
        static bool AtOrBefore(SourceLocation at, int line, int column) =>
            at.Line < line || (at.Line == line && at.Column <= column);
        // A verify row inside the body sees no parameter or local of it.
        return module.Declarations.TakeWhile(declaration => AtOrBefore(declaration.Location, line, column)).LastOrDefault()
            is BoundFunctionDecl { Body: { } body } function && AtOrBefore(body.Location, line, column)
            && Trulic.Compiler.Syntax.Views.SyntaxView.Of(function.Syntax) is Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax { StatementsSpan: { } statements }
            && function.Syntax.Tree.GetOffset(new SourceLocation(line, column)) < statements.End
            ? function
            : null;
    }

    private static BoundType? TypedReceiverAt(BoundModule module, Token dot)
    {
        BoundNode? receiver = null;
        foreach (var node in module.AllNodes())
            if (node.End is { } end && end.Line == dot.Line && end.Column == dot.Column
                && node.IsWrittenReceiver
                && node is BoundExpr and not (BoundConversion or BoundLanding)
                && (receiver is null || Before(node.Location, receiver.Location)))
                receiver = node;
        return BoundModule.TypeOf(receiver);

        static bool Before(SourceLocation a, SourceLocation b) =>
            a.Line < b.Line || a.Line == b.Line && a.Column < b.Column;
    }

    private static BoundType? ReceiverTypeAt(BoundModule module, Token receiver, int line, int column)
    {
        foreach (var node in module.AllNodes())
        {
            if (node.Location.Line != receiver.Line || node.Location.Column != receiver.Column
                || node.WrittenHead != receiver.Value)
                continue;
            if (module.ScopeAt(node) is { } scope
                && scope.BoundTypes.TryGetValue(receiver.Value, out var type)
                && node.Location.Line <= line
                && node.Location.Column < column)
                return type;
        }
        return null;
    }

    private enum CompletionContext
    {
        TopLevel,
        TypePosition,
        FunctionBody,
        MemberAccess,
        EnumBody,
        TransitionsBody,
    }
}
