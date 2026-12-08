using System.Text.Json;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static class DocumentationJsonEmitter
{
    public static string Emit(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        return JsonSerializer.Serialize(docs, DocJson.Options);
    }
}
