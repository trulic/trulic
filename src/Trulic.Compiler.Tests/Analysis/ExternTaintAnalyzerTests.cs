using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="ExternTaintAnalyzer"/>. A <c>proof</c> on a function
/// whose call graph transitively reaches an <c>extern</c> can never be
/// discharged symbolically, so the analyzer must identify exactly those
/// functions — across module boundaries, via resolved imports — without
/// over-tainting functions that merely call an imported <em>pure</em> helper.
/// </summary>
public class ExternTaintAnalyzerTests
{
    private static ExternTaintAnalyzer Analyze(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return ExternTaintAnalyzer.Analyze(modules);
    }

    private const string CryptoLib = """
        extern module Lib.Crypto impl "Crypto.impl.cs"
        public extern Hash(data: Bytes): Bytes
        """;

    [Fact]
    public void DirectCallToImportedExtern_TaintsCaller_AndNamesTheExtern()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes { return Hash(d); }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Digest"));
        Assert.Equal("Lib.Crypto.Hash", taint.ReachedExtern("App.Core.Digest"));
    }

    [Fact]
    public void TransitiveCallToImportedExtern_TaintsEveryFunctionOnThePath()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Inner(d: Bytes): Bytes { return Hash(d); }
            pure Outer(d: Bytes): Bytes { return Inner(d); }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Inner"));
        Assert.True(taint.ReachesExtern("App.Core.Outer"));
        Assert.Equal("Lib.Crypto.Hash", taint.ReachedExtern("App.Core.Outer"));
    }

    [Fact]
    public void ImportedPureFunction_DoesNotTaintCaller()
    {
        var taint = Analyze("""
            module Lib.Util
            pure Inc(x: Integer): Integer { return x + 1; }
            """, """
            module App.Core
            import Lib.Util
            pure Bump(x: Integer): Integer { return Inc(x); }
            """);

        Assert.False(taint.ReachesExtern("App.Core.Bump"));
        Assert.Null(taint.ReachedExtern("App.Core.Bump"));
        Assert.Empty(taint.TaintedFunctions);
    }

    [Fact]
    public void FunctionReachingNoExtern_IsNotTainted_EvenAlongsideOneThatDoes()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto
            pure Pure(x: Integer): Integer { return x + 1; }
            pure Tainted(d: Bytes): Bytes { return Hash(d); }
            """);

        Assert.False(taint.ReachesExtern("App.Core.Pure"));
        Assert.True(taint.ReachesExtern("App.Core.Tainted"));
        Assert.Single(taint.TaintedFunctions);
    }

    [Fact]
    public void ExternNode_ItselfIsNotReportedAsTainted()
    {
        // The extern is the boundary, not a function that crosses it.
        var taint = Analyze(CryptoLib);
        Assert.False(taint.ReachesExtern("Lib.Crypto.Hash"));
        Assert.Empty(taint.TaintedFunctions);
    }

    [Fact]
    public void QualifiedCallToExtern_ResolvesThroughImportAlias()
    {
        var taint = Analyze(CryptoLib, """
            module App.Core
            import Lib.Crypto as C
            pure Digest(d: Bytes): Bytes { return C.Hash(d); }
            """);

        Assert.True(taint.ReachesExtern("App.Core.Digest"));
    }
}
