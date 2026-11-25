using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate under <see cref="GateProvenanceAudit"/>.
/// </summary>
/// <remarks>
/// An audit whose membership is hand-kept cannot report that its population
/// moved, which is the defect it exists to record wearing the audit's own
/// clothes. So the rows are crossed against the test classes the built assembly
/// declares, in both directions, and every judged row is tied to an assertion
/// that exists.
/// <para>
/// <b>What is gated.</b> The population, the linkage from a row to its claim,
/// the census in each state, the set of rows in the <c>Unowned</c> state, the
/// projects this audit does not read — and the OWNER a row claims.
/// </para>
/// <para>
/// <b>What is not, and knowingly so.</b> Whether a row says the right thing is
/// not derived in full. Part of a row is derived here: a row claiming an owner
/// names it as a reference, <see cref="EveryRowClaimingAnOwner_NamesOneThatResolves"/>
/// resolves it, and <see cref="EveryMemberOfACrossedOwner_IsCoveredOrDeclined"/>
/// crosses an owner that is a set of names against what the row covers or
/// declines. What is left to a reader is stated in
/// <see cref="GateProvenanceAudit"/> beside the states, together with what a
/// wrong row looks like and where one is cheapest to write.
/// </para>
/// </remarks>
public class GateProvenanceAuditTests
{
    /// <summary>
    /// The rows whose completeness claim nothing answers, and the claim in each
    /// that puts it there.
    /// </summary>
    /// <remarks>
    /// This is the ratchet. Each entry is a defect rather than an accepted
    /// limit: the class presents an axis as covered, and the axis is a list the
    /// class keeps, with nothing outside it asked. The count can only fall by a
    /// stated edit — either the axis is crossed against an owner and the row
    /// becomes <see cref="GateProvenance.Closed"/>, or no owner exists and the
    /// reason is written where a reader meets it and the row becomes
    /// <see cref="GateProvenance.StatedUnowned"/>.
    /// </remarks>
    private static readonly string[] UnownedRows =
    [
        "AliasChainCoercionE2ETests",
        "AliasVisibilityGridTests",
        "AmbientZoneDenylistTests",
        "BoundaryParserEquivalenceTests",
        "BuiltInImportLocationGridTests",
        "CalleeEmitsOwnershipTests",
        "CivilLiteralTextTests",
        "CivilTemporalArithmeticTests",
        "ConstructMatrixTests",
        "ContextualCapabilityThreadingTests",
        "DurationEmitRuleTests",
        "GeneratedIngressNormalizationTests",
        "HostInstantEmitRuleTests",
        "ImportSpellingE2ETests",
        "IndexRegistryConvergenceTests",
        "LiteralPatternTypingGridTests",
        "MatchCoverageAgreementGridTests",
        "QualifiedHeadSilenceE2ETests",
        "QualifiedRejectingCallE2ETests",
        "QualifiedVariantReferenceE2ETests",
        "ReviewSemanticIdentityE2ETests",
        "ScalarArithmeticGridTests",
        "TargetTypeResolutionMatrixTests",
        "TemporalArithmeticGridTests",
        "VariantOwnershipRatchetTests",
        "WorkflowCrashDumpTests",
        "ZoneSurfaceRefusalTests",
    ];

    /// <summary>
    /// SHA-256 over <c>key=state</c> for every row, ordered by key, joined by
    /// newlines. One value, and it duplicates no key.
    /// </summary>
    private const string CensusDigest =
        "5e21478f0f503802f2e14478ab6ca77c0dff2e9d18b9b33885de63c13ab8f011";

