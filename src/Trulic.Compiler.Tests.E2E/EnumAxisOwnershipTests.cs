using System.Reflection;
using System.Runtime.CompilerServices;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate under <c>Enum.GetValues&lt;T&gt;()</c> over an enum this assembly
/// declares.
/// </summary>
/// <remarks>
/// <b>Reflection is the strongest derivation marker this repository has, and
/// over a type the test project itself declares it derives nothing.</b> Both
/// sides of the comparison then come from one author, and the assertion cannot
/// fail for the reason it exists to report — AGENTS.md § Testing guidelines,
/// "Derive one side of a comparison, not both". A survey of this project found
/// the shape at most of its enum-derived axes, which is why the default here is
/// refusal rather than an inventory.
/// <para>
/// <b>What a gate can and cannot do about it.</b> It cannot supply an owner
/// that does not exist: a grammar fact, a classifier's own decline categories
/// and a fault-mode axis are readings of the evidence, and nothing above them
/// answers "are these the right values". What it can do is force the question
/// at the declaration and keep the answer where a reader meets it — so an axis
/// is <see cref="AxisClosedAgainstAttribute">crossed against an owner</see>, or
/// it is <see cref="AxisWithNoOwnerAttribute">stated to have none</see>, and a
/// new one is neither until somebody writes which.
/// </para>
/// <para>
/// <b>What holds this gate.</b> Its population is
/// <see cref="EnumAxisSurface.Sites"/>, over the IL of the assembly the tests
/// run against rather than a reconstruction of the sources it was built from —
/// so there is no file set to go short, no preprocessor symbol to be missing,
/// and no boundary drawn by asking whether this tree happens to need it. Its
/// member vocabulary is closed against <c>System.Enum</c> and <c>System.Type</c>
/// themselves by <see cref="EveryStaticMemberOfEnum_IsClassified"/> and
/// <see cref="EveryTypeMemberNamingAnEnum_IsClassified"/>, membership and
/// disposition both, so a spelling the BCL adds fails here instead of passing
/// through. And <see cref="TheReading_ReachesBothAnswers"/> is the turnstile:
/// two empty lists compare equal, and a reading that classified nothing would
/// otherwise pass every assertion below.
/// </para>
/// <para>
/// <b>What it does not hold, and this is the same limit the survey raised
/// against it.</b> The scope is one assembly, and the rule it enforces governs
/// every test project this repository has: <c>BindingWalkConvergenceTests</c>
/// (<c>Trulic.Compiler.Tests</c>) and <c>TableSiteCoverageConvergenceTests</c>
/// (<c>Trulic.Verification.Tests</c>) are convergence gates of exactly this
/// kind living outside it, and the other five test projects are unread. A check
/// that reads one aggregate lets a member go dark — AGENTS.md § Testing
/// guidelines, "Enforce a rule on the whole thing it governs, not on a smaller
/// window" — so this gate is a smaller window, said plainly, and widening it is
/// a change to which assemblies <see cref="EnumAxisSurface.Sites"/> reads and
/// nothing else. Nor does it judge a stated reason: that half is prose, and
/// <see cref="NoStatedUnownedAxis_MirrorsAnEnumOutsideThisAssembly"/> is the
/// only part of it a machine re-takes.
/// </para>
/// </remarks>
public class EnumAxisOwnershipTests
{
    /// <summary>
    /// Every call this reading found names an enum, or it names why it could
    /// not say.
    /// </summary>
    /// <remarks>
    /// A site the reading cannot classify is credited by no answer at all, so it
    /// fails here rather than dropping out of the population. That is the
    /// difference between a gate that refuses what it has not proven it reads
    /// and one whose silence means nothing.
    /// </remarks>
    [Fact]
    public void EverySiteThisProjectHas_ReadsAnEnumThisReadingCanName()
    {
        var refused = EnumAxisSurface.Sites()
            .Where(site => site.Refusal is not null)
            .Select(site => $"{site.Where} — {site.Refusal}\n    {site.Call}")
            .ToList();

        Assert.True(
            refused.Count == 0,
            "This project asks an enum for its member set at site(s) this reading cannot "
                + "classify:\n  " + string.Join("\n  ", refused)
                + "\nEither answer the member in the table for the type that declares it, or "
                + "write the call so the enum it reads is named at compile time.");
    }

