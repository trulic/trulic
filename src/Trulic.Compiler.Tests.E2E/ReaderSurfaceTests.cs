using System.Reflection;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Names the test that answers for a reader's members, so a machine reads the
/// claim rather than a person remembering it.
/// </summary>
/// <remarks>
/// It sits on the test rather than on the reader because the test is where the
/// claim is made. A reader does not know which gate covers it, and asking it to
/// would put the answer in the hand of the thing being answered for.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
internal sealed class PinsTheMembersOfAttribute(Type reader) : Attribute
{
    /// <summary>The reader whose declared members this test crosses.</summary>
    public Type Reader { get; } = reader;
}

/// <summary>
/// The gate over which types in this project must answer for their members.
/// </summary>
/// <remarks>
/// <b>The population of readers is derived, not handed over.</b>
/// <see cref="WorkflowReaderSurface"/> exists because a list of matcher names
/// omits whatever nobody thought to put in it, and reaching it by a pair of file
/// names puts that same defect one level up, with a third reader outside every
/// gate in silence. The set comes from the shape a reader has: a table of
/// key/value pairs whose values carry a category beside a reason.
/// <para>
/// <b>What this gate claims, and what it leaves to the readers' own gates.</b>
/// It answers WHICH readers must be answered for, and it counts the ones that
/// are not. What each member understands and refuses stays with the reader's
/// own crossing — <c>WorkflowCrashDumpTests.EveryMemberOfTheReaderIsPinnedOrExcused</c>
/// is that, and it now takes its source from the type rather than from a path.
/// Two gates asserting one crossing would be two answers to one question, and
/// the narrower would go quiet.
/// </para>
/// <para>
/// <b>The unpinned readers are counted rather than described.</b> A count that
/// describes goes stale in silence and the same count asserted fails loudly, so
/// a reader arriving unpinned reddens this gate on the day it is written. What
/// the count does NOT do is shrink on its own: pinning a reader is a stated
/// edit to <see cref="UnpinnedReaders"/>, which is the ratchet and is the
/// honest shape while a sixty-seven-member reader stands unpinned.
/// </para>
/// <para>
/// <b>What it does not hold.</b> It cannot make a row correct — the limit
/// <see cref="WorkflowReaderSurface"/> states, carried over unchanged. It reads
/// one assembly, which is the same smaller-window cost
/// <see cref="EnumAxisOwnershipTests"/> states about itself. And a type that
/// judges without carrying a disposition table is not a reader to this
/// derivation: <c>WorkflowSchema</c> bounds a vendored copy rather than
/// dispositioning keys, so it is answered by its own gate and is not in this
/// set.
/// </para>
/// </remarks>
public class ReaderSurfaceTests
{
    /// <summary>
    /// The readers whose members nothing answers for yet, and why not.
    /// </summary>
    /// <remarks>
    /// Each entry is a decision, not an exemption: the members are real and
    /// unanswered, and the row says what answering them would cost.
    /// </remarks>
    private static readonly IReadOnlyDictionary<string, string> UnpinnedReaders =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AliasElementMixingGridTests"] =
                "a test class, and its form table is a GRID rather than a disposition: a spelling "
                + "beside the READING of the operand, which reads as a category with a sentence. "
                + "Its members are its own tests, and the grid is crossed against the bare "
                + "comparison as an oracle and run in the host; a member pin is the wrong "
                + "instrument here, as for SelfReceiverMemberAgreementTests",
            ["DraftProofJob"] =
                "sixty-odd members, each needing the tests that pin what it understands and what "
                + "it refuses named by hand. WorkflowDraftGateTests crosses the reader's "
                + "DISPOSITIONS against what it reads; nothing yet crosses its MEMBERS, and rows "
                + "written to reach green would be the exact defect a pin exists to prevent",
            ["EnumAxisSurface"] =
                "written in the same change as this gate, and pinned by EnumAxisOwnershipTests "
                + "member by member in behaviour but not by a table naming which test answers for "
                + "which member",
            ["IndexRegistryConvergenceTests"] =
                "a test class rather than a helper, so its members are its own tests and a row "
                + "naming the test that pins each one would name itself. What its disposition "
                + "table needs is a crossing of the REGISTRY against the index owner, which the "
                + "class already carries; a member pin is the wrong instrument here and inventing "
                + "one to clear this row would be the shape this gate refuses",
            ["SelfReceiverMemberAgreementTests"] =
                "a test class rather than a helper, and the table that brings it into this set is "
                + "a GRID rather than a disposition: one spelling after the receiver's dot beside "
                + "the KIND its position asks for, which reads as a category with a sentence. Its "
                + "MEMBERS are its own tests, so a row naming the test that pins each one would "
                + "name itself. What the grid needs is its cells crossed against the builder and "
                + "against an independent oracle, which the class runs in both directions "
                + "already; a member pin is the wrong instrument here and writing one to clear "
                + "this row would be the shape this gate refuses",
            ["OptionTypingGridTests"] =
                "a test class rather than a helper, and the tables that bring it into this set are "
                + "GRID axes: a position, a pattern form or an operand spelling beside the text it "
                + "renders. Its MEMBERS are its own tests, so a row naming the test that pins each "
                + "one would name itself. Each axis is crossed with a derived owner where one "
                + "exists (TheWrittenTables_CoverTheDerivedAxes), and each clean cell runs; a "
                + "member pin is the wrong instrument here",
            ["VerifyRowEffectfulCallGridTests"] =
                "a test class rather than a helper, and its tables are GRID axes: a callee kind "
                + "or a row position beside the host text and the refusal it renders. Its MEMBERS "
                + "are its own tests; each cell's outcome is asserted whole and each clean cell "
                + "runs, so a member pin is the wrong instrument here",
            ["QualifiedCallHeadConvergenceTests"] =
                "the same, and it is the reader that made the sentence-by-name bound visible: its "
                + "disposition spells the sentence `Why`, so it was invisible while an identical "
                + "record spelling it `Reason` was a reader",
        };

    /// <summary>
    /// The derivation reaches past the pair of paths it replaced.
    /// </summary>
    /// <remarks>
    /// The turnstile. A derivation that collapsed back to the pair of files this
    /// surface can be handed would pass every assertion below while having
    /// stopped doing the one thing it is for, so a reader outside that pair must
    /// be in the set.
    /// </remarks>
    [Fact]
    public void TheReaderSet_ReachesPastTheTwoPathsItReplaced()
    {
        var readers = WorkflowReaderSurface.Readers();

        Assert.NotEmpty(readers);
        Assert.Contains(readers, reader => reader == typeof(WorkflowCrashDumps));

        var beyond = readers
            .Where(reader => reader != typeof(WorkflowCrashDumps) && reader != typeof(WorkflowSchema))
            .ToList();

        Assert.True(
            beyond.Count > 0,
            "The reader set holds only the pair of files this surface can be handed, so the derivation "
                + "has stopped reaching past them and every claim below is about that pair again.");
    }

    /// <summary>
    /// The readers nothing pins are exactly the ones recorded, so one arriving
    /// fails and one leaving fails too.
    /// </summary>
    /// <remarks>
    /// Named as well as counted: a failure saying only that a number moved
    /// leaves the reader to find which. Both directions in one assertion — a
    /// second test for the arriving half alone would be implied by this one and
    /// would state the same rule twice.
    /// </remarks>
    [Fact]
    public void TheUnpinnedReaders_AreExactlyTheseAndNoMore()
    {
        var pinned = PinClaims().Select(claim => claim.Reader.Name).ToHashSet(StringComparer.Ordinal);

        var actual = WorkflowReaderSurface.Readers()
            .Select(reader => reader.Name)
            .Where(name => !pinned.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        var expected = UnpinnedReaders.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList();

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The readers whose members nothing pins have changed.\n"
                + "recorded: " + string.Join(", ", expected) + "\n"
                + "found:    " + string.Join(", ", actual)
                + "\nA reader that joined carries a disposition table and nothing answers for the "
                + "members it declares: put [PinsTheMembersOf(typeof(<reader>))] on the test that "
                + "crosses them, or add it here with what pinning it would cost. A reader that "
                + "left is pinned now, and its row here goes with the same change.");
    }

    /// <summary>
    /// Every unpinned reader says what answering for it would cost.
    /// </summary>
    [Fact]
    public void EveryUnpinnedReader_SaysWhyItIsNotPinned()
    {
        var silent = UnpinnedReaders
            .Where(entry => string.IsNullOrWhiteSpace(entry.Value))
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(silent.Count == 0, "Unreasoned entries: " + string.Join(", ", silent));
    }

    /// <summary>
    /// A pin claim names a reader the derivation actually finds.
    /// </summary>
    /// <remarks>
    /// A claim naming a type that stopped carrying a disposition table is a
    /// pin over a population that no longer exists, and it reads as coverage.
    /// </remarks>
    [Fact]
    public void EveryPinClaim_NamesAReaderTheDerivationFinds()
    {
        var readers = WorkflowReaderSurface.Readers().ToHashSet();

        var stale = PinClaims()
            .Where(claim => !readers.Contains(claim.Reader))
            .Select(claim => $"{claim.Test} pins {claim.Reader.Name}")
            .OrderBy(text => text, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "These tests claim to pin the members of a type this derivation does not read as a "
                + "reader: " + string.Join(", ", stale));
    }

    /// <summary>
    /// Every reader is read out of a file that declares it.
    /// </summary>
    /// <remarks>
    /// The file half of the derivation, exercised rather than assumed:
    /// <c>SourceOf</c> throws when a type is declared in no compiled file or in
    /// two, so running it over the whole set is what turns that refusal into a
    /// gate.
    /// </remarks>
    [Fact]
    public void EveryReader_IsReadFromAFileThatDeclaresIt()
    {
        foreach (var reader in WorkflowReaderSurface.Readers())
        {
            var members = WorkflowReaderSurface.DeclaredMembers(reader);

            Assert.True(
                members.Count > 0,
                reader.Name + " is read from " + WorkflowReaderSurface.SourceOf(reader)
                    + ", and the parse finds no member in it.");
        }
    }

    /// <summary>
    /// The fixture spelled the way the escapes were spelled is a reader, through
    /// each of the members it declares.
    /// </summary>
    /// <remarks>
    /// The committed half of the widening. Every reader this project has is a
    /// plain generic dictionary in a field, so the narrower reading found all of
    /// them and reverting the widening left every assertion green;
    /// <see cref="ReaderShapeFixture"/> is the case that separates the two, and
    /// this is where it is asked. The member list is the pin this test claims:
    /// the fixture is small enough that naming what it declares IS crossing it.
    /// </remarks>
    [Fact]
    [PinsTheMembersOf(typeof(ReaderShapeFixture))]
    public void TheShapeFixture_IsAReaderThroughWhatItDeclares()
    {
        Assert.Contains(typeof(ReaderShapeFixture), WorkflowReaderSurface.Readers());

        Assert.Equal(
            ["Disposition.ReadByTheGate", "Disposition.Reason", "Dispositions"],
            WorkflowReaderSurface.DeclaredMembers(typeof(ReaderShapeFixture)));
    }

    /// <summary>
    /// A table whose judgements are spelled as a tuple is a reader.
    /// </summary>
    /// <remarks>
    /// The committed half of the tuple widening, and it needs its own fixture
    /// because the tree holds three tuple REASON tables and no tuple
    /// disposition: without one, admitting tuples reverts green while a table
    /// written that way tomorrow goes unseen.
    /// </remarks>
    [Fact]
    [PinsTheMembersOf(typeof(TupleDispositionFixture))]
    public void ATupleSpelledDisposition_IsAReaderThroughWhatItDeclares()
    {
        Assert.Contains(typeof(TupleDispositionFixture), WorkflowReaderSurface.Readers());

        Assert.Equal(
            ["Dispositions"],
            WorkflowReaderSurface.DeclaredMembers(typeof(TupleDispositionFixture)));
    }

    /// <summary>
    /// The source reading sees every member this project compiled behind a
    /// preprocessor symbol.
    /// </summary>
    /// <remarks>
    /// The committed half of <see cref="ProjectSources.Symbols"/>. A member list
    /// read under narrower symbols than the compiler used is short by exactly
    /// the guarded members, and a pin held against it then requires nothing of
    /// them — silently, because the member is compiled and its own tests run.
    /// <see cref="BuildSymbolFixture"/> is the only guarded thing in this tree,
    /// so without it the derivation reverts to a hand-written list with every
    /// assertion green.
    /// <para>
    /// Neither side is written down, and neither may be: the fixture's members
    /// are the ones THIS configuration compiled, so naming them would make the
    /// test itself configuration-dependent — which it was, and which no Debug
    /// run could report. Reflection over the fixture says what the compiler
    /// emitted; the parse says what the reading sees.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheSourceReading_SeesEveryMemberBehindAPreprocessorGuard()
    {
        var read = WorkflowReaderSurface.DeclaredMembers(typeof(BuildSymbolFixture));

        var compiled = typeof(BuildSymbolFixture)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(field => field.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(compiled);

        var missing = compiled.Where(name => !read.Contains(name)).ToList();

        Assert.True(
            missing.Count == 0,
            "The compiler emitted member(s) of BuildSymbolFixture that the source reading does "
                + "not see: " + string.Join(", ", missing)
                + ".\nProjectSources.Symbols defines narrower symbols than the build did, so every "
                + "guarded member of every reader is missing from the list its pin is held "
                + "against.");
    }

    private static List<(string Test, Type Reader)> PinClaims() =>
        typeof(ReaderSurfaceTests).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(method => method.GetCustomAttributes<PinsTheMembersOfAttribute>()
                .Select(attribute => (Test: method.Name, attribute.Reader)))
            .OrderBy(claim => claim.Test, StringComparer.Ordinal)
            .ToList();
}
