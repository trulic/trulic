using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

public sealed class PrivateEditorTests
{
    [Fact]
    public void TopLevel_OffersThePrivateModifier()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///module.trulic", "module Test.Module\n\n");
        var completions = CompletionProvider.GetCompletions(workspace, "file:///module.trulic", 3, 1);
        Assert.Equal(new[] { new CompletionItem("private", CompletionItemKind.Keyword) },
            completions.Where(item => item.Label == "private"));
    }

    [Fact]
    public void ForeignPrivate_HasNoHover()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///lib.trulic", "module Lib\nprivate pure Hidden(n: Integer): Integer { return n }");
        workspace.OpenDocument("file:///consumer.trulic", "module Consumer\nimport Lib\npure Use(n: Integer): Integer {\n return Hidden(n)\n}");
        Assert.NotNull(HoverProvider.GetHover(workspace, "file:///lib.trulic", 2, 14));
        Assert.Null(HoverProvider.GetHover(workspace, "file:///consumer.trulic", 4, 9));
    }

    [Theory]
    [InlineData("import Lib", "Hidden")]
    [InlineData("import Lib { Hidden }", "Hidden")]
    [InlineData("import Lib as L", "L.Hidden")]
    [InlineData("import Lib", "Lib.Hidden")]
    public void ForeignPrivate_IsAbsentFromCompletionAndHover(string import, string call)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///lib.trulic", """
            module Lib
            private type HiddenType: Integer
            type VisibleType: Integer
            private pure Hidden(n: Integer): Integer { return n }
            pure Visible(n: Integer): Integer {
              return n

              verify "v" { (1) == 1 }
            }
            """);
        const string uri = "file:///consumer.trulic";
        workspace.OpenDocument(uri, $"module Consumer\n{import}\npure Use(n: Integer): Integer {{\n return {call}(n)\n}}");
        var completions = CompletionProvider.GetCompletions(workspace, uri, 4, 9);
        Assert.Equal(import.Contains('{') ? [] : new[] { "Visible", "VisibleType" }, completions
            .Where(c => c.Label is "Hidden" or "HiddenType" or "Visible" or "VisibleType")
            .Select(c => c.Label).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Null(HoverProvider.GetHover(workspace, uri, 4, 9 + call.LastIndexOf('.') + 1));
    }
}
