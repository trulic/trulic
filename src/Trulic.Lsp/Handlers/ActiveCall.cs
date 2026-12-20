using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Handlers;

/// <summary>A parameter that a call or a verify row fills. A capability takes a label, and only a row or an
/// <c>it(…)</c> call can state one.</summary>
internal sealed record ActiveParameter(string Name, string Type, BoundType? Bound, bool IsCapability);

/// <summary>
/// The call of a declared function, the <c>it(…)</c> call or the verify row whose argument list holds the cursor, as
/// the binder resolves it: the parameters it can fill, the argument at the cursor and the parameters the other
/// arguments already fill. Completion and signature help read the same answer.
/// </summary>
internal sealed record ActiveCall(
    string Name,
    IReadOnlyList<ActiveParameter> Parameters,
    string ReturnType,
    string? Doc,
    int Argument,
    string? Label,
    bool AtValue,
    IReadOnlySet<string> Supplied,
    bool PositionalOpen,
    bool LabelledParameters)
{
    /// <summary>The index in <see cref="Parameters"/> of the parameter the argument at the cursor fills: the one its
    /// label names, the one at its position while no label precedes it, or else the first that no argument fills.
    /// Null when no parameter fits.</summary>
    public int? Active
    {
        get
        {
            if (Label is not null && Label != EditorDraft.Blank)
                return IndexOf(Label);
            if (PositionalOpen)
            {
                var positional = Parameters.Where(p => !p.IsCapability).ToList();
                return Argument < positional.Count ? IndexOf(positional[Argument].Name) : null;
            }
            var open = Parameters.FirstOrDefault(p => !Supplied.Contains(p.Name));
            return open is null ? null : IndexOf(open.Name);
        }
    }

    /// <summary>The parameters a label at the cursor can still name: each one no other argument fills. An
    /// <c>it(…)</c> call labels only capabilities.</summary>
    public IEnumerable<ActiveParameter> OpenLabels =>
        Parameters.Where(p => !Supplied.Contains(p.Name) && (p.IsCapability || LabelledParameters));

    private int? IndexOf(string name)
    {
        for (var i = 0; i < Parameters.Count; i++)
            if (Parameters[i].Name == name)
                return i;
        return null;
    }

    /// <summary>The call or row whose parentheses hold <paramref name="position"/>, the innermost first; null when the
    /// position is in none, or when the binder resolves no declared function for it.</summary>
    public static ActiveCall? At(DocumentSnapshot snapshot, SourceLocation position)
    {
        if (snapshot.Hir is not { } module || snapshot.Source is null)
            return null;
        var tree = snapshot.Tree;
        var offset = tree.GetOffset(position);
        var list = tree.Root.DescendantNodes()
            .Where(node => node.Kind is SyntaxKind.ArgumentList or SyntaxKind.VerifyInputList && Encloses(node, offset))
            .OrderByDescending(node => node.Span.Start)
            .FirstOrDefault();
        if (list?.Parent is not { } owner)
            return null;

        var (function, declaring, subjectCall, receiver) = owner.Kind switch
        {
            SyntaxKind.CallExpression => CalleeOf(snapshot, module, owner),
            SyntaxKind.VerifyRow => SubjectOf(module, owner) is { } subject ? (subject, module, false, false) : default,
            _ => default,
        };
        if (function is null || declaring is null)
            return null;
        var row = owner.Kind == SyntaxKind.VerifyRow;
        var parameters = ParametersOf(function, declaring, withCapabilities: row || subjectCall, skipReceiver: receiver);

        var arguments = Arguments(list);
        var index = arguments.FindLastIndex(argument => argument.Start <= offset);
        index = Math.Max(index, 0);
        var supplied = new HashSet<string>(StringComparer.Ordinal);
        var positionalOpen = true;
        var positional = parameters.Where(p => !p.IsCapability).ToList();
        for (var i = 0; i < arguments.Count; i++)
        {
            var (_, label, _) = arguments[i];
            if (i < index && label is not null)
                positionalOpen = false;
            if (i == index)
                continue;
            if (label is not null)
                supplied.Add(label);
            else if (positionalOpen && i < positional.Count)
                supplied.Add(positional[i].Name);
        }
        var at = index < arguments.Count ? arguments[index] : default;
        var atValue = at.Colon is { } colon && offset > colon;
        return new ActiveCall(
            function.Name,
            parameters,
            function.ReturnType.Spelling,
            function.Doc,
            index,
            at.Label,
            atValue,
            supplied,
            positionalOpen,
            LabelledParameters: !subjectCall);
    }

    private static bool Encloses(SyntaxNode list, int offset)
    {
        var tokens = list.ChildTokens().ToList();
        if (tokens.Count == 0 || tokens[0].Kind != TokenKind.LParen || offset < tokens[0].Span.End)
            return false;
        var close = tokens[^1];
        return close.Kind != TokenKind.RParen || offset <= close.Span.Start;
    }

    /// <summary>Each written argument: where it starts (after the comma before it), its label and the offset of the
    /// label's colon.</summary>
    private static List<(int Start, string? Label, int? Colon)> Arguments(SyntaxNode list)
    {
        var arguments = new List<(int Start, string? Label, int? Colon)>();
        var start = list.ChildTokens().First().Span.End;
        string? label = null;
        int? colon = null;
        foreach (var child in list.Children)
        {
            if (child is SyntaxToken { Kind: TokenKind.Comma } comma)
            {
                arguments.Add((start, label, colon));
                (start, label, colon) = (comma.Span.End, null, null);
            }
            else if (child is SyntaxNode { Kind: SyntaxKind.VerifyLabeledInput } labelled
                     && labelled.ChildTokens().ToList() is [{ } name, { Kind: TokenKind.Colon } separator, ..])
            {
                (label, colon) = (name.Value, separator.Span.Start);
            }
        }
        arguments.Add((start, label, colon));
        return arguments;
    }

    /// <summary>The function a call applies, the module that declares it, whether the call is <c>it(…)</c>, and
    /// whether the call passes a receiver as the first argument.</summary>
    private static (BoundFunctionDecl? Function, BoundModule? Declaring, bool Subject, bool Receiver) CalleeOf(
        DocumentSnapshot snapshot, BoundModule module, SyntaxNode call)
    {
        if (module.Node(call) is not BoundCall bound)
            return default;
        if (bound.Callee is BoundIt)
            return SubjectOf(module, call) is { } subject ? (subject, module, true, false) : default;
        if (bound.Target is not BoundDeclarationSymbol target)
            return default;
        foreach (var candidate in snapshot.Scope.Select(scope => scope.Bound).Prepend(module))
        {
            if (candidate is null || candidate.Analysis.Module.Name != target.Module)
                continue;
            if (candidate.Declarations.OfType<BoundFunctionDecl>().FirstOrDefault(f => f.Name == target.Name) is { } found)
                return (found, candidate, false, bound.IsReceiverCall);
        }
        return default;
    }

    /// <summary>The function whose verification holds <paramref name="node"/>; null in a <c>transitions</c> block, a
    /// type and any other declaration.</summary>
    private static BoundFunctionDecl? SubjectOf(BoundModule module, SyntaxNode node) =>
        (node.FirstAncestor(SyntaxKind.VerifyBlock) ?? node.FirstAncestor(SyntaxKind.VerifyForallBlock)) is not null
        && node.FirstAncestor(SyntaxKind.FunctionDeclaration) is { } declaration
            ? module.Node(declaration) as BoundFunctionDecl
            : null;

    private static List<ActiveParameter> ParametersOf(
        BoundFunctionDecl function, BoundModule declaring, bool withCapabilities, bool skipReceiver)
    {
        var parameters = function.Parameters.Skip(skipReceiver ? 1 : 0)
            .Select(p => new ActiveParameter(p.Name, p.Type.Spelling, declaring.BindWritten(p.Type), IsCapability: false))
            .ToList();
        if (withCapabilities && function.Kind == FunctionKind.Contextual)
            foreach (var capability in function.Capabilities)
                if (Capabilities.DeclaredType(capability) is { } type)
                    parameters.Add(new ActiveParameter(
                        capability, type.Format(), declaring.Analysis.BindType(type), IsCapability: true));
        return parameters;
    }
}
