using System.Reflection;
using static Trulic.Compiler.Tests.E2E.GateProvenance;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Where a completeness claim's population comes from.
/// </summary>
/// <remarks>
/// The five states are a reading of the evidence, and nothing derives that
/// these are the right cuts. What they do carry is one ordering: each state
/// below the one before it answers the membership question less, and
/// <see cref="Unowned"/> does not answer it at all. A class carrying more than
/// one claim takes the LOWEST state any of its claims reaches, and its row
/// names that claim, so a strong class with one unanswered axis is not read as
/// answered.
/// </remarks>
internal enum GateProvenance
{
    /// <summary>
    /// No test in the class takes a population. Each test names its own
    /// subject, so nothing here reads as covering a set.
    /// </summary>
    NoClaim,

    /// <summary>
    /// An owner outside the test answers the membership question: the built
    /// assembly, a shipped type asked by reflection, a committed corpus read
    /// from its directory.
    /// </summary>
    Derived,

    /// <summary>
    /// The population is hand-kept, and a named test crosses it against an
    /// owner. AGENTS.md § Testing guidelines, "Derive one side of a comparison,
    /// not both", working.
    /// </summary>
    Closed,

    /// <summary>
    /// The population is hand-kept, nothing crosses it, and the class says so
    /// where a reader meets it — that the set is not derived, and what a member
    /// missing from it costs.
    /// </summary>
    /// <remarks>
    /// <b>The line against <see cref="Unowned"/> is what the class SAYS, not
    /// whether an owner could be reached.</b> Almost any axis has an owner
    /// somebody could write a derivation for, so reading this state as "no
    /// owner is reachable" empties it and leaves one state for two different
    /// things. What separates them is whether a reader meets the limit: a class
    /// that explains one EXCLUSION has not stated its set is hand-kept, and a
    /// class that says the set is not derived and what a fourth member would
    /// cost has.
    /// </remarks>
    StatedUnowned,

    /// <summary>
    /// The population is hand-kept, nothing crosses it, and nothing says so.
    /// This is a known defect rather than an accepted limit.
    /// </summary>
    /// <remarks>
    /// <b>A class takes the state of its WEAKEST claim.</b> A grid whose
    /// head-form axis is derived from an owner and whose value population is
    /// hand-kept lands here, not on <see cref="Derived"/>: the strongest claim
    /// says what the class reaches, and the state says what a reader may rely
    /// on.
    /// </remarks>
    Unowned,
}


/// <summary>How a row's owner can be reached, and how far this gate can follow it.</summary>
internal enum OwnerReach
{
    /// <summary>The owner is a member whose value is a set of names. It is read and crossed.</summary>
    Enumerable,

    /// <summary>
    /// The member resolves, so a rename fails, and this gate does not cross it. Either the owner
    /// is CODE whose answer is a walk, or the tests consume the owner's answer directly and there
    /// is no set of this project's own to cross it against.
    /// </summary>
    Resolved,

    /// <summary>
    /// The owner is a location the filesystem or the repository fills. Nothing here resolves it
    /// to members.
    /// </summary>
    Filled,
}

/// <summary>
/// What answers a row's membership question, as data rather than as a sentence.
/// </summary>
/// <remarks>
/// A row saying <see cref="GateProvenance.Derived"/> or <see cref="GateProvenance.Closed"/> makes a
/// claim about an owner. Carried as prose that claim is unexecuted: a row whose sibling crosses
/// NOTHING reads exactly like a row whose sibling crosses everything, and rows shipped here that
/// way.
/// Carried as a member reference it is resolved, and where both sides are name sets it is run.
/// </remarks>
internal sealed record Owner
{
    private Owner() { }

    public OwnerReach Reach { get; private init; }

    /// <summary>The full name of the type declaring the owner, or the location it is filled from.</summary>
    public string Where { get; private init; } = string.Empty;

    /// <summary>The owner's member name, for a reach that resolves one.</summary>
    public string? Member { get; private init; }

    /// <summary>The set this project keeps against the owner, for an enumerable reach.</summary>
    public Type? Covering { get; private init; }

    public string? CoveringMember { get; private init; }

    /// <summary>Owner members this row does not cover, each against the reason.</summary>
    public IReadOnlyDictionary<string, string> Declined { get; private init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>An owner whose members are read and crossed against a set this project keeps.</summary>
    public static Owner Crossing(
        string declaringFullName,
        string member,
        Type covering,
        string coveringMember,
        IReadOnlyDictionary<string, string>? declined = null) =>
        new()
        {
            Reach = OwnerReach.Enumerable,
            Where = declaringFullName,
            Member = member,
            Covering = covering,
            CoveringMember = coveringMember,
            Declined = declined ?? new Dictionary<string, string>(StringComparer.Ordinal),
        };

    /// <summary>An owner whose member resolves and whose answer this gate does not cross.</summary>
    public static Owner Resolving(string declaringFullName, string member) =>
        new() { Reach = OwnerReach.Resolved, Where = declaringFullName, Member = member };

    /// <summary>An owner that is a location something else fills.</summary>
    public static Owner Filling(string location) =>
        new() { Reach = OwnerReach.Filled, Where = location };
}

/// <summary>One judged row of the audit.</summary>
/// <remarks>
/// <c>Claim</c> is the test method whose completeness claim the row judges,
/// spelled bare for a method of the row's own class and <c>Class.Method</c>
/// otherwise. It is empty for <see cref="GateProvenance.NoClaim"/> and required
/// for every other state, so a judgement always points at the assertion it is
/// about and a rename fails rather than leaving the row pointing at nothing.
/// </remarks>
internal sealed record Judged(GateProvenance Provenance, string Claim, string Why, Owner? Owner = null);

/// <summary>Why a test project outside this one is not audited here.</summary>
internal sealed record OutsideScope(string Why, string[] Gates);

/// <summary>
/// The audit table over every test class this assembly declares, and the scope
/// it governs.
/// </summary>
/// <remarks>
/// <b>The defect.</b> <c>docs/testing/unfalsifiable-surface-taxonomy.md</c>
/// § "Cannot generate the input" names it and decides which of two answers
/// applies. A gate whose population is a list the gate itself keeps passes
/// everything absent from the list, and it reads as coverage while it does so.
/// Where the input space has an owner, the answer is a mechanism that refuses
/// what it cannot prove it reads; <see cref="EnumAxisOwnershipTests"/> and
/// <see cref="ReaderSurfaceTests"/> are that. Where the input space is a
/// catalog this repository owns and nothing above it answers "are these the
/// right values", there is nothing to ask but judgement, and the answer is an
/// audit table. This is that table for the gates in this project.
/// <para>
/// <b>The population is every test class, not every gate.</b> Deciding
/// mechanically which classes are gates was measured and does not carry the
/// weight. A strict recognizer over this tree carries false positives and
/// misses whole gate classes; a loose one is dominated by methods that match on
/// an exact count alone, and <c>Assert.Equal(2, diagnostics.Count)</c> is
/// indistinguishable from <c>Assert.Equal(23, written.Count)</c>. A check also
/// recognises the CLAIM and cannot decide the PROVENANCE: most sites of the
/// strongest derivation marker in this tree read an enum the test project
/// declares itself. So the population is the one set
/// with an owner, and "is this a gate" is a judged state on the row instead.
/// That also reaches the case a census keyed on ASSERTIONS cannot see: a class
/// that crosses hand-listed axes and asserts nothing about their membership has
/// no claim to inspect, and it still has a row here.
/// </para>
/// <para>
/// <b>What a claim is, and it is the audit's own boundary.</b> A class carries
/// a completeness claim when one of its tests takes a POPULATION as input — a
/// set the class holds or computes, a directory it reads, a member set it
/// reflects over — and asserts something of every member or compares it against
/// another set. A class whose cases are separate facts, or separate
/// <c>InlineData</c> rows, names its own subject once per case and makes no
/// claim about the set of them, whatever its prose says. That line is judgement
/// and it decides rows: <see cref="BindingSpaceMatrixTests"/> says it enumerates
/// a product and writes the product as separate facts, so it is judged
/// <see cref="GateProvenance.NoClaim"/> here while its prose claims more. A
/// coverage claim living only in prose is the taxonomy's "No executable
/// counterpart" axis, which has its own home.
/// </para>
/// <para>
/// <b>How a row is arrived at, and why the sweeps are the instrument.</b> Each
/// state is reached by applying one criterion to every row before any row's
/// reason is read, because a reason records what somebody already concluded.
/// The criterion is scoped the way the state rule is scoped — to EVERY claim a
/// class makes, not to the one its row names — and twice the defect was in that
/// scoping rather than in a judgement: a criterion applied to the wrong half of
/// itself passed a class whose <c>MemberData</c> generated a cross from arrays
/// the source held, and a sweep scoped to a class's PRINCIPAL claim passed a
/// class whose second claim carried the unanswered axis.
/// </para>
/// <para>
/// <b>The criteria are four, and nothing derives that four is the right
/// number.</b> A row reaches its state by one of them, applied to every claim
/// the class makes: a test's input comes from an owner outside the test; a test
/// takes a set the class holds and a member missing from that set makes the
/// class's claim untrue for it; the class's tests run over a table it keeps and
/// a named test crosses that table against an owner; and the owner such a
/// crossing reads SUPPLIES the population rather than answering about members
/// the class already listed. The last exists because the other three pass a
/// class that asks a real owner the wrong question. They are a reading of the
/// evidence, the way the taxonomy's axes are, and a fifth direction is how this
/// table is expected to be found wrong — as a row moving, not as a defect in
/// the four.
/// </para>
/// <para>
/// <b>A sweep that returns no survivors is worth what its calibration is
/// worth, and the calibration names its controls.</b> Each scan is calibrated
/// over rows already moved on the same criterion and kept only if it flags
/// them: <see cref="BoundaryParserEquivalenceTests"/>,
/// <see cref="DurationEmitRuleTests"/>, <see cref="HostInstantEmitRuleTests"/>
/// and <see cref="QualifiedHeadSilenceE2ETests"/> for the hand-kept-set
/// criterion, and <see cref="IndexRegistryConvergenceTests"/> for the axis
/// criterion. A scan that reads a held name OCCURRING BESIDE an owner as a
/// crossing passes <see cref="HarnessAltitudeAuditTests"/> — the row that
/// criterion exists to find — so the reading asks whether the owner supplies
/// the population or only answers about members already listed.
/// </para>
/// <para>
/// <b>What holds a row, and what a wrong row looks like.</b> A state is a
/// person's reading, and part of it is derived. A row graded
/// <see cref="GateProvenance.Derived"/> or <see cref="GateProvenance.Closed"/>
/// names its owner as a REFERENCE rather than in prose;
/// <see cref="GateProvenanceAuditTests.EveryRowClaimingAnOwner_NamesOneThatResolves"/>
/// resolves the type and the member, and where that owner is a set of names
/// <see cref="GateProvenanceAuditTests.EveryMemberOfACrossedOwner_IsCoveredOrDeclined"/>
/// crosses every member of it against what the row covers or declines by name
/// with a reason. That is the criterion this table applies to other classes,
/// executed against this table's own rows.
/// </para>
/// <para>
/// A wrong row is therefore a narrow thing, and it is worth
/// saying what one looks like. It is a row whose owner resolves, whose members
/// are each covered, and whose covering names still do not answer the claim the
/// class makes — a real owner asked the wrong question. What that excludes: a
/// row graded <c>Closed</c> over a policy the class handed its own names to,
/// and a row graded <c>Derived</c> over a walk narrowed by an extension list
/// the class wrote down, each of which reads exactly like a row crossing a
/// real owner.
/// </para>
/// <para>
/// The wider hole is the state that claims no owner, and it is a row WRITTEN
/// into that state rather than one MOVED there. A move is caught: the census
/// and the digest red on any of them, and one out of
/// <see cref="GateProvenance.Derived"/> or <see cref="GateProvenance.Closed"/>
/// reds the owner census as well, because it drops an owner — a move between
/// two states that claim none does not, which is why the two are named rather
/// than counted. Writing one is read by nothing above the population: <see cref="GateProvenance.NoClaim"/> is asked
/// for no owner, and nothing outside a reader's judgement says the class does
/// make a claim. That is where a wrong row is cheapest to write and hardest to
/// see, and naming it here buys no protection against one written today. The owners that resolve but are not
/// READ are counted rather than implied, by
/// <see cref="GateProvenanceAuditTests.TheOwnersThisGateDoesNotRead_AreExactlyThisMany"/>:
/// for those rows the criterion is still applied by a person.
/// </para>
/// </remarks>
internal static class GateProvenanceAudit
{
    /// <summary>
    /// Every test class this assembly declares, keyed the way
    /// <see cref="Rows"/> keys them.
    /// </summary>
    /// <remarks>
    /// <b>xunit is asked, rather than a name matched.</b> A test method is one
    /// carrying an attribute ASSIGNABLE to <see cref="FactAttribute"/>, which is
    /// the same question xunit's own discovery asks, so a fact spelled with a
    /// subclassed attribute counts and a class not named <c>…Tests</c> counts.
    /// <see cref="CustomFactFixture"/> is the input that separates that reading
    /// from a name match, and without it the narrower reading finds every class
    /// here and reverts green.
    /// <para>
    /// The inference is crossed against the runner rather than trusted:
    /// <see cref="XunitDiscovery"/> runs xunit's own discovery over the same
    /// assembly and
    /// <c>GateProvenanceAuditTests.TheDerivation_FindsWhatXunitItselfDiscovers</c>
    /// compares the two sets both ways, so a class the runner drops fails here
    /// rather than leaving the run in silence.
    /// </para>
    /// <para>
    /// Three shapes are REFUSED rather than answered, because for each of them
    /// the class this reading would key the row by is not the class xunit runs
    /// the test on: a fact-declaring class that is abstract, an open generic
    /// one, and a class that INHERITS a fact without declaring one. None exists
    /// in this tree, so the refusal is what keeps the reading honest on the day
    /// one arrives instead of putting the row on the wrong name.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<Type> TestClasses()
    {
        if (_testClasses is not null) return _testClasses;

        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance;

        var found = new List<Type>();

        foreach (var type in typeof(GateProvenanceAudit).Assembly.GetTypes())
        {
            var declares = type.GetMethods(Declared).Any(IsATest);

            if (!declares)
            {
                if (type.GetMethods(Any).Any(IsATest))
                {
                    throw new InvalidOperationException(
                        type.FullName + " inherits a test it does not declare. xunit runs that "
                        + "test on this class, and this reading would key its row by the base. "
                        + "Declare the fact here, or teach this reading which name to use.");
                }

                continue;
            }

            if (type.IsAbstract || type.IsGenericTypeDefinition)
            {
                throw new InvalidOperationException(
                    type.FullName + " declares a test and is abstract or an open generic. xunit "
                    + "runs such a test on the closed subclasses, so the population is those "
                    + "subclasses and this reading would name the wrong class.");
            }

            found.Add(type);
        }

        return _testClasses = found.OrderBy(KeyOf, StringComparer.Ordinal).ToList();

        static bool IsATest(MethodInfo method) =>
            method.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length > 0;
    }

    private static IReadOnlyList<Type>? _testClasses;

