using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

internal sealed class DocRedaction
{
    public const string Placeholder = "[redacted]";

    public DocRedaction(IReadOnlyList<BoundModule> modules)
    {
        Tags = CollectRedactingTagNames(modules);
        Fields = DocTaggedFields.Of(modules, Tags);
        Results = new TaintAnalyzer.ProtectedResults(modules, Tags);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                var block = declaration switch
                {
                    BoundRecordDecl record => record.Transitions,
                    BoundUnionDecl union => union.Transitions,
                    _ => null,
                };
                if (block is not null)
                    ProtectTransitions(module, block);
            }
    }

    public string Disclose(BoundModule module, BoundExpr value) =>
        Fields.Disclosed(value, call => DocRowDisclosure.ProtectedArguments(call, module, Tags)) ?? Placeholder;

    private void ProtectTransitions(BoundModule module, BoundTransitions block)
    {
        if (block.InitRecord is { } init)
            foreach (var field in init)
                ProtectWrite(field);

        void ProtectWrite(BoundFieldInit field)
        {
            if (field.Path.Length > 0 && Fields.Contains(field.Path[^1]))
                Fields.HideTransitionValue(field.Value);
        }

        void ProtectArrow(BoundTransitionArrow arrow, HashSet<string> parameters)
        {
            foreach (var update in arrow.Updates)
                ProtectWrite(update);
            if (arrow.Guard is { } guard && ReadsHidden(module, guard, parameters))
                Fields.HideTransitionValue(guard);
            foreach (var check in arrow.Checks)
                if (ReadsHidden(module, check.Condition, parameters))
                    Fields.HideTransitionValue(check.Condition);
        }

        HashSet<string> Protected(IEnumerable<BoundParameter> parameters) =>
            new(parameters.Where(p => ShouldRedact(p.Tags, Tags)).Select(p => p.Name), StringComparer.Ordinal);

        var hasProtectedInputs = false;
        foreach (var entry in block.Entries.Concat(block.Handles.SelectMany(group => group.Facts)))
        {
            var parameters = Protected(entry.Parameters);
            hasProtectedInputs |= parameters.Count > 0;
            foreach (var arrow in entry.Arrows)
                ProtectArrow(arrow, parameters);
        }
        foreach (var lent in block.Lent)
        {
            var parameters = Protected(lent.BoundParameters);
            hasProtectedInputs |= parameters.Count > 0;
            if (lent.Clauses is { } clauses)
                ProtectArrow(clauses, parameters);
        }
        if (!hasProtectedInputs)
            return;

        foreach (var row in block.Verify.SelectMany(v => v.Rows).Concat(block.Forall.SelectMany(f => f.Rows)))
        {
            var index = block.IndexCalledBy(row);
            if (index < 0 || row.Inputs.Length == 0 || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call)
                continue;
            var parameters = block.Decorating ? block.Lent[index].BoundParameters : block.Entries[index].Parameters;
            var creation = !block.Decorating && block.Entries[index].IsCreation;
            foreach (var i in DocRowDisclosure.HiddenCallArguments(call, parameters, creation ? 0 : -1, Tags))
            {
                var value = call.Arguments[i];
                Fields.HideTransitionValue(HirBinder.Unwrap(value) is BoundFieldInit named ? named.Value : value);
            }
        }
    }

    public HashSet<string> Tags { get; }
    public DocTaggedFields Fields { get; }
    public TaintAnalyzer.ProtectedResults Results { get; }

    public bool HidesCondition(BoundModule module, BoundFunctionDecl? function, BoundCheck check)
    {
        if (Results.IsEmpty && Fields.IsEmpty)
            return false;
        var parameters = function is null ? [] : DocRowDisclosure.RedactingParameters(function, Tags);
        return ReadsHidden(module, check.Condition, parameters);
    }

    private bool ReadsHidden(BoundModule module, BoundExpr expression, HashSet<string> parameters) =>
        HirWalk.DescendantsAndSelf(expression).Any(node =>
            DocRowDisclosure.ReadsHiddenAt(node, parameters, Results, module, Fields)
            || node is BoundFieldReference field && Fields.Contains(field.Name));

    public HashSet<SyntaxNode>? HiddenValues(BoundModule module, BoundDecl declaration)
    {
        if (Results.IsEmpty && Fields.IsEmpty)
            return null;
        var hidden = Fields.CollectRedacted(declaration, call => DocRowDisclosure.ProtectedArguments(call, module, Tags));
        foreach (var check in HirWalk.DescendantsAndSelf(declaration).OfType<BoundCheck>())
            if (HidesCondition(module, declaration as BoundFunctionDecl, check))
                (hidden ??= []).Add(check.Condition.Syntax);
        return hidden;
    }

    public bool Protects(BoundDecl declaration) => declaration switch
    {
        BoundFunctionDecl function => Results.Contains(function)
            || function.Parameters.Any(parameter => ShouldRedact(parameter.Tags, Tags)),
        BoundRecordDecl record => record.Fields.Any(field => ShouldRedact(field.Tags, Tags)),
        _ => false,
    };

    /// <summary>The tags whose values a page hides: <c>Secret</c> and each tag that blocks a target.</summary>
    private static HashSet<string> CollectRedactingTagNames(IEnumerable<BoundModule> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { "Secret" };
        foreach (var module in modules)
            foreach (var tag in module.DeclarationsOf<BoundTagDecl>())
                if (tag.Blocks.Length > 0)
                    names.Add(tag.Name);
        return names;
    }

    public static bool ShouldRedact(IEnumerable<BoundTag> tags, IReadOnlyCollection<string> redactingTagNames) =>
        tags.Any(tag => redactingTagNames.Contains(tag.Name));
}
