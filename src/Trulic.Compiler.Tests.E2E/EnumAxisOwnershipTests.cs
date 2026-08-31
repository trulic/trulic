using System.Reflection;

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
/// <see cref="EnumAxisSurface.Sites"/>, over the files this project compiles
/// rather than a list of files. Its member vocabulary is closed against
/// <c>System.Enum</c> itself by
/// <see cref="EveryStaticMemberOfEnum_IsClassified"/>, so a spelling the BCL
/// adds fails here instead of passing through. And
/// <see cref="TheReading_ReachesBothAnswers"/> is the turnstile: two empty lists
/// compare equal, and a reading that classified nothing would otherwise pass
/// every assertion below.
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
/// a change to <see cref="EnumAxisSurface.ProjectFiles"/> and nothing else.
/// Nor does it judge a stated reason: that half is prose, and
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
            .Select(site => $"{site.File}:{site.Line} — {site.Refusal}\n    {site.Argument}")
            .ToList();

        Assert.True(
            refused.Count == 0,
            "This project asks an enum for its member set at site(s) this reading cannot "
                + "classify:\n  " + string.Join("\n  ", refused)
                + "\nEither write the call in a shape the reading names — a type argument, a "
                + "`typeof`, or a local built from exactly one `typeof` — or answer the member "
                + "in EnumAxisSurface.RecognizedMembers.");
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

            if (closed.Owner.StartsWith(EnumAxisSurface.OwnNamespace, StringComparison.Ordinal))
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
    /// </remarks>
    [Fact]
    public void EveryAnsweredAxis_IsOneASiteActuallyReads()
    {
        var read = AxesDeclaredHere().Select(entry => entry.Axis.Name).ToHashSet(StringComparer.Ordinal);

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
        var outside = ReferencedEnums()
            .Select(type => (type, members: type.GetEnumNames().ToHashSet(StringComparer.Ordinal)))
            .ToList();

        Assert.NotEmpty(outside);

        var mirrors = new List<string>();

        foreach (var axis in AttributedEnums<AxisWithNoOwnerAttribute>())
        {
            var members = axis.GetEnumNames().ToHashSet(StringComparer.Ordinal);

            foreach (var (other, theirs) in outside)
            {
                if (members.SetEquals(theirs))
                    mirrors.Add($"{axis.Name} spells the same members as {other.FullName}");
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
            .Where(name => !EnumAxisSurface.RecognizedMembers.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unclassified.Count == 0,
            "System.Enum declares static member(s) EnumAxisSurface.RecognizedMembers does not "
                + "answer: " + string.Join(", ", unclassified)
                + ". Say whether each hands back the member set.");

        var understated = statics
            .Where(method => HandsBackTheSet(method))
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .Where(name => !EnumAxisSurface.RecognizedMembers[name].ReadsTheMemberSet)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            understated.Count == 0,
            "These members hand back an array of the enum's members and are marked as not "
                + "reading the set: " + string.Join(", ", understated));

        var overstated = EnumAxisSurface.RecognizedMembers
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
        var silent = EnumAxisSurface.RecognizedMembers
            .Where(entry => string.IsNullOrWhiteSpace(entry.Value.Reason))
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(silent.Count == 0, "Unreasoned member(s): " + string.Join(", ", silent));

        var declared = typeof(Enum)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance
                | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        var stale = EnumAxisSurface.RecognizedMembers.Keys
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

        Assert.NotEmpty(EnumAxisSurface.ProjectFiles());
        Assert.NotEmpty(sites);

        var readingTheSet = sites.Where(site => site.Refusal is null).ToList();
        Assert.NotEmpty(readingTheSet);

        Assert.Contains(readingTheSet, site => site.Axis is not null);
        Assert.Contains(readingTheSet, site => site.Axis is null);
    }

    /// <summary>
    /// Both answers are in use, and between them they account for every axis.
    /// </summary>
    /// <remarks>
    /// <b>Without the first half this gate degrades into an inventory in
    /// silence.</b> Every assertion above is satisfied by an assembly where
    /// nothing is crossed against an owner and everything says nothing owns it
    /// — which is the gate having stopped asking the question it exists to ask,
    /// reported as green. So at least one axis must be genuinely crossed.
    /// <para>
    /// The second half is arithmetic over the two derived sets rather than a
    /// count written down beside them. It says the answers PARTITION the axes:
    /// an axis in neither and an axis in both are each named elsewhere, and
    /// summing here is what makes those two halves impossible to satisfy from
    /// one side. Nothing in this file states how many axes there are — the
    /// failure message enumerates them, so a reader is handed the census rather
    /// than a number somebody typed.
    /// </para>
    /// </remarks>
    [Fact]
    public void BothAnswers_AreInUse_AndPartitionTheAxes()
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

        Assert.True(
            closed.Count + unowned.Count == axes.Count,
            "The two answers do not partition the axes this project derives.\n"
                + "crossed against an owner: " + string.Join(", ", closed) + "\n"
                + "stated to have none:      " + string.Join(", ", unowned) + "\n"
                + "read by a site:           "
                + string.Join(", ", axes.Select(axis => axis.Name).OrderBy(n => n, StringComparer.Ordinal)));
    }

    /// <summary>
    /// Every axis a site reads that this assembly also declares, with the sites
    /// that read it.
    /// </summary>
    private static List<(Type Axis, List<string> Sites)> AxesDeclaredHere()
    {
        var declared = EnumAxisSurface.DeclaredEnums();

        return EnumAxisSurface.Sites()
            .Where(site => site.Axis is not null)
            .GroupBy(site => site.Axis!, StringComparer.Ordinal)
            .Select(group => (
                Axis: declared[group.Key].Single(),
                Sites: group.Select(site => $"{site.File}:{site.Line}").ToList()))
            .OrderBy(entry => entry.Axis.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static List<Type> AttributedEnums<TAttribute>()
        where TAttribute : Attribute =>
        typeof(EnumAxisOwnershipTests).Assembly.GetTypes()
            .Where(type => type.IsEnum && type.GetCustomAttribute<TAttribute>() is not null)
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every enum reachable from the assemblies this project references, which
    /// is the population an axis could have an owner in.
    /// </summary>
    private static List<Type> ReferencedEnums() =>
        typeof(EnumAxisOwnershipTests).Assembly.GetReferencedAssemblies()
            .Where(name => name.Name?.StartsWith("Trulic", StringComparison.Ordinal) == true)
            .Select(Assembly.Load)
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsEnum)
            .ToList();
}
