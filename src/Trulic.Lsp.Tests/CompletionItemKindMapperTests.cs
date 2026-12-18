using LspCompletionKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind;
using TrulicCompletionKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

public class CompletionItemKindMapperTests
{
    [Theory]
    [InlineData(TrulicCompletionKind.Keyword, LspCompletionKind.Keyword)]
    [InlineData(TrulicCompletionKind.Type, LspCompletionKind.Class)]
    [InlineData(TrulicCompletionKind.Function, LspCompletionKind.Function)]
    [InlineData(TrulicCompletionKind.Field, LspCompletionKind.Field)]
    [InlineData(TrulicCompletionKind.Variable, LspCompletionKind.Variable)]
    [InlineData(TrulicCompletionKind.EnumMember, LspCompletionKind.EnumMember)]
    [InlineData(TrulicCompletionKind.Constant, LspCompletionKind.Constant)]
    public void Map_converts_each_kind(TrulicCompletionKind input, LspCompletionKind expected)
    {
        Assert.Equal(expected, CompletionItemKindMapper.Map(input));
    }

    [Fact]
    public void Map_unknown_kind_falls_back_to_Text()
    {
        // Value outside the declared enum range exercises the switch default.
        var unknown = (TrulicCompletionKind)(-1);
        Assert.Equal(LspCompletionKind.Text, CompletionItemKindMapper.Map(unknown));
    }
}
