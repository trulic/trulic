using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Lsp.Handlers;

public record CompletionItem(string Label, CompletionItemKind Kind, string? Detail = null);

public enum CompletionItemKind
{
    Keyword,
    Type,
    Function,
    Field,
    Variable,
    EnumMember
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
        "tag", "verify", "example", "transitions", "rationale"
    ];

    private static readonly string[] BodyKeywords =
    [
        "let", "return", "reject", "emit", "if", "else", "match",
        "table", "with", "check", "rejects", "because",
        "in", "when", "where", "and", "or", "not", "is", "as",
        "rounded", "to", "by", "tagged", "it",
        "Some", "None", "true", "false",
        "forall"
    ];

    private static readonly string[] TransitionsKeywords =
    [
        "init", "never", "ever", "unchanged", "verify", "using", "check",
        "rejects", "with", "because", "fulfills", "NotAllowed", "when", "otherwise", "from"
    ];

    public static IReadOnlyList<CompletionItem> GetCompletions(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var completions = new List<CompletionItem>();
        var tokens = workspace.GetTokens(uri);
        var symbolTable = workspace.GetSymbolTable(uri);
        var module = workspace.GetDocumentModule(uri);
        var context = DetermineContext(tokens, line, column, module);

        switch (context)
        {
            case CompletionContext.TypePosition:
                AddTypeCompletions(completions, symbolTable);
                break;

            case CompletionContext.MemberAccess:
                AddMemberCompletions(completions, workspace, uri, tokens, line, column);
                break;

            case CompletionContext.TransitionsBody:
                AddTransitionsCompletions(completions, module, symbolTable, line, column);
                break;

            case CompletionContext.EnumBody:
                break;

            case CompletionContext.FunctionBody:
                if (ArmCases(workspace, uri, tokens, line, column) is { Count: > 0 } cases)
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
        TrulicWorkspace workspace, string uri, IReadOnlyList<Token> tokens, int line, int column) =>
        workspace.ReadTyped(uri, (module, analysis) =>
        {
            MatchExpr? match = null;
            foreach (var root in ExpressionRootEnumerator.Enumerate(module))
                match = InnermostMatch(root.Node, line, column) ?? match;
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
            if (!atHead
                || analysis.Typed.TypeOf(match.Subject) is not { } subject
                || analysis.VariantDomainOf(subject, analysis.VariantInjectionScope()) is not { } domain)
                return null;
            return domain.EffectiveVariants
                .Select(variant => domain.TypeCaseOf(variant.Name) is not null
                    ? new CompletionItem(variant.Name, CompletionItemKind.Type, $"type case of {domain.Name}")
                    : new CompletionItem(variant.Name, CompletionItemKind.EnumMember, $"case of {domain.Name}"))
                .ToList();
        });

    private static MatchExpr? InnermostMatch(AstNode node, int line, int column)
    {
        if (node.End is not null && !Within(node, line, column)) return null;
        MatchExpr? inner = null;
        foreach (var child in AstWalk.Children(node))
            inner = InnermostMatch(child, line, column) ?? inner;
        return inner ?? (node is MatchExpr match && Within(match, line, column) ? match : null);
    }

    private static bool Within(AstNode node, int line, int column)
    {
        if (node.End is not { } end) return false;
        var start = node.Location;
        return (line > start.Line || (line == start.Line && column >= start.Column))
            && (line < end.Line || (line == end.Line && column < end.Column));
    }

    private static CompletionContext DetermineContext(
        IReadOnlyList<Token> tokens, int line, int column, ModuleDecl? module)
    {
        // Find the token immediately before the cursor
        Token? prevToken = null;
        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Newline or TokenKind.Eof)
                continue;

            if (token.Line > line || (token.Line == line && token.Column >= column))
                break;

            prevToken = token;
        }

        if (prevToken is null)
            return CompletionContext.TopLevel;

        // Inside a transitions block a colon starts an arrow, not a type.
        if (module is not null && TransitionsAt(module, symbols: null, line, column) is not null
            && prevToken.Kind != TokenKind.Dot)
            return CompletionContext.TransitionsBody;

        // Colon and Dot are unambiguous from the token alone
        if (prevToken.Kind == TokenKind.Colon)
            return CompletionContext.TypePosition;
        if (prevToken.Kind == TokenKind.Dot)
            return CompletionContext.MemberAccess;

        // Use AST to disambiguate context based on enclosing declaration
        if (module is not null)
        {
            var enclosing = DeclarationFinder.FindEnclosingDeclaration(module, line, column);
            if (enclosing is FunctionDecl { Body: { Location: var bodyLocation } }
                && (line > bodyLocation.Line
                    || (line == bodyLocation.Line && column >= bodyLocation.Column)))
                return CompletionContext.FunctionBody;
            if (enclosing is EnumDecl en && en.Location.Line < line
                && (en.End is not { } end || line < end.Line || (line == end.Line && column <= end.Column)))
                return CompletionContext.EnumBody;
            if (enclosing is ShapeDecl or UnionDecl or TraitDecl)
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

    private static (TransitionsBlock Block, UnionDecl? States)? TransitionsAt(
        ModuleDecl module, SymbolTable? symbols, int line, int column)
    {
        foreach (var declaration in module.Declarations)
        {
            var (block, fields) = declaration switch
            {
                UnionDecl u => (u.Transitions, (IReadOnlyList<FieldDecl>)[]),
                ShapeDecl sh => (sh.Transitions, sh.Fields),
                EntityDecl en => (en.Transitions, en.Fields),
                _ => (null, []),
            };
            if (block is not { End: { } end } || !Contains(block.Location, end, line, column))
                continue;
            var states = declaration as UnionDecl;
            if (states is null && fields.FirstOrDefault(f => f.Name == block.TargetField) is { } field)
                states = symbols?.ResolveType(field.Type.Name)?.Declaration as UnionDecl;
            return (block, states);
        }
        return null;
    }

    private static bool Contains(SourceLocation start, SourceLocation end, int line, int column) =>
        (line > start.Line || (line == start.Line && column > start.Column))
        && (line < end.Line || (line == end.Line && column < end.Column));

    private static void AddTransitionsCompletions(
        List<CompletionItem> completions, ModuleDecl? module, SymbolTable? symbols, int line, int column)
    {
        foreach (var kw in TransitionsKeywords)
            completions.Add(new CompletionItem(kw, CompletionItemKind.Keyword));
        if (module is null || TransitionsAt(module, symbols, line, column) is not { } at)
            return;
        var group = at.Block.Handles.FirstOrDefault(g =>
            g.End is { } groupEnd && Contains(g.Location, groupEnd, line, column));
        if (group is not null && symbols?.ResolveType(group.Union.Name)?.Declaration is UnionDecl facts)
            foreach (var member in TransitionFacts.MembersOf(facts))
                completions.Add(new CompletionItem(member, CompletionItemKind.EnumMember, facts.Name));
        var entries = at.Block.Entries.Concat(at.Block.Handles.SelectMany(g => g.Facts));
        foreach (var entry in entries)
            foreach (var arrow in entry.Arrows.Where(arrow =>
                         line >= arrow.Location.Line && line <= (arrow.End?.Line ?? arrow.Location.Line)))
                foreach (var name in TransitionPatterns.BindersAt(entry, arrow).Select(binder => binder.Name).Distinct(StringComparer.Ordinal))
                    completions.Add(new CompletionItem(name, CompletionItemKind.Variable, "pattern binding"));
        if (at.States is not { } states)
            return;
        foreach (var state in TransitionFacts.StatesOf(states))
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
            if (entry.Declaration is not BuiltInMarker)
                completions.Add(new CompletionItem(entry.Name, CompletionItemKind.Type, entry.ModuleName));
        }
    }

    private static void AddFunctionCompletions(List<CompletionItem> completions, SymbolTable? symbolTable)
    {
        if (symbolTable is null)
            return;

        foreach (var entry in symbolTable.AllFunctions)
            completions.Add(new CompletionItem(entry.Name, CompletionItemKind.Function, entry.ModuleName));
    }

    private static void AddMemberCompletions(
        List<CompletionItem> completions,
        TrulicWorkspace workspace,
        string uri,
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

        var symbolTable = workspace.GetSymbolTable(uri);
        if (symbolTable is null)
            return;

        var cached = workspace.ReadTyped(uri, static (typedModule, typedAnalysis) =>
            Tuple.Create(typedModule, typedAnalysis));
        var module = cached?.Item1 ?? workspace.GetDocumentModule(uri);
        if (module is null)
            return;

        var analysis = cached?.Item2 ?? ModuleAnalysis.Build(module, workspace.GetAllModules());

        TypeRef? receiverType = null;

        var enclosingFunc = DeclarationFinder.FindEnclosingFunction(module, line, column);
        if (enclosingFunc is not null)
        {
            // Check parameters of the enclosing function only
            foreach (var param in enclosingFunc.Params)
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
                    if (stmt is LetStatement let
                        && let.Name == identBeforeDot.Value
                        && let.TypeAnnotation is not null
                        && (let.Location.Line < line
                            || (let.Location.Line == line && let.Location.Column < column)))
                    {
                        receiverType = let.TypeAnnotation;
                        break;
                    }
                }
            }
        }

        var typedReceiver = TypedReceiverAt(module, analysis, prev!);
        var receiverBoundType = typedReceiver
            ?? ReceiverTypeAt(module, analysis, identBeforeDot, line, column)
            ?? (receiverType is null ? null : analysis.BindType(receiverType));
        receiverType = receiverBoundType?.Type ?? receiverType;

        // A binding typed as the owner itself (`Zone: Zone`) still reaches the constructors, as in BuiltInConstructorAnalyzer.
        if (beforeIdent?.Kind != TokenKind.Dot
            && BuiltInConstructors.Of(identBeforeDot.Value) is { } owner
            && symbolTable.ResolveType(owner.Name)?.Declaration is null or BuiltInMarker
            && (receiverType is null || receiverType.Name == owner.Name))
        {
            foreach (var constructor in owner.Constructors)
                completions.Add(constructor.IsValue
                    ? new CompletionItem(constructor.Name, CompletionItemKind.Field, owner.Name)
                    : new CompletionItem(constructor.Name + "()", CompletionItemKind.Function, owner.Name));
        }

        // Also check if it's a union (for variant access like Status.Draft)
        var typeEntry = typedReceiver is null ? symbolTable.ResolveType(identBeforeDot.Value) : null;
        if (typeEntry?.Declaration is UnionDecl union)
        {
            foreach (var variant in union.Variants)
                completions.Add(new CompletionItem(variant.Name, CompletionItemKind.EnumMember));
            return;
        }
        if (typeEntry?.Declaration is EnumDecl en)
        {
            foreach (var member in en.Members)
                completions.Add(new CompletionItem(member.Name, CompletionItemKind.EnumMember));
            return;
        }
        var checkedType = typeEntry?.Declaration switch
        {
            TypeAliasDecl a => a.Checks,
            ShapeDecl s => s.Checks,
            EntityDecl e => e.Checks,
            _ => null,
        };
        if (checkedType is not null)
        {
            var offered = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in checkedType)
                if (RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form && offered.Add(form.Variant))
                    completions.Add(new CompletionItem(form.Variant, CompletionItemKind.EnumMember)
                    {
                        Detail = AliasRejectionKinds.MessageOf(check),
                    });
            if (offered.Count > 0 && typeEntry!.Declaration is TypeAliasDecl)
                return;
        }

        // Resolve shape fields
        if (receiverType is not null)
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
                foreach (var field in MemberFields(receiverBoundType, analysis))
                    completions.Add(new CompletionItem(field.Name, CompletionItemKind.Field));
            }

            if (receiverBoundType is not null
                && analysis.ResolveBaseType(receiverBoundType)?.Base is { } receiverBase)
            {
                foreach (var name in MapEntry.FieldNames)
                {
                    if (MapEntry.FieldOf(receiverBase, name) is { } fieldType)
                        completions.Add(new CompletionItem(name, CompletionItemKind.Field, fieldType.Type.Format()));
                }
            }

            if (receiverBoundType is not null
                && analysis.ResolveBaseType(receiverBoundType)?.Base is { } builtIn
                && analysis.DeclarationOf(builtIn) is null)
            {
                var receiverName = builtIn.Type.Name;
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

            foreach (var entry in symbolTable.AllFunctions)
            {
                if (entry.Declaration is FunctionDecl function &&
                    function.Kind == FunctionKind.Pure &&
                    function.Params.Count > 0 &&
                    !IntrinsicMemberCalls.IsReserved(entry.Name) &&
                    receiverBoundType is not null &&
                    analysis.BindType(function.Params[0].Type) is { } parameterType &&
                    ModuleAnalysis.SameType(parameterType, receiverBoundType))
                {
                    completions.Add(new CompletionItem(entry.Name, CompletionItemKind.Function, entry.ModuleName));
                }
            }
        }
    }

    private static IReadOnlyList<FieldDecl> MemberFields(BoundType type, ModuleAnalysis analysis)
    {
        if (type.Identity is BoundTypeIdentity.Case @case && analysis.UnionOfCase(type) is { } union)
            return analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.PayloadOf(@case.CaseName) ?? [];
        return analysis.ResolvedDeclarationOf(type)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            TraitDecl trait => trait.Fields,
            _ => [],
        };
    }

    private static BoundType? TypedReceiverAt(ModuleDecl module, ModuleAnalysis analysis, Token dot)
    {
        AstNode? receiver = null;
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var pending = new Stack<AstNode>();
            pending.Push(root.Node);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node.End is { } end && end.Line == dot.Line && end.Column == dot.Column
                    && node is IdentifierExpr or MemberAccessExpr or CallExpr or IndexExpr
                    && (receiver is null || Before(node.Location, receiver.Location)))
                    receiver = node;
                foreach (var child in AstWalk.Children(node))
                    pending.Push(child);
            }
        }
        return receiver is null ? null : analysis.Typed.TypeOf(receiver);

        static bool Before(SourceLocation a, SourceLocation b) =>
            a.Line < b.Line || a.Line == b.Line && a.Column < b.Column;
    }

    private static BoundType? ReceiverTypeAt(
        ModuleDecl module,
        ModuleAnalysis analysis,
        Token receiver,
        int line,
        int column)
    {
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, node =>
                node.Location.Line == receiver.Line
                && node.Location.Column == receiver.Column
                && node switch
                {
                    IdentifierExpr id => id.Name == receiver.Value,
                    QualifiedIdentifierExpr { Parts.Count: > 0 } path => path.Parts[0] == receiver.Value,
                    _ => false,
                }))
            {
                if (site.BoundTypes.TryGetValue(receiver.Value, out var type)
                    && site.Node.Location.Line <= line
                    && site.Node.Location.Column < column)
                {
                    return type;
                }
            }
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