    /// <summary>
    /// The row keys of <see cref="TestClasses"/>, once each. Grid parts share
    /// their declaring class's key, so this list can be shorter than the classes.
    /// </summary>
    public static IReadOnlyList<string> TestClassKeys() =>
        TestClasses().Select(KeyOf).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// A class's row key: its full name with this project's root namespace
    /// removed, so a class in a sub-namespace keeps it.
    /// </summary>
    /// <remarks>
    /// A class outside the root namespace throws rather than being keyed by a
    /// name that reads like a class in it. A <see cref="GridPartAttribute"/>
    /// class runs one partition of a theory its declaring class owns, so it is
    /// keyed by that class and judged by that class's row. A part with no
    /// declaring test class throws, because no row would judge its rows.
    /// </remarks>
    public static string KeyOf(Type type)
    {
        if (type.IsDefined(typeof(GridPartAttribute), inherit: false))
        {
            const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

            return type.DeclaringType is { } owner && owner.GetMethods(Declared)
                    .Any(method => method.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length > 0)
                ? KeyOf(owner)
                : throw new InvalidOperationException(
                    type.FullName + " is a grid part, and no test class declares it. Its rows "
                    + "would run with no row in this audit judging them.");
        }

        const string Root = "Trulic.Compiler.Tests.E2E.";
        var name = type.FullName ?? type.Name;

        return name.StartsWith(Root, StringComparison.Ordinal)
            ? name[Root.Length..]
            : throw new InvalidOperationException(
                name + " is a test class outside this project's root namespace, so its row key "
                + "would collide with a class inside it.");
    }

    /// <summary>
    /// The test projects this audit does not read, and why.
    /// </summary>
    /// <remarks>
    /// The scope is one project, and a scope stated only in prose is the shape
    /// this table exists to refuse. So the projects are crossed against what the
    /// repository declares as a test project, and each row names the gates of
    /// the same kind that live there — the ones this audit therefore says
    /// nothing about.
    /// <c>GateProvenanceAuditTests.TheScope_AccountsForEveryTestProjectTheRepositoryDeclares</c>
    /// holds both halves.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, OutsideScope> ProjectsOutsideTheScope =
        new Dictionary<string, OutsideScope>(StringComparer.Ordinal)
        {
            ["Trulic.Compiler.Tests"] = new(
                "the compiler's unit suite, and it holds the two convergence gates that derive "
                + "their axis from the emitters' IL — the binder's own traversals, and the node "
                + "kinds one emitter case co-lowers crossed against what each analyzer "
                + "type-tests. Both carry a derived population and a hand-kept residual the "
                + "gate crosses against it — "
                + "BindingWalkConvergenceTests.AllowedWithoutCase and "
                + "CoLoweredKindConvergenceTests' half-reached baseline, the second asserted in "
                + "both directions so a retired defect must delete its rows. Unread here all "
                + "the same, because this audit's scope is one project",
                ["BindingWalkConvergenceTests", "CoLoweredKindConvergenceTests"]),
            ["Trulic.Verification.Tests"] = new(
                "the verification suite. It holds the corpus sweep asserting every corpus table "
                + "still yields a verification condition, and the harness-altitude audit's own "
                + "population lives against it",
                ["TableSiteCoverageConvergenceTests"]),
            ["Trulic.Analyzers.Tests"] = new(
                "the analyzer package's suite. Nothing here has read it, so whether it carries a "
                + "completeness claim is unknown rather than answered",
                []),
            ["Trulic.Cli.Tests"] = new(
                "the CLI suite. Nothing here has read it",
                []),
            ["Trulic.Lsp.Tests"] = new(
                "the language-server suite. Nothing here has read it",
                []),
            ["Trulic.Testing.Tests"] = new(
                "the testing harness's own suite. Nothing here has read it",
                []),
        };

