using LspCompletionKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind;
using TrulicCompletionKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp;

/// <summary>
/// Maps Trulic completion item kinds to LSP completion item kinds.
/// </summary>
internal static class CompletionItemKindMapper
{
    public static LspCompletionKind Map(TrulicCompletionKind kind) => kind switch
    {
        TrulicCompletionKind.Keyword => LspCompletionKind.Keyword,
        TrulicCompletionKind.Type => LspCompletionKind.Class,
        TrulicCompletionKind.Function => LspCompletionKind.Function,
        TrulicCompletionKind.Field => LspCompletionKind.Field,
        TrulicCompletionKind.Variable => LspCompletionKind.Variable,
        TrulicCompletionKind.EnumMember => LspCompletionKind.EnumMember,
        _ => LspCompletionKind.Text,
    };
}
