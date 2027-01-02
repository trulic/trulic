using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

/// <summary>What a reader sees of the rule of a function. A decision, a step or a result that reads a protected value is
/// hidden whole, since the rest of it states what the value is compared with. The guide, a build hint and a failed example
/// hide the same parts.</summary>
internal sealed class RuleDisclosure(DocRedaction redaction, BoundModule module, BoundFunctionDecl function)
{
    private Dictionary<SyntaxNode, bool>? _foldBinders;
    private readonly HashSet<string> _names = DocRowDisclosure.RedactingParameters(function, redaction.Tags);

    /// <summary>Whether a tag of the return hides each result.</summary>
    public bool HidesResults { get; } = DocRedaction.ShouldRedact(function.ReturnTags, redaction.Tags);

    /// <summary>The hidden parts so far, and each protected value in the rest of the body.</summary>
    public HashSet<SyntaxNode>? Hidden { get; private set; } = redaction.HiddenExpressions(module, function.Body!);

    public void Hide(BoundNode node) => (Hidden ??= []).Add(node.Syntax);

    /// <summary>Hides the value of <paramref name="step"/>, and each read of it, when it reads a protected value.</summary>
    public void Bind(BoundLet step) => Bind(step, []);

    private void Bind(BoundLet step, HashSet<string> bound)
    {
        if (!Reads(step.Value, bound)) return;
        _names.Add(step.Name);
        Hide(step.Value);
    }

    /// <summary>Hides the calculations that the hidden parts read. A public literal can supply the other side of a protected
    /// comparison.</summary>
    public void HideCalculations()
    {
        if (Hidden is not null)
            DocRedaction.HideCalculations(module, Hidden);
    }

    /// <summary>Hides each part of the body and returns <see cref="Hidden"/>. With <paramref name="results"/> a tag of the
    /// return hides the results too.</summary>
    public HashSet<SyntaxNode>? HideParts(bool results)
    {
        Statements(function.Body!, []);
        HideCalculations();
        return Hidden;

        void Part(BoundNode node, HashSet<string> bound)
        {
            if (Reads(node, bound)) Hide(node);
        }

        void Result(BoundNode node, HashSet<string> bound)
        {
            if (node is BoundExpr expression && HirBinder.Unwrap(expression) is BoundBlock block)
                Statements(block, bound);
            else if (results && HidesResults)
                Hide(node);
            else
                Part(node, bound);
        }

        void Statements(BoundBlock block, HashSet<string> bound)
        {
            foreach (var statement in block.Statements)
                switch (statement)
                {
                    case BoundLet step:
                        Bind(step, bound);
                        break;
                    case BoundIf decision:
                        Part(decision.Condition, bound);
                        Statements(decision.Then, bound);
                        if (decision.Else is { } otherwise) Statements(otherwise, bound);
                        break;
                    case BoundReturn returned:
                        Returned(returned.Value, bound);
                        break;
                    case BoundExpressionStatement { Expression: var expression }:
                        Returned(expression, bound);
                        break;
                    default:
                        Part(statement, bound);
                        break;
                }
            if (block.Result is { } result) Returned(result, bound);
        }

        void Returned(BoundExpr value, HashSet<string> bound)
        {
            switch (HirBinder.Unwrap(value))
            {
                case BoundConditional decision:
                    Part(decision.Condition, bound);
                    Result(decision.Then, bound);
                    Result(decision.Else, bound);
                    break;
                case BoundMatch match:
                    BindFoldResults(match, bound);
                    var hidden = Reads(match.Subject, bound);
                    if (hidden && !IsNamePath(match.Subject)) Hide(match.Subject);
                    foreach (var arm in match.Arms)
                    {
                        var inner = new HashSet<string>(bound, StringComparer.Ordinal);
                        if (HidesPattern(arm.Pattern, hidden, inner)) Hide(arm.Pattern);
                        if (arm.Guard is { } guard) Part(guard, inner);
                        Result(arm.Body, inner);
                    }
                    break;
                case BoundTable table:
                    var columns = table.Inputs.Select(column => Reads(column, bound)).ToArray();
                    foreach (var column in table.Inputs.Where((input, i) => columns[i] && !IsNamePath(input))) Hide(column);
                    foreach (var row in table.Rows)
                    {
                        var inner = new HashSet<string>(bound, StringComparer.Ordinal);
                        for (var i = 0; i < row.Patterns.Length; i++)
                            if (HidesPattern(row.Patterns[i], i < columns.Length && columns[i], inner)) Hide(row.Patterns[i]);
                        Result(row.Result, inner);
                    }
                    break;
                default:
                    Result(value, bound);
                    break;
            }
        }
    }

    /// <summary>Whether <paramref name="node"/> reads a protected value, with the names <paramref name="bound"/> that a
    /// pattern gives to one.</summary>
    public bool Reads(BoundNode node, HashSet<string> bound) => ReadsUnder(node, With(_names, bound));