    /// <summary>
    /// Every axis this assembly both declares and reads carries one of the two
    /// answers.
    /// </summary>
    [Fact]
    public void EveryAxisThisAssemblyDeclares_IsOwnedOrStatedUnowned()
    {
        var unanswered = new List<string>();

        foreach (var (axis, sites) in AxesDeclaredHere())
        {
            var closed = axis.GetCustomAttribute<AxisClosedAgainstAttribute>();
            var unowned = axis.GetCustomAttribute<AxisWithNoOwnerAttribute>();

            if (closed is not null && unowned is not null)
            {
                unanswered.Add($"{axis.Name} carries both answers at once");
                continue;
            }

            if (closed is null && unowned is null)
            {
                unanswered.Add(
                    $"{axis.Name}, read at {string.Join(", ", sites)}");
            }
        }

        Assert.True(
            unanswered.Count == 0,
            "This project derives an axis from an enum it declares itself, and nothing says "
                + "where the membership comes from:\n  " + string.Join("\n  ", unanswered)
                + "\nPut [AxisClosedAgainst(owner, test)] on the enum and write the test that "
                + "crosses it against that owner, or put [AxisWithNoOwner(reason)] on it and say "
                + "why nothing outside this assembly answers the question.");
    }

    /// <summary>
    /// An axis claiming an owner names a test that exists and an owner that is
    /// not this assembly.
    /// </summary>
    /// <remarks>
    /// A row naming a test which does not exist pins nothing, which is the cost
    /// <c>WorkflowCrashDumpTests.EveryPinnedRowNamesTestsThatExist</c> already
    /// pays one altitude up. What no gate here re-takes is whether the named
    /// test actually crosses the named owner — the same limit
    /// <see cref="WorkflowReaderSurface"/> states about a pinned row, and it
    /// carries over unchanged.
    /// </remarks>
    [Fact]
    public void EveryAxisClosedAgainstAnOwner_NamesATestThatExists()
    {
        var methods = typeof(EnumAxisOwnershipTests).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        var broken = new List<string>();

        foreach (var axis in AttributedEnums<AxisClosedAgainstAttribute>())
        {
            var closed = axis.GetCustomAttribute<AxisClosedAgainstAttribute>()!;

            if (!methods.Contains(closed.Test))
                broken.Add($"{axis.Name} names the test '{closed.Test}', which this assembly does not declare");

            if (Namespaces().Any(space =>
                    closed.Owner.StartsWith(space + ".", StringComparison.Ordinal)))
                broken.Add($"{axis.Name} names '{closed.Owner}' as its owner, which is inside this assembly");

            if (string.IsNullOrWhiteSpace(closed.Owner))
                broken.Add($"{axis.Name} names no owner");
        }

        Assert.True(broken.Count == 0, string.Join("\n  ", broken));
    }

    /// <summary>
    /// An axis stated to have no owner says why, in words.
    /// </summary>
    [Fact]
    public void EveryStatedUnownedAxis_GivesAReason()
    {
        var silent = AttributedEnums<AxisWithNoOwnerAttribute>()
            .Where(axis => string.IsNullOrWhiteSpace(
                axis.GetCustomAttribute<AxisWithNoOwnerAttribute>()!.Reason))
            .Select(axis => axis.Name)
            .ToList();

        Assert.True(
            silent.Count == 0,
            "These enums claim no owner and give no reason: " + string.Join(", ", silent));
    }

