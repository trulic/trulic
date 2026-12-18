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
    }

    public HashSet<string> Tags { get; }
    public DocTaggedFields Fields { get; }
    public TaintAnalyzer.ProtectedResults Results { get; }

    public bool HidesCondition(BoundModule module, BoundFunctionDecl? function, BoundCheck check)
    {
        if (Results.IsEmpty && Fields.IsEmpty)
            return false;
        var parameters = function is null ? [] : DocRowDisclosure.RedactingParameters(function, Tags);
        return HirWalk.DescendantsAndSelf(check.Condition).Any(node =>
            DocRowDisclosure.ReadsHiddenAt(node, parameters, Results, module, Fields)
            || node is BoundFieldReference field && Fields.Contains(field.Name));
    }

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
