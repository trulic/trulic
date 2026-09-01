namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Members this project compiles only under a preprocessor symbol, so that the
/// symbols the source reading defines are held against the ones the compiler
/// used.
/// </summary>
/// <remarks>
/// <b>A fixture, and it is an assertion's population rather than an example.</b>
/// <see cref="ProjectSources.Symbols"/> derives the symbols instead of writing
/// them down, and nothing else in this project is guarded — so with no member
/// here the derivation reverts to a hand-written list with every test green,
/// and a member of a reader behind a guard would go missing from the list a pin
/// is held against.
/// <see cref="ReaderSurfaceTests.TheSourceReading_SeesEveryMemberBehindAPreprocessorGuard"/>
/// is where that is asked.
/// <para>
/// The two symbols are chosen for what they separate. <c>DEBUG</c> is the
/// configuration half. <c>NET10_0_OR_GREATER</c> is one rung of the framework
/// ladder the SDK adds, which is the half no list written by hand carries and
/// the half that moves when the target framework does.
/// </para>
/// </remarks>
internal static class BuildSymbolFixture
{
#if DEBUG
    /// <summary>Compiled only under the configuration half of the symbol set.</summary>
    internal const string CompiledUnderDebug = nameof(CompiledUnderDebug);
#endif

#if NET10_0_OR_GREATER
    /// <summary>Compiled only under the framework ladder the SDK adds.</summary>
    internal const string CompiledUnderTheFrameworkLadder = nameof(CompiledUnderTheFrameworkLadder);
#endif
}
