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

    [Fact]
    public void BaselineHashState_MatchesFullRecomputeAcrossSingleModuleSubstitutions()
    {
        IReadOnlyList<ModuleDecl> baseline =
        [
            TrulicParser.Parse("""
                module Probe.Leaf
                union Ev { Ping }
                pure Base(n: Integer): Integer { return n + 1; }
                pure MaybeEmit(n: Integer): Integer { return n; }
                """),
            TrulicParser.Parse("""
                module Probe.Mid
                import Probe.Leaf
                pure Wrap(n: Integer): Integer
                  verify "wrap" { (2) == 3 }
                { return Base(n); }
                pure CallEmit(n: Integer): Integer { return MaybeEmit(n); }
                """),
            TrulicParser.Parse("""
                module Probe.Top
                import Probe.Mid
                pure Top(n: Integer): Integer { return Wrap(n) + CallEmit(n); }
                """),
            TrulicParser.Parse("""
                module Probe.Unrelated
                pure Other(n: Integer): Integer { return n * 2; }
                """),
        ];

        var state = LogicHasher.CreateBaselineHashState(baseline);

        // Mutate Leaf body (affects Leaf, Mid, Top; leaves Unrelated untouched),
        // mutate Leaf to start emitting an event (changes calleeEmits for Mid & Top),
        // mutate Mid's verify row (changes Specified only), and mutate Unrelated.
        var substitutions = new (int Index, ModuleDecl Replacement)[]
        {
            (0, TrulicParser.Parse("""
                module Probe.Leaf
                union Ev { Ping }
                pure Base(n: Integer): Integer { return n + 2; }
                pure MaybeEmit(n: Integer): Integer { return n; }
                """)),
            (0, TrulicParser.Parse("""
                module Probe.Leaf
                union Ev { Ping }
                pure Base(n: Integer): Integer { return n + 1; }
                pure MaybeEmit(n: Integer): Integer { emit Ev.Ping; return n; }
                """)),
            (1, TrulicParser.Parse("""
                module Probe.Mid
                import Probe.Leaf
                pure Wrap(n: Integer): Integer
                  verify "wrap" { (2) == 4 }
                { return Base(n); }
                pure CallEmit(n: Integer): Integer { return MaybeEmit(n); }
                """)),
            (3, TrulicParser.Parse("""
                module Probe.Unrelated
                pure Other(n: Integer): Integer { return n * 3; }
                """)),
        };

        foreach (var (index, replacement) in substitutions)
        {
            var fullModules = baseline.ToArray();
            fullModules[index] = replacement;
            var expected = LogicHasher.ComputeTargetAndSpecifiedHashes(fullModules);
            var actual = state.ComputeForSubstituted(index, replacement);

            Assert.Equal(
                expected.Target.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
                actual.Target.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
            Assert.Equal(
                expected.Specified.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
                actual.Specified.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
        }
    }

    [Fact]
    public void BaselineHashState_FallsBackCleanlyOnDuplicateModuleNamesOrExternChanges()
    {
        IReadOnlyList<ModuleDecl> dupModules =
        [
            TrulicParser.Parse("""
                module Probe.Dup
                pure A(): Integer { return 1; }
                """),
            TrulicParser.Parse("""
                module Probe.Dup
                pure A(): Integer { return 2; }
                """),
        ];

        var dupState = LogicHasher.CreateBaselineHashState(dupModules);
        var replacement = TrulicParser.Parse("""
            module Probe.Dup
            pure A(): Integer { return 3; }
            """);
        var expected = LogicHasher.ComputeTargetAndSpecifiedHashes([replacement, dupModules[1]]);
        var actual = dupState.ComputeForSubstituted(0, replacement);

        Assert.Equal(
            expected.Target.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
            actual.Target.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
        Assert.Equal(
            expected.Specified.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
            actual.Specified.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
    }
}