    private bool ReadsUnder(BoundNode node, HashSet<string> hidden)
    {
        if (DocRowDisclosure.ReadsHiddenAt(node, hidden, redaction.Results, module, redaction.Fields)
            || _foldBinders is { Count: > 0 } && node is BoundExpr value && redaction.Results.HidesFoldRead(function, value))
            return true;
        switch (node)
        {
            case BoundMemberAccess member when _foldBinders is { Count: > 0 } && !IsNamePath(member.Object):
                return ReadsUnder(member.Object, hidden);
            case BoundMemberAccess member:
                return redaction.Results.AnyRead(module, member, read =>
                    DocRowDisclosure.ReadsHiddenAt(read, hidden, redaction.Results, module, redaction.Fields));
            case BoundMatch match:
                return ReadsUnder(match.Subject, hidden) || match.Arms.Any(arm =>
                {
                    var inner = With(hidden, Binders(arm.Pattern));
                    return ReadsUnder(arm.Pattern, hidden)
                        || arm.Guard is { } guard && ReadsUnder(guard, inner)
                        || ReadsUnder(arm.Body, inner);
                });
            case BoundTable table:
                return table.Inputs.Any(column => ReadsUnder(column, hidden)) || table.Rows.Any(row =>
                {
                    var inner = new HashSet<string>(hidden, StringComparer.Ordinal);
                    for (var column = 0; column < row.Patterns.Length && column < table.Inputs.Length; column++)
                    {
                        if (ReadsUnder(row.Patterns[column], hidden))
                            return true;
                        inner.UnionWith(Binders(row.Patterns[column]));
                    }
                    return ReadsUnder(row.Result, inner);
                });
            default:
                return HirWalk.Children(node).Any(child => ReadsUnder(child, hidden));
        }
    }

    private static HashSet<string> With(HashSet<string> hidden, HashSet<string> more) =>
        more.Count == 0 ? hidden : new HashSet<string>(hidden.Concat(more), StringComparer.Ordinal);

    public void BindFoldResults(BoundMatch match, HashSet<string> bound)
    {
        if (match.Fold is not { } fold) return;
        var hidden = Reads(match.Subject, bound);
        var children = new HashSet<SyntaxNode>(match.Arms.SelectMany(arm => fold.ChildBindings(arm.Pattern))
            .Select(child => child.Binder.Syntax));
        // A protected value can choose a case or the number of children without supplying any payload.
        var hidesResult = fold.InputNodes(module, match.Subject).Any(node => node.Case is null
            && (Reads(node.Value, bound) || redaction.CallsProtectedDecision(module, node.Value)));
        var foldBinders = _foldBinders ??= [];
        foreach (var arm in match.Arms)
        {
            var names = Binders(arm.Pattern);
            foreach (var binder in arm.Pattern.Binders)
            {
                if (hidden && !children.Contains(binder.Syntax)) names.Add(binder.Name);
                foldBinders[binder.Syntax] = names.Contains(binder.Name);
            }
            hidesResult |= Reads(arm.Body, With(bound, names));
        }
        foreach (var child in children)
            foldBinders[child] |= hidesResult;
    }

    /// <summary>Whether a page hides <paramref name="pattern"/>, whose subject is protected when <paramref name="subject"/>
    /// holds. Adds to <paramref name="bound"/> the names that it gives to a protected value.</summary>
    public bool HidesPattern(BoundPattern pattern, bool subject, HashSet<string> bound)
    {
        if (pattern is BoundWildcardPattern)
            return false;
        if (!subject) bound.UnionWith(Binders(pattern));
        if (_foldBinders is { Count: > 0 } foldBinders)
        {
            foreach (var binder in pattern.Binders)
                if (foldBinders.TryGetValue(binder.Syntax, out var hidden) ? hidden : subject)
                    bound.Add(binder.Name);
        }
        else if (subject)
        {
            foreach (var binder in pattern.Binders)
                bound.Add(binder.Name);
        }
        return subject;
    }

    /// <summary>The names that a pattern gives to a value of a protected field.</summary>
    private HashSet<string> Binders(BoundPattern pattern) => redaction.Fields.CollectRedacted(module, pattern) is not { } hidden ? []
        : new(pattern.Descendants().Where(below => hidden.Contains(below.Syntax)).SelectMany(below => below.Binders)
            .Select(binder => binder.Name), StringComparer.Ordinal);

    /// <summary>Whether <paramref name="node"/> names a value and states nothing of it.</summary>
    public static bool IsNamePath(BoundExpr node) => HirBinder.Unwrap(node) switch
    {
        BoundReference { SelfObject: null } or BoundPath => true,
        BoundReference { SelfObject: { } self } => IsNamePath(self),
        BoundMemberAccess member => IsNamePath(member.Object),
        _ => false,
    };
}