    /// <summary>
    /// Every test class has a row, and every row names a test class.
    /// </summary>
    /// <remarks>
    /// Both directions in one assertion. A class arriving with no row fails, and
    /// a row naming a class this assembly no longer declares fails too — the
    /// second is what a hand-kept audit cannot do, because a row for a deleted
    /// class reads exactly like coverage.
    /// </remarks>
    [Fact]
    public void EveryTestClass_HasARowAndEveryRowNamesATestClass()
    {
        var declared = GateProvenanceAudit.TestClassKeys()
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        var judged = GateProvenanceAudit.Rows.Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(declared);

        var missing = declared.Except(judged, StringComparer.Ordinal).ToList();
        var stale = judged.Except(declared, StringComparer.Ordinal).ToList();

        Assert.True(
            missing.Count == 0 && stale.Count == 0,
            "The audit and the assembly disagree about which test classes exist.\n"
                + "no row: " + string.Join(", ", missing) + "\n"
                + "no class: " + string.Join(", ", stale)
                + "\nA class with no row is a gate nobody judged. A row with no class is a "
                + "judgement about something that is gone, and it reads as coverage.");
    }

    /// <summary>
    /// The derivation asks xunit's attribute rather than matching a name.
    /// </summary>
    /// <remarks>
    /// The turnstile. Every other class in this assembly is named
    /// <c>…Tests</c> and spells its facts <c>[Fact]</c> or <c>[Theory]</c>, so a
    /// reading narrowed to either finds all of them and every assertion here
    /// stays green while the population has stopped being derived.
    /// <see cref="CustomFactFixture"/> is the one input that separates the two,
    /// and both halves of it are asked: its name is not a match, and its fact
    /// carries a subclassed attribute.
    /// </remarks>
    [Fact]
    public void TheDerivation_AsksXunitRatherThanMatchingAName()
    {
        var found = GateProvenanceAudit.TestClasses();

        Assert.Contains(typeof(CustomFactFixture), found);

        var byName = found
            .Where(type => type.Name.EndsWith("Tests", StringComparison.Ordinal))
            .ToList();

        Assert.True(
            found.Except(byName).Any(),
            "Every test class this derivation finds is named `…Tests`, so a reading that matched "
                + "the name would find the same set and this gate would prove nothing. The "
                + "fixture that separates the two has stopped being found.");

        var facts = typeof(CustomFactFixture)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetCustomAttributes<FactAttribute>())
            .ToList();

