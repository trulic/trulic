using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class LogicHasherPairedTests
{
    [Theory]
    [InlineData("1", "2")]
    [InlineData("2", "2")]
    [InlineData("1", "3")]
    public void PairedHashes_EqualBothCompleteIndependentCalls(string helperValue, string expectedValue)
    {
        IReadOnlyList<ModuleDecl> modules =
        [
            TrulicParser.Parse($$"""
                module Probe.PairLib
                pure Helper(): Integer { return {{helperValue}}; }
                """),
            TrulicParser.Parse($$"""
                module Probe.PairApp
                import Probe.PairLib
                shape Item { Value: Integer }
                pure Identity(n: Integer): Integer
                  verify "identity" { (Helper()) == {{expectedValue}} }
                { return n; }
                pure Root(n: Integer): Integer { return n.Identity(); }
                """),
        ];

        var expectedTarget = LogicHasher.ComputeTargetHashes(modules).OrderBy(p => p.Key).ToArray();
        var expectedSpecified = LogicHasher.ComputeSpecifiedHashes(modules).OrderBy(p => p.Key).ToArray();
        var actual = LogicHasher.ComputeTargetAndSpecifiedHashes(modules);

        Assert.Equal(4, expectedTarget.Length);
        Assert.Equal(4, expectedSpecified.Length);
        Assert.Equal(expectedTarget, actual.Target.OrderBy(p => p.Key).ToArray());
        Assert.Equal(expectedSpecified, actual.Specified.OrderBy(p => p.Key).ToArray());
        Assert.NotEqual(actual.Target["Probe.PairApp.Identity"], actual.Specified["Probe.PairApp.Identity"]);
    }

    [Fact]
    public void PairedHashes_NullModules_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => LogicHasher.ComputeTargetAndSpecifiedHashes(null!));
    }
}