    /// <summary>
    /// Neither answer may be written on an enum nothing reads.
    /// </summary>
    /// <remarks>
    /// An answer on an unread enum is an exemption granted in advance. It also
    /// ages silently: the reason stands while the site that needed it is
    /// deleted, and the next reader takes it for a live claim.
    /// <para>
    /// <b>Asking for an answer and retiring one are conservative in opposite
    /// directions, and one population cannot serve both.</b> Asking may
    /// over-approximate: an enum a method names is one somebody should answer
    /// for even where this site is not what reads it. Retiring may not: a token
    /// loaded for an unrelated reason then holds a dead answer open.
    /// </para>
    /// <para>
    /// <b>Both directions are not available here, and that is measured rather
    /// than assumed.</b> The two shapes are indistinguishable in IL: a method
    /// that loads one enum token and reads a member set off a <c>Type</c> the
    /// reading cannot trace is the same instructions whether the token is what
    /// the call reads or something else in the method. So the choice is which
    /// failure to take, not whether to take one. This rule reads EVERY site,
    /// which takes the ageing — because the other direction makes
    /// <c>var t = typeof(X); t.GetEnumNames();</c> unsatisfiable: the demand
    /// requires an answer and the retirement calls the same answer idle, with no
    /// annotation in between. <b>A gate that reds on legal code with no way out
    /// is the one the next person weakens; a stale attribute is visible at the
    /// declaration, where a reader meets it.</b>
    /// </para>
    /// <para>
    /// <b>What bounds the ageing.</b> A token keeps an answer alive only where
    /// its method also reads some enum's member set off a <c>Type</c> — a
    /// <c>typeof</c> anywhere else names nothing and retires as usual. So the
    /// residue is an axis mentioned in a method that genuinely reads a member
    /// set it cannot trace, not any mention anywhere.
    /// <see cref="LocalTypeAxisFixture"/> is the case that holds the direction
    /// taken.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryAnsweredAxis_IsOneASiteActuallyReads()
    {
        var read = AxesDeclaredHere()
            .Select(entry => entry.Axis.Name)
            .ToHashSet(StringComparer.Ordinal);

        var idle = AttributedEnums<AxisWithNoOwnerAttribute>()
            .Concat(AttributedEnums<AxisClosedAgainstAttribute>())
            .Select(axis => axis.Name)
            .Distinct(StringComparer.Ordinal)
            .Where(name => !read.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            idle.Count == 0,
            "These enums answer for an axis nothing in this project derives: "
                + string.Join(", ", idle)
                + ". Remove the attribute, or restore the site that needed it.");
    }

    /// <summary>
    /// An axis stated to have no owner must not be a copy of one that does.
    /// </summary>
    /// <remarks>
    /// This is the half of the reason a machine can re-take. "Nothing owns
    /// these values" is judgement everywhere except here: if some enum outside
    /// this assembly spells the same member names, an owner exists and the
    /// stated reason is false. The comparison is over the whole member-name set
    /// and both directions, so a subset — an axis that covers part of an
    /// owner's vocabulary on purpose — is not caught, and is not claimed to be.
    /// </remarks>
    [Fact]
    public void NoStatedUnownedAxis_MirrorsAnEnumOutsideThisAssembly()
    {
        var outside = EnumAxisSurface.ReferencedEnums();

        // `NotEmpty` cannot tell "reaches the framework" from "reaches only
        // this repository", which is the state this rule was in before the
        // population was widened — so the fix reverted with nothing red.
        // DateTimeKind is the pin because no reference assembly DECLARES it:
        // only a population read from the implementation files beside the tests
        // holds it, which is what separates that population from the emitted
        // assembly's own reference list.
        Assert.Contains(outside, entry => entry.Name == "System.DateTimeKind");

        var mirrors = new List<string>();

        foreach (var axis in AttributedEnums<AxisWithNoOwnerAttribute>())
        {
            var members = axis.GetEnumNames().ToHashSet(StringComparer.Ordinal);

            foreach (var (other, theirs) in outside)
            {
                if (members.SetEquals(theirs))
                    mirrors.Add($"{axis.Name} spells the same members as {other}");
            }
        }

        Assert.True(
            mirrors.Count == 0,
            "An axis stated to have no owner is a copy of one that does:\n  "
                + string.Join("\n  ", mirrors)
                + "\nCross the axis against that type with [AxisClosedAgainst] instead.");
    }

    /// <summary>
    /// Every static member of <c>System.Enum</c> is classified, and every one
    /// that hands back an array is classified as reading the member set.
    /// </summary>
    /// <remarks>
    /// The table's population is the BCL's, not a list of the spellings
    /// somebody thought of. The <c>Read</c> half is derived too: a member whose
    /// return type is an array hands back the whole set, whatever it is called,
    /// so <c>GetValuesAsUnderlyingType</c> could not have been forgotten and
    /// the next such spelling cannot be either.
    /// </remarks>
    [Fact]
    public void EveryStaticMemberOfEnum_IsClassified()
    {
        var statics = typeof(Enum)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .ToList();

        Assert.NotEmpty(statics);

        var unclassified = statics
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .Where(name => !EnumAxisSurface.RecognizedEnumMembers.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unclassified.Count == 0,
            "System.Enum declares static member(s) EnumAxisSurface.RecognizedEnumMembers does not "
                + "answer: " + string.Join(", ", unclassified)
                + ". Say whether each hands back the member set.");

        var understated = statics
            .Where(method => HandsBackTheSet(method))
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .Where(name => !EnumAxisSurface.RecognizedEnumMembers[name].ReadsTheMemberSet)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            understated.Count == 0,
            "These members hand back an array of the enum's members and are marked as not "
                + "reading the set: " + string.Join(", ", understated));

