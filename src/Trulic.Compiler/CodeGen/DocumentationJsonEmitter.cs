using System.Text.Json;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Writes <c>docs.json</c>: the <see cref="DocSystem"/> serialized (#1381).
/// The model is the machine contract; <c>docs/spec/doc-artifact.schema.json</c>
/// is generated from its records.
/// </summary>
public static class DocumentationJsonEmitter
{
    /// <summary>The artifact of <paramref name="docs"/>.</summary>
    public static string Emit(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        return JsonSerializer.Serialize(docs, DocJson.Options);
    }
}
