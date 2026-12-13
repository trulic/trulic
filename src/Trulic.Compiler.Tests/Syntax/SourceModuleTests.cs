using System.Threading;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>A <see cref="SourceModule"/> reports what the parser reports, builds its tree only when a reader asks,
/// and is the same module version only as the same object.</summary>
public class SourceModuleTests
{
    private const string Valid = "module Test.Carrier\n\n// a comment\npure F(n: Integer): Integer { return n + 1; }\n";

    [Theory]
    [InlineData(Valid)]
    [InlineData("module Test.Carrier\n\npure F(n: Integer): Integer { return n + ; }\n")]
    [InlineData("module Test.Carrier\n\npure F(): String { return \"open; }\n")]
    public void Diagnostics_AreTheParsersDiagnostics(string text)
    {
        var (expectedModule, expected) = TrulicParser.TryParse(text);
        var (module, diagnostics) = SourceModule.TryParse(text, "carrier.trulic");

        Assert.Equal(expected, diagnostics);
        Assert.Equal(expectedModule is null, module is null);
        if (module is not null)
        {
            Assert.Equal(expected, module.Diagnostics);
            Assert.Equal("Test.Carrier", module.Name);
            Assert.Equal("carrier.trulic", module.Path);
        }
    }

    [Fact]
    public void ALexerError_GivesNoModule()
    {
        var text = "module Test.Carrier\n\npure F(): String { return \"open; }\n";
        var (module, diagnostics) = SourceModule.TryParse(text);

        Assert.Null(module);
        Assert.NotEmpty(diagnostics);
        Assert.Equal(Lexer.Tokenize(text).Diagnostics, diagnostics);
    }

    [Fact]
    public void TheTree_IsBuiltOnFirstRead_AndPrintsBackTheText()
    {
        var module = SourceModule.Parse(Valid);
        Assert.False(module.HasTree);

        var tree = module.Tree;

        Assert.True(module.HasTree);
        Assert.Equal(Valid, tree.Root.ToFullString());
        Assert.Same(tree, module.Tree);
    }

    [Fact]
    public void ConcurrentFirstReads_GetOneTree()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var module = SourceModule.Parse(Valid);
            var trees = ReadTogether(8, () => module.Tree);
            Assert.All(trees, tree => Assert.Same(trees[0], tree));
        }
    }

    /// <summary>The values that <paramref name="count"/> threads read at the same moment.</summary>
    internal static T[] ReadTogether<T>(int count, Func<T> read)
    {
        using var start = new Barrier(count);
        var values = new T[count];
        var threads = Enumerable.Range(0, count).Select(i => new Thread(() =>
        {
            start.SignalAndWait();
            values[i] = read();
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        return values;
    }

    [Fact]
    public void TwoParsesOfOneText_AreTwoModules()
    {
        var first = SourceModule.Parse(Valid);
        var second = SourceModule.Parse(Valid);

        Assert.NotSame(first, second);
        Assert.NotEqual(first, second);
    }
}