    /// <summary>
    /// One judged row for every test class this assembly declares.
    /// </summary>
    /// <remarks>
    /// Keyed by <see cref="KeyOf"/> and asserted against
    /// <see cref="TestClasses"/> in both directions, so a class arriving without
    /// a row fails and a row naming no class fails too.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, Judged> Rows =
        new Dictionary<string, Judged>(StringComparer.Ordinal)
        {
            ["ConstructedOuterLandingE2ETests"] = new(
                NoClaim, "", "Selected construction and receiver regressions; no claim to cover every constructor or receiver form"),
            ["GenericStoredPayloadTests"] = new(
                StatedUnowned, "StoredPayload_CompilesAndPreservesValues",
                "Cells selects three containers, five routes and three landings by hand. Population pins 45 cells; an omitted language route receives no coverage"),
            ["ListBuilderExecutionTests"] = new(
                StatedUnowned, "CarriedListLandings_PreserveValuesAndBothRejectionChannels",
                "Cells crosses seven routes, nine forms and three checks from hand-kept ListLandingFixture arrays. ShortCompletedLists_RejectThroughTheOuterChannel selects context, named and holder; omitted routes or forms receive no coverage"),
            ["MapReceiverExecutionTests"] = new(
                StatedUnowned, "CompletedSet_PreservesValuesAndRejectionChannels",
                "Cells selects context, holder and let, six hand-kept MapReceiverFixture forms and three checks. This does not exhaust receiver forms"),
            ["TypedContainerExecutionTests"] = new(
                StatedUnowned, "WrittenMap_PreservesValuesAndOuterRejection",
                "Cells selects six routes excluding inferred, three checks and direct, branch and nested flows by hand. Six ExactBuilder_DoesNotCheckItsShortReceiver controls are separate cases; omitted flows receive no coverage"),
            ["ListBuilderProbeTests"] = new(
                NoClaim, "", "Separate capture and format assertions name their fixtures. ProbeCorpusTests owns discovery of all committed probes"),
            ["GenericPayloadReviewExecutionTests"] = new(
                Derived, "CapturedPrograms_ExecuteEveryAuthoredRow",
                "Each separately selected probe reads all immediate Trulic files and compiled authored rows. The seven selections do not exhaust generic payload forms or all probes",
                Owner.Filling("src/Trulic.Compiler.Tests.E2E/probes/1517-r1-{nested-map,outer-named,outer-reordered,outer-holder,outer-and-element,inferred-element,inferred-element-reordered}")),
            ["RejectionExpectationExecutionTests"] = new(
                StatedUnowned, "OwnerExecutionPopulation_IsTheCompleteIndependentCore",
                "Forms and owner cells use hand-kept RowRootDisclosureFixture axes. The class "
                + "executes 132 form cells and a 90-cell positional/literal/unhidden owner core, "
                + "including facts, rather than all 792 owner cells. An omitted form, host or "
                + "route receives no execution coverage here; counts pin the selected populations, "
                + "not their completeness against the language"),
            ["RowRootDisclosureExecutionTests"] = new(
                StatedUnowned, "EveryLegalCoreCell_CompilesAndExecutesItsRows",
                "CoreCases uses hand-kept RowRootDisclosureFixture context, route and payload "
                + "axes with explicit exclusions and protected variants. Its 36 selected cells "
                + "cross no independent language owner; an omitted context, route or payload "
                + "receives no execution coverage here. Forty-eight hand-kept path spelling/form/protection/use "
                + "controls also execute both arms; an omitted spelling, form or use receives no coverage"),
            ["CompilationTelemetryTests"] = new(
                NoClaim, "",
                "each isolated child supplies one recorder boundary fixture; no population completeness claim"),
            ["AdrNumberingTests"] = new(
                Derived, "CommittedAdrs_EachClaimTheirOwnNumber",
                "the population is every Markdown file under docs/adr/, read from the directory",
                Owner.Filling("docs/adr/")),
            ["AggregateIntrinsicsE2ETests"] = new(
                NoClaim, "",
                "one aggregate per test, each asserting the value it returns over its own "
                + "emitted program"),
            ["AliasChainCoercionE2ETests"] = new(
                Unowned, "EveryPositionAndDepth_AnalysesCleanAndCompiles",
                "the lowered-position axis is a short array inside Grid(). The positions that "
                + "coerce belong to ExpressionEmitter.EmitCoerced and nothing asks it, so a "
                + "fourth coercing position joins the emitter and never joins this grid"),
            ["AliasChainDepthE2ETests"] = new(
                NoClaim, "",
                "one property over the chain lengths the defect was measured at"),
            ["AliasCycleSilenceTests"] = new(
                Derived, "AliasCycle_FiresOnlyWhereAProbePinsIt",
                "the population is examples/, stdlib/, patterns/ and every probe directory, "
                + "read from disk, and the expected firing set comes from each probe's "
                + "expected.txt rather than from the rule. An empty program fails the read. "
                + "Only the probes hold chains longer than one alias",
                Owner.Filling("examples/, stdlib/, patterns/ and src/Trulic.Compiler.Tests.E2E/probes/")),
            ["AliasExpectationRefusalE2ETests"] = new(
                NoClaim, "",
                "a differential over one fixture: a true claim, a false claim the alias accepts, "
                + "a false claim it refuses in each of the three expectation positions and under "
                + "each of the six comparison operators, three checks that throw rather than "
                + "refuse, the two spellings "
                + "the fallback does not reach, and a row that throws outside the guarded "
                + "statement. Each cell runs the emitted row and reads its verdict"),
            ["AliasVerificationE2ETests"] = new(
                NoClaim, "",
                "direct execution pins for alias row outcomes, same-target identity, and inherited construction"),
            ["AliasChainForeignHopE2ETests"] = new(
                NoClaim, "",
                "two named fixtures for one defect, each asserting its own emitted text"),
            ["AliasSubjectPatternE2ETests"] = new(
                NoClaim, "",
                "round-trip pins over named fixtures; each asserts the arm one spelling selects"),
            ["AliasElementMixingGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCell",
                "the form and relation axes are hand-kept; the forms are the operand readings of "
                + "AliasMixingAnalyzer.CheckComparison and the relations are the §3.3 lattice, and "
                + "the class states that a new reading is not crossed until a form names it"),
            ["AliasVisibilityGridTests"] = new(
                Unowned, "EveryException_NamesACellTheGridGenerates",
                "the axes live in AliasVisibilityGrid, and the only closure test asks that the "
                + "exceptions are cells the grid generates — the one direction that cannot "
                + "report an axis going short"),
            ["AmbientZoneDenylistTests"] = new(
                Unowned, "EveryRoute_IsRefusedByTheIlPredicate",
                "the route list is written beside AmbientZone.IsRead rather than read from it, "
                + "and that predicate's own arms are a set reflection can reach. A route the "
                + "predicate answers can therefore be missing from the sweep, and the purity "
                + "half is then not taken over it either"),
            ["ArmBindingShadowE2ETests"] = new(
                NoClaim, "",
                "nineteen round-trip pins, each over its own fixture function"),
            ["AstSpanInvariantTests"] = new(
                Derived, "EveryParsedNode_HasAConsistentSpan",
                "every node of every module under examples/ and stdlib/, walked from the parsed "
                + "tree rather than from a list of node kinds",
                Owner.Filling("examples/ and stdlib/")),
            ["BareRejectionHeadGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the clause-shape, position and form axes are hand-kept, and the class states that a "
                + "clause shape the language adds is not crossed until a row names it"),
            ["ClauseFreeRejectionHeadGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the owner, head and declaration axes are hand-kept, and the class states that an owner "
                + "kind, a spelling or a declaration the language adds is not crossed until a row names it"),
            ["BareVariantValueTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the spelling, slot-route and outcome axes are hand-kept, and the class states "
                + "that a slot the language adds is not crossed until a route names it"),
            ["BadSamplesDiagnosticTests"] = new(
                Derived, "NoOrphanedGoldens",
                "the corpus comes from samples/bad/ and is crossed against samples/bad/expected/ "
                + "in both directions",
                Owner.Filling("samples/bad/ and samples/bad/expected/")),
            ["BareIdentifierPatternHeadE2ETests"] = new(
                StatedUnowned, "TheGrids_AreTheFullCrosses",
                "the legal-head, no-variant type, bare name, site and subject route axes are "
                + "hand-kept; the legal heads are the §4.7.6 pattern grammar and the types are the "
                + "ones a parameter can carry, and nothing derives either from the binder"),
            ["BindingSpaceMatrixTests"] = new(
                NoClaim, "",
                "the class says it enumerates a product and writes that product as ten separate "
                + "facts, so no test takes a population. The prose claims more than the "
                + "assertions do, which is a different axis of the taxonomy"),
            ["BooleanSubjectEmitTests"] = new(
                NoClaim, "",
                "two emit-backed twins for one annotation, each over its own program"),
            ["BoundaryParserCoercionTests"] = new(
                NoClaim, "",
                "boundary-hardening cases, one input shape per test"),
            ["BoundaryParserEquivalenceTests"] = new(
                Unowned, "GeneratedParser_MatchesHandwrittenReference_AcrossCorpus",
                "the class states an unqualified equivalence between the generated parser and a "
                + "reference, and takes it over a corpus the class holds. An input absent from "
                + "that corpus is an input the equivalence is unproven for, and nothing says so"),
            ["BuiltInNameOwnershipEmitDifferentialTests"] = new(
                NoClaim, "",
                "two fixtures differing in one declaration, on the cell two predicates disagree "
                + "about"),
            ["BuiltInHeadE2ETests"] = new(
                NoClaim, "",
                "named fixtures, one per route to a built-in head; each runs its verify rows "
                + "and asserts the exact row count"),
            ["BodyEndGridTests"] = new(
                Closed, "EndingAxis_HoldsEveryStatementKind",
                "the body endings are hand-written, and this test crosses the statement kinds "
                + "they hold against every statement kind the AST namespace declares, found by "
                + "reflection; emit is declined by name because a pure function cannot write it",
                Owner.Filling("src/Trulic.Compiler/Ast/Statements.cs")),
            ["UsingClauseGridTests"] = new(
                StatedUnowned, "Cell_RefusesExactlyTheBrokenClauses",
                "the kind axis is closed against FunctionKind by KindAxis_IsEveryFunctionKind; the "
                + "clause shapes and the uses are hand-kept, and the class says so and names the "
                + "cells it leaves out"),
            ["BuiltInImportLocationGridTests"] = new(
                Unowned, "EveryCell_HasItsExactGrammarOrReservationOutcome",
                "the declaration-kind and built-in-name axes come from the invariant sweep, but "
                + "the five import locations are hand-kept and not crossed against an owner"),
            ["CallArgumentCoercionE2ETests"] = new(
                NoClaim, "",
                "three round-trips over one call shape"),
            ["CallSiteEffectLoweringE2ETests"] = new(
                Closed, "TheConditionalGrid_CoversEveryConditionalEdgeTheWalkDeclares",
                "the position cells are hand-written and the conditional kinds are read back "
                + "from AstWalk.ConditionalEdges over the cells' own programs, so a kind the "
                + "walk marks conditional without a cell fails the cross",
                Owner.Resolving("Trulic.Compiler.Analysis.AstWalk", "ConditionalEdges")),
            ["CallSpellingResolutionTests"] = new(
                Derived, "WhereBothOwnersClaimANode_TheEmittedCallNamesTheFunction",
                "the population is every module under the committed source directories, read "
                + "recursively from each of them, and the sweep refuses a run that parsed none",
                Owner.Filling("the committed source directories")),
            ["CalleeEmitsOwnershipTests"] = new(
                Unowned, "OneEmittingFunctionNeverChangesASameNamedOne",
                "Cells is the scope-relation axis between a callee and a same-named emitting "
                + "collider, hand-kept, and nothing crosses it against the scope relations the "
                + "callee-emits index can actually see"),
            ["CapitalisedComponentPathTests"] = new(
                NoClaim, "",
                "one lowering pinned on one path spelling"),
            ["CheckVerdictConvergenceTests"] = new(
                Derived, "TheVerdict_IsTheBaselines_ButTheListedFlips",
                "the programs are the typing corpus the totality gate reads from disk; the "
                + "baseline was written once, before the readers moved onto the typed table, "
                + "and every change from it is a listed flip with its reason",
                Owner.Filling("examples/, stdlib/, src/, samples/bad/, docs/ and src/Trulic.Compiler.Tests.E2E/probes/")),
            ["CheckHostScopeTests"] = new(
                Closed, "EveryBoundDeclarationKind_HasARejectionCell",
                "the grid runs over a spelling table the class keeps, and this test compares its "
                + "keys against the declaration kinds SymbolTable.Register's own IL dispatches. "
                + "The host by claimed-name cross beside it is separate facts and claims "
                + "nothing",
                Owner.Resolving("Trulic.Compiler.Analysis.SymbolTable", "Register")),
            ["CiChangeSelectionTests"] = new(
                StatedUnowned, "EveryWorkStep_UsesSelection",
                "the class states that its workflow list and reader spellings are hand-kept; "
                + "a new workflow or a reader through another helper needs a case, so it does "
                + "not claim the full dependency graph"),
            ["CitationIntegrityTests"] = new(
                Derived, "EveryCitedTestTypeExists",
                "the claim reads TWO populations and git decides membership in both. "
                + "TrackedFiles asks ls-files for the source half; AuthoredMarkdown resolves "
                + "the prose half against TrackedMarkdown, so a file the walk finds and the "
                + "repository does not have is not prose this gate reads. It was an extension "
                + "list that decided INCLUSION for the source half, and a citation outside it "
                + "could redden nothing; that list is deleted rather than lengthened. What the "
                + "class still writes is a SUBTRACTION, and it does NOT stop at prose the "
                + "repository fails to author: a dated record is authored, is tracked, carries "
                + "citations today, and is excluded by name because a record of what was true "
                + "on one day gets an excuse a live design surface does not. That is a stated "
                + "decision a reader can disagree with, not an axis nobody answers. This row "
                + "names ONE owner and the claim has two, which is this table's own limit and "
                + "not a property of the class",
                Owner.Resolving(
                    "Trulic.Compiler.Tests.E2E.CitationIntegrityTests", "TrackedFiles")),
            ["CivilConversionE2ETests"] = new(
                NoClaim, "",
                "conversion cases taken to execution, each naming its own zone and answer"),
            ["CivilLiteralTextTests"] = new(
                Unowned, "ATextNamingNoValue_IsRefusedAtEveryRoute",
                "ValueNamingNames is the three built-in scalar names the rule judges, written "
                + "beside ScalarLiteralTextRules rather than read from it. The text corpus below "
                + "it is openly a sample and its residual is pinned, but the NAME axis is not"),
            ["CivilTemporalArithmeticTests"] = new(
                Unowned, "TheSilenceCorpus",
                "the silence corpus is not written one case at a time. Its rows come from a "
                + "cross of two arrays the source holds — the civil names against the ordering "
                + "operators — and nothing crosses either against an owner. The names belong to "
                + "the scalar vocabulary and the operators to the lexer, so a name or an "
                + "operator this cross misses is an over-fire of an error the author cannot "
                + "suppress, and no test can report it"),
            ["CodeGenCompilationTests"] = new(
                Derived, "MultiModule_FullExamplesCorpus_EmittedCode_Compiles",
                "the whole examples/ directory is emitted as one compilation, so a module added "
                + "there enters this gate with no edit",
                Owner.Filling("examples/")),
            ["CodeGenExecutionTests"] = new(
                Derived, "AliasBranchAxes_CrossTheNumericAndTextPopulation",
                "numeric and text scalar kinds come from the built-in vocabulary; the census independently pins the four kinds and all 144 alias-depth, branch and slot cells",
                Owner.Resolving("Trulic.Compiler.Analysis.SymbolTable", "BuiltInTypeNames")),
            ["CodegenPathParityTests"] = new(
                Derived, "Codegen_Is_Identical_Across_Paths",
                "the corpus is the snapshot fixtures plus examples/ and stdlib/, read from those "
                + "directories, and every module in it is driven through both emit paths",
                Owner.Filling("the snapshot fixtures, examples/ and stdlib/")),
            ["CodegenSnapshotCompilationTests"] = new(
                Derived, "SnapshotFixture_EmittedCode_Compiles",
                "the fixtures are read from the snapshot directory, so a new snapshot is "
                + "compiled here without an edit",
                Owner.Filling("the codegen snapshot directory")),
            ["BytesReceiverGridTests"] = new(
                Derived, "TheGrid_CoversTheWholeVocabulary",
                "the axis is IntrinsicMemberCalls.All, split by BytesMembers into the members a "
                + "byte string carries and the refusals derived from the remainder, and the "
                + "closure test asserts the three sets sum to the vocabulary",
                Owner.Resolving("Trulic.Compiler.Analysis.IntrinsicMemberCalls", "All")),
            ["GridPartitionTests"] = new(
                Closed, "TheSplitTheories_AreExactlyThese",
                "the split theories and their providers are a table the class keeps, and this "
                + "test crosses its keys in both directions against the theories the grid "
                + "part classes declare, found by reflection over the built assembly",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.GridPartition", "Parts")),
            ["GridSampleTests"] = new(
                Closed, "TheSampledGrids_AreExactlyThese",
                "the sampled grids are a table the class keeps, and this test crosses it against "
                + "every GridSample.Axes the built assembly declares, found by reflection",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.GridSample", "Cover")),
            ["IntegerRangeE2ETests"] = new(
                NoClaim, "",
                "selected representable integer boundaries and a large Decimal comparison "
                + "compile and execute; exact negative-minimum literals are ValueSlotTypingE2ETests' cells"),
            ["IntrinsicReceiverGridTests"] = new(
                Derived, "TheGrid_CoversEveryJudgedReceiverKind",
                "both axes come from their owners — the member axis is IntrinsicMemberCalls.All "
                + "and the receiver axis is IntrinsicReceivers.JudgedKinds — and the closure "
                + "test fails on a receiver kind the rule judges and no cell declares",
                Owner.Crossing(
                    "Trulic.Compiler.Analysis.IntrinsicReceivers", "JudgedKinds",
                    typeof(IntrinsicReceiverGridTests), "CrossedKinds",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["Result"] = "an explicit `Result` slot is extern-only (TRULIC2044), so "
                            + "no function can take one as a parameter",
                        ["Entry"] = "a map's entry is a type no declaration can write (§3.12); "
                            + "CallbackElementGridTests crosses members on one",
                    })),
            ["ExampleRootAmbiguityTests"] = new(
                StatedUnowned, "TheCells_AreEverySpellingNamesakeAndPosition",
                "the spelling axis is ImportBindings.QualifiersOf of one import; the namesake, "
                + "position and binder axes are hand-kept, and the class states that a new way to "
                + "declare a reading, a new position or a new binder kind is not crossed until an "
                + "axis names it"),
            ["ListSlotElementGridTests"] = new(
                StatedUnowned, "TheGrid_CrossesEveryAxis",
                "the numeric element types come from HostMappedScalarNames filtered by "
                + "ConversionLattice.IsNumeric; the spelling, position, slot and other element axes are "
                + "hand-kept, and the class states that a member the language adds is not crossed "
                + "until an axis names it"),
            ["StoredContainerScalarGridTests"] = new(
                StatedUnowned, "TheGrid_CrossesEveryAxis",
                "the container, scalar pair, position and alias axes are hand-kept, and the class "
                + "states that a member the language adds is not crossed until an axis names it. "
                + "The incompatible kind pairs from #1512 cross the six reported positions"),
            ["StoredInstanceGridTests"] = new(
                StatedUnowned, "TheGrid_CrossesEveryAxis",
                "the declaration, relation, holder and position axes are hand-kept, and the class "
                + "states that a member the language adds is not crossed until an axis names it"),
            ["AliasEqualityGridTests"] = new(
                StatedUnowned, "TheGrid_CrossesEveryAxis",
                "the base, position, operator and side axes are hand-kept, and the class states "
                + "that its closure test pins the size of each axis"),
            ["OptionTypingGridTests"] = new(
                StatedUnowned, "TheWrittenTables_CoverTheDerivedAxes",
                "the numeric pairs come from HostMappedScalarNames filtered by ConversionLattice.IsNumeric and "
                + "the ordering payloads from HostMappedScalarNames, each crossed with a written table; the "
                + "positions, pattern forms and operand spellings are hand-kept, and the class states that a "
                + "member the language adds is not crossed until an axis names it"),
            ["CallbackElementGridTests"] = new(
                Derived, "TheMemberAxis_IsEveryCarriedWalk",
                "the member axis is IntrinsicMemberCalls.All filtered by IntrinsicReceivers.Carries "
                + "and the policy's collection contracts, pinned per kind; each clean cell runs and "
                + "is compared with an oracle over the same elements",
                Owner.Resolving("Trulic.Compiler.Analysis.IntrinsicMemberCalls", "All")),
            ["EntryFieldRuleGridTests"] = new(
                Derived, "EveryReaderOfTheDeclaredBase_HasACell",
                "the rule axis is a scan of the compiler sources for the readers of the declared "
                + "base, each with a template or a named omission; a parameter of the field's type "
                + "is the oracle each receiver is compared with, and each clean cell runs",
                Owner.Filling("the sources of Trulic.Compiler, Trulic.Verification, Trulic.Lsp and Trulic.Cli")),
            ["MemberCallResolutionE2ETests"] = new(
                NoClaim, "",
                "named fixtures, one per call form and Color Color head; each runs its verify "
                + "rows and asserts the exact row count"),
            ["EnumE2ETests"] = new(
                NoClaim, "",
                "one compiled enum fixture; each test invokes one emitted member (the C# enum, "
                + "its Boundary companion, a function over it) and asserts the exact value or "
                + "parse error"),
            ["ColorColorCallE2ETests"] = new(
                NoClaim, "",
                "named fixtures, one per reading that answers a Color Color call alone; each "
                + "runs its verify rows and asserts the exact row count"),
            ["AliasLandingE2ETests"] = new(
                NoClaim, "",
                "named fixtures, one per landing form, channel set and handling form (#751); "
                + "each compiles, invokes the emitted function and asserts the exact Result or "
                + "rejection it returns"),
            ["PatternOverBuiltInResultE2ETests"] = new(
                NoClaim, "",
                "hand-written patterns over a built-in result that did not compile, each run "
                + "holding and falsified"),
            ["RecordRejectionE2ETests"] = new(
                NoClaim, "",
                "one compiled fixture with a shape, an entity and a generic shape whose checks "
                + "name inline rejections; each test invokes one function and asserts the exact "
                + "Result, rejection record and message"),
            ["RecordGuardE2ETests"] = new(
                NoClaim, "",
                "one compiled fixture with a shape, an entity, a generic shape and a shape with "
                + "a transitions block, all with checks; each test builds, copies, transitions or "
                + "parses one value and asserts the exact throw, rejection or Result"),
            ["RecordEntryCheckE2ETests"] = new(
                NoClaim, "",
                "one compiled fixture with records with checks in fields, options, lists, a union "
                + "case, a generic shape, a self-naming alias and a transitions block; each test "
                + "hands one entry a value a host copy broke and asserts the exact throw or Result, "
                + "or reads the emitted calls"),
            ["ConstrainedAliasHostBoundaryTests"] = new(
                NoClaim, "",
                "compiled fixtures for direct, nested and chained aliases; the tests pass checked "
                + "values or CLR defaults to functions and transitions and assert their exact outcomes"),
            ["LiteralLandingE2ETests"] = new(
                NoClaim, "",
                "the literal forms and the landing positions are hand-kept lists (#751); each "
                + "cell is one function in one compiled fixture, and each test invokes it and "
                + "asserts the exact value, rejection or throw"),
            ["RecordLandingE2ETests"] = new(
                NoClaim, "",
                "one compiled fixture with a shape whose checks name rejections (#751); each "
                + "test invokes one function that builds or copies the record at one landing "
                + "position and asserts the exact Result, rejection or throw"),
            ["ExternRecordResultE2ETests"] = new(
                NoClaim, "",
                "one compiled fixture with an extern module whose host body breaks a record with "
                + "C# `with` (#751, review B1); each test invokes one extern, bare, Option, Result "
                + "or unwalked, or its Trulic caller, and asserts the exact Result or Unexpected"),
            ["GenericEntryCheckE2ETests"] = new(
                NoClaim, "",
                "one compiled fixture with a generic union and a generic shape whose transitions "
                + "a host calls at Account (#751, Codex P2); each test invokes one entry with a "
                + "state or an argument a host copy broke and asserts the exact Result or throw"),
            ["RecursiveAliasLoadE2ETests"] = new(
                NoClaim, "",
                "hand-kept aliases that name themselves through an inline generic value type "
                + "(#751); each test compiles one fixture, loads the alias and asserts its "
                + "default, value, equality and hash, or a nested value built in Trulic"),
            ["AliasLandingPositionE2ETests"] = new(
                NoClaim, "",
                "the landing positions and the clause states are hand-kept lists (#751); each "
                + "position is one function in one compiled fixture, and each test invokes it "
                + "and asserts the exact value, rejection or throw"),
            ["BytesValueSemanticsE2ETests"] = new(
                NoClaim, "",
                "round-trip pins over named fixtures; each mutates a host array after "
                + "construction and asserts the value did not move"),
            ["CollectionIntrinsicReceiverGridTests"] = new(
                Closed, "Grid_CoversEveryListIntrinsic",
                "the axes are hand-authored and the requirement is read from "
                + "IntrinsicMemberCalls.All, with the exclusions taken from TemporalMembers "
                + "rather than spelled here",
                Owner.Resolving("Trulic.Compiler.Analysis.IntrinsicMemberCalls", "All")),
            ["IntrinsicArgumentTypeE2ETests"] = new(
                NoClaim, "",
                "one program per receiver kind, its calls read from the policy keyed by kind and "
                + "member; EveryRowKind_IsCompiled fails on a kind the program does not cover"),
            ["OptionResultEqualityE2ETests"] = new(
                NoClaim, "",
                "the member cells come from the policy's Option result rows, the rows keyed by "
                + "kind and member, the Bytes rows and the receiver table; "
                + "the element kinds (scalar, alias, Option, shape, union, List) are hand-kept, "
                + "and an alias over an Option is a separate theory"),
            ["CollectionMapIntrinsicsE2ETests"] = new(
                NoClaim, "",
                "one intrinsic per test, each asserting the value it returns"),
            ["CollectionSpellingE2ETests"] = new(
                NoClaim, "",
                "the silence half of TRULIC6007/6008: each fixture one spelling, analyzed clean "
                + "at every severity and run end to end. The receiver kinds are a grid in "
                + "CollectionSpellingAnalyzerTests; a spelling here is one shape, not a member of a set"),
            ["ConstructMatrixTests"] = new(
                Unowned, "Matrix_MismatchesMatchCommittedBaseline",
                "the axis values live in MatrixCells, hand-written, and the baseline turnstile "
                + "holds the CELLS both ways while nothing holds the axis values. A spelling "
                + "nobody thought of is absent from both sides"),
            ["ContextualCapabilityThreadingTests"] = new(
                Unowned, "EveryCapabilityRelationEmitsItsDeclaredResult",
                "Cells is the capability-relation axis, hand-kept, and nothing crosses it "
                + "against the relations FunctionEmitter can actually emit"),
            ["CrossModuleNamePinTests"] = new(
                NoClaim, "",
                "issue pins (#1210, #1441, #1457, a repeated import), each over the program its "
                + "issue states; the #1457 theory runs that issue's two import orders and two "
                + "clause spellings and claims no other import shape"),
            ["RowContextualCallGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCell",
                "the callee-kind, row-position and capability-supply axes are hand-kept enums, and "
                + "the class states that a row position the language adds is not crossed until "
                + "an axis names it"),
            ["EmittedCaseRowGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCell",
                "the case-spelling, payload-form and row-kind axes are hand-kept enums, and the "
                + "class states that a spelling the language adds is not crossed until an axis "
                + "names it"),
            ["EmitStatementGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCell",
                "the emit-spelling, payload-form, union-shape and emitter axes are hand-kept enums, "
                + "and the class states that a spelling the language adds is not crossed until an "
                + "axis names it"),
            ["EmitsValueGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCell",
                "the value-kind and row-kind axes are hand-kept enums, and the class states that a "
                + "kind the language adds is not crossed until an axis names it"),
            ["ImportedEmitterPropagationTests"] = new(
                NoClaim, "",
                "five programs across a module boundary, run through their rows: three import "
                + "spellings, three levels across two modules, and a non-emitting control"),
            ["UnionTransitionsExecutionTests"] = new(
                NoClaim, "",
                "one union machine, run through its entries and its verify rows, with one wrong "
                + "row as the control"),
            ["TransitionReceiverParameterTests"] = new(
                NoClaim, "",
                "named entries pin the receiver diagnostic and its source location, including a copied entry. "
                + "The host field read, ordinary function parameter and creation parameter run through verify rows"),
            ["GuardedArrowsExecutionTests"] = new(
                NoClaim, "",
                "one guarded union machine and one guarded field machine, run through their "
                + "entries and verify rows, with a reordered chain as the control"),
            ["TransitionHandlesExecutionTests"] = new(
                NoClaim, "",
                "a read model, a union machine and two field machines with facts, driven through "
                + "the generated Initial, Apply and Replay and their verify rows, with a rejecting "
                + "fact and a state-seeded machine that has no Replay as the controls"),
            ["TransitionClaimShowcaseE2ETests"] = new(
                NoClaim, "",
                "one showcase module, its transition claims run through the proof dispatcher, "
                + "with every other claim of the module as the control that nothing is refused"),
            ["TransitionHostApiExecutionTests"] = new(
                NoClaim, "",
                "one union machine and one field machine, driven through the generated Can, "
                + "Command, Apply, Replay, Name and Parse members, with refused commands as the control"),
            ["TransitionValueTargetE2ETests"] = new(
                NoClaim, "",
                "one union machine and one field machine whose targets compute the type case they "
                + "enter (a function's result, bare and module-qualified, an `if` and a `match`), "
                + "analysed clean and run through their verify rows"),
            ["TransitionEntryNamedLikeAFunctionGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the import-form and owner axes are hand-kept, and the class states that an import "
                + "form or an owner the language adds is not crossed until a value names it"),
            ["TypeCaseRowExpectationE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D8 found in #744's ship-plan: a row's expected value over a "
                + "field whose union lists a scalar, a built-in, a record or a list case, in a function's "
                + "row, a nested path, a command's row and a row of facts, each with a row that must fail "
                + "as the control; a built-in's constructor call beside a union listing it, and at that "
                + "union's slot, run through their verify rows"),
            ["LifecycleAcceptanceTests"] = new(
                NoClaim, "",
                "one probe, the #744 lifecycle, counted and analysed, and its rendered page pinned "
                + "against a committed golden"),
            ["TransitionCapabilityThreadingTests"] = new(
                StatedUnowned, "Grid_HasEveryCombinationOfItsDeclaredAxes",
                "the regression axes are hand-kept; the class states that a new call form "
                + "or expression position needs an explicit addition to Cells"),
            ["FactCheckRejectionHeadGridTests"] = new(
                StatedUnowned, "Population_IsComplete",
                "the form, depth, owner, held-type and block axes are hand-kept, with one named exclusion; "
                + "the class states that the group's channel, its module and its visibility are named theories"),
            ["TransitionFieldValueGridTests"] = new(
                StatedUnowned, "Population_IsComplete",
                "the position, held-type, identity and contribution axes are hand-kept, with three "
                + "named exclusions; the class states that the other forms and heads are named facts, "
                + "and a new rejection position needs an explicit addition to the axes"),
            ["ErrorValueRejectionExecutionTests"] = new(
                StatedUnowned, "Population_IsTwenty",
                "the value/form/context sets are hand-kept; the class states that new forms require new cells"),
            ["RejectingCheckCallTests"] = new(
                StatedUnowned, "Population",
                "the value/form/context sets are hand-kept; the class states that new forms require new cells"),
            ["RejectionRepairBoundaryGridTests"] = new(
                StatedUnowned, "RowPopulation_CrossesAllSubjects",
                "the value/form/context sets are hand-kept; the class states that new forms require new cells"),
            ["RejectionRound2GridTests"] = new(
                StatedUnowned, "Population",
                "the value/form/context sets are hand-kept; the class states that new forms require new cells"),
            ["RejectionRound3Tests"] = new(
                StatedUnowned, "HeadPopulation",
                "the value/form/context sets are hand-kept; the class states that new forms require new cells"),
            ["RejectionValueEvidenceTests"] = new(
                StatedUnowned, "EvidencePopulation",
                "the value/form/context sets are hand-kept; the class states that new forms require new cells"),
            ["RejectionRound2Tests"] = new(
                Closed, "FixturePopulationHasNoUnselectedProgram",
                "selected cases and controls cross all fixture directories, not all language forms",
                Owner.Filling("src/Trulic.Compiler.Tests.E2E/RejectionRound2/")),
            ["RejectionOwnerSiteGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the owner, form, function-shape and site axes are hand-kept, and the class states that an "
                + "owner kind or a site the language adds is not crossed until a row names it"),
            ["PrivateNamesakeOwnerGridTests"] = new(
                StatedUnowned, "Population_IsComplete",
                "the namesake-kind, import-shape and site axes are hand-kept with no exclusion; the class "
                + "states that the fact, refusal and reported-module cases are named theories"),
            ["PrivateFunctionNamesakeGridTests"] = new(
                StatedUnowned, "Population_IsComplete",
                "the private-kind, public-side, call-shape, import-shape and file-order axes are hand-kept "
                + "with no exclusion; the class states which cells are refused and why"),
            ["CustomFactFixture"] = new(
                NoClaim, "",
                "the fixture that separates asking xunit from matching a name. Its one fact "
                + "asserts its own shape"),
            ["DecimalSemanticsE2ETests"] = new(
                NoClaim, "",
                "ratification pins for one equality model, each over its own emitted program"),
            ["DerivedProseClaimTests"] = new(
                Derived, "TheRecognizedClaimPopulation_IsPinned",
                "the claims come from C# comments, Trulic source, and Markdown under src/ and "
                + "docs/. A separate Git reading bounds that file population, and the count and "
                + "classification values come from their live policy owners",
                Owner.Filling("tracked src/**/*.cs, src/**/*.trulic, and docs/**/*.md")),
            ["DocExampleCompilationTests"] = new(
                NoClaim, "",
                "two named onboarding documents, one InlineData row each"),
            ["ExampleDocXmlCompilationTests"] = new(
                NoClaim, "",
                "two named example owners, one InlineData row each; each compiles the emitted C#"),
            ["XmlDocCrefCompilationTests"] = new(
                NoClaim, "",
                "one hand-written module whose doc comments name each declaration kind once; "
                + "the expected crefs are written out, and C# binds them"),
            ["DocCommentOwnershipTests"] = new(
                Derived, "EveryDocumentedMember_HasExactlyOneSummary",
                "the population is every project src/Trulic.sln declares, and each project's "
                + "documented members are read from the XML the compiler generated for it. "
                + "Neither half is a list the class keeps: a project added to the solution is "
                + "swept, and a member is judged by what its documentation ended up saying "
                + "rather than by how its comment was written. The class asserts a built "
                + "project with no doc file rather than skipping it, so the one accepted limit "
                + "— a project not built at all — cannot pass as coverage",
                Owner.Filling("src/Trulic.sln")),
            ["DocSnippetGateTests"] = new(
                Closed, "EveryRowKindAFunctionCarries_HasASpelledRow",
                "the row spellings are hand-written and their keys are compared against "
                + "RowBearingBlocks.Keywords, which reads the kinds a function declaration "
                + "carries",
                Owner.Crossing(
                    "Trulic.Compiler.Tests.E2E.RowBearingBlocks", "Keywords",
                    typeof(DocSnippetGateTests), "RowSpellings")),
            ["DocsSnippetsCompilationTests"] = new(
                Derived, "EveryDocTrulicSnippet_PassesCompileCheck",
                "the snippets come from every Markdown file under docs/, and each flagged set is "
                + "asserted against that population as an exact set rather than by containment",
                Owner.Filling("docs/ and README.md")),
            ["DurationEmitRuleTests"] = new(
                Unowned, "TheBoundaryParser_AcceptsExactlyWhatTheLiteralRuleAccepts",
                "the claim is that the parser accepts EXACTLY what the rule accepts, taken over "
                + "a text list the test holds. The population is every text, which no "
                + "enumeration answers, and the class does not say so"),
            ["EmitsContractTests"] = new(
                NoClaim, "",
                "three guarantees about the intents list, each round-tripped on its own program"),
            ["EmitsOutcomeVerificationTests"] = new(
                NoClaim, "",
                "every verify row of ONE kitchen-sink fixture, with the row count pinned. That "
                + "is a claim about the fixture, not about a population"),
            ["EmissionBoundaryMatchGridTests"] = new(
                Closed, "TheRootConstructors_AreEachCrossedOrLogged",
                "both axes are hand-kept enums, and each is crossed against an owner outside "
                + "this assembly, in BOTH directions. The rule axis is crossed against every "
                + "TRULIC code the per-match rule layer loads, read from the IL of "
                + "TransitionAnalyzer.CheckMatch and the Check… methods it reaches. The "
                + "position axis is crossed against the methods of ExpressionRootEnumerator "
                + "that CONSTRUCT a root, so a position the owner gains is a construction site "
                + "with no cell and fails; a second test crosses the verify-row surfaces "
                + "against the declaration kinds SpecificationRoots dispatches. Neither axis "
                + "is counted from a fixture this class writes. The codes and the construction "
                + "sites the grid does not cross are each recorded by name with the reason, and "
                + "each cell's expected value is MEASURED in the function-body position rather "
                + "than written down twice",
                Owner.Resolving("Trulic.Compiler.Analysis.TransitionAnalyzer", "CheckMatch")),
            ["EmittedCodeExecutionTests"] = new(
                NoClaim, "",
                "full-pipeline execution pins, one generated function per test"),
            ["NumericPlatformConversionTests"] = new(
                Derived, "EmittedPrograms_DoNotDependOnPlatformFloatingConversion",
                "the emitted corpus is independently derived from shipped sources; ten injected conversion routes test the semantic walk, while handwritten host implementations require a separate audit",
                Owner.Filling("examples/, stdlib/, src/, docs/ and src/Trulic.Compiler.Tests.E2E/probes/")),
            ["NumericRuntimeUpgradeDocTests"] = new(
                Derived, "UpgradeGate_CoversEveryNativeTestProject",
                "the native test projects come from project files under src/, identified by the test-project declaration or naming convention, independently of the documented project list",
                Owner.Filling("src/**/*.csproj")),
            ["EmittedCodeInferenceGateTests"] = new(
                Derived, "EmittedProgram_LeavesNoTypeToTheHost",
                "the population is examples/, stdlib/, every dogfooded .trulic module, every "
                + "codegen snapshot, every clean probe and every emit-flagged documentation "
                + "block, read from disk; the walk is Roslyn's, so the emitter cannot narrow it",
                Owner.Filling("examples/, stdlib/, src/, docs/ and src/Trulic.Compiler.Tests.E2E/probes/")),
            ["EmitterCoercionTableTests"] = new(
                Closed, "CoercionTable_HasExactlyTheEnumeratedTargetShapes",
                "the table is hand-written and its target shapes are compared against the "
                + "target-type tests inside ExpressionEmitter.EmitCoerced, read from that file",
                Owner.Filling("src/Trulic.Compiler/CodeGen/ExpressionEmitter.cs")),
            ["EndToEndTests"] = new(
                NoClaim, "",
                "pipeline smoke pins over named modules"),
            ["EnumAxisOwnershipTests"] = new(
                Derived, "EveryAxisThisAssemblyDeclares_IsOwnedOrStatedUnowned",
                "the sites come from every call in every method body every type in the built "
                + "assembly declares, and the member vocabulary is closed against the BCL",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.EnumAxisSurface", "Reading")),
            ["EqualityCompositionTests"] = new(
                NoClaim, "",
                "ratification pins for composed equality, one composite per test"),
            ["ExampleBlockQualifierShadowingE2ETests"] = new(
                NoClaim, "",
                "both polarities of one defect, each on its own module"),
            ["ExamplePathGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the path, host and value axes are hand-kept, and the class states that a kind the "
                + "language adds is not crossed until a row names it"),
            ["ExternCallerPipelineTests"] = new(
                NoClaim, "",
                "one fixture and its control: the extern whose check clause calls a "
                + "capability-bearing function, and the same extern without that call"),
            ["ExplicitTextProjectionTests"] = new(
                StatedUnowned, "TextProjection_RendersTheSameTextInEveryCulture",
                "the culture axis is hand-kept and the reason for each name is written at the "
                + "declaration. No owner enumerates cultures, and the zone axis is crossed by CI "
                + "rather than in process, which the class says"),
            ["ExpressionEvaluationTests"] = new(
                NoClaim, "",
                "round-trip evaluation pins, one expression form per test"),
            ["ExpressionKindTypingConvergenceTests"] = new(
                Closed, "EveryExpressionKindTheEmitterLowers_IsTypedOrDeclinedWithAReason",
                "the cells run over a kind table the class keeps, and this test crosses it "
                + "against the kinds ExpressionEmitter.Emit's own IL lowers, so teaching the "
                + "emitter a kind fails here until the resolver is taught it too",
                Owner.Resolving("Trulic.Compiler.CodeGen.ExpressionEmitter", "Emit")),
            ["RejectionHeadFamilyGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredTotals",
                "the subject, position, form and syntax axes are hand-kept, and the class states that a "
                + "subject kind or a rejection position the language adds is not crossed until a row names it"),
            ["RejectionPayloadOwnerTypeTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the position, form and spelling axes are hand-kept, and the class states that a "
                + "rejection position the language adds is not crossed until a row names it"),
            ["ExpressionPositionMatchE2ETests"] = new(
                NoClaim, "",
                "one refusal and its legal twin"),
            ["ExtensionReceiverCorrespondenceTests"] = new(
                Derived, "Predicate_AgreesWithEveryEmittedSignature",
                "the population is every function the examples, stdlib and snapshot corpora "
                + "declare, and the two sides are the predicate and the emitted signature",
                Owner.Filling("examples/, stdlib/ and the snapshot fixtures")),
            ["FieldNameGridTests"] = new(
                Closed, "PositionAxis_HoldsEveryListOfFieldNames",
                "the positions are hand-written, and this test crosses their holders against every "
                + "AST node that holds a field assignment, an indexed one or an is-item, found by "
                + "reflection; WithExpr types its list as AstNode, so it is named",
                Owner.Filling("src/Trulic.Compiler/Ast/Expressions.cs")),
            ["ForeignSpellingResidualTests"] = new(
                Derived, "TheRetiredSpellings_SurviveOnlyWhereAReasonIsWritten",
                "the files come from git ls-files (CitationIntegrityTests.TrackedFiles), so every "
                + "tracked file is read, and one that spells a retired name without a row, or at "
                + "another count than its row, fails",
                Owner.Filling("every file this repository tracks")),
            ["ForeignRejectionOwnerGridTests"] = new(
                StatedUnowned, "ThePopulation_IsEveryOwnerAtEveryPosition",
                "the owner and position axes, and the owner and import axes (a third-module "
                + "owner included) of the handling form over an alias of another module, are "
                + "hand-kept and crossed in full; the class "
                + "states which owners, positions and imports it covers, and the population tests "
                + "pin the count of clean and refused cells"),
            ["ForeignModulePrefixE2ETests"] = new(
                NoClaim, "",
                "one defect and its legal twin, both executed"),
            ["ForeignVariantPatternE2ETests"] = new(
                NoClaim, "",
                "the corrected module and the offending one, for one diagnostic"),
            ["ForeignVariantValueE2ETests"] = new(
                NoClaim, "",
                "the corrected module and the offending one, for one diagnostic"),
            ["FoldAccumulatorTests"] = new(
                NoClaim, "",
                "ten fixtures, each its own program run end to end: one per accumulator case the binder's fold rule distinguishes (seed kind, slot, element width, Decimal callback) and one refusal"),
            ["FormatterIdempotenceTests"] = new(
                Derived, "Format_IsIdempotent",
                "every module under examples/ and stdlib/, read from those directories",
                Owner.Filling("examples/ and stdlib/")),
            ["GateProvenanceAuditTests"] = new(
                Closed, "EveryTestClass_HasARowAndEveryRowNamesATestClass",
                "this table's own gate, and the table is what every other assertion here runs "
                + "over. This test crosses it against the test classes the built assembly "
                + "declares, and that reading is itself crossed against xunit's own discovery",
                Owner.Crossing(
                    "Trulic.Compiler.Tests.E2E.GateProvenanceAudit", "TestClassKeys",
                    typeof(GateProvenanceAudit), "Rows")),
            ["GeneratedMemberNameGridTests"] = new(
                StatedUnowned, "EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule",
                "each host's member names are read off the control module's compiled classes "
                + "(declared, inherited and nested), so a member an emitter adds is a cell; the "
                + "hosts and uses are hand-kept, and the class states that a class a new "
                + "declaration emits is not checked until a host names it"),
            ["GenericParameterFieldCollisionE2ETests"] = new(
                StatedUnowned, "Axes_BoundTheCoveredSourceExpressibleSubcube",
                "the host axis comes from SweepAxes, while the scenario axis is hand-kept. "
                + "The class states that a new declaration scope or type-position consumer "
                + "needs a scenario or an explicit omission"),
            ["GeneratorRootTests"] = new(
                NoClaim, "",
                "named cells for the generator's half of the root system (#922, #1186): an "
                + "excluded default item, a build-folder default item, a hand-listed excluded "
                + "file, and TRULIC4011 fired, silenced by a trulic.json, absent with no file, "
                + "and suppressed by NoWarn"),
            ["GenericTypeArgumentSpellingE2ETests"] = new(
                NoClaim, "",
                "named cells for #700: an unspelled example or construction refused in a body, "
                + "a verify row and an example value, a wrong annotation refused, a spelled "
                + "example's fields and its instantiation at a slot judged, and spelled shape, "
                + "entity and cross-module examples asserted quiet and running"),
            ["GenericVariantSlotGridTests"] = new(
                StatedUnowned, "TheGrid_CrossesEveryAxis",
                "the slot, variant shape, spelling and declaring-module axes are hand-kept, and the "
                + "class states that a slot the language adds is not crossed until an axis names it"),
            ["VariantFieldNameTests"] = new(
                StatedUnowned, "AFieldNamedAfterAMemberOfItsRecord_CompilesUnlessRefused",
                "the candidate field names are read from the emitted records and object; the kinds and field types are "
                + "hand-kept, and the class states that a kind emitting its fields another way is not "
                + "crossed until a row names it"),
            ["GenericUnionVariantInferenceE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D2: a generic union's variant at a return, on a verify "
                + "row's expected side, as a row input, with its arguments written and with only "
                + "a payload, asserted running, and an unpinned variant and a wrong arity refused. "
                + "Transition rows exercise the pinned instance with direct, alias and table arguments"),
            ["GenericConstructionInferenceE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D2: a generic shape's construction typed by the return, by "
                + "its fields and by a later use, asserted running, and an unpinned construction "
                + "refused with the spelling to write"),
            ["WholeBodyLetInferenceE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D1: an empty list typed by an `add`, `None`, a chained `let` "
                + "and a generic variant typed by a later use, and a `let` over a whole-number "
                + "constant typed `Integer`, asserted running, and two uses at two types and an "
                + "unpinned hole refused"),
            ["BareVariantOneUnionE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D3: a bare variant with no slot taking its one visible union, "
                + "asserted running, two visible unions refused naming both, and the variant at an "
                + "`Integer` slot refused"),
            ["DeclaredBesideBuiltInSlotE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241: a declared value at a built-in slot and back, a value that "
                + "is not an option at an `Option` slot and `==` between a declared and a built-in "
                + "value refused, and the spellings the slot states asserted running"),
            ["BareConstructionE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D14: a `{ … }` built at a verify row, a return, an argument, a "
                + "field, an annotated `let`, a `Some` and a `match` arm, and at an imported slot, "
                + "asserted running, and one no slot types and one at a union slot refused at the brace"),
            ["PatternFitE2ETests"] = new(
                NoClaim, "",
                "named cells for #680, #842 and #880 under #1241: patterns that fit their position "
                + "asserted running, and a literal of another scalar, a list literal, a head of another "
                + "shape and a call in a table row each refused at the pattern"),
            ["ValueSlotFitE2ETests"] = new(
                NoClaim, "",
                "named cells for #763, #961, #989 and #996 under #1241: values that convert to their "
                + "slot asserted running, and a quotient at an imported alias payload, an alias at "
                + "another alias, a number as a check condition and a text at an alias payload refused"),
            ["MapLiteralInferenceE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D11: a map literal typed by the return, by its entries, by a "
                + "later `set` and by a verify row's parameter, asserted running, and keys of two "
                + "types and an unpinned empty map refused with the spelling to write"),
            ["ForallBindingInferenceE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D12: a `forall` binding typed by a row input, asserted "
                + "typed with no error, two rows that give two types refused naming both sites, "
                + "and a binding nothing pins refused naming the annotation"),
            ["StringLiteralNotRetypedE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D13: a string literal where the position states `Date`, "
                + "asserted running, and a `let` over a literal used as a date refused"),
            ["BranchTraitJoinE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D4: two shapes of one trait joined at the trait and a later "
                + "use picking one of two traits, asserted running, and two shared traits with no "
                + "use refused naming both"),
            ["HostMemberNameTests"] = new(
                StatedUnowned, "EachKindsTable_IsTheNamesItsHostTypeCannotCarry",
                "each kind's candidate names are read off the built assembly (the members its emitted "
                + "type declares and those object gives it) and compiled, so a table is crossed both "
                + "ways; the kinds themselves are hand-kept, and the class states that a kind the "
                + "compiler adds is not checked until a row names it"),
            ["RecordMemberNameGridTests"] = new(
                StatedUnowned, "ANameIsRefusedExactlyWhenTheHostFailsOnIt",
                "each position's candidate names are read off the control's compiled types (declared, "
                + "explicit interface and copy-method names, and object's members) and each cell is "
                + "compiled past analysis, so refusal and host failure are crossed both ways; the "
                + "positions are hand-kept, and the class states that a position a new construct emits "
                + "is not crossed until a row names it"),
            ["MapFieldJsonE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241: a shape's map fields (scalar, alias, shape and union keys, a "
                + "list of maps, an optional map) and an entity's map field round-tripped through "
                + "JsonSerializer and Parse, and a field its parser refuses read as a JsonException"),
            ["TypeUnionE2ETests"] = new(
                NoClaim, "",
                "named cells for #1241 D8, D8a and D8b: the identity rule, a match that binds, "
                + "matches and destructures type cases beside an inline case, a container case and "
                + "a join at the union, asserted running; the tagged wire form round-tripped through "
                + "Parse and the converter; an overlap, a bare type parameter and a two-case use refused"),
            ["DeclaredSlotCompatibilityGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "EveryValuePosition_HasACellOrADecline crosses the positions against "
                + "ValueSlotTypingE2ETests.ValuePositions, every node-carrying AST property not declined there, "
                + "read by reflection; the contexts within one position (the binder's slot sites: a call's "
                + "parameter, a variant's payload, a transition update) are hand-kept, which the class states, "
                + "so a context the binder adds needs a cell written by hand"),
            ["DeclaredSlotEqualityJoinGridTests"] = new(
                StatedUnowned, "EveryAxis_IsCrossedInFull",
                "The holder, branch and depth axes are hand-kept, as the class states. "
                + "The product is crossed in full; a result holder added to ResultFlow needs a cell by hand"),
            ["ContainerKindEqualityGridTests"] = new(
                StatedUnowned, "EveryAxis_IsCrossedInFull",
                "the kind, operator, alias and nesting axes, and the constant builder and nesting "
                + "axes, are hand-kept, as the class states; EveryAxis_IsCrossedInFull and "
                + "EveryConstantAxis_IsCrossedInFull pin each size, so a container kind the language "
                + "adds is not crossed until an axis names it. Shape and trait operands cross both "
                + "orders and both operators for List, Map and Option"),
            ["ContainerRowExpectationTests"] = new(
                NoClaim, "",
                "named cells for #1465 and the Result payload rule: each branch and builder form on "
                + "a row's expected side asserted against a return of it, the alias control, and a "
                + "Result payload at a slot and as a row expectation. The branch and builder product "
                + "is crossed in DeclaredSlotEqualityJoinGridTests, not here"),
            ["DeclaredTypeSlotE2ETests"] = new(
                NoClaim, "",
                "named cells for #1198, #1200, #1205 and #1206: a value of another declaration at a "
                + "slot and at `==`, another instantiation inside an `Option` and at `==`, a construction "
                + "through an alias and a member of an instantiated value refused, and the legal "
                + "declared values, a declaring shape in a trait list and the alias call asserted "
                + "quiet and running"),
            ["GeneratedIngressNormalizationTests"] = new(
                Unowned, "TheCorpus_ProducesEveryIngressShape",
                "the completeness half is genuinely derived from the shipped corpus, and this "
                + "one assertion is not: it compares the shape set against the strings that "
                + "the reader's own Ingresses() produces, so both sides are the same reading"),
            ["HarnessAltitudeAuditTests"] = new(
                StatedUnowned, "EveryAnalysisEntryPoint_RunsTheAnalyzerItStandsFor",
                "the row population is genuinely closed — the document's rows against a census "
                + "of the verification suite, with the entry points reflected. A SECOND claim is "
                + "not: the analysis signal every row carries is computed from three driver "
                + "names the class keeps, and this test walks those three rather than asking "
                + "what drives analysis. It reports a listed name gone stale and never a driver "
                + "unlisted, and the class writes that down beside the names"),
            ["HiddenBaseUnionChainE2ETests"] = new(
                NoClaim, "",
                "one module shape, and what it does downstream"),
            ["HostJsonBoundaryTests"] = new(
                NoClaim, "",
                "fixtures for the agreed host boundary forms, including the shared options across two modules"),
            ["HostInstantAcceptanceTests"] = new(
                Derived, "EmittedSupportClass_CallsNothingThatReadsTheMachineZone",
                "the calls come from the emitted support class and the shared Runtime class in IL, and the host-kind axis "
                + "from DateTimeKind, which the BCL owns",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.IlProbe", "DeclaredMethodsDeep")),
            ["HostInstantEmitRuleTests"] = new(
                Unowned, "InstantLiteral_IsRefusedInEveryCoercedPosition",
                "the coerced-position axis is a table the class holds. The positions that coerce "
                + "belong to the emitter, which nothing here asks — the same axis and the same "
                + "gap as AliasChainCoercionE2ETests"),
            ["IfRejectPreconditionE2ETests"] = new(
                Derived, "Analyzer_IsSilent_OnCanonicalExamplesAndStdlib",
                "the silence sweep reads every module under the corpus directories rather than "
                + "naming files",
                Owner.Filling("examples/ and stdlib/")),
            ["ImportQualifierShadowingE2ETests"] = new(
                NoClaim, "",
                "over-stripping cases, each pinned by emitted text, build and behaviour"),
            ["ImportSpellingE2ETests"] = new(
                Unowned, "EverySpellingOfAnImport_AnalysesCleanAndCompiles",
                "the axes are all hand-kept. The import spellings a language reference section "
                + "defines and the positions each resolver sees are both nameable populations, "
                + "and neither is crossed, so a fourth spelling never joins the grid"),
            ["IndexRegistryConvergenceTests"] = new(
                Unowned, "EveryIndexField_IsRegistered",
                "the claim rests on two hand-kept axes and only one is crossed. The registry is "
                + "crossed against the fields the audited passes declare, and the AUDITED PASSES "
                + "are two types the class names. That owner adds no pass of its own — it "
                + "answers about members already listed — so a pass that builds an index and is "
                + "not named here is outside the claim rather than inside and unregistered"),
            ["InvariantSweepTests"] = new(
                Closed, "DeclarationKindAxis_CoversEveryTypeDeclaringAstKind",
                "the sweep runs over a fixture table the class keeps, and this test crosses that "
                + "table and its exclusions against the AST's own declaration types in both "
                + "directions. Each family's cell count is asserted against the product of its "
                + "axis lengths",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.InvariantSweep.SweepAxes", "AstDeclarationTypes")),
            ["CaseContainerLandingE2ETests"] = new(
                NoClaim, "",
                "named cells for #1477 and #1491: each container shape the criteria name at a "
                + "return, an argument, a field and a row expectation, the issue programs, the "
                + "widening forms, and the refusals of a container of no case, each compiled and "
                + "its rows run. The position and pair product is crossed in "
                + "StoredContainerScalarGridTests, not here. #1512 compares bare, written Some, "
                + "and stored Option payloads"),
            ["StoredInstanceLandingE2ETests"] = new(
                NoClaim, "",
                "named cells for #1480: each instance form the criteria name at a return, an "
                + "argument, a field, a row expectation and a branch, the issue programs, the "
                + "argument steps, nested and recursive declarations, and the refusals of an "
                + "argument that does not widen, each compiled and its rows run. The declaration, "
                + "relation, holder and position product is crossed in StoredInstanceGridTests, not here"),
            ["LandingConversionE2ETests"] = new(
                NoClaim, "",
                "named cells for #1454, #1464, #1467, #1469, #1479 and #1215: each form the criteria "
                + "name, with its control, compiled and its rows run, and populated extern Results "
                + "landed arm by arm. The position and pair product is crossed in "
                + "StoredContainerScalarGridTests, not here"),
            ["LabelledCheckParenthesizedConditionTests"] = new(
                NoClaim, "",
                "one labelled check, executed and rendered; each test names its own subject"),
            ["LiteralPatternTypingGridTests"] = new(
                Unowned, "ClassifiedExactlyWhenTheSubjectCompiles",
                "the literal axis is crossed against LiteralKind. The SUBJECT axis is not: the "
                + "vocabulary cells hand the policy the names this class wrote and read its "
                + "answers back, so a built-in name in neither the axis nor its exclusion list "
                + "is outside the biconditional rather than inside and failing it. The class "
                + "says the list cannot drift from the policy's, and nothing holds that"),
            ["LiteralPatternRemedyGateTests"] = new(
                Derived, "EveryScalarClass_IsCoveredOrExplicitlyDeclined",
                "the class axis comes from ScalarClass by reflection. Covered subjects come "
                + "from SymbolTable.AllBuiltInTypeNames through ClassOfType, and the only "
                + "declined class is named separately",
                Owner.Resolving("Trulic.Compiler.Analysis.SymbolTable", "AllBuiltInTypeNames")),
            ["LoweredRootReferenceSilenceTests"] = new(
                NoClaim, "",
                "one module per reference form a lowered non-executable root may legally carry, "
                + "each named by its form; the two turnstiles name their own subject"),
            ["ManifestClaimDescriptorE2ETests"] = new(
                NoClaim, "",
                "one fixture read back through reflection"),
            ["ManifestImportClosureE2ETests"] = new(
                NoClaim, "",
                "one module pair, compiled whole"),
            ["MapCallbackSilenceTests"] = new(
                NoClaim, "",
                "six fixtures, each its own program run end to end — the silence half of TRULIC2124. A fixture is one shape, not a member of a set: the set of shapes a `Map` callback can take is unbounded, and the ones here are the ones the diagnostic's own boundary names"),
            ["MatchArmDropExecutionTests"] = new(
                NoClaim, "",
                "both directions of one annotation's consequence, executed"),
            ["MatchCoverageAgreementGridTests"] = new(
                Unowned, "EveryPatternKindTheCoverageOwnerReads_IsSpelledByACell",
                "three families. The shape family is a cross product of FOUR axes — the "
                + "variant's arity, the head form, the field pattern and the guard — and the "
                + "head-form axis is crossed against the AST node kinds MatchArmSubsumption "
                + "discriminates in a pattern position, read TRANSITIVELY from the IL of its "
                + "three public entry points rather than from a list of helpers. The closure family "
                + "crosses closure form against completeness. The field, guard, closure-form "
                + "and completeness axes carry [AxisWithNoOwner] with the reason at the "
                + "declaration. The ARITY axis is MatchCoverageGrid.Variants, a hand-written "
                + "list rather than an enum, so EnumAxisOwnershipTests structurally cannot "
                + "reach it and it carries neither an owner nor a written decline: what bounds "
                + "it is the language, where 0, 1 and more-than-1 are the arities that decide "
                + "which head forms exist. A class takes the state of its weakest claim, and that "
                + "is the value population each cell is driven "
                + "with: no gate re-takes it, a variant with no uncovered witness would read as "
                + "agreement. The scalar total-pattern axis derives from "
                + "ScalarMemberPatterns.Scalars; its four constrained controls and sample "
                + "values stay hand-listed. "
                + "The pattern-kind axis IS derived, from the IL of the coverage owner the claim "
                + "names"),
            ["MatchEmissionAllocationTests"] = new(
                NoClaim, "",
                "one program, measured alone, with no verification run open"),
            ["MatchEmissionLoweringGridTests"] = new(
                StatedUnowned, "EveryClosureFamilyAndFallback_ExecutesInEveryEmissionPosition",
                "the four local axes state why no external enum owns their representative members; "
                + "the test crosses every member a construct admits, rejects every Roslyn warning or "
                + "error, and executes every emitted row"),
            ["MatchGuardSemanticsE2ETests"] = new(
                NoClaim, "",
                "two guarantees, each on its own program"),
            ["MemberSurfaceE2ETests"] = new(
                NoClaim, "",
                "one legal program proves analysis silence, host compilation, and execution"),
            ["ModulePathQualifiedCallE2ETests"] = new(
                NoClaim, "",
                "one qualified spelling, its control and its silence case"),
            ["MutationBlindSpotMapTests"] = new(
                Closed, "MapsOperatorCatalog_IsExactlyTheMutationOpMembers",
                "the map's covered blocks are kept in its document, and each is compared as an "
                + "exact set against its owner — the operator catalog by reflection, the scope "
                + "from the config, the triggers and matrix from the workflows, and fault guards from the C# adapter syntax",
                Owner.Resolving("Trulic.Compiler.Analysis.Mutation.MutationOp", "ToString")),
            ["MutationCatalogReachTests"] = new(
                Closed, "TheCatalogDerivesMatchArmStepsFromSmtEncodingPolicy",
                "the per-declaration step counts are hand-kept, and the test crosses them against "
                + "the variant generator run over the committed SmtEncodingPolicy module — a "
                + "declaration that stops deriving reddens the row as loudly as one that starts",
                Owner.Resolving(
                    "Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator", "Generate")),
            ["NestedArmPayloadMatchE2ETests"] = new(
                StatedUnowned, "TheBindingGrid_IsTheFullCross",
                "round-trip pins over fixtures chosen so a wrong re-binding changes the answer, "
                + "and a binding grid whose site, spelling and binder-depth axes are hand-kept. "
                + "The class states that a new binding construct or spelling needs a value"),
            ["NestedCalleeKindGridTests"] = new(
                Closed, "EveryKindTheSharedWalkDescendsInto_IsCrossedOrReasoned",
                "the cells are hand-written and the kinds are read from AstWalk.Children's own "
                + "IL, with every uncrossed kind carrying a reason",
                Owner.Resolving("Trulic.Compiler.Analysis.AstWalk", "Children")),
            ["NestedSubPatternQualificationE2ETests"] = new(
                StatedUnowned, "TheGrid_IsTheFullCross",
                "the spelling, depth, site, head and collision axes are hand-kept, and the class "
                + "states that a new pattern spelling, site or field-type route needs a value or "
                + "a named cell"),
            ["OneTypeOwnerGateTests"] = new(
                Derived, "NoShippedCode_NamesARemovedTypeApi",
                "the population is every C# file of the shipped projects under src/, read from "
                + "disk, and a test asserts the typing pass is in it; the removed names are the "
                + "issue's list, and a new type API has no list to join",
                Owner.Filling("the shipped project directories under src/")),
            ["OperandTypeGridTests"] = new(
                Closed, "EverySiteTheSlotOwnerWalks_IsCoveredByAPosition",
                "the grid runs over position and feed tables the class keeps, and this test "
                + "crosses the positions against the slot owner's own walk read from IL. The "
                + "name axis is the built-in vocabulary filtered by the scalar ABI, and each "
                + "family's size is asserted",
                Owner.Resolving("Trulic.Compiler.Analysis.NumericNarrowingAnalyzer", "Analyze")),
            ["OptionGuardTests"] = new(
                NoClaim, "",
                "each fact runs one hand-authored module: the issue's program, the guard forms, "
                + "false claims over a guarded read and an alias of an Option. The guard forms "
                + "the analyzer reads are crossed in OptionPresenceTests, not here"),
            ["OptionPayloadLiteralE2ETests"] = new(
                NoClaim, "",
                "the element axis is hand-authored (both host-mapped numbers and an "
                + "alias) and crossed against four hand-authored positions; the refusal cells "
                + "beside it are InlineData rows and make no claim of their own"),
            ["OutputValidationInventoryTests"] = new(
                StatedUnowned, "EveryProducer_IsNamedByARowOrReachedByOneThatIs",
                "the population is bounded by the producer suffixes a shipped type declares, and "
                + "no further. Output surface has no owner to ask, and the inventory's own "
                + "§ \"What holds this file\" states that limit where a reader meets it"),
            ["OwnerReadingTests"] = new(
                NoClaim, "",
                "each fact names one reading and the answer it gives. The fixture below them is a "
                + "sample of the shapes a reading meets and no test asserts it is all of them: a "
                + "shape absent from it costs a DECLINE, which the gate that asked turns into a "
                + "failure naming the member, not a wrong name"),
            ["PathSegmentLoweringTests"] = new(
                NoClaim, "",
                "nine fixtures, each its own program run end to end: one per spelling whose path segment needs the identity of its path to lower, and a parameter spelled like a capability. The set of such spellings is IntrinsicReceiverGridTests' claim; these rows take one of each to execution"),
            ["PayloadCaseGridTests"] = new(
                StatedUnowned, "TheGrid_HasItsDeclaredSize",
                "the spelling, owner-name, import-order, slot, payload and kind axes are hand-kept "
                + "and the cells are their product; each exclusion is named with "
                + "its reason and count, and a new slot or spelling is not crossed until a value names it"),
            ["PatternPositionGridTests"] = new(
                StatedUnowned, "TheGrid_IsTheCrossOfItsAxesLessTheOmittedCells",
                "the position, subject-kind and spelling axes are hand-kept; the cells are "
                + "derived from them, and the class names each omitted cell with its reason. "
                + "A new pattern position or kind of subject is not crossed until a value names it"),
            ["PatternQualificationCorrectionTests"] = new(
                StatedUnowned, "ForeignAliasPatterns_QualifyEveryHeadCaseAndImportShape",
                "the head, nested-case, position and import-collision axes are the reviews' "
                + "hand-kept regression set; the scalar member population is derived from "
                + "TemporalMembers.All, but no owner supplies every nested pattern position"),
            ["PatternTemplatesTests"] = new(
                Derived, "PatternTemplate_CompilesWithoutAnyDiagnostics",
                "the templates are read from patterns/, so a new template is gated on the day it "
                + "is committed",
                Owner.Filling("patterns/")),
            ["ProbeCorpusTests"] = new(
                Derived, "Probe_MatchesCommittedClassification",
                "the probes are read from src/Trulic.Compiler.Tests.E2E/probes/ and each is "
                + "classified against its committed expected.txt in both directions",
                Owner.Filling("src/Trulic.Compiler.Tests.E2E/probes/")),
            ["ProjectionHandlerPatternE2ETests"] = new(
                NoClaim, "",
                "round-trip pins over one snapshot fixture"),
            ["PrivateDeclarationEmitTests"] = new(
                Derived, "EveryPrivateDeclaration_EmitsInternal_AndTheHostSurfaceHoldsOnlyThePublicOnes",
                "the emitted assembly supplies the declared types, exported types and public functions; "
                    + "each complete population is compared with an independent expected surface",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.PrivateDeclarationEmitTests", "CompileAndLoad")),
            ["ProjectSourceIndexTests"] = new(
                NoClaim, "",
                "source-index fixtures pin parse counts, scope, and lookup refusals"),
            ["ProofSurfaceNarrowingE2ETests"] = new(
                NoClaim, "",
                "the specification surfaces one rule reaches, written out one at a time"),
            ["ProseSeverityClaimTests"] = new(
                Derived, "TheHarvestedClaims_AreExactlyTheProseThisTreeCarries",
                "the claim side comes from the tracked Markdown and the declared side from the "
                + "shipping projects' syntax trees, with every decline counted against a census "
                + "git takes",
                Owner.Filling("the Markdown this repository tracks")),
            ["QualifiedCallHeadConvergenceTests"] = new(
                Closed, "TheHeadKinds_AreExactlyTheDeclarationKindsAModuleCanHold",
                "the fixtures run over a head table the class keeps, and this test compares its "
                + "keys as an exact set against the declaration kinds the parser produces, plus "
                + "the two heads that are not declarations",
                Owner.Resolving("Trulic.Compiler.Syntax.Parsing.Parser", "ParseDeclaration")),
            ["QualifiedHeadSilenceE2ETests"] = new(
                Unowned, "LegalQualifiedHeads_ProduceNoDiagnostics",
                "the corpus carries one legal head from every source the resolver consults, and "
                + "the sources are a set QualifiedCallHeadConvergenceTests derives. Nothing "
                + "crosses this corpus against it, so a source it misses is an unswept "
                + "over-fire of a non-overridable error"),
            ["NonLocalTypeQualificationPreparationTests"] = new(
                NoClaim, "",
                "focused regression fixtures, each over its own import, framework, or alias route"),
            ["QualifiedPatternHeadIdentityE2ETests"] = new(
                StatedUnowned, "TheGrids_AreTheFullCrosses",
                "the route, depth, spelling and site axes are hand-kept; the route axis is the "
                + "qualifier spellings the reference lists plus the alias rule and the "
                + "unimported union, and the class names the cells the language cannot spell"),
            ["QualifiedRejectingCallE2ETests"] = new(
                Unowned, "EveryCallSpellingAndPosition_CompilesAndAnswers",
                "the import forms and the hosts are hand-kept. A call spelling reaches emit "
                + "through the rewriter and through the author's own qualifier, and neither "
                + "route is asked what spellings it can produce"),
            ["QualifiedVariantReferenceE2ETests"] = new(
                Unowned, "QualifiedVariantReference_EmittedCode_Compiles",
                "the qualifier axis is the import spellings plus the bare form, held as a table "
                + "here. It is the same axis ImportSpellingE2ETests holds, and neither crosses "
                + "it against what the resolvers accept"),
            ["QualifierDepthGridTests"] = new(
                StatedUnowned, "EveryCell_EmitsAndCompiles",
                "the spellings are hand-kept, and the class names the sub-cube it covers and the "
                + "combination it does not — depth three or more behind an explicit alias, which "
                + "cannot be written"),
            ["ReceiverParenthesisationTests"] = new(
                Derived, "EveryExpressionKind_IsClassifiedAsAReceiver",
                "the axis is every non-abstract AstNode subtype the compiler assembly declares "
                + "whose name ends Expr, read by reflection, and the class's representative "
                + "table is crossed against it — so a kind added to the language fails here "
                + "rather than defaulting to whichever branch the emitter happens to take. The "
                + "sibling claim then reads the emitted C# back with the host parser, which is "
                + "a second source rather than the emitter's own answer",
                Owner.Resolving("Trulic.Compiler.CodeGen.ExpressionEmitter", "ReceiverStaysBare")),
            ["ReaderSurfaceTests"] = new(
                Closed, "TheUnpinnedReaders_AreExactlyTheseAndNoMore",
                "the unpinned readers are a table the class keeps, and this test crosses it in "
                + "both directions against the readers derived from the shape a disposition "
                + "table has, over the built assembly",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.WorkflowReaderSurface", "Readers")),
            ["ReadmeExampleTests"] = new(
                NoClaim, "",
                "four quotations in one README, each compared with the surface it quotes"),
            ["RetiredTransitionVocabularyTests"] = new(
                Derived, "TheRetiredBanKeyword_AppearsOnlyInAdrHistoryAndTheRenameTable",
                "the population is every file git tracks under the seven roots the issue's grep "
                + "names, read through CitationIntegrityTests.TrackedFiles; the retired words come "
                + "from the compile-fix rename table, and the allowed places are named paths",
                Owner.Filling("tracked src/, docs/, examples/, samples/, stdlib/, patterns/ and vscode-extension/")),
            ["RecursiveValueLayoutE2ETests"] = new(
                NoClaim, "",
                "the reference-backed List and Map controls plus the #1076 refusal probe"),
            ["ErrorMemberPatternGridTests"] = new(
                StatedUnowned, "EveryCell_HasItsExactOutcome",
                "the subject and spelling axes are hand-kept, and the class says so beside the "
                + "grid: nothing enumerates the positions a pattern holds or the spellings of an "
                + "error member, so a missing one is a cell no test runs"),
            ["PatternSubjectFitGridTests"] = new(
                StatedUnowned, "EveryCell_HasItsExactOutcome",
                "the pattern-kind and subject axes are hand-kept, and the class says so beside the "
                + "grid: nothing enumerates the ways a value reaches an arm, so a missing one is a "
                + "cell no test runs"),
            ["TypeCasePatternFormGridTests"] = new(
                StatedUnowned, "APositionalPatternOnATypeCase_IsOneRefusal",
                "the form, position and union axes are hand-kept, and the class says so beside the "
                + "grid: nothing enumerates the positions a pattern holds or the spellings of a "
                + "case, so a missing one is a cell no test runs"),
            ["RejectingCallHandlingFormE2ETests"] = new(
                StatedUnowned, "EveryCell_IsCleanCompilesAndAnswers",
                "the subject, arm-shape, host and refusal axes are hand-kept, and the class says "
                + "so beside the grid. Only the kinds each subject names are read from the error "
                + "union's declaration and crossed against VariantDomains. Nothing enumerates the "
                + "rejecting call spellings or the arm shapes the handling form accepts"),
            ["HiddenUnionMatchE2ETests"] = new(
                StatedUnowned, "EveryCell_IsCleanCompilesAndAnswers",
                "the import, subject and arm-spelling axes are hand-kept, and the class says so "
                + "beside the grid. Nothing enumerates the qualifiers an import binds or the "
                + "spellings a variant arm accepts"),
            ["QualifiedCaseNamesakeGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCellLessTheTransitiveQualifiedOnes",
                "the qualifier, namesake, position and import axes are hand-kept and the cells "
                + "are their product less the one sub-cube the class names, and the class says so "
                + "beside the grid. Nothing enumerates the qualifiers an import binds or the "
                + "positions that spell a case"),
            ["CaseOwnerPathGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCellLessTheOmittedSubCubes",
                "the owner, supply, shape and position axes are hand-kept and the cells are their "
                + "product less the five sub-cubes the class names, and the class says so beside the "
                + "grid. Nothing enumerates the positions that spell a case or the owners a case may "
                + "be written through"),
            ["HandlingFormSuccessArmGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCellLessTheOmittedSubCubes",
                "the spelling, success, error and order axes are hand-kept and the cells are "
                + "their product less the two sub-cubes the class names, and the class says so "
                + "beside the grid. Nothing enumerates the spellings of a success arm or the "
                + "success types a handling form returns"),
            ["BinderSpellsCaseTests"] = new(
                StatedUnowned, "ANameThatSpellsACase_WarnsWithItsOwnersNoun_AndTheProgramRuns",
                "the position and owner axes are hand-kept and the cells are their full cross; "
                + "each axis says so beside its declaration. Nothing enumerates the positions a "
                + "binder stands in or the owners whose cases a slot can take, so a new position "
                + "or owner is not crossed until a value names it"),
            ["VariantPatternFieldTests"] = new(
                StatedUnowned, "APatternThatLeavesAFieldOut_NamesTheFieldAndTheUnderscoreSpelling",
                "the position, head, site and construction-place axes are hand-kept, the "
                + "position and head cells are their full cross, and each axis says so beside its "
                + "declaration. Nothing enumerates the places a by-name variant pattern or "
                + "construction stands, so a new place is not crossed until a value names it"),
            ["VariantsHolderGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCellLessTheEnumPayloadOnes",
                "the owner, spelling and position axes are hand-kept and the cells are their "
                + "product less the one sub-cube the class names, and the class says so beside the "
                + "grid. Nothing enumerates the positions that spell a case or the owners a case "
                + "may be written through"),
            ["TimeTextJsonBoundaryGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCell",
                "the time-type, position and text axes are hand-kept, and the class names them "
                + "beside the grid; the expected side is Parse on the same text, and the machine "
                + "zone is the CI timezone job's axis, not an in-process one"),
            ["CivilTimeJsonOperationTests"] = new(
                NoClaim, "",
                "named legacy and modern scope cases, including joined work and expiration"),
            ["IntegerJsonWriteTests"] = new(
                StatedUnowned, "ThePositionGrid_IncludesEachTestedDepthAndOwner",
                "the axes name tested depths, owners, and metadata positions. The grid crosses the listed values "
                + "and does not enumerate every possible nesting"),
            ["GenericTypeCaseBoundaryGridTests"] = new(
                StatedUnowned, "TheGrid_HasEveryCell",
                "the payload, union and module axes are hand-kept, and the class says so beside "
                + "the grid: they are the spellings BoundaryParserTypeAnalyzer tells apart for a "
                + "type case, and nothing enumerates them"),
            ["RemainingSlotRegressionTests"] = new(
                StatedUnowned, "AListLiteralInsideSome_TakesEveryNestedListSlot",
                "the slot-position axes are hand-kept, and the class states that another route "
                + "must extend the corresponding theory before the class covers it"),
            ["RejectionHeadResolutionE2ETests"] = new(
                StatedUnowned, "AHeadWhoseNameAnImportedFunctionShares_ResolvesAsTheMember",
                "one program, chosen rather than swept: the three stages that rewrite calls "
                + "are named in the class, and a head is exempt at each by POSITION. The "
                + "differential is what makes the cell answer — the right member passes AND a "
                + "sibling member fails naming both — so a rule that stopped resolving heads "
                + "could not satisfy it. Nothing enumerates the stages"),
            ["RejectsRowSpellingE2ETests"] = new(
                StatedUnowned, "RightMember_Passes_AndWrongMember_Fails",
                "the spelling axis is hand-kept: it is read off the parser's name-headed "
                + "expression forms and nothing enumerates them. The class says so beside the "
                + "grid, and says what another spelling costs — RejectionForms declines it, "
                + "so the row reports Unverified rather than a pass"),
            ["RejectsClauseQualifiedOwnerE2ETests"] = new(
                StatedUnowned, "AnImportedOwnerBehindAQualifier_IsCleanCompilesAndRuns",
                "the qualifier axis is read from ImportBindings.QualifiersOf for the import the "
                + "program writes, but the owner-kind axis (a declared error, an alias's and a "
                + "record's own rejection) is hand-kept, and the class says so beside the grid. "
                + "Nothing enumerates the domains a rejects clause may name"),
            ["ResultFlowE2ETests"] = new(
                NoClaim, "",
                "selected builder and container regressions with exact values and diagnostics; "
                + "no claim to enumerate every result-flow form"),
            ["RoundedResultSlotGridTests"] = new(
                StatedUnowned, "ARoundedOrDividedValue_FitsASlotExactlyWhereTheHostAccepts",
                "the slot axis is ConversionLattice.ScalarNames, but the value and position axes "
                + "are hand-kept: the value kinds are read off the rounding and division rules, "
                + "and nothing enumerates them. The class says so beside the axes, and says what "
                + "a missing kind costs: a value form the slot rules type differently is never "
                + "compiled against the host"),
            ["RowInputTextGateTests"] = new(
                Derived, "EveryRowKindAFunctionCarries_IsGated",
                "the row kinds are reflected off the function declaration rather than named, and "
                + "a derivation returning fewer than three fails before the sweep runs",
                Owner.Resolving("Trulic.Compiler.Ast.FunctionDecl", "VerifyBlocks")),
            ["Runtime.CalendarShiftLawTests"] = new(
                StatedUnowned, "EverySpanBetweenTwoLabels_TakesTheFirstToTheSecondsDay",
                "the swept domain is hand-chosen and the class says what it spans — a leap year "
                + "and its neighbours, so 29 February is an ordinary member. No owner "
                + "enumerates labels"),
            ["Runtime.ZoneProbeBracketTests"] = new(
                Derived, "EveryZoneInTheRelease_ContributesRowsToTheSweeps",
                "the population is every zone in the bundled release, and the data half of the "
                + "bracket argument is measured against the release that ships",
                Owner.Resolving("Trulic.Runtime.Tzdb.ZoneDatabase", "Ids")),
            ["Runtime.ZoneRoundTripLawTests"] = new(
                Derived, "AnOrdinaryLabel_ReadsBackAsItself_InEveryZone",
                "the law is measured over the whole bundled release rather than over sampled "
                + "zones",
                Owner.Resolving("Trulic.Runtime.Tzdb.ZoneDatabase", "Ids")),
            ["RuntimeTypeQualificationE2ETests"] = new(
                Derived, "RuntimePopulation_IsFullyClassified",
                "the population is every public top-level type in the runtime assembly, and the "
                + "classification compares it with emitted spellings and explicit exclusions",
                Owner.Resolving(
                    "Trulic.Compiler.Tests.E2E.InvariantSweep.SweepAxes", "RuntimeTypeNames")),
            ["ReviewSemanticIdentityE2ETests"] = new(
                Unowned, "RuntimeNamedTypeParameter_KeepsItsBoundIdentity",
                "the runtime-mapped source-name population is closed against the mapping owner, "
                + "but the generic host and direct-or-container position axes are hand-kept"),
            ["StackedDocCommentTests"] = new(
                Derived, "NoNewStackedDocComment_IsIntroducedAnywhereUnderSrc",
                "the population is every .cs file a directory scan of src/ finds, minus bin and "
                + "obj. The pin is zero: every site present when the gate was written has been "
                + "repaired, so the first stacked summary anywhere under src/ moves the number "
                + "and the failure names every site",
                Owner.Filling("src/")),
            ["SameNamedTypeAndFunctionGridTests"] = new(
                Closed, "KindAxis_HoldsEveryTypeDeclarationNamedByItsOwnName",
                "the kinds are hand-written, and this test crosses them against every *Decl node "
                + "of the syntax tree, found by reflection, each on the axis or named with its "
                + "reason; the uses are hand-kept",
                Owner.Filling("src/Trulic.Compiler/Ast/Declarations.cs")),
            ["SameNamedUnionIdentityE2ETests"] = new(
                NoClaim, "",
                "one module shape in which two same-named unions are reachable"),
            ["ScalarAliasHeadPatternGridTests"] = new(
                StatedUnowned, "AliasWrittenScalarHeads_AgreeAcrossEveryGridDimension",
                "the six local axes state why no external enum owns their members; the test "
                + "crosses every member, rejects every Roslyn warning or error, compares emitted "
                + "arm sets with the base spelling, and executes every cell"),
            ["ScalarArithmeticGridTests"] = new(
                Unowned, "Cell_IsEitherDocumentedAndClean_OrRefusedInTrulicVocabulary",
                "the type axis is derived from the scalar ABI minus the temporal owner, and the "
                + "seam is crossed against the sibling grid so the two partition the vocabulary, "
                + "but the OPERATOR axis is a table the class holds. The operators the language "
                + "has belong to the lexer, which nothing here asks, so an operator it misses is "
                + "a scalar combination the grid never refuses — the same judgement as "
                + "TemporalArithmeticGridTests, whose axis this one copies"),
            ["ScalarEqualityAnalyzerTests"] = new(
                Derived, "EqualityAccepts_IsIdentityOrExactNumericJoin",
                "the pair axis is every pair of ConversionLattice.ScalarNames, crossed against the "
                + "owner's own answer. The refusal and silence cases beside it are InlineData "
                + "rows and make no claim of their own",
                Owner.Resolving("Trulic.Compiler.Analysis.Binding.ConversionLattice", "ScalarNames")),
            ["ScalarSlotFitTests"] = new(
                Closed, "TheWrittenSlotTable_IsExactlyWhatTheFitOwnerAccepts",
                "the written pair table is compared against ConversionLattice.AcceptedPairs, and the "
                + "numeric names against the slots a whole-number constant target-types to",
                Owner.Resolving("Trulic.Compiler.Analysis.Binding.ConversionLattice", "AcceptedPairs")),
            ["ShadowedAliasTerminalE2ETests"] = new(
                NoClaim, "",
                "one module shape, with the hazard executed on the fixture that emits"),
            ["SharedCasePayloadTests"] = new(
                NoClaim, "",
                "one module with two unions that share their case names, crossing three payload "
                + "mistakes with two slots, and the whole payload as the control that runs"),
            ["SiblingCallManifestE2ETests"] = new(
                NoClaim, "",
                "manifest round-trips over named fixtures, each asserting its row's outcome"),
            ["StdlibEncodingErrorPayloadTests"] = new(
                NoClaim, "",
                "one payload per failure branch, plus a sweep over that function's own inputs"),
            ["StringOrderingSeamE2ETests"] = new(
                NoClaim, "",
                "round-trip pins for text ordering, one spelling of the operators per test"),
            ["StringSemanticsE2ETests"] = new(
                NoClaim, "",
                "round-trip pins for the string model, one operation per test"),
            ["SubjectApplicationArityGridTests"] = new(
                StatedUnowned, "TheGrid_HasThisManyCellsInEachOutcome",
                "the application and row-position axes are hand-kept, and the class states that "
                + "a row form that carries an `it` is not crossed until a position names it"),
            ["SubjectApplicationCapabilityGridTests"] = new(
                StatedUnowned, "TheGrid_HasThisManyCellsInEachOutcome",
                "the capability-shape and row-position axes are hand-kept, and the class names "
                + "the hosts the shapes are written over"),
            ["RowSlotValueGridTests"] = new(
                StatedUnowned, "TheGrid_HasThisManyCellsInEachOutcome",
                "the slot, site and value axes are hand-kept, and the class states that the "
                + "outcome is a function of the slot and the value alone"),
            ["SubjectApplicationConsumerE2ETests"] = new(
                NoClaim, "",
                "three named fixtures, one per consumer of the call-return index that an `it` "
                + "subject reaches, each asserting the emitted text its own consumer produces"),
            ["SubjectApplicationEmissionPhaseE2ETests"] = new(
                Closed, "EveryEmittedReturnShapeIsCovered",
                "the emitted shapes of a verify subject are the cross product of the wrappers "
                + "FunctionEmitter.BuildReturnType applies, and this test reads those wrapper "
                + "names out of that method's IL, so a third wrapper demands its cells. The two "
                + "cells over one shape are routes to it, and their count is asserted separately",
                Owner.Resolving("Trulic.Compiler.CodeGen.FunctionEmitter", "BuildReturnType")),
            ["SwitchFallThroughGateTests"] = new(
                Derived, "CorpusModule_HasNoGuardedArmLeftToCloseAMatch",
                "the corpus modules are read from their directories, so the claim that no "
                + "shipped match needs a guard to close it covers whatever is committed",
                Owner.Filling("examples/ and stdlib/")),
            ["TraitArgumentConformanceE2ETests"] = new(
                NoClaim, "",
                "named cells for #698: an undeclared shape refused at a body call and a verify "
                + "row, and a silence corpus (declared shape and entity, trait to trait, a "
                + "cross-module trait, an alias over a declaring shape) asserted quiet and running"),
            ["ValueSlotTypingE2ETests"] = new(
                Derived, "EveryValuePosition_IsTypedByItsSlotOwnerOrDeclined",
                "the positions are every node-carrying property the AST declares, read by "
                + "reflection, and the typed ones are read from the IL of CheckValue's and "
                + "EmitCoerced's callers; a position neither owner types is declined by name with "
                + "a reason, and a decline an owner now types, or that the AST no longer declares, "
                + "fails. The per-fix cells sample positions by hand and claim no set",
                Owner.Resolving("Trulic.Compiler.Analysis.NumericNarrowingAnalyzer", "CheckValue")),
            ["TableCellTypingGridTests"] = new(
                StatedUnowned, "TheClassVerdict_IsTheSameInBothConstructs_AndAgreesWithRoslyn",
                "the RANGE half is derived from two owners — the names from "
                + "SymbolTable.AllBuiltInTypeNames and the classification from "
                + "MatchPatternPolicy.ClassOfType — and nothing filters that population: an "
                + "Integral name whose host type has no recorded bounds fails rather than "
                + "dropping out, asked over the whole population by "
                + "EveryIntegralBuiltIn_HasRecordedBoundsAndFourBoundaryCells. The CLASS half reads "
                + "LiteralPatternTypingGridTests' two axes, so it inherits that class's limit: "
                + "the literal axis is crossed against LiteralKind and the SUBJECT axis is a "
                + "list kept by hand there. The class doc states that inheritance and what a "
                + "built-in outside both lists costs, which is a scalar class whose two "
                + "constructs are never compared",
                null),
            ["TableColumnRouteSilenceTests"] = new(
                StatedUnowned, "EveryColumnRoute_IsQuietAndEmitsCompilingCode",
                "the SYNTACTIC half of the axis is closed by the class's own grammar cells — a "
                + "column is one lower-case Identifier token and every other form is a parse "
                + "error — and each route's column is checked against the binder's answer at its "
                + "table site. The route list itself is kept by hand: nothing enumerates the "
                + "binders BoundSites threads, so a binder added later joins no list here. The "
                + "class doc states that and names the three routes that cannot be expressed at "
                + "all, and a missing route costs a non-overridable false positive nobody "
                + "measured",
                null),
            ["TableRowEmissionGridTests"] = new(
                StatedUnowned, "EveryTableCell_AgreesWithItsCheckAndItsMatchTwin",
                "the column-family axis is crossed against MatchArmSubsumption.CoverageKind and its "
                + "product flag, read from the domain the rewrite records on each column "
                + "(TheColumnFamilies_AreEveryCoverageKind); the row-set and width axes state why no "
                + "external enum owns them. The test crosses every member, compares each one-column "
                + "cell's dead rows with the match that has the same arms, holds the live rows equal "
                + "to the branch sites and the emitted outcomes, rejects every Roslyn warning or "
                + "error, and executes every cell, including the throw of a partial table"),
            ["TargetTypeResolutionMatrixTests"] = new(
                Unowned, "TypeShapeAxis_IsADefendedEnumeration",
                "every axis is asserted against a second copy of itself — a string "
                + "array compared against the array the grid crosses, both written in this file. "
                + "The prose calls the axis defended, which is a false statement about what the "
                + "assertion's silence means"),
            ["TemporalArithmeticGridTests"] = new(
                Unowned, "Cell_IsEitherDocumentedAndClean_OrRefusedInTrulicVocabulary",
                "the type axis is derived from the scalar ABI and the feed axis is crossed "
                + "against the sibling grid, but the OPERATOR axis is a table the class holds. "
                + "The operators the language has belong to the lexer, which nothing here asks, "
                + "so an operator it misses is a temporal combination the grid never refuses"),
            ["TaintWithUpdateE2ETests"] = new(
                NoClaim, "",
                "named update-base fixtures cross field tags, source tags, and imports, "
                + "with exact diagnostics and emitted execution. These fixtures do not "
                + "claim to enumerate all expression forms or binding scopes"),
            ["TemporalAddHostSemanticsTests"] = new(
                NoClaim, "",
                "one named receiver per test, each pinning what the host does at the edge of "
                + "its own type. A fifth time type gaining the shift is not pinned by this "
                + "class; the receiver-typed grid is what covers every kind"),
            ["TemporalMemberTableTests"] = new(
                Closed, "TheExpectations_CoverTheTableExactly",
                "the expectations are hand-written and compared as an exact set against "
                + "TemporalMembers.All, so a row added there is executed here with no edit",
                Owner.Resolving("Trulic.Compiler.Analysis.TemporalMembers", "All")),
            ["TimeTypeSetTests"] = new(
                Closed, "EveryNamedDeclarationKind_HasAFixtureOrAStatedReason",
                "the declaration kinds come from the AST and are crossed against the fixtures "
                + "and the stated reasons in both directions",
                Owner.Resolving("Trulic.Compiler.Ast.ModuleDecl", "Declarations")),
            ["TransitionFieldPathTests"] = new(
                StatedUnowned, "EveryFieldReferenceReadsTheSubject",
                "the position axis is crossed against the expression slots of TransitionArrow "
                + "and CheckClause by ThePositionAxis_CoversEveryExpressionSlotOfAnArrow; the "
                + "spelling axis is hand-kept, and the class says that no owner enumerates the "
                + "ways an expression names a field"),
            ["TransitionTargetPayloadScopeTests"] = new(
                StatedUnowned, "UnresolvablePayload_IsRefusedInTrulic",
                "the payload-shape grids are hand-kept, and the class says so: the target "
                + "grammar is ParsePostfixExpr and no owner enumerates the expression forms "
                + "under it, so a shape missing from the grids is one this gate does not judge"),
            ["SelfReceiverMemberAgreementTests"] = new(
                Closed, "TheBuilderAndTheToolchainAgree",
                "the spellings after `self.`, and the KIND each position requires, are hand-kept; "
                + "the VERDICTS are derived from two owners that do not move together. "
                + "UfcsRewriter.MembersResolvingOn answers for the arrow, and the SAME member "
                + "spelled on an ordinary parameter of the host — where the arrow's rule never "
                + "runs — answers independently, so a builder mutated to admit or decline "
                + "everything still fails. A spelling missing from the table is a receiver form "
                + "this gate does not judge, and the contextual cell's oracle is non-clean for "
                + "the purity rule rather than for the receiver, which the class says",
                Owner.Resolving("Trulic.Compiler.Analysis.UfcsRewriter", "MembersResolvingOn")),
            ["TypedEnumProjectionTests"] = new(
                StatedUnowned, "Cube_HasEveryCell",
                "the depth, import, receiver, and spelling axes are hand-kept. Cells states "
                + "that unlisted receiver forms and deeper aliases are not checked"),
            ["TypedTableTotalityTests"] = new(
                Derived, "EveryNode_HasAnEntry_OrAnErrorAtIt",
                "the population is examples/, stdlib/, every dogfooded .trulic module, every "
                + "codegen snapshot, every probe, samples/bad/ and every documentation block, "
                + "read from disk; the nodes come from an AST walk over the expression roots, "
                + "not from the typing pass",
                Owner.Filling("examples/, stdlib/, src/, samples/bad/, docs/ and src/Trulic.Compiler.Tests.E2E/probes/")),
            ["UfcsEmitTargetE2ETests"] = new(
                NoClaim, "",
                "four emit sites, each pinned by emitted text and by execution"),
            ["UnfalsifiableSurfaceTaxonomyTests"] = new(
                Closed, "EveryTestingDocument_IsTheHomeOfExactlyOneAxis",
                "the axis table is kept in the taxonomy, and this test crosses its homes against "
                + "the docs/testing/ directory in both directions. Every sentence counting axes "
                + "is found in the prose rather than listed",
                Owner.Filling("docs/testing/")),
            ["UnionPayloadDestructuringE2ETests"] = new(
                NoClaim, "",
                "round-trip pins over one snapshot fixture"),
            ["UnionTextRenderingE2ETests"] = new(
                StatedUnowned, "AVariantsText_IsItsNameAndPayloadInConstructorSpelling",
                "the runtime's variants with a payload are found by a scan of every Variants "
                + "holder in the runtime, but the user-declared forms (emitted shape, generic, "
                + "alias field, string escape, container) are hand-kept. The "
                + "class states that a form missing from the grid is an emitted record no cell "
                + "renders"),
            ["ValueMatchExhaustivenessE2ETests"] = new(
                NoClaim, "",
                "the pipeline tier for two diagnostics, one program per claim"),
            ["ValueHeadedDeclarationReferenceE2ETests"] = new(
                StatedUnowned, "Axes_BoundTheSourceExpressibleCubeAndOutcomes",
                "the roots are the three forms reported by #717, while the binding and "
                + "resolution axes are hand-kept. The class states that a new root or binder "
                + "does not enter this issue-bounded cube without an explicit addition"),
            ["ValuePathPatternTests"] = new(
                StatedUnowned, "EveryPatternPosition_IsJudged",
                "the built-in subjects are derived from SymbolTable.BuiltInTypeNames and the "
                + "variant-domain owner, and the shape and entity subjects are hand-kept; the "
                + "spelling and position axes are hand-kept and crossed with one subject of each "
                + "remedy class, and the class states that a new pattern position is not crossed "
                + "until a cell names it"),
            ["VariantOwnershipRatchetTests"] = new(
                Unowned, "VariantIndexBuilders_AreExactlyTheAllowListedSites",
                "the allow list is crossed against a textual sweep, and the sweep's own "
                + "population is four project paths the class holds. Other shipping projects "
                + "are outside it, so a re-derivation added in one of those is unfrozen and "
                + "nothing says which projects are unread"),
            ["VariantValueLetTypingE2ETests"] = new(
                NoClaim, "",
                "round-trip pins for one typing route, with its silence cases"),
            ["VerificationFailureReasonDocumentationTests"] = new(
                Derived, "Adr0003ReasonList_MatchesVerificationFailureReason",
                "the code population comes from every member of VerificationFailureReason and "
                + "the documentation population comes from ADR-0003's Reason row",
                Owner.Filling("VerificationFailureReason and ADR-0003's Reason row")),
            ["VerifyPredicateEmitGridTests"] = new(
                StatedUnowned, "ASubjectKind_LowersEveryPredicateForm",
                "the subject-kind and predicate-form axes are enums this assembly declares, each "
                + "carrying the reason nothing outside answers for its members; the verify "
                + "context axis is closed against the specification-root owner. The separate "
                + "expression-node claim derives its population from the AST and emitter IL"),
            ["VerifyRowEffectfulCallGridTests"] = new(
                StatedUnowned, "TheGrid_HasThisManyCellsInEachOutcome",
                "the callee-kind and row-position axes are hand-kept, and the class states that "
                + "a row form the emitter adds is not crossed until a position names it"),
            ["VerifyRowStateScopeTests"] = new(
                NoClaim, "",
                "two named fixtures for one measurement, each pinning its own classification "
                + "through the probe corpus classifier — the bare spelling that reaches Roslyn "
                + "and the member spelling the analyzer refuses"),
            ["WithExpressionTargetTypingE2ETests"] = new(
                NoClaim, "",
                "two shapes that did not compile, each asserted by building"),
            ["WithSharedPrefixE2ETests"] = new(
                NoClaim, "",
                "hand-written programs whose shared with paths did not compile, each run "
                + "for its value or its refusal"),
            ["WorkflowCoverageMergeTests"] = new(
                Derived, "EveryThreshold_RecordsTheDerivationItComesFrom",
                "the thresholds come from the workflow's own environment rather than from a list "
                + "of names, so a threshold added beside them is held to the same rules, and a "
                + "threshold whose value moves past the measurement beside it fails by name",
                Owner.Filling(".github/workflows/dotnet-tests.yml")),
            ["WorkflowDraftGateTests"] = new(
                Derived, "EverySelectedClass_PinsItsOwnMembership",
                "the selected classes are crossed between the committed filter and the "
                + "assembly, and every key the workflows declare is read or dismissed by name",
                Owner.Resolving("Trulic.Compiler.Tests.E2E.DraftProofJob", "SelectedTypes")),
            ["WorkflowMutationHonestyTests"] = new(
                StatedUnowned, "TheCross_CoversEveryCombinationOfItsAxes",
                "the report and marker axes are enums this assembly declares, each carrying the reason "
                + "nothing outside answers for its members, and the cross's exact size is "
                + "asserted so a value arriving cannot be absorbed"),
            ["WorkflowMutationThresholdTests"] = new(
                Derived, "HostedPartialRuns_DisableTheWholeProjectFloor",
                "the arguments come from the hosted run's own expanded command line and the "
                + "reading refuses any flag outside the permitted set, while the compiler config "
                + "owns the independently asserted whole-project floor",
                Owner.Filling(".github/workflows/mutation.yml")),
            ["WorkflowTrulicGateTests"] = new(
                NoClaim, "",
                "the two workflows that hold a trulic job, each named and read for its one "
                + "build and the drift step after it"),
            ["Z3FileReaderPlacementTests"] = new(
                StatedUnowned, "TrulicCode_NeverCallsAZ3PathOpener",
                "the assemblies are the Trulic ones in the output folder whose metadata references "
                + "Microsoft.Z3, and the calls come from their IL; the CLI is not in that folder, and "
                + "the class states it is not scanned; the opener set is a name rule over Z3's public "
                + "methods, and the class states that an opener named otherwise passes"),
            ["ZoneDataProvenanceTests"] = new(
                Derived, "TheRuntime_ReachesNoHostZoneData",
                "the calls come from every method the runtime assembly declares, read from IL, "
                + "and the sweep is kept honest by a method that does read the machine zone",
                Owner.Resolving("Trulic.Runtime.TrulicList", "Of")),
            ["ZoneProjectionE2ETests"] = new(
                NoClaim, "",
                "projection and component cases taken to execution, one per test"),
            ["ZoneSurfaceRefusalTests"] = new(
                Unowned, "TheDeclarationAxis_ReadsTheSwitchThatBindsATypeName",
                "the binder is asked, and it is asked about a module the class wrote. The kinds "
                + "it recognises are read from one hand-written fixture, so the owner adds no "
                + "kind of its own and a declaration kind absent from that fixture is outside "
                + "the claim rather than inside and uncovered. The AST answers this question, "
                + "and InvariantSweepTests asks it that way in this same assembly"),
        };
}
