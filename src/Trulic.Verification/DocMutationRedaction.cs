using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

namespace Trulic.Verification;

/// <summary>
/// The text of a mutation variant as the docs show it (ADR-0017, #1392). The
/// run writes an edit, Z3's witness, the row it names and the cause as
/// source text, and that text can hold a value at a field or a parameter
/// that carries <c>@Secret</c> or another <c>blocks</c> tag. A text that
/// renders a tagged field (<see cref="DocTaggedFields.Renders"/>) reads as
/// the placeholder whole, and so does each text that states the inputs or
/// the result of a function whose parameter or return carries such a tag.
/// The mutation baseline keeps the identity the run measured; only the
/// docs projection changes.
/// </summary>
internal sealed class DocMutationRedaction
{
    private readonly DocTaggedFields _fields;
    private readonly HashSet<string> _secretSubjects = new(StringComparer.Ordinal);

    public DocMutationRedaction(IReadOnlyList<ModuleDecl> modules)
    {
        var redacting = DocRedaction.CollectRedactingTagNames(modules);
        _fields = DocTaggedFields.Of(modules, redacting);
        foreach (var module in modules)
            foreach (var function in module.Declarations.OfType<FunctionDecl>())
                if (DocRedaction.ShouldRedact(function.ReturnTags, redacting)
                    || function.Params.Any(parameter => DocRedaction.ShouldRedact(parameter.Tags, redacting)))
                    _secretSubjects.Add(module.Name + "." + function.Name);
    }

    /// <summary><paramref name="variant"/> with each text that may show a tagged value read as the placeholder.</summary>
    public DocMutationVariant Shown(DocMutationVariant variant)
    {
        // A witness, a row and a cause state the subject's inputs and result.
        var statesSecrets = _secretSubjects.Contains(variant.Subject);
        string? Text(string? text, bool statesInputs) =>
            text is not null && (statesInputs && statesSecrets || _fields.Renders(text)) ? DocRedaction.Placeholder : text;
        return variant with
        {
            Edit = Text(variant.Edit, statesInputs: false)!,
            Cause = Text(variant.Cause, statesInputs: true),
            Witness = Text(variant.Witness, statesInputs: true),
            Row = Text(variant.Row, statesInputs: true),
            RowNote = Text(variant.RowNote, statesInputs: true),
            Sampling = variant.Sampling is { } sampling
                ? sampling with
                {
                    BoundaryInputs = [.. sampling.BoundaryInputs.Select(input => Text(input, statesInputs: true)!)],
                    Limitation = Text(sampling.Limitation, statesInputs: true),
                    ProverCause = Text(sampling.ProverCause, statesInputs: true),
                }
                : null,
        };
    }
}
