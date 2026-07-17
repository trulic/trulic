using System;
using Trulic.Lsp.LspPolicy;
using LspCompletionKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind;
using TrulicCompletionKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp;

/// <summary>
/// Bridges the completion engine's kind vocabulary onto the rendering
/// decision in <c>LspPolicy.trulic</c> (<c>CompletionRendering</c>). These
/// methods translate representations only; the mapping lives in the policy
/// module.
/// </summary>
internal static class CompletionItemKindMapper
{
    public static LspCompletionKind Map(TrulicCompletionKind kind) =>
        ToPolicy(kind) is { } policyKind
            ? FromPolicy(policyKind.CompletionRendering())
            : LspCompletionKind.Text;

    // An out-of-range enum value (never produced by the completion engine)
    // stays outside the policy vocabulary and falls back to Text.
    private static CompletionKind? ToPolicy(TrulicCompletionKind kind) => kind switch
    {
        TrulicCompletionKind.Keyword => CompletionKind.Keyword,
        TrulicCompletionKind.Type => CompletionKind.Type,
        TrulicCompletionKind.Function => CompletionKind.Function,
        TrulicCompletionKind.Field => CompletionKind.Field,
        TrulicCompletionKind.Variable => CompletionKind.Variable,
        TrulicCompletionKind.EnumMember => CompletionKind.EnumMember,
        _ => null,
    };

    private static LspCompletionKind FromPolicy(LspPolicy.LspCompletionKind kind) => kind switch
    {
        LspPolicy.LspCompletionKind.Variants.Keyword => LspCompletionKind.Keyword,
        LspPolicy.LspCompletionKind.Variants.Class => LspCompletionKind.Class,
        LspPolicy.LspCompletionKind.Variants.Function => LspCompletionKind.Function,
        LspPolicy.LspCompletionKind.Variants.Field => LspCompletionKind.Field,
        LspPolicy.LspCompletionKind.Variants.Variable => LspCompletionKind.Variable,
        LspPolicy.LspCompletionKind.Variants.EnumMember => LspCompletionKind.EnumMember,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unmapped completion kind"),
    };
}
