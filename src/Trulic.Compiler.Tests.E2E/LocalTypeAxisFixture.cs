namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An axis this project reads through a <c>Type</c> local, which is the shape
/// the two rules over a site have to agree about.
/// </summary>
/// <remarks>
/// The reading cannot prove which type <c>axis.GetEnumNames()</c> reads — the
/// producer of a stack slot is not the preceding instruction wherever control
/// joins — so the site itself is <see cref="AxisOwnership.RuntimeChosen"/> and
/// this axis is named only by the token the method loads. Nothing else in this
/// project is read that way, so it is the one case that separates a rule
/// counting every site from one counting only the sites that name their own
/// axis.
/// </remarks>
[AxisWithNoOwner(
    "a fixture: the members are two names chosen to hold a rule, and no owner "
    + "outside this assembly has an opinion about them")]
internal enum LocalTypeAxis
{
    /// <summary>Read through a local rather than named at the call.</summary>
    ReadThroughALocal,

    /// <summary>A second member, so the axis is a set rather than a singleton.</summary>
    AndNamedByATokenAlone,
}

/// <summary>
/// The read <see cref="LocalTypeAxis"/> exists for.
/// </summary>
/// <remarks>
/// <b>A fixture, and it is a rule's population rather than an example.</b>
/// <c>EnumAxisOwnershipTests.EveryAnsweredAxis_IsOneASiteActuallyReads</c>
/// counts an axis as read when any site attributes it, including a site that
/// only names it through a token the method loads. Without this shape in the
/// tree that choice is untested: every other axis here is named at its call, so
/// counting only those would be green and the day somebody wrote
/// <c>var t = typeof(X); t.GetEnumNames();</c> the gate would demand an answer
/// and reject the same answer as idle, with nothing in between.
/// </remarks>
internal static class LocalTypeAxisFixture
{
    /// <summary>Reads the axis through a local, which is the whole point.</summary>
    internal static int Count()
    {
        var axis = typeof(LocalTypeAxis);

        return axis.GetEnumNames().Length;
    }
}