        Assert.NotEmpty(facts);
        Assert.All(facts, fact => Assert.IsNotType<FactAttribute>(fact));
    }

    /// <summary>
    /// The derivation and xunit's own discovery find the same classes.
    /// </summary>
    /// <remarks>
    /// <see cref="GateProvenanceAudit.TestClasses"/> reads an attribute and
    /// infers what xunit does with it. The inference is the whole population,
    /// so the case it cannot report is a class the RUNNER drops: a fact whose
    /// discoverer yields nothing takes its assertion out of the run instead of
    /// failing it, and a suite that drops a test reports the same green as a
    /// suite that passes it. So the runner is asked, and the two readings are
    /// crossed in both directions.
    /// <para>
    /// The reverse direction is load-bearing too: a class xunit discovers and
    /// this reading misses has no row, and the audit would then say nothing
    /// about a gate that is running.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheDerivation_FindsWhatXunitItselfDiscovers()
    {
        var byXunit = XunitDiscovery.TestClassNames(typeof(GateProvenanceAuditTests).Assembly);

        var byReflection = GateProvenanceAudit.TestClasses()
            .Select(type => type.FullName ?? type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(byXunit);

        var dropped = byXunit.Except(byReflection, StringComparer.Ordinal).ToList();
        var phantom = byReflection.Except(byXunit, StringComparer.Ordinal).ToList();

        Assert.True(
            dropped.Count == 0 && phantom.Count == 0,
            "This audit's population and the set xunit runs have diverged.\n"
                + "xunit runs, no row: " + string.Join(", ", dropped) + "\n"
                + "has a row, xunit does not run: " + string.Join(", ", phantom)
                + "\nA class in the second list is judged here and never executes, which is the "
                + "shape this audit exists to refuse.");
    }

    /// <summary>
    /// Every judged row names a test that exists and carries a fact.
    /// </summary>
    /// <remarks>
    /// The linkage a hand-kept audit gives up. A row whose claim was renamed
    /// away is a judgement about an assertion nothing makes, and it reads as
    /// coverage — the same cost
    /// <c>WorkflowCrashDumpTests.EveryPinnedRowNamesTestsThatExist</c> pays one
    /// altitude up. What no gate here re-takes is whether the named test makes
    /// the claim the row says it makes.
    /// </remarks>
    [Fact]
    public void EveryJudgedRow_NamesAClaimThatExists()
    {
        // A grid part shares its declaring class's key; the declaring class holds the claim.
        var byKey = GateProvenanceAudit.TestClasses()
            .Where(type => !type.IsDefined(typeof(GridPartAttribute), inherit: false))
            .ToDictionary(GateProvenanceAudit.KeyOf, type => type, StringComparer.Ordinal);

        var broken = new List<string>();
        var checkedRows = 0;

        foreach (var (key, row) in GateProvenanceAudit.Rows)
        {
            if (row.Provenance == GateProvenance.NoClaim)
            {
                if (row.Claim.Length != 0)
                    broken.Add($"{key} claims no completeness and still names '{row.Claim}'");
                continue;
            }

            if (row.Claim.Length == 0)
            {
                broken.Add($"{key} is judged {row.Provenance} and names no claim");
                continue;
            }

            var separator = row.Claim.LastIndexOf('.');
            var owner = separator < 0 ? key : row.Claim[..separator];
            var method = separator < 0 ? row.Claim : row.Claim[(separator + 1)..];

            if (!byKey.TryGetValue(owner, out var type))
            {
                broken.Add($"{key} names the claim '{row.Claim}', whose class is not a test class");
                continue;
            }

            var carriesAFact = type.GetNestedTypes(BindingFlags.Public)
                .Where(nested => nested.IsDefined(typeof(GridPartAttribute), inherit: false))
                .Prepend(type)
                .SelectMany(ownerType => ownerType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                .Where(candidate => string.Equals(candidate.Name, method, StringComparison.Ordinal))
                .Any(candidate =>
                    candidate.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length > 0);

            if (!carriesAFact)
                broken.Add($"{key} names the claim '{row.Claim}', which {owner} does not run as a test");
            else
                checkedRows++;
        }

        Assert.True(
            checkedRows > 0,
            "No row names a claim, so this gate resolved nothing and would pass on an audit "
                + "whose every judgement pointed at a method that had been renamed away.");

        Assert.True(
            broken.Count == 0,
            "These rows do not point at an assertion:\n  " + string.Join("\n  ", broken));
    }

    /// <summary>
    /// The rows nothing answers are exactly the ones recorded.
    /// </summary>
    /// <remarks>
    /// Named as well as counted, so a failure says WHICH class moved. The list
    /// falls only by a stated edit, which is the whole point of the table: a
    /// class judged unowned is a defect somebody has to answer, and answering it
    /// changes the row rather than the count.
    /// </remarks>
    [Fact]
    public void TheUnownedRows_AreExactlyTheseAndNoMore()
    {
        var actual = GateProvenanceAudit.Rows
            .Where(row => row.Value.Provenance == GateProvenance.Unowned)
            .Select(row => row.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        var recorded = UnownedRows.OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.True(
            recorded.SequenceEqual(actual, StringComparer.Ordinal),
            "The classes whose completeness claim nothing answers have changed.\n"
                + "recorded: " + string.Join(", ", recorded) + "\n"
                + "found:    " + string.Join(", ", actual)
                + "\nA class that joined presents an axis as covered and keeps the axis itself. "
                + "A class that left is answered now: cross it against an owner, or state that "
                + "no owner exists, and move its row in the same change.");
    }

    /// <summary>
    /// The census in each state.
    /// </summary>
    /// <remarks>
    /// The numbers are asserted because they are the numbers this work reports,
    /// and a number nothing re-takes cannot fail — AGENTS.md § Testing
    /// guidelines, "Cite the test that re-takes a measurement".
    /// <para>
    /// <b>What each of the three assertions over this table's STATES carries,
    /// and why there are three.</b> They cover the state of every row and
    /// nothing else about a row — a reason rewritten, or a claim re-pointed at
    /// another test, passes all three. A count is a SUM, so it says the SHAPE
    /// of a change:
    /// which state gained and which lost. One misjudgement always reddens it.
    /// A PAIR of judgements moving in opposite directions does not, because the
    /// sums land where they were. <see cref="UnownedRows"/> names the defect
    /// state member by member, so a row leaving it costs a by-name deletion.
    /// <see cref="CensusDigest"/> covers every row's state at once, so no row
    /// changes state without a stated edit whatever the counts do. The three
    /// are kept together: the digest cannot say what moved, and the counts and
    /// the named set cannot say that nothing else did.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheCensus_IsExactlyThisManyRowsInEachState()
    {
        var census = GateProvenanceAudit.Rows
            .GroupBy(row => row.Value.Provenance)
            .ToDictionary(group => group.Key, group => group.Count());

        var expected = new SortedDictionary<GateProvenance, int>
        {
            [GateProvenance.NoClaim] = 123,
            [GateProvenance.Derived] = 49,
            [GateProvenance.Closed] = 26,
            [GateProvenance.StatedUnowned] = 79,
            [GateProvenance.Unowned] = 27,
        };

        var actual = new SortedDictionary<GateProvenance, int>();
        foreach (var state in expected.Keys) actual[state] = census.GetValueOrDefault(state);

        Assert.Equal(expected, actual);
        Assert.Equal(304, GateProvenanceAudit.Rows.Count);
        Assert.Equal(GateProvenanceAudit.Rows.Count, census.Values.Sum());
    }

    /// <summary>
    /// The state of every row, ordered by key, as one digest.
    /// </summary>
    /// <remarks>
    /// The counts beside it are a sum, and two judgements moving in opposite
    /// directions leave every sum where it was. This covers each row's state
    /// individually without keeping a second copy of the keys, which is what a
    /// named membership per state would cost — and a duplicate of the table is
    /// the shape this audit exists to refuse.
    /// <para>
    /// Ordered by key rather than by the order the table is written in, so
    /// moving a row within the literal is not a failure. What fails is a state
    /// that changed.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryRowsState_IsCoveredByThisDigest()
    {
        var canonical = string.Join(
            '\n',
            GateProvenanceAudit.Rows
                .OrderBy(row => row.Key, StringComparer.Ordinal)
                .Select(row => row.Key + "=" + row.Value.Provenance));

        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

        Assert.True(
            string.Equals(digest, CensusDigest, StringComparison.Ordinal),
            "A row's state changed. This assertion cannot say which row, so read the diff "
                + "of GateProvenanceAudit.Rows in the change you are making: the moved row is "
                + "the one whose first argument is not the one it was.\n"
                + "The counts in " + nameof(TheCensus_IsExactlyThisManyRowsInEachState) + " say "
                + "the SHAPE of the change where they moved at all; this fires even when they "
                + "did not, which is a pair of rows moving in opposite directions. Move the row, "
                + "then recompute this constant in the same edit — it is SHA-256 over "
                + "\"<key>=<state>\" for every row, ordered by key, joined by newlines.\n"
                + "found: " + digest);
    }

    /// <summary>
    /// A row claiming an owner names one, and it resolves.
    /// </summary>
    /// <remarks>
    /// <see cref="GateProvenance.Derived"/> and <see cref="GateProvenance.Closed"/> are claims
    /// ABOUT an owner. Carried as prose the claim is never executed, and a row whose sibling
    /// crosses nothing reads exactly like one whose sibling crosses everything — which is how a
    /// row graded <c>Closed</c> over a policy it hands its own names to, and a row graded
    /// <c>Derived</c> over a walk narrowed by a written extension list, both shipped here.
    /// <para>
    /// The other three states claim no owner, so naming one is a claim the state does not make.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryRowClaimingAnOwner_NamesOneThatResolves()
    {
        var missing = new List<string>();
        var spurious = new List<string>();
        var resolved = 0;

        foreach (var (key, row) in GateProvenanceAudit.Rows)
        {
            var claimsAnOwner =
                row.Provenance is GateProvenance.Derived or GateProvenance.Closed;

            if (!claimsAnOwner)
            {
                if (row.Owner is not null) spurious.Add(key);
                continue;
            }

            if (row.Owner is null) { missing.Add(key); continue; }

            if (row.Owner.Reach == OwnerReach.Filled) continue;

            try
            {
                OwnerReading.Member(OwnerReading.Resolve(row.Owner.Where), row.Owner.Member!);
                resolved++;
            }
            catch (InvalidOperationException gone)
            {
                missing.Add($"{key}: {gone.Message}");
            }
        }

        Assert.True(resolved > 0, "No row's owner resolved, so this gate read nothing.");

        Assert.True(
            missing.Count == 0,
            "These rows say an owner answers their membership question and do not name it: "
                + string.Join(", ", missing));

        Assert.True(
            spurious.Count == 0,
            "These rows name an owner while claiming a state that has none: "
                + string.Join(", ", spurious));
    }

    /// <summary>
    /// Where a row's owner is a set of names, every member of it is covered or declined.
    /// </summary>
    /// <remarks>
    /// This is docs/testing/output-validation-inventory.md's "named, reached, or declined" one
    /// altitude down, and it is the criterion EXECUTED rather than applied by hand once. A covering
    /// name matches an owner member when it is that member, or ends in a dot and that member —
    /// a key that carries its namespace still names the member it ends with.
    /// </remarks>
    [Fact]
    public void EveryMemberOfACrossedOwner_IsCoveredOrDeclined()
    {
        var report = new List<string>();
        var crossed = 0;

        foreach (var (key, row) in GateProvenanceAudit.Rows)
        {
            if (row.Owner is not { Reach: OwnerReach.Enumerable } owner) continue;

            var members = OwnerReading.Names(OwnerReading.Resolve(owner.Where), owner.Member!)
                ?? throw new InvalidOperationException(
                    $"{key} names {owner.Where}.{owner.Member} as a set of names, and it reads as "
                    + "something else. A row cannot claim a crossing this gate cannot run.");

            var covering = OwnerReading.Names(owner.Covering!, owner.CoveringMember!)
                ?? throw new InvalidOperationException(
                    $"{key} names {owner.Covering!.Name}.{owner.CoveringMember} as what covers its "
                    + "owner, and it reads as something else.");

            Assert.NotEmpty(members);
            crossed++;

            foreach (var member in members)
            {
                var covered = covering.Any(name =>
                    string.Equals(name, member, StringComparison.Ordinal)
                    || name.EndsWith("." + member, StringComparison.Ordinal));

                if (!covered && !owner.Declined.ContainsKey(member))
                    report.Add($"  {key}: {owner.Where}.{owner.Member} has '{member}', which "
                        + $"{owner.Covering!.Name}.{owner.CoveringMember} does not cover");
            }

            foreach (var declined in owner.Declined.Keys)
            {
                if (!members.Contains(declined, StringComparer.Ordinal))
                    report.Add($"  {key} declines '{declined}', which its owner does not have");
            }
        }

        Assert.True(crossed > 0, "No owner was crossed, so this gate read nothing.");

        Assert.True(
            report.Count == 0,
            "An owner has members the row neither covers nor declines:\n"
                + string.Join('\n', report)
                + "\nCover the member, decline it by name with the reason, or move the row: an "
                + "owner with an uncovered member is not answering the membership question.");
    }

    /// <summary>
    /// How many owners this gate resolves but does not read as a set.
    /// </summary>
    /// <remarks>
    /// The honest residue, asserted rather than implied. An owner that is CODE or a LOCATION has
    /// its member resolved — a rename fails — and its answer is not read here, so the criterion
    /// for those rows is applied by a person and not by this gate. The number can only fall by
    /// making an owner readable, and it fails when it grows.
    /// </remarks>
    [Fact]
    public void TheOwnersThisGateDoesNotRead_AreExactlyThisMany()
    {
        var unread = GateProvenanceAudit.Rows.Values
            .Where(row => row.Owner is { } owner && owner.Reach != OwnerReach.Enumerable)
            .GroupBy(row => row.Owner!.Reach)
            .ToDictionary(group => group.Key, group => group.Count());

        Assert.Equal(36, unread.GetValueOrDefault(OwnerReach.Resolved));
        Assert.Equal(36, unread.GetValueOrDefault(OwnerReach.Filled));
    }

    /// <summary>
    /// Every row says why it is judged the way it is.
    /// </summary>
    [Fact]
    public void EveryRow_SaysWhy()
    {
        var silent = GateProvenanceAudit.Rows
            .Where(row => string.IsNullOrWhiteSpace(row.Value.Why))
            .Select(row => row.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            silent.Count == 0,
            "Rows carrying a state and no reason: " + string.Join(", ", silent)
                + ". A state on its own is a verdict a reader cannot check.");
    }

    /// <summary>
    /// The scope accounts for every test project the repository declares.
    /// </summary>
    /// <remarks>
    /// A rule enforced on a smaller window than the thing it governs lets the
    /// rest drift under a green run — AGENTS.md § Testing guidelines, "Enforce a
    /// rule on the whole thing it governs". This audit reads one project, so the
    /// other projects are the window's edge, and the edge is derived: the
    /// projects come from what each one declares itself to be, and this project
    /// from the assembly's own name. A test project added to the repository
    /// fails here until somebody says whether it is audited or why it is not.
    /// <para>
    /// Each named gate is resolved against the sources of the project claimed to
    /// hold it, so a rename leaves the scope statement red rather than pointing
    /// at nothing.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheScope_AccountsForEveryTestProjectTheRepositoryDeclares()
    {
        var audited = typeof(GateProvenanceAuditTests).Assembly.GetName().Name
            ?? throw new InvalidOperationException("this assembly has no name to read its scope from.");

        var declared = TestProjects();

        Assert.Contains(audited, declared);

        var accounted = GateProvenanceAudit.ProjectsOutsideTheScope.Keys
            .Append(audited)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            declared.SequenceEqual(accounted, StringComparer.Ordinal),
            "The test projects this repository declares and the ones this audit accounts for "
                + "have diverged.\n"
                + "declared:  " + string.Join(", ", declared) + "\n"
                + "accounted: " + string.Join(", ", accounted)
                + "\nA project that arrived holds gates nothing here judges, and this table "
                + "reads as though it covered them.");

        var unreasoned = GateProvenanceAudit.ProjectsOutsideTheScope
            .Where(entry => string.IsNullOrWhiteSpace(entry.Value.Why))
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(
            unreasoned.Count == 0,
            "Projects named outside the scope with no reason: " + string.Join(", ", unreasoned));

        var lost = new List<string>();

        foreach (var (project, outside) in GateProvenanceAudit.ProjectsOutsideTheScope)
        {
            var declaredThere = TypesDeclaredIn(project);

            foreach (var gate in outside.Gates)
            {
                if (!declaredThere.Contains(gate))
                    lost.Add($"{project} is said to hold {gate}, which it does not declare");
            }
        }

        Assert.True(
            lost.Count == 0,
            "The scope statement names gates that no longer exist:\n  " + string.Join("\n  ", lost));
    }

    /// <summary>
    /// The audit is a reader, and this is what it declares.
    /// </summary>
    /// <remarks>
    /// The table is key/value pairs whose value carries a state beside a reason,
    /// which is the shape <see cref="WorkflowReaderSurface"/> reads as a reader —
    /// so this type joins that gate's population by being written, and answering
    /// for its members is owed rather than optional. The type is small enough
    /// that naming what it declares IS crossing it: every member below except
    /// the cache is answered by a test in this class, and a member added without
    /// one shows up here as a name nobody expected. The cache holds what
    /// <c>TestClasses</c> computed and answers no question of its own.
    /// </remarks>
    [Fact]
    [PinsTheMembersOf(typeof(GateProvenanceAudit))]
    public void TheAudit_AnswersForEveryMemberItDeclares()
    {
        Assert.Contains(typeof(GateProvenanceAudit), WorkflowReaderSurface.Readers());

        Assert.Equal(
            [
                "Covering",                 // EveryMemberOfACrossedOwner_IsCoveredOrDeclined
                "CoveringMember",           // EveryMemberOfACrossedOwner_IsCoveredOrDeclined
                "Crossing",                 // EveryMemberOfACrossedOwner_IsCoveredOrDeclined
                "Declined",                 // EveryMemberOfACrossedOwner_IsCoveredOrDeclined
                "Filling",                  // TheOwnersThisGateDoesNotRead_AreExactlyThisMany
                "Judged.Claim",             // EveryJudgedRow_NamesAClaimThatExists
                "Judged.Owner",             // EveryRowClaimingAnOwner_NamesOneThatResolves
                "Judged.Provenance",        // TheCensus_IsExactlyThisManyRowsInEachState
                "Judged.Why",               // EveryRow_SaysWhy
                "KeyOf",                    // EveryTestClass_HasARowAndEveryRowNamesATestClass
                "Member",                   // EveryRowClaimingAnOwner_NamesOneThatResolves
                "OutsideScope.Gates",       // TheScope_AccountsForEveryTestProjectTheRepositoryDeclares
                "OutsideScope.Why",         // TheScope_AccountsForEveryTestProjectTheRepositoryDeclares
                "ProjectsOutsideTheScope",  // TheScope_AccountsForEveryTestProjectTheRepositoryDeclares
                "Reach",                    // TheOwnersThisGateDoesNotRead_AreExactlyThisMany
                "Resolving",                // EveryRowClaimingAnOwner_NamesOneThatResolves
                "Rows",                     // EveryTestClass_HasARowAndEveryRowNamesATestClass
                "TestClassKeys",            // EveryMemberOfACrossedOwner_IsCoveredOrDeclined
                "TestClasses",              // TheDerivation_AsksXunitRatherThanMatchingAName
                "Where",                    // EveryRowClaimingAnOwner_NamesOneThatResolves
                "_testClasses",             // the cache, answered by nothing on its own
            ],
            WorkflowReaderSurface.DeclaredMembers(typeof(GateProvenanceAudit)));
    }

    /// <summary>
    /// Every project directory under <c>src/</c> that declares itself a test
    /// project.
    /// </summary>
    /// <remarks>
    /// Read from the project files rather than from a name glob: a test project
    /// whose directory is not spelled <c>…Tests</c> is still one, and it would
    /// leave this audit's window with nothing to say so.
    /// </remarks>
    private static List<string> TestProjects() =>
        Directory.EnumerateFiles(
                Path.Combine(GoldenFile.RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path)
                .Contains("<IsTestProject>true</IsTestProject>", StringComparison.Ordinal))
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>Every type name one project's sources declare.</summary>
    /// <remarks>
    /// Parsed rather than searched. A token match cannot tell a declaration from
    /// a mention, and the mentions of these gate names in this repository's
    /// prose are exactly what such a match would find.
    /// </remarks>
    private static HashSet<string> TypesDeclaredIn(string project)
    {
        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", project);
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var declaration in CSharpSyntaxTree.ParseText(File.ReadAllText(file))
                         .GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                names.Add(declaration.Identifier.ValueText);
            }
        }

        return names;
    }
}