        var overstated = EnumAxisSurface.RecognizedEnumMembers
            .Where(entry => entry.Value.ReadsTheMemberSet)
            .Select(entry => entry.Key)
            .Where(name => !statics.Any(method =>
                string.Equals(method.Name, name, StringComparison.Ordinal) && HandsBackTheSet(method)))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            overstated.Count == 0,
            "These members are marked as reading the member set and no overload of them hands "
                + "back an array: " + string.Join(", ", overstated));
    }

    /// <summary>
    /// Whether a member of <c>System.Enum</c> hands back the whole member set.
    /// </summary>
    /// <remarks>
    /// A bare <c>Array</c> counts, not only a typed array. The non-generic
    /// overloads return <c>Array</c>, and <c>GetValuesAsUnderlyingType</c>
    /// returns it under both — so an <c>IsArray</c> test alone reports the
    /// third spelling as reading nothing, which is the case this predicate was
    /// written wrong for and corrected by.
    /// </remarks>
    private static bool HandsBackTheSet(MethodInfo method) =>
        method.ReturnType.IsArray || method.ReturnType == typeof(Array);

    /// <summary>
    /// Every classified member says what it does, and no two categories share a
    /// spelling.
    /// </summary>
    [Fact]
    public void EveryClassifiedMember_GivesAReason()
    {
        var silent = EnumAxisSurface.RecognizedEnumMembers
            .Concat(EnumAxisSurface.RecognizedTypeMembers)
            .Where(entry => string.IsNullOrWhiteSpace(entry.Value.Reason))
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(silent.Count == 0, "Unreasoned member(s): " + string.Join(", ", silent));

        var declared = typeof(Enum)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance
                | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        var stale = EnumAxisSurface.RecognizedEnumMembers.Keys
            .Where(name => !declared.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "These entries name a member System.Enum does not declare: " + string.Join(", ", stale));
    }

    /// <summary>
    /// The turnstile. Two empty lists compare equal, and every assertion above
    /// passes over a reading that classified nothing.
    /// </summary>
    /// <remarks>
    /// Both answers must be reached, not just one: a reading that named only
    /// outside enums would leave the whole gate vacuous while looking busy, and
    /// a reading that named only its own would mean the outside arm had stopped
    /// resolving.
    /// </remarks>
    [Fact]
    public void TheReading_ReachesBothAnswers()
    {
        var sites = EnumAxisSurface.Sites();

        Assert.NotEmpty(sites);

        var readingTheSet = sites.Where(site => site.Refusal is null).ToList();
        Assert.NotEmpty(readingTheSet);

        Assert.Contains(readingTheSet, site => site.Ownership == AxisOwnership.DeclaredHere);
        Assert.Contains(readingTheSet, site => site.Ownership == AxisOwnership.Outside);
        Assert.Contains(sites, site => site.Ownership == AxisOwnership.RuntimeChosen);
    }

    /// <summary>
    /// Both answers are in use.
    /// </summary>
    /// <remarks>
    /// <b>Without this the gate degrades into an inventory in silence.</b>
    /// Every other assertion here is satisfied by an assembly where nothing is
    /// crossed against an owner and everything says nothing owns it — the gate
    /// having stopped asking the question it exists to ask, reported as green.
    /// So at least one axis must be genuinely crossed, and at least one must
    /// state that nothing owns it.
    /// <para>
    /// That every axis carries EXACTLY ONE answer is
    /// <see cref="EveryAxisThisAssemblyDeclares_IsOwnedOrStatedUnowned"/>'s,
    /// which has a branch for an axis carrying both and a branch for one
    /// carrying neither. A count of the two sets cannot say it: one axis
    /// answered twice cancels one answered not at all, and the sum is equal
    /// either way. Nothing here states how many axes there are — the failure
    /// enumerates them, so a reader is handed the census rather than a number
    /// somebody typed.
    /// </para>
    /// </remarks>
    [Fact]
    public void BothAnswers_AreInUse()
    {
        var axes = AxesDeclaredHere().Select(entry => entry.Axis).ToList();

        var closed = axes.Where(axis => axis.GetCustomAttribute<AxisClosedAgainstAttribute>() is not null)
            .Select(axis => axis.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();
        var unowned = axes.Where(axis => axis.GetCustomAttribute<AxisWithNoOwnerAttribute>() is not null)
            .Select(axis => axis.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();

        Assert.True(
            closed.Count > 0,
            "No axis this project derives is crossed against an owner outside this assembly, so "
                + "every one of them says nothing owns it and this gate has become an inventory "
                + "that cannot fail for its own reason. Axes read: "
                + string.Join(", ", axes.Select(axis => axis.Name)));

        Assert.True(
            unowned.Count > 0,
            "Every axis claims an owner, so the reason half of this gate is unexercised and a "
                + "wrong claim there would be reported by nothing.");
    }

    /// <summary>
    /// No instance member of <c>System.Enum</c> hands back a member set.
    /// </summary>
    /// <remarks>
    /// The reading answers <c>Enum</c>'s STATIC members and passes over its
    /// instance ones, because an instance member is reached through one value
    /// and answers about that value. That is a claim about the BCL, so it is
    /// taken from the BCL rather than written down: an instance member whose
    /// return type is an array would be a third route into a member set, and it
    /// would fail here.
    /// </remarks>
    [Fact]
    public void EveryInstanceMemberOfEnum_ReadsOneValue()
    {
        var instance = typeof(Enum)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .ToList();

        Assert.NotEmpty(instance);

        var setReturning = instance
            .Where(HandsBackTheSet)
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            setReturning.Count == 0,
            "System.Enum declares instance member(s) that hand back a set: "
                + string.Join(", ", setReturning)
                + ". The reading passes over instance members, so this is a route into a member "
                + "set that nothing answers for.");
    }

    /// <summary>
    /// Every member of <c>System.Type</c> that names an enum is classified.
    /// </summary>
    /// <remarks>
    /// The second route into an enum's member set, bounded the same way the
    /// first is: the population is the BCL's, not a list of the spellings
    /// somebody thought of, so a member .NET adds fails here instead of passing
    /// through. The bound is the naming — a member of <c>Type</c> without
    /// <c>Enum</c> in its name reads fields, members or names, and is not a
    /// route to an enum's members.
    /// <para>
    /// <b>No exclusion beside that one, and an accessor is the reason there is
    /// none.</b> A property is called through its getter, so a reading of IL
    /// meets <c>get_IsEnum</c>; excusing the special-name members instead would
    /// be a bound accepted because nothing in this tree needs it, which is the
    /// shape this gate exists to refuse. Answering the getter costs one row and
    /// leaves the population whole.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryTypeMemberNamingAnEnum_IsClassified()
    {
        var naming = typeof(Type)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name.Contains(EnumAxisSurface.EnumMarker, StringComparison.Ordinal))
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(naming);

        var unclassified = naming
            .Where(name => !EnumAxisSurface.RecognizedTypeMembers.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unclassified.Count == 0,
            "System.Type declares member(s) naming an enum that "
                + "EnumAxisSurface.RecognizedTypeMembers does not answer: "
                + string.Join(", ", unclassified)
                + ". Say whether each hands back the member set.");

        var stale = EnumAxisSurface.RecognizedTypeMembers.Keys
            .Where(name => !naming.Contains(name, StringComparer.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "These entries name a member System.Type does not declare: " + string.Join(", ", stale));

        // The DISPOSITION half, which the twin table over `System.Enum` also
        // carries: deriving membership both ways while what each entry SAYS
        // stays a hand-written column lets `GetEnumValues` turn from Reads to
        // Ignores, removing every `typeof(X).GetEnumValues()` site with every
        // assertion green.
        var members = typeof(Type)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name.Contains(EnumAxisSurface.EnumMarker, StringComparison.Ordinal))
            .ToList();

        var understated = members
            .Where(HandsBackTheSet)
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .Where(name => !EnumAxisSurface.RecognizedTypeMembers[name].ReadsTheMemberSet)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            understated.Count == 0,
            "These members hand back the enum's whole member set and are marked as not reading "
                + "it: " + string.Join(", ", understated));

        var overstated = EnumAxisSurface.RecognizedTypeMembers
            .Where(entry => entry.Value.ReadsTheMemberSet)
            .Select(entry => entry.Key)
            .Where(name => !members.Any(method =>
                string.Equals(method.Name, name, StringComparison.Ordinal) && HandsBackTheSet(method)))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            overstated.Count == 0,
            "These members are marked as reading the member set and no overload of them hands "
                + "back one: " + string.Join(", ", overstated));
    }

    /// <summary>
    /// Both routes into a member set are exercised by this project.
    /// </summary>
    /// <remarks>
    /// A route nothing takes is a table nothing reads. This project takes both:
    /// the static <c>Enum</c> members drive its grids, and the mirror rule below
    /// reads an enum's names off a <c>Type</c> it found by reflection.
    /// </remarks>
    [Fact]
    public void BothRoutesIntoAMemberSet_AreTaken()
    {
        var sites = EnumAxisSurface.Sites();

        Assert.Contains(sites, site => EnumAxisSurface.RecognizedEnumMembers.ContainsKey(site.Member));
        Assert.Contains(sites, site => EnumAxisSurface.RecognizedTypeMembers.ContainsKey(site.Member));
    }

    /// <summary>
    /// The walk reaches every kind of body an axis can be read from.
    /// </summary>
    /// <remarks>
    /// <b>The one claim this gate makes that nothing in this repository can
    /// hold.</b> The walk is over every type the assembly declares and every
    /// method and constructor each one declares — which reaches a lambda's
    /// display class, an iterator's and an async method's state machines, and an
    /// ordinary nested type, because <c>GetTypes()</c> hands those back flat.
    /// Every axis this project actually reads sits in an ordinary top-level
    /// body, so narrowing the walk to skip compiler-generated types, or nested
    /// ones, leaves every other assertion here green. A boundary whose only
    /// evidence is that the residual over the tree it governs comes out empty is
    /// the defect this gate exists to refuse, wearing the gate's own clothes.
    /// <para>
    /// So the fixture comes from OUTSIDE that tree.
    /// <see cref="EnumAxisSurface.Reading"/> compiles and loads a snippet
    /// declaring one axis per body kind, read once each, and both sides are
    /// derived: the expected axes are the enums that assembly declares, and the
    /// found axes are what the walk reported over it. An axis added to the
    /// snippet and not read fails here, and so does a body kind the walk stops
    /// reaching.
    /// </para>
    /// <para>
    /// <b>Two criteria admit a member here, and nothing else does.</b> Two are
    /// weaker than one unless both are bounded, so both are stated and every
    /// member is placed against one of them. A shape added by reflex costs a
    /// fixture member somebody maintains for no property; one dropped by reflex
    /// takes a route with it.
    /// </para>
    /// <para>
    /// <b>One — a narrowing it alone would catch is an edit somebody could
    /// plausibly make.</b> The OPERATOR: a filter over the runtime's special-name
    /// marking is a likely narrowing, and most special-named members have a
    /// non-special twin that survives one — a property is reached through the
    /// property beside its accessors, a type initialiser through the constructor
    /// list — where an operator is only ever the special-named method. The
    /// GENERIC METHOD: <c>Resolve</c> and <c>ResolveType</c> already carry a
    /// generic context and swallow the failure to resolve one, so skipping a
    /// method that still has type parameters is an edit with a motive. Each
    /// takes its narrowing alone, measured rather than assumed: without them,
    /// both narrowings are green.
    /// </para>
    /// <para>
    /// <b>Two — it is the compiled form of an ordinary source construct whose
    /// body is not the member a reader would name.</b> That bound is what keeps
    /// this criterion from admitting anything: a lambda compiles into a display
    /// class, an iterator and an async method into a state machine's
    /// <c>MoveNext</c>, a FIELD INITIALISER into a constructor, a nested type's
    /// method into a type of its own. Each is a place an axis is ordinarily
    /// read and none of them is where the source appears to put it. The static
    /// and instance field initialisers are both here for that: nothing rules out
    /// <c>private readonly int _n = Enum.GetValues&lt;X&gt;().Length;</c>, and its
    /// call lives in <c>.ctor</c>.
    /// </para>
    /// <para>
    /// The plain method is in neither and is the control: its source form IS its
    /// compiled form, so a walk that has stopped entirely is distinguishable
    /// from one that has stopped reaching a kind.
    /// </para>
    /// <para>
    /// <b>The fixture is not belt-and-braces.</b> This assembly reads all
    /// twenty-one of its member sets from ordinary named methods — no lambda, no
    /// state machine, no constructor of either kind, no operator — so every
    /// criterion-two route and both criterion-one members are held HERE and
    /// nowhere else.
    /// </para>
    /// <para>
    /// A type nested two levels deep is NOT here: the walk is FLAT — every type
    /// the assembly declares, nested or not, in one enumeration — so there is no
    /// depth to narrow and a second level exercises nothing the first does not.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheWalk_ReachesEveryBodyKindAnAxisCanBeReadFrom()
    {
        var (assembly, sites) = EnumAxisSurface.Reading(("BodyKinds.cs", """
            namespace Zz;

            internal enum ViaOrdinaryBody { Alpha }

            internal enum ViaStaticConstructor { Alpha }

            internal enum ViaLambda { Alpha }

            internal enum ViaIterator { Alpha }

            internal enum ViaAsync { Alpha }

            internal enum ViaNestedType { Alpha }

            internal enum ViaOperator { Alpha }

            internal enum ViaGenericMethod { Alpha }

            internal enum ViaInstanceFieldInitialiser { Alpha }

            internal sealed class Holder
            {
                private readonly int _count =
                    System.Enum.GetValues<ViaInstanceFieldInitialiser>().Length;

                internal int Count => _count;
            }

            internal sealed class Operand
            {
                public static int operator +(Operand left, Operand right) =>
                    System.Enum.GetValues<ViaOperator>().Length;
            }

            internal static class Bodies
            {
                internal static readonly int Held =
                    System.Enum.GetValues<ViaStaticConstructor>().Length;

                internal static int Ordinary() => System.Enum.GetValues<ViaOrdinaryBody>().Length;

                internal static int Lambda()
                {
                    System.Func<int> read = () => System.Enum.GetValues<ViaLambda>().Length;

                    return read();
                }

                internal static System.Collections.Generic.IEnumerable<int> Iterator()
                {
                    yield return System.Enum.GetValues<ViaIterator>().Length;
                }

                internal static async System.Threading.Tasks.Task<int> Async()
                {
                    await System.Threading.Tasks.Task.Yield();

                    return System.Enum.GetValues<ViaAsync>().Length;
                }

                internal static int Generic<TValue>() =>
                    System.Enum.GetValues<ViaGenericMethod>().Length;

                internal sealed class Nested
                {
                    internal static int Read() => System.Enum.GetValues<ViaNestedType>().Length;
                }
            }
            """));

        var declared = assembly.GetTypes()
            .Where(type => type.IsEnum)
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(declared);

        var found = sites
            .Where(site => site.Ownership == AxisOwnership.DeclaredHere)
            .Select(site => site.Axis!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            declared.SequenceEqual(found, StringComparer.Ordinal),
            "The walk did not reach every body this fixture reads an axis from.\n"
                + "declared: " + string.Join(", ", declared) + "\n"
                + "found:    " + string.Join(", ", found)
                + "\nEach axis above is read from a different kind of body — a static "
                + "constructor, a lambda's display class, an iterator's and an async method's "
                + "state machines, an ordinary nested type, an instance field initialiser, an "
                + "operator, a generic method, and a plain method. An "
                + "axis missing from the second list is a body the walk stopped visiting, and "
                + "every call inside that kind of body is outside the population.");
    }

    /// <summary>
    /// A <c>typeof</c> written at the call names that type and nothing else.
    /// </summary>
    /// <remarks>
    /// The precise half. The two instructions before the call are the whole
    /// evidence, so a second enum named elsewhere in the same method cannot
    /// reach this site's answer.
    /// </remarks>
    [Fact]
    public void ATypeOfAtTheSite_NamesThatTypeAlone()
    {
        var sites = EnumAxisSurface.Of(("AtTheSite.cs", """
            namespace Zz;

            internal enum ReadHere { Alpha, Beta }

            internal enum NamedButNotRead { Gamma }

            internal static class Reader
            {
                public static int Count()
                {
                    var other = typeof(NamedButNotRead);
                    _ = other;
                    return typeof(ReadHere).GetEnumNames().Length;
                }
            }
            """));

        var site = Assert.Single(sites);

        Assert.Equal(AxisOwnership.DeclaredHere, site.Ownership);
        Assert.Equal("ReadHere", site.Axis);
    }

    /// <summary>
    /// A token the method names is asked for, and the site it did not come from
    /// still says its own type was chosen while the program ran.
    /// </summary>
    /// <remarks>
    /// <b>Both halves.</b> Answering a site WITH a token the method happens to
    /// load would replace the residue with a guess: here two sites read two
    /// different types and the method loads one token, so under that rule both
    /// sites would claim the token and the axis the second site actually reads
    /// would be named nowhere — credited in silence, and absent from the residue
    /// it belongs to.
    /// <para>
    /// So the token is asked for BESIDE the site's own answer rather than
    /// instead of it. <c>Decoy</c> raises an answer somebody must write, and
    /// both sites report that what they read was chosen while the program ran,
    /// which is where <c>Hidden</c> honestly sits.
    /// </para>
    /// </remarks>
    [Fact]
    public void ATokenTheMethodNames_IsAskedForBesideTheSitesOwnAnswer()
    {
        var sites = EnumAxisSurface.Of(("Decoy.cs", """
            namespace Zz;

            internal enum Decoy { Alpha }

            internal enum Hidden { Beta }

            internal static class Reader
            {
                public static readonly System.Type Elsewhere = typeof(Hidden);

                public static int Count()
                {
                    var decoy = typeof(Decoy);
                    _ = decoy.GetEnumNames();
                    return Elsewhere.GetEnumNames().Length;
                }
            }
            """));

        Assert.Contains(sites, site =>
            site.Ownership == AxisOwnership.DeclaredHere && site.Axis == "Decoy");

        Assert.Equal(2, sites.Count(site => site.Ownership == AxisOwnership.RuntimeChosen));

        Assert.DoesNotContain(sites, site => site.Axis == "Hidden");
    }

    /// <summary>
    /// A local must BE a <c>typeof</c>, not merely contain one.
    /// </summary>
    /// <remarks>
    /// <c>typeof(X).Assembly.GetType(…)</c> names the assembly anchor and not
    /// the type actually read, so taking the single <c>typeof</c> anywhere in
    /// the initializer answers about the wrong type. This project holds the
    /// shape once — <c>OperandTypeGridTests</c> reaches a nested type that way —
    /// and it is the runtime-chosen residue the surface states, so the answer
    /// asserted here is that there is no answer.
    /// </remarks>
    [Fact]
    public void ALocalThatMerelyContainsATypeOf_NamesNoAxis()
    {
        var sites = EnumAxisSurface.Of(("AssemblyAnchor.cs", """
            namespace Zz;

            internal enum AnchoredAxis { Alpha }

            internal static class Reader
            {
                public static int Count()
                {
                    var axis = typeof(Reader).Assembly.GetType("Zz.AnchoredAxis")!;
                    return axis.GetEnumNames().Length;
                }
            }
            """));

        var site = Assert.Single(sites);

        Assert.Equal(AxisOwnership.RuntimeChosen, site.Ownership);
        Assert.Null(site.Axis);
    }

    /// <summary>
    /// Every axis a site reads that this assembly also declares, with the sites
    /// that read it.
    /// </summary>
    private static List<(Type Axis, List<string> Sites)> AxesDeclaredHere()
    {
        var declared = EnumAxisSurface.DeclaredEnums();

        return EnumAxisSurface.Sites()
            .Where(site => site.Ownership == AxisOwnership.DeclaredHere)
            .GroupBy(site => site.Axis!, StringComparer.Ordinal)
            .Select(group => (
                Axis: declared[group.Key].Single(),
                Sites: group.Select(site => site.Where).ToList()))
            .OrderBy(entry => entry.Axis.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static List<Type> AttributedEnums<TAttribute>()
        where TAttribute : Attribute =>
        typeof(EnumAxisOwnershipTests).Assembly.GetTypes()
            .Where(type => type.IsEnum && type.GetCustomAttribute<TAttribute>() is not null)
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>The namespaces this assembly declares types in.</summary>
    private static List<string> Namespaces() =>
        typeof(EnumAxisOwnershipTests).Assembly.GetTypes()
            .Select(type => type.Namespace)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
}
