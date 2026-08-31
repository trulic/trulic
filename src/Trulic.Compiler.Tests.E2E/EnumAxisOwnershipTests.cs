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
            .Select(site => $"{site.File}:{site.Line} — {site.Refusal}\n    {site.Call}")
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
        var outside = EnumAxisSurface.ReferencedEnums();

        // `NotEmpty` cannot tell "reaches the framework" from "reaches only
        // this repository", which is the state this rule was in before the
        // population was widened — so the fix reverted with nothing red.
        // DateTimeKind is the pin because it is the enum this project already
        // crosses as an axis, and because System.Runtime declares it nowhere:
        // reaching it at all means the reference closure was resolved rather
        // than the emitted assembly's own reference list read back.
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

        Assert.NotEmpty(EnumAxisSurface.ProjectFiles());
        Assert.NotEmpty(sites);

        var readingTheSet = sites.Where(site => site.Refusal is null).ToList();
        Assert.NotEmpty(readingTheSet);

        Assert.Contains(readingTheSet, site => site.Ownership == AxisOwnership.DeclaredHere);
        Assert.Contains(readingTheSet, site => site.Ownership == AxisOwnership.Outside);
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
    /// This project's sources bind, so the reading saw every call the project
    /// makes.
    /// </summary>
    /// <remarks>
    /// The reading resolves symbols. A source that does not bind yields no
    /// symbol, and a call that yields no symbol is not in the population — so a
    /// compilation that has stopped resolving would empty this gate while every
    /// assertion above went on passing. Asserted here rather than assumed.
    /// </remarks>
    [Fact]
    public void TheProjectsSources_Bind()
    {
        var errors = EnumAxisSurface.BindingErrors();

        Assert.True(
            errors.Count == 0,
            "The reading compiled this project's sources and they did not bind, so every call "
                + "below an unresolved name is invisible to it:\n  "
                + string.Join("\n  ", errors.Take(20)));
    }

    /// <summary>
    /// Everything the built assembly declares is something the reading parsed.
    /// </summary>
    /// <remarks>
    /// <b>Binding is not completeness, and the population is held against
    /// both.</b> Sources that bind say the reading understood what it read; they
    /// say nothing about whether it read everything. A file left out of the file
    /// set, an exclusion route that moved, or a symbol the reading does not
    /// define, each removes calls from the population while every other
    /// assertion stays green — the declaration is compiled, its own tests run
    /// against it, and no gate has an opinion.
    /// <para>
    /// So the reading is crossed against what the compiler actually produced.
    /// The assembly is the owner: it is the artifact the project ships and the
    /// one the tests run against, and nothing derived from the reading narrows
    /// it. Both exclusions are properties of the assembly alone — what the
    /// compiler synthesized, by the runtime's own marking, and what sits outside
    /// every namespace, which is where a test host puts the entry point it
    /// injects and the compiler puts its anonymous types and implementation
    /// details. The second is sound only while this project's own sources
    /// declare nothing there, which is asked of the reading here rather than
    /// assumed.
    /// </para>
    /// <para>
    /// <b>The crossing is over MEMBERS, because that is the granularity a loss
    /// has.</b> A symbol the reading does not define takes a method far more
    /// often than a whole type, and a crossing over type names cannot see that:
    /// both sides name the containing type and agree.
    /// <see cref="BuildSymbolFixture"/> is the standing case, so
    /// <see cref="EnumAxisSurface.Symbols"/> is held against the symbols the
    /// compiler used rather than trusted.
    /// </para>
    /// </remarks>
    [Fact]
    public void EverythingTheAssemblyDeclares_IsInTheReading()
    {
        var types = EnumAxisSurface.TypesTheReadingSees();
        var members = EnumAxisSurface.MembersTheReadingSees();

        Assert.NotEmpty(types);
        Assert.NotEmpty(members);

        var outsideANamespace = EnumAxisSurface.TypesTheReadingSeesOutsideANamespace();

        Assert.True(
            outsideANamespace.Count == 0,
            "The reading's own sources declare type(s) outside every namespace: "
                + string.Join(", ", outsideANamespace)
                + ".\nThe crossing below drops the assembly's namespace-less types, because that "
                + "is where a test host injects its entry point and the compiler puts what it "
                + "synthesizes. With this project declaring one too, that exclusion now hides a "
                + "type of its own.");

        var declared = typeof(EnumAxisOwnershipTests).Assembly.GetTypes()
            .Where(type => type.Namespace is not null)
            .Where(type => !Synthesized(type))
            .ToList();

        var missingTypes = declared
            .Select(Nesting)
            .Where(name => !types.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            missingTypes.Count == 0,
            "The assembly declares type(s) the reading's sources do not: "
                + string.Join(", ", missingTypes)
                + ".\nThe reading is bounded by the files it parses and the symbols it defines, "
                + "and one of those is narrower than what the compiler used — so every call in "
                + "those types is outside the population while their own tests go on passing.");

        var missingMembers = declared
            .SelectMany(type => type
                .GetMembers(BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(member => !Synthesized(member))
                .Select(member => Nesting(type) + "." + Simple(member.Name)))
            .Where(name => !members.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            missingMembers.Count == 0,
            "The assembly declares member(s) the reading's sources do not: "
                + string.Join(", ", missingMembers)
                + ".\nA member goes missing here when the reading reads a narrower source set or "
                + "defines narrower symbols than the compiler did, and every call inside such a "
                + "member is outside the population while the member itself is compiled and its "
                + "own tests run against it.");
    }

    /// <summary>
    /// A type's name under the chain of types it is nested in, with the arity
    /// suffix the runtime spells a generic type with removed.
    /// </summary>
    /// <remarks>
    /// The reading yields the identifier a source writes, which carries no
    /// arity, so leaving it on puts every generic type in the missing set — a
    /// red on unrelated work rather than a hole, and a gate that reds on
    /// unrelated work is one the next person weakens.
    /// </remarks>
    private static string Nesting(Type type)
    {
        var chain = new List<string>();

        for (var current = type; current is not null; current = current.DeclaringType)
        {
            chain.Insert(0, Simple(current.Name));
        }

        return string.Join("+", chain);
    }

    private static string Simple(string name)
    {
        var arity = name.IndexOf('`', StringComparison.Ordinal);

        return arity < 0 ? name : name[..arity];
    }

    /// <summary>
    /// Whether the compiler made this type rather than a source declaring it.
    /// </summary>
    /// <remarks>
    /// The runtime's own marking, followed up the nesting chain: a lambda's
    /// closure carries it, and a type nested inside one does not carry it
    /// itself.
    /// </remarks>
    private static bool Synthesized(Type type)
    {
        for (var current = type; current is not null; current = current.DeclaringType)
        {
            if (current.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the compiler made this member rather than a source declaring it.
    /// </summary>
    /// <remarks>
    /// Two markings, both the runtime's own: the attribute covers backing
    /// fields, closures, state machines and a record's generated members, and
    /// the special-name bit covers what a source declares under another name — a
    /// property's accessors, an operator, a constructor. Chosen by measurement:
    /// with those two the residual over this assembly is empty, so nothing here
    /// is excused by hand.
    /// </remarks>
    private static bool Synthesized(MemberInfo member) =>
        member.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
        || member switch
        {
            MethodBase method => method.IsSpecialName,
            PropertyInfo property => property.IsSpecialName,
            FieldInfo field => field.IsSpecialName,
            EventInfo declared => declared.IsSpecialName,
            Type nested => Synthesized(nested),
            _ => false,
        };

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
    /// route to an enum's members. A property accessor is excluded by the
    /// runtime's own special-name marking rather than by its spelling:
    /// <c>Type.IsEnum</c>'s getter names an enum and answers a Boolean about
    /// the receiver, and no accessor hands back a set.
    /// </remarks>
    [Fact]
    public void EveryTypeMemberNamingAnEnum_IsClassified()
    {
        var naming = typeof(Type)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => !method.IsSpecialName)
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

        // The DISPOSITION half, which the twin table over `System.Enum` has had
        // since it was written and this one did not: membership was derived
        // both ways while what each entry SAYS stayed a hand-written column, so
        // turning `GetEnumValues` from Reads to Ignores removed every
        // `typeof(X).GetEnumValues()` site with every assertion green.
        var members = typeof(Type)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => !method.IsSpecialName)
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
    /// A <c>Type</c>-valued local is followed to its own declaration, not to the
    /// first one in the enclosing body that shares its name.
    /// </summary>
    /// <remarks>
    /// The shape is legal C# and this project does not contain it, so nothing
    /// re-took the fix until the reading could be asked about a source it does
    /// not compile. Two blocks each declare <c>axis</c>; the call is in the
    /// second. Answering from the first credits an assembly outside this one for
    /// a call that reads an axis declared here, and the axis then needs no
    /// answer.
    /// </remarks>
    [Fact]
    public void ATypeValuedLocal_IsFollowedToItsOwnDeclaration()
    {
        var sites = EnumAxisSurface.Of(("SiblingScopes.cs", """
            namespace Zz;

            internal enum SiblingAxis { Alpha, Beta }

            internal static class Reader
            {
                public static int Count()
                {
                    { var axis = typeof(System.DateTimeKind); _ = axis; }
                    { var axis = typeof(SiblingAxis); return axis.GetEnumNames().Length; }
                }
            }
            """));

        var site = Assert.Single(sites);

        Assert.Equal(AxisOwnership.DeclaredHere, site.Ownership);
        Assert.Equal("SiblingAxis", site.Axis);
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

    /// <summary>The namespaces this assembly declares types in.</summary>
    private static List<string> Namespaces() =>
        typeof(EnumAxisOwnershipTests).Assembly.GetTypes()
            .Select(type => type.Namespace)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
}
