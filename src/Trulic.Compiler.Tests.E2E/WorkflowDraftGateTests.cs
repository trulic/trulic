using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What the one job a draft pull request runs selects, and what keeps a draft
/// pull request from merging on greens it earned by running nothing.
///
/// <para>Both are claims about <c>dotnet-tests.yml</c> that only that job can
/// hold. Every other job in every pull-request workflow skips drafts, so a
/// change made ON a draft pull request meets exactly one real check; a claim
/// held anywhere else is asserted after the edit it was supposed to refuse has
/// already had its effect.</para>
///
/// <para><b>What it does not hold.</b> Three facts belong to GitHub and to a
/// ruleset on <c>main</c>, and no offline test can take any of them. Each is
/// paired with the half of it this class does take, from the committed
/// workflows and the assembly:
/// <list type="bullet">
/// <item>That a job skipped by an <c>if:</c> reports a conclusion which
/// SATISFIES a required status check. What is taken: which jobs carry such a
/// guard, and that the trigger list keeps the event that ends the draft
/// (<see cref="TheDraftMitigation_KeepsTheEventThatEndsIt"/>).</item>
/// <item>That a check which never reports BLOCKS instead. What is taken: that
/// removing a trigger removes the run, which is why one event is named rather
/// than the list pinned.</item>
/// <item>That <c>workflow-gates</c> is in <c>main</c>'s required set IN ITS OWN
/// RIGHT, alongside <c>test</c>. Nothing in this tree commits branch protection,
/// and this class's whole consequence rests on it: drop <c>workflow-gates</c>
/// from that set — a GitHub-side edit invisible to every file here — and every
/// test below still passes while holding nothing. It cannot be carried by
/// <c>test</c>'s <c>needs</c>, because on a draft head <c>test</c> is itself
/// skipped-and-satisfying and its dependency step never evaluates. What is
/// taken: that <c>workflow-gates</c> carries no draft guard, no skipping
/// <c>needs</c> and no skippable test step, and that every other job does
/// (<see cref="ThisGate_IsSelectedByTheJobThatRunsOnADraft"/>).</item>
/// </list>
/// A property reaching the runner through the build rather than the command
/// line is NOT on this list, because it is now read;
/// <see cref="DraftProofJob.RecognizedMsBuildProperties"/> states what that
/// reading covers and what stays outside it, and this list does not restate it.
/// <c>WorkflowMutationHonestyTests</c> states its GitHub-owned facts the same
/// way.</para>
/// <para><b>Two more, belonging to the proof that the gate run happened.</b>
/// <see cref="DraftProofJob"/> reads the three steps of that proof as text and
/// checks their shape, their paths and their order; what the shapes DO is not
/// its to take:
/// <list type="bullet">
/// <item>That <c>rm -rf</c> removes a directory and that <c>test -f</c> exits
/// non-zero for a file that is not there. Those are the shell's, and requiring
/// two exact commands rather than a vocabulary of permitted ones is what keeps
/// the borrowed belief to two sentences that can be checked by reading them.
/// </item>
/// <item>That a result file means tests RAN. It means the runner started and
/// wrote results; a run in which every selected test was skipped would write
/// one too. The proof reads the file's existence, not its contents. What covers
/// an empty selection is a different guard —
/// <c>RunConfiguration.TreatNoTestsAsError</c>, which this reader requires on
/// any filtering command — and between them they leave one gap: a suite whose
/// every member carries <c>Skip</c>. That is a deliberate edit to every test
/// method in the classes this job selects, and nothing here would notice.</item>
/// </list>
/// </para>
/// </summary>
public class WorkflowDraftGateTests
{
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
        DraftProofJob.AssertSelects(typeof(WorkflowDraftGateTests));

    /// <summary>
    /// The anchoring property, over the whole assembly rather than over the
    /// classes somebody remembered.
    ///
    /// <para>A filter term that matches only past a class's dot selects ONE
    /// method and leaves its siblings behind — and takes that claim back out of
    /// the job the day the method is renamed, with every suite still green. The
    /// committed term carries the namespace, so it can only land where the
    /// namespace ends and no method name can match it; this re-takes that
    /// against the assembly rather than trusting the spelling.</para>
    ///
    /// <para>The population is every method carrying an attribute xUnit
    /// dispatches on, so a <c>[Theory]</c> and any derived fact are in it.</para>
    /// </summary>
    [Fact]
    public void NoTest_EntersTheDraftProofJobByItsMethodName()
    {
        var entrants = DraftProofJob.EntrantsByMethodName(
            typeof(WorkflowDraftGateTests).Assembly, out var inspected);

        Assert.True(
            inspected > 0,
            "This assembly declares no test methods this reader can see, so the property below is "
            + "asserted over nothing.");

        Assert.True(
            entrants.Count == 0,
            "These tests are selected by the job a draft pull request runs through their own METHOD "
            + "names, without their siblings:\n"
            + string.Join('\n', entrants.Select(name => "  " + name))
            + "\nRenaming one takes its claim out of that job with every suite still green. Move the "
            + "claim into a class the filter selects, or anchor the filter.");
    }

    /// <summary>
    /// Membership of the draft-proof job is deliberate, and this is what makes
    /// it so: every class the job selects must pin its own membership, and the
    /// pin must be ABOUT that class.
    /// </summary>
    /// <remarks>
    /// A name-only check accepts a copied pin that still names the class it was
    /// copied from. That pin runs, asserts, and passes for a true reason — and
    /// renaming its own class out of the convention is then silent, which is the
    /// defect the pin exists to prevent, arriving through the pin. So the method
    /// is read rather than merely found: its IL must load its own declaring type
    /// and call <see cref="DraftProofJob.AssertSelects"/>. AGENTS.md states the
    /// rule as reachability, not presence, and cites
    /// <c>BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots</c>
    /// for it.
    /// <para>
    /// The filter's term is a SUBSTRING, so a class also enters through a nested
    /// namespace carrying it, whatever the class is called. That direction only
    /// adds and cannot drop a claim, but such a class sits in the job with
    /// nothing holding it there, and this names it rather than blessing it.
    /// </para>
    /// </remarks>
    [Fact]
    public void EverySelectedClass_PinsItsOwnMembership()
    {
        var selected = DraftProofJob.SelectedTypes(typeof(WorkflowDraftGateTests).Assembly);

        Assert.True(
            selected.Count > 0,
            "The job a draft pull request runs selects no test class in this assembly at all.");

        var unpinned = selected
            .Where(type => !PinsItself(type))
            .Select(type => "  " + type.FullName)
            .ToList();

        Assert.True(
            unpinned.Count == 0,
            "These classes are selected by the job a draft pull request runs and hold no pin on their "
            + "OWN membership of it:\n" + string.Join('\n', unpinned)
            + "\nA rename then drops one out of that job in silence. Give each a `"
            + nameof(ThisGate_IsSelectedByTheJobThatRunsOnADraft)
            + "` that calls DraftProofJob.AssertSelects(typeof(<this class>)), or move it out of the "
            + "selection. A pin naming another class passes for a reason that is not about this one.");
    }

    /// <summary>
    /// A pin is a method that calls the membership assertion and hands it its
    /// own declaring type. Both halves are read from the IL.
    /// </summary>
    private static bool PinsItself(Type type) =>
        DraftProofJob.TestMethods(type).Any(method =>
            IlProbe.Callees(method).Any(callee =>
                callee.DeclaringType == typeof(DraftProofJob)
                && callee.Name == nameof(DraftProofJob.AssertSelects))
            && IlProbe.LoadedTypeTokens(method).Contains(type));

    // ---- the read set -------------------------------------------------------

    /// <summary>
    /// Every key the committed workflows declare is answered. This is the half
    /// whose left side comes from the files: a key added to a workflow forces an
    /// entry rather than being credited in silence.
    /// </summary>
    [Fact]
    public void EveryKeyTheWorkflowsDeclare_IsReadOrDismissed()
    {
        var refusals = DraftProofJob.Refusals()
            .Where(refusal => refusal.Contains("never classified", StringComparison.Ordinal))
            .ToList();

        Assert.True(
            refusals.Count == 0,
            "The committed workflows declare keys or arguments this reader has never classified:\n"
            + string.Join('\n', refusals));
    }

    /// <summary>
    /// The other half, and its left side is GitHub's own schema rather than
    /// anything this repository writes: for every key the schema defines on a
    /// job or a step, either this reader answers it or planting it refuses by
    /// name. A key nobody thought of therefore cannot be credited.
    /// </summary>
    /// <remarks>
    /// The schema copy is bounded by digest and age in <see cref="WorkflowSchema"/>,
    /// which is what keeps this side from being one more list this repository
    /// maintains.
    /// </remarks>
    [Theory]
    [MemberData(nameof(SchemaKeysOnAJobOrStep))]
    public void EverySchemaKey_IsAnsweredOrRefused(string key)
    {
        var surface = key.Split(':')[0];
        var name = key.Split(':')[1];

        if (DraftProofJob.RecognizedKeys.ContainsKey(key))
        {
            return;
        }

        var reading = DraftProofJob.Of([("probe.yml", SyntheticWorkflow(surface, name))]);

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains($"`{name}`", StringComparison.Ordinal)
                && refusal.Contains("never classified", StringComparison.Ordinal));
    }

    public static TheoryData<string> SchemaKeysOnAJobOrStep()
    {
        var data = new TheoryData<string>();

        foreach (var key in WorkflowSchema.DeclaredKeys())
        {
            data.Add(key);
        }

        return data;
    }

    /// <summary>
    /// The schema copy on disk is the one that was reviewed. A hand edit to it
    /// fails here, which keeps it from becoming a kept list.
    /// </summary>
    [Fact]
    public void TheVendoredSchema_IsTheCopyThatWasReviewed()
    {
        Assert.Equal(WorkflowSchema.Digest, WorkflowSchema.DigestOnDisk());
    }

    /// <summary>
    /// Nothing here fetches the live schema, so the recorded fetch date is the
    /// only thing that can notice the copy has stopped being current.
    /// </summary>
    [Fact]
    public void TheVendoredSchema_HasNotGoneStale()
    {
        var age = WorkflowSchema.AgeInDays();

        // A future date makes the copy young forever.
        Assert.True(
            age >= 0,
            "The vendored workflow schema records a fetch date " + -age + " days in the "
                + "future. Set WorkflowSchema.FetchedOn to the day it was fetched.");

        Assert.True(
            age <= WorkflowSchema.StaleAfterDays,
            "The vendored workflow schema was fetched " + age + " days ago, and it may "
                + "no longer be what SchemaStore publishes. Refresh it:\n"
                + "  curl -sSL " + WorkflowSchema.SourceUrl
                + " -o src/Trulic.Compiler.Tests.E2E/WorkflowSchema/github-workflow.json\n"
                + "  sha256sum src/Trulic.Compiler.Tests.E2E/WorkflowSchema/github-workflow.json\n"
                + "Then set WorkflowSchema.FetchedOn and WorkflowSchema.Digest, and answer "
                + "whatever " + nameof(EverySchemaKey_IsAnsweredOrRefused) + " names.");
    }

    /// <summary>
    /// The read set is exactly this. A table that grew silently would refuse
    /// less each time it grew, and a refusal that refuses nothing passes
    /// whatever it is handed. Adding an entry is the deliberate act the reader
    /// asks for; this is where it is made deliberate.
    /// </summary>
    /// <remarks>
    /// Membership only. Which entries are READ is not restated here — a mirror
    /// of the table beside the table is one claim copied twice, and flipping
    /// both together leaves it green. That half is derived from the reader's own
    /// IL by <see cref="EveryDisposition_MatchesWhatTheReaderActuallyReads"/>.
    /// </remarks>
    [Fact]
    public void TheReadSet_IsExactly()
    {
        string[] keys =
        [
            "job:defaults", "job:env", "job:if", "job:needs", "job:runs-on", "job:steps", "job:strategy",
            "on:pull_request", "pull_request:types",
            "step:continue-on-error", "step:env", "step:if", "step:name", "step:run",
            "step:timeout-minutes", "step:uses", "step:with",
            "workflow:concurrency", "workflow:env", "workflow:jobs", "workflow:name", "workflow:on",
        ];

        string[] arguments =
        [
            "--", "--configuration", "--filter", "--logger", "--no-build", "--results-directory",
            "--settings", "-c", "-s", "runsettings:RunConfiguration.TreatNoTestsAsError",
        ];

        Assert.Equal(keys, DraftProofJob.RecognizedKeys.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(
            arguments,
            DraftProofJob.RecognizedArguments.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    /// <summary>
    /// <c>ReadByTheGate</c> is a claim about the reader, and this is the side
    /// that can contradict it: the names <see cref="DraftProofJob"/> loads in its
    /// own IL.
    /// </summary>
    /// <remarks>
    /// Without this the flag is inert. It stores a boolean nothing branches on,
    /// and its only other reader was a literal beside the table — so relabelling
    /// <c>job:if</c>, the most load-bearing key there is, to <c>Dismissed</c> and
    /// updating the copy left the whole suite green. A table checked against a
    /// copy of itself is the shape this pull request exists to remove, sitting
    /// inside the fix for it.
    /// <para>
    /// Both directions are held. A key marked read that the reader never names
    /// is a claim about code that does not exist; a key marked dismissed that it
    /// does name carries a reason written for a key the reader is acting on.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryDisposition_MatchesWhatTheReaderActuallyReads()
    {
        var named = NamesTheReaderLoads();

        Assert.True(named.Count > 0, "The reader loads no string at all, so the comparison below is empty.");

        var claimedRead = DraftProofJob.RecognizedKeys
            .Where(entry => entry.Value.ReadByTheGate)
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);

        var actuallyRead = KeysTheReaderAsksFor();

        Assert.True(
            claimedRead.SetEquals(actuallyRead),
            "The key dispositions disagree with the reader's own IL.\n"
            + "  marked read but never asked for: "
            + Show(claimedRead.Except(actuallyRead, StringComparer.Ordinal))
            + "\n  asked for but marked dismissed: "
            + Show(actuallyRead.Except(claimedRead, StringComparer.Ordinal))
            + "\nA dismissal says the key cannot change the answer, so the reader must not be asking "
            + "for it; a read says it does, so the reader must be.");

        var claimedArguments = DraftProofJob.RecognizedArguments
            .Where(entry => entry.Value.ReadByTheGate)
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);

        // An argument is read when the reader compares a command word against
        // its name — the option itself, or the key of a RunSettings assignment.
        var actuallyReadArguments = DraftProofJob.RecognizedArguments
            .Select(entry => entry.Key)
            .Where(key => named.Contains(Bare(key)))
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(
            claimedArguments.SetEquals(actuallyReadArguments),
            "The argument dispositions disagree with the reader's own IL.\n"
            + "  marked read but never named: "
            + Show(claimedArguments.Except(actuallyReadArguments, StringComparer.Ordinal))
            + "\n  named but marked dismissed: "
            + Show(actuallyReadArguments.Except(claimedArguments, StringComparer.Ordinal)));
    }

    private static string Bare(string key) => key[(key.IndexOf(':', StringComparison.Ordinal) + 1)..];

    /// <summary>
    /// Every <c>&lt;surface&gt;:&lt;key&gt;</c> pair the reader asks the YAML
    /// for, read out of its own IL.
    /// </summary>
    /// <remarks>
    /// The surface comes from the accessor's NAME — <c>JobValue</c> asks a job,
    /// <c>StepValue</c> asks a step — because a receiver's type cannot say which
    /// surface it is. That name-to-surface step is a spelling rule applied to
    /// every accessor alike, not a list of which keys are read, which is the
    /// claim under test.
    /// <para>
    /// Three narrowings, each closing a way the derived set could drift from the
    /// reading. Only methods REACHABLE from a reading entry point count, so a
    /// dead helper cannot vote a key into the set. A call whose key is not a
    /// literal at the call site FAILS rather than being skipped, so moving a key
    /// into a constant cannot vote one out. And
    /// <see cref="EveryYamlRead_GoesThroughASurfaceAccessor"/> holds the
    /// population itself, because a plain <c>WorkflowYaml.Child</c> call is not
    /// an accessor call and would simply not be in it.
    /// </para>
    /// </remarks>
    private static HashSet<string> KeysTheReaderAsksFor()
    {
        var asked = new HashSet<string>(StringComparer.Ordinal);
        var unnamed = new List<string>();

        foreach (var method in ReachableReadingMethods())
        {
            foreach (var (callee, argument) in IlProbe.LiteralArgumentsToCalls(method, IsSurfaceAccessor))
            {
                if (argument is null)
                {
                    unnamed.Add($"  {method.DeclaringType?.Name}.{method.Name} calls {callee} with a key "
                        + "that is not a literal at the call site");
                    continue;
                }

                asked.Add(Surface(callee[..^"Value".Length]) + ":" + argument);
            }
        }

        Assert.True(
            unnamed.Count == 0,
            "A surface accessor is called with a key this reader cannot read from the call site:\n"
            + string.Join('\n', unnamed)
            + "\nThe key would then be read by the reader and absent from the derived set, so its "
            + "disposition could say anything. Pass the key as a literal.");

        return asked;
    }

    /// <summary>
    /// The claim that makes the derivation's population the whole population:
    /// every YAML key lookup the reading REACHES goes through a surface
    /// accessor, wherever the method lives and however the lookup is spelled.
    /// </summary>
    /// <remarks>
    /// Every half of that sentence carries an escape. The population is what
    /// the reading reaches from its entry points, across the whole assembly,
    /// not the methods DECLARED on <see cref="DraftProofJob"/>: a walk over
    /// declared methods lets a read moved into a sibling class leave the audit
    /// while the reader goes on using it. What is refused is the lookup, in
    /// any spelling YamlDotNet offers, not CALLS TO NAMED HELPERS: a helper ban
    /// is bypassed by indexing a mapping directly. The permission is held by
    /// the two primitives of <see cref="WorkflowYaml"/>, not the whole class: a
    /// class-wide permission lets a third method added beside them read a key
    /// while permitted. And "reaches" is itself a walk with an edge it cannot
    /// follow — a delegate stored in a static field — so that lowering is
    /// refused rather than silently skipped.
    /// <para>
    /// Enumerating a mapping's keys is not a lookup and stays allowed: that is
    /// how a surface's keys are classified, and it names no key. Only asking a
    /// mapping FOR a key can carry a name past the audit.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryYamlRead_GoesThroughASurfaceAccessor()
    {
        var reached = ReachableReadingMethods();

        Assert.True(reached.Count > 1, "The reading reaches nothing, so this claim is over an empty set.");

        var bypasses = new List<string>();

        foreach (var method in reached.Where(method => !IsPermittedReader(method)))
        {
            foreach (var callee in IlProbe.Callees(method).Where(IsYamlKeyLookup))
            {
                bypasses.Add($"  {method.DeclaringType?.Name}.{method.Name} looks a key up through "
                    + $"{callee.DeclaringType?.Name}.{callee.Name}");
            }
        }

        // Two lowerings are holes in the walk rather than edges in it, and
        // both are refused rather than chased.
        //
        // A delegate's body is reached through an `ldftn` in a type
        // initialiser, which no reading entry point calls, while the call site
        // is an `Invoke` on a framework type the walk does not descend into.
        //
        // A call through an interface or an overridable method enqueues the
        // DECLARATION, which has no body, and the walk stops there: the
        // implementation that actually runs is never visited. A YAML read
        // behind either is invisible here.
        foreach (var method in reached)
        {
            foreach (var callee in IlProbe.Callees(method).Where(IsDelegateInvocation))
            {
                bypasses.Add($"  {method.DeclaringType?.Name}.{method.Name} invokes a "
                    + $"{callee.DeclaringType?.Name}, whose body this walk cannot reach");
            }

            foreach (var callee in IlProbe.Callees(method).Where(IsUnfollowableDispatch))
            {
                bypasses.Add($"  {method.DeclaringType?.Name}.{method.Name} calls "
                    + $"{callee.DeclaringType?.Name}.{callee.Name}, a declaration this walk cannot "
                    + "follow to the implementation that runs");
            }
        }

        Assert.True(
            bypasses.Count == 0,
            "These reads bypass the surface accessors:\n"
            + string.Join('\n', bypasses.Distinct(StringComparer.Ordinal))
            + "\nA key read this way is invisible to the disposition audit, so its entry could claim "
            + "anything. Route the read through the accessor for its surface.");

        var accessors = IlProbe.DeclaredMethodsDeep(typeof(DraftProofJob)).Where(IsSurfaceAccessor).ToList();

        Assert.True(accessors.Count > 0, "DraftProofJob declares no surface accessor, so the audit reads nothing.");

        foreach (var accessor in accessors)
        {
            Assert.True(
                IlProbe.Callees(accessor).Any(IsYamlKeyLookup),
                accessor.Name + " is named as a surface accessor and looks no key up, so it contributes "
                + "keys the reader never asks for.");
        }
    }

    /// <summary>
    /// Asking a YAML mapping for a key, in any spelling. The indexer and the
    /// dictionary probes are the ways a name reaches a lookup;
    /// <c>WorkflowYaml</c>'s two readers are the same question one level up.
    /// </summary>
    private static bool IsYamlKeyLookup(MethodBase callee)
    {
        if (callee.DeclaringType == typeof(WorkflowYaml))
        {
            return callee.Name is nameof(WorkflowYaml.Child) or nameof(WorkflowYaml.Scalar);
        }

        if (callee.Name is not ("get_Item" or "TryGetValue" or "ContainsKey"))
        {
            return false;
        }

        var declaring = callee.DeclaringType;

        return declaring is not null
            && (declaring.Assembly == typeof(YamlNode).Assembly
                || (declaring.IsGenericType && declaring.GetGenericArguments().Any(typeof(YamlNode).IsAssignableFrom)));
    }

    /// <summary>
    /// The methods allowed to look a key up: the two primitives, and the
    /// accessors that are one line each around them — those asking for a schema
    /// key, and those asking for a key the workflow author chose.
    /// </summary>
    /// <remarks>
    /// The permission is granted to the two METHODS, not to the type they live
    /// on. Permitting the type let a third method be added beside them — a
    /// wrapper with a name of its own — that looked a key up while permitted,
    /// and whose callers were not looking at an accessor either, so the key it
    /// read left the audit entirely.
    /// </remarks>
    private static bool IsPermittedReader(MethodBase method) =>
        IsYamlPrimitive(method) || IsSurfaceAccessor(method) || IsDataAccessor(method);

    private static bool IsYamlPrimitive(MethodBase method) =>
        method.DeclaringType == typeof(WorkflowYaml)
        && method.Name is nameof(WorkflowYaml.Child) or nameof(WorkflowYaml.Scalar);

    private static bool IsDataAccessor(MethodBase method) =>
        method.DeclaringType == typeof(DraftProofJob)
        && method.Name.EndsWith("Named", StringComparison.Ordinal);

    /// <summary>
    /// The two accessor kinds are told apart at the CALL SITE, and each is held
    /// to the opposite constraint.
    /// </summary>
    /// <remarks>
    /// A schema key is a literal, so a <c>…Value</c> call without one hides a
    /// vocabulary term from the audit. A data key is not, so a <c>…Named</c>
    /// call WITH one smuggles a vocabulary term through the accessor that
    /// carries no disposition. Neither constraint alone closes the pair.
    /// </remarks>
    [Fact]
    public void EveryDataLookup_AsksForAKeyTheWorkflowChose()
    {
        var literal = new List<string>();

        foreach (var method in ReachableReadingMethods())
        {
            foreach (var (callee, argument) in IlProbe.LiteralArgumentsToCalls(method, IsDataAccessor))
            {
                if (argument is not null)
                {
                    literal.Add($"  {method.DeclaringType?.Name}.{method.Name} calls {callee} with the "
                        + $"literal \"{argument}\"");
                }
            }
        }

        Assert.True(
            literal.Count == 0,
            "These calls ask a data accessor for a fixed key:\n" + string.Join('\n', literal)
            + "\nA fixed key is a schema key, and a data accessor carries no disposition for it. Use the "
            + "accessor for that key's surface.");
    }

    private static bool IsSurfaceAccessor(MethodBase method) =>
        method.DeclaringType == typeof(DraftProofJob)
        && method.Name.EndsWith("Value", StringComparison.Ordinal);

    /// <summary>Calling a delegate, which is where this walk stops seeing.</summary>
    private static bool IsDelegateInvocation(MethodBase callee) =>
        callee.Name == "Invoke"
        && callee.DeclaringType is { } declaring
        && typeof(Delegate).IsAssignableFrom(declaring);

    /// <summary>
    /// Calling a declaration whose body is somewhere this walk does not go: an
    /// interface method, or one an override can replace, when a type in this
    /// assembly could be the thing that runs. The walk enqueues what the call
    /// site names, so what it reads is the declaration.
    /// </summary>
    /// <remarks>
    /// The first version of this asked where the DECLARATION lives, and a read
    /// behind <c>IEnumerable&lt;string&gt;</c> walked past it: the declaration
    /// is the framework's, the implementation is this repository's. What
    /// matters is where the BODY can come from, so that is what is asked.
    /// <para>
    /// Bodies the compiler generates are excluded, and that is not an
    /// exemption: an iterator's <c>MoveNext</c> and a lambda's body are reached
    /// by <see cref="ReachableReadingMethods"/> through the nested type that
    /// holds them, so they are followed rather than skipped. Including them
    /// would refuse every <c>foreach</c> over an iterator — a refusal that
    /// fires where the walk already sees, which is noise, and noise is how a
    /// refusal stops being read.
    /// </para>
    /// </remarks>
    private static bool IsUnfollowableDispatch(MethodBase callee) =>
        (callee.IsAbstract || (callee.IsVirtual && !callee.IsFinal))
        && !IsCompilerEmittedDisposal(callee)
        && BodiesInThisAssembly.Value.Contains(Declaration(callee));

    /// <summary>
    /// <c>IDisposable.Dispose</c>, which nobody writes at these call sites: it
    /// is what <c>foreach</c> and <c>using</c> emit into a finally block.
    /// </summary>
    /// <remarks>
    /// Types in this assembly do implement <c>IDisposable</c>, so without this
    /// the rule above refuses every loop and every <c>using</c> in the reading —
    /// a refusal that fires where the walk already sees, which is noise, and
    /// noise is how a refusal stops being read. What makes the exclusion SOUND
    /// rather than assumed is
    /// <see cref="NoDisposableOfThisAssembly_IsBuiltByTheReading"/>: the
    /// emitted call can only reach a body written here if the reading
    /// constructs something written here that has one, and that is asserted
    /// separately rather than believed.
    /// </remarks>
    private static bool IsCompilerEmittedDisposal(MethodBase callee) =>
        callee.DeclaringType == typeof(IDisposable) && callee.Name == nameof(IDisposable.Dispose);

    /// <summary>
    /// The reading builds nothing of this assembly's that carries a
    /// <c>Dispose</c>, which is what lets
    /// <see cref="IsCompilerEmittedDisposal"/> pass those calls over.
    /// </summary>
    /// <remarks>
    /// The disposal a <c>foreach</c> or a <c>using</c> emits names
    /// <c>IDisposable.Dispose</c> at the call site, so the walk cannot say
    /// whose body runs. It does not have to, as long as none of the candidates
    /// is this repository's: a framework enumerator's <c>Dispose</c> is not
    /// somewhere a YAML read can be put. Constructing a disposable written here
    /// is what would change that, so that is what is refused — by name, and
    /// before it can be relied on.
    /// </remarks>
    [Fact]
    public void NoDisposableOfThisAssembly_IsBuiltByTheReading()
    {
        var built = new List<string>();

        foreach (var method in ReachableReadingMethods())
        {
            foreach (var callee in IlProbe.Callees(method))
            {
                if (callee is ConstructorInfo
                    && callee.DeclaringType is { } type
                    && type.Assembly == typeof(DraftProofJob).Assembly
                    && typeof(IDisposable).IsAssignableFrom(type)
                    && !IsCompilerGenerated(type))
                {
                    built.Add($"  {method.DeclaringType?.Name}.{method.Name} builds {type.Name}");
                }
            }
        }

        Assert.True(
            built.Count == 0,
            "The reading constructs a disposable written in this assembly:\n"
            + string.Join('\n', built.Distinct(StringComparer.Ordinal))
            + "\nEvery `foreach` and `using` in the reading emits a call to `IDisposable.Dispose`, "
            + "which the dispatch refusal passes over on the grounds that only framework bodies can "
            + "be behind it. Building one of this repository's makes that false, and a YAML read in "
            + "its `Dispose` would be invisible to the audit.");
    }

    /// <summary>
    /// One declaration, named the way both sides can agree on: the method's row
    /// on the OPEN form of its declaring type.
    /// </summary>
    /// <remarks>
    /// A call site names a declaration at the instantiation it uses —
    /// <c>IEnumerable&lt;string&gt;.GetEnumerator</c> — while a generic type
    /// implementing <c>IEnumerable&lt;T&gt;</c> declares it at the open form.
    /// Those are different <see cref="MethodBase"/> objects for one row of
    /// metadata, so comparing the objects let a body supplied through an open
    /// contract go unrecorded, and the dispatch to it was neither followed nor
    /// refused. The metadata token is shared by every instantiation, so it is
    /// what the comparison uses.
    /// </remarks>
    private static (Type Declaring, int Row) Declaration(MethodBase method) =>
        (method.DeclaringType is { IsGenericType: true } declaring
            ? declaring.GetGenericTypeDefinition()
            : method.DeclaringType!,
         method.MetadataToken);

    /// <summary>
    /// Every overridable declaration that a hand-written type in this assembly
    /// supplies a body for — by overriding it, or by implementing it as part of
    /// an interface.
    /// </summary>
    private static readonly Lazy<HashSet<(Type Declaring, int Row)>> BodiesInThisAssembly = new(() =>
    {
        var supplied = new HashSet<(Type Declaring, int Row)>();

        foreach (var type in typeof(DraftProofJob).Assembly.GetTypes())
        {
            if (type.IsInterface || IsCompilerGenerated(type))
            {
                continue;
            }

            foreach (var method in type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.GetBaseDefinition() is { } declaration && declaration != method)
                {
                    supplied.Add(Declaration(declaration));
                }
            }

            foreach (var contract in type.GetInterfaces())
            {
                // A generic type DEFINITION has no interface map — the runtime
                // will not build one for an open type — so the contract's own
                // declarations are recorded instead. Skipping the whole type
                // here, which is what this did, left a body supplied by a
                // hand-written generic type recorded nowhere, and the dispatch
                // to it was then neither followed nor refused.
                foreach (var declaration in type.IsGenericTypeDefinition
                    ? contract.GetMethods()
                    : type.GetInterfaceMap(contract).InterfaceMethods)
                {
                    supplied.Add(Declaration(declaration));
                }
            }
        }

        return supplied;
    });

    private static bool IsCompilerGenerated(Type type) =>
        type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
        || type.Name.StartsWith('<')
        || (type.DeclaringType is { } outer && IsCompilerGenerated(outer));

    /// <summary>
    /// The methods a reading actually reaches, from the two entry points every
    /// gate here calls — across the whole assembly, following iterator and async
    /// state machines and lambdas.
    /// </summary>
    /// <remarks>
    /// Reachability rather than declaring type is what makes this a claim about
    /// the READING. A helper in a sibling class is in scope when the reading
    /// calls it and out of scope when it does not, which is the question the
    /// audit is actually asking.
    /// </remarks>
    private static HashSet<MethodBase> ReachableReadingMethods()
    {
        var seen = new HashSet<MethodBase>();
        var queue = new Queue<MethodBase>();

        foreach (var root in IlProbe.DeclaredMethodsDeep(typeof(DraftProofJob))
            .Where(method => method.Name is nameof(DraftProofJob.Of) or nameof(DraftProofJob.Committed)))
        {
            queue.Enqueue(root);
        }

        Assert.NotEmpty(queue);

        while (queue.Count > 0)
        {
            var method = queue.Dequeue();
            if (!seen.Add(method))
            {
                continue;
            }

            // An iterator's body lives in its state machine; the stub only
            // constructs it, so a reader written as `yield return` would look
            // like a method that reads nothing.
            foreach (var machine in (method.DeclaringType?.GetNestedTypes(BindingFlags.NonPublic) ?? [])
                .Where(nested => nested.Name.Contains($"<{method.Name}>", StringComparison.Ordinal)))
            {
                foreach (var inner in IlProbe.DeclaredMethodsDeep(machine))
                {
                    queue.Enqueue(inner);
                }
            }

            foreach (var callee in IlProbe.Callees(method))
            {
                if (callee.DeclaringType?.Assembly == typeof(DraftProofJob).Assembly)
                {
                    queue.Enqueue(callee);
                }
            }
        }

        return seen;
    }

    /// <summary>An accessor's surface, spelled the way a workflow spells it.</summary>
    private static string Surface(string accessor) =>
        Regex.Replace(accessor, "(?<!^)([A-Z])", "_$1").ToLowerInvariant();

    private static string Show(IEnumerable<string> names)
    {
        var listed = names.OrderBy(name => name, StringComparer.Ordinal).ToList();
        return listed.Count == 0 ? "(none)" : string.Join(", ", listed);
    }

    /// <summary>
    /// Every string <see cref="DraftProofJob"/> loads while READING, its iterator
    /// state machines and lambda closures included — a reader that moved a key
    /// name into a loop would otherwise stop naming it.
    /// </summary>
    /// <remarks>
    /// Every constructor is excluded — the type initialiser is the one that
    /// matters — and that exclusion is what keeps this from being circular: a
    /// dictionary literal loads every one of its own keys with <c>ldstr</c>, so
    /// counting it would derive the table from the table and every entry would
    /// look read. What is left is the names the reading code itself mentions.
    /// The key half is narrower still: it counts only accessor CALLS, which a
    /// field initialiser cannot make, so it is not circular by construction.
    /// </remarks>
    private static HashSet<string> NamesTheReaderLoads()
    {
        var named = new HashSet<string>(StringComparer.Ordinal);

        foreach (var method in IlProbe.DeclaredMethodsDeep(typeof(DraftProofJob))
            .Where(method => method is not ConstructorInfo))
        {
            named.UnionWith(IlProbe.LoadedStrings(method));
        }

        return named;
    }

    /// <summary>
    /// Every entry names a surface this reader meets, and its reason says
    /// something rather than merely existing.
    /// </summary>
    /// <remarks>
    /// A pin that asks for prose is satisfied by prose, so this holds only the
    /// two things about a reason that are checkable: that it is a sentence
    /// rather than a token, and that it is not the key repeated back. What the
    /// reason CLAIMS — that a dismissed key cannot change the answer — is not
    /// gated here and cannot be; what is gated is that the claim matches the
    /// reader's behaviour, and
    /// <see cref="EveryDisposition_MatchesWhatTheReaderActuallyReads"/> is where.
    /// </remarks>
    [Fact]
    public void EveryEntryInTheReadSet_NamesASurfaceAndAnswers()
    {
        foreach (var (key, disposition) in DraftProofJob.RecognizedKeys)
        {
            Assert.True(
                key.StartsWith("workflow:", StringComparison.Ordinal)
                || key.StartsWith("on:", StringComparison.Ordinal)
                || key.StartsWith("pull_request:", StringComparison.Ordinal)
                || key.StartsWith("job:", StringComparison.Ordinal)
                || key.StartsWith("step:", StringComparison.Ordinal),
                key + " names no surface this reader reads.");

            AssertAnswers(key, disposition.Reason);
        }

        foreach (var (key, disposition) in DraftProofJob.RecognizedArguments)
        {
            AssertAnswers(key, disposition.Reason);
        }
    }

    /// <summary>
    /// A reason must say something other than the key's own name. Nothing more
    /// is checked, and the boundary is deliberate.
    /// </summary>
    /// <remarks>
    /// Length is not the axis. <c>display only</c> is a complete and honest
    /// dismissal — it is what the sibling table says about the same key — and a
    /// floor that forced it to be padded would buy worse prose and no gate. What
    /// a reason CLAIMS is not checkable from here at all. What is checkable is
    /// whether the claim matches the reader, and that is held against the IL by
    /// <see cref="EveryDisposition_MatchesWhatTheReaderActuallyReads"/>: a
    /// dismissal on a key the reader names fails there, however well the
    /// sentence reads.
    /// </remarks>
    private static void AssertAnswers(string key, string reason)
    {
        Assert.False(
            string.IsNullOrWhiteSpace(reason),
            $"'{key}' carries no reason. Say what this reader does about it, or why it cannot change "
            + "which jobs a draft runs or what they select.");

        Assert.False(
            reason.Trim().Trim('.').Equals(Bare(key), StringComparison.OrdinalIgnoreCase),
            $"'{key}' answers with its own name, which says nothing.");
    }

    /// <summary>
    /// Every property the table says reaches the runner's selection is refused
    /// when a project sets it, and so is a property the table does not answer
    /// at all.
    /// </summary>
    /// <remarks>
    /// <see cref="DraftProofJob.RecognizedMsBuildProperties"/> states what the
    /// population is and why. What matters here is that the unclassified case
    /// is the FALLTHROUGH over that population rather than a list somebody
    /// keeps: the probe names below exercise it from inside and from outside
    /// the token families three earlier bounds were drawn around.
    /// </remarks>
    [Theory]
    [MemberData(nameof(PropertiesThatReachTheRunner))]
    public void EveryPropertyThatReachesTheRunner_Refuses(string property)
    {
        var refusals = DraftProofJob.RefusalsInMsBuildFile(
            "  probe", "Probe.csproj", $"<Project><PropertyGroup><{property}>x</{property}></PropertyGroup></Project>");

        Assert.Contains(refusals, refusal => refusal.Contains($"`{property}`", StringComparison.Ordinal));
    }

    public static TheoryData<string> PropertiesThatReachTheRunner()
    {
        var data = new TheoryData<string>();

        foreach (var (name, disposition) in DraftProofJob.RecognizedMsBuildProperties)
        {
            if (disposition.ReadByTheGate)
            {
                data.Add(name);
            }
        }

        // The fallthrough. The first two carry the tokens the old bounds were
        // drawn around; the third carries none of them, which is the case every
        // one of those bounds let through.
        data.Add("VSTestSomethingNobodyHasClassified");
        data.Add("RunSettingsSomethingNobodyHasClassified");
        data.Add("SomethingNobodyHasClassified");

        return data;
    }

    /// <summary>
    /// The properties this gate is required to refuse are exactly the ones the
    /// table marks <c>Read</c> — stated here for the reason the key set is
    /// stated: the table and the reader agreeing is symmetric, so dropping a
    /// property to <c>Dismissed</c> is a way to agree at the lower value.
    /// </summary>
    [Fact]
    public void ThePropertiesTheGateMustRefuse_AreExactlyThoseMarkedRead()
    {
        string[] required =
        [
            "IsTestProject", "RunSettingsFilePath", "TestingPlatformCommandLineArguments",
            "TestingPlatformDotnetTestSupport", "VSTestSetting", "VSTestTestCaseFilter",
        ];

        var marked = DraftProofJob.RecognizedMsBuildProperties
            .Where(entry => entry.Value.ReadByTheGate)
            .Select(entry => entry.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            required.SequenceEqual(marked, StringComparer.Ordinal),
            "The properties this gate must refuse and the ones it says it reads differ.\n"
            + "  required, not marked Read: " + Show(required.Except(marked, StringComparer.Ordinal))
            + "\n  marked Read, not required: " + Show(marked.Except(required, StringComparer.Ordinal)));
    }

    /// <summary>
    /// A property the table answers as unable to change the selection is not
    /// refused, which is what keeps the refusal from being "refuse everything"
    /// — and what makes the entries carry a reason rather than a silence.
    /// </summary>
    [Fact]
    public void APropertyTheTableDismisses_IsNotRefused() =>
        Assert.Empty(DraftProofJob.RefusalsInMsBuildFile(
            "  probe", "Probe.csproj",
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"));

    /// <summary>
    /// A comment naming a property is prose, not a property. The file is parsed
    /// rather than searched, and this repository already carries such a comment
    /// in another project.
    /// </summary>
    [Fact]
    public void ACommentNamingAProperty_IsNotAProperty() =>
        Assert.Empty(DraftProofJob.RefusalsInMsBuildFile(
            "  probe", "Probe.csproj",
            "<Project><!-- runs on xUnit and VSTest like the rest --><PropertyGroup /></Project>"));

    /// <summary>
    /// An <c>Import</c> carries the question into a file this reader does not
    /// follow, so it is refused rather than passed over — the same defect one
    /// file out.
    /// </summary>
    [Fact]
    public void AnImportThisReaderDoesNotFollow_Refuses() =>
        Assert.Contains(
            DraftProofJob.RefusalsInMsBuildFile(
                "  probe", "Probe.csproj", """<Project><Import Project="Extra.props" /></Project>"""),
            refusal => refusal.Contains("carries an `Import`", StringComparison.Ordinal));

    /// <summary>
    /// Every key marked <c>Read</c> changes what the reading concludes.
    /// </summary>
    /// <remarks>
    /// The IL audit is symmetric: it holds that the labels and the reader agree,
    /// so LOWERING the claim is a way to agree. Deleting a key's protection and
    /// relabelling it <c>Dismissed</c> satisfies it. The other half is which
    /// keys MUST be read, and a hand-written mirror holds it badly, by being a
    /// copy. This holds it behaviourally, with one workflow per
    /// key that differs from the base only in that key, and the two readings
    /// required to differ.
    /// <para>
    /// A key marked <c>Read</c> with no case here fails as a missing case, so
    /// the set cannot quietly grow past its fixtures.
    /// </para>
    /// </remarks>
    [Theory]
    [MemberData(nameof(KeysThatMustChangeTheReading))]
    public void EveryKeyMarkedRead_ChangesTheReading(string key, string mutated)
    {
        var basis = Read(BaseWorkflow);
        var after = Read(mutated);

        Assert.True(
            basis != after,
            $"`{key}` is marked Read, and a workflow differing from the base only in that key reads the "
            + "same. Either the reader has stopped acting on it — in which case the protection is gone, "
            + "not the label — or the case here no longer varies the key.");
    }

    private static string Read(string yaml)
    {
        var reading = DraftProofJob.Of([("probe.yml", yaml)]);

        return string.Join("|", reading.Refusals)
            + "//" + string.Join("|", reading.JobsOnADraft)
            + "//" + string.Join("|", reading.JobsOnlyOnDrafts)
            + "//" + string.Join("|", reading.Selections.Select(s => $"{s.Job}:{s.Project}:{s.Term}"));
    }

    private static readonly string BaseWorkflow = WorkflowYaml.Fixture("""
        on:
          pull_request:
            types: [opened, synchronize, ready_for_review]
        jobs:
          guarded:
            if: github.event.pull_request.draft == false
            runs-on: ubuntu-latest
            steps:
              - run: echo guarded
          gate:
            runs-on: ubuntu-latest
            steps:
              - name: Gates
                run: dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X' -- RunConfiguration.TreatNoTestsAsError=true
        """);

    public static TheoryData<string, string> KeysThatMustChangeTheReading()
    {
        var cases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workflow:on"] = BaseWorkflow.Replace("on:\n  pull_request:", "not_on:\n  pull_request:", StringComparison.Ordinal),
            ["workflow:jobs"] = BaseWorkflow.Replace("jobs:", "not_jobs:", StringComparison.Ordinal),
            ["workflow:env"] = BaseWorkflow.Replace(
                "jobs:", "env:\n  VSTestSetting: ci.runsettings\njobs:", StringComparison.Ordinal),
            ["on:pull_request"] = BaseWorkflow.Replace("  pull_request:", "  push:", StringComparison.Ordinal),
            ["pull_request:types"] = BaseWorkflow.Replace(
                "types: [opened, synchronize, ready_for_review]", "types: [opened]", StringComparison.Ordinal),
            ["job:if"] = BaseWorkflow.Replace(
                "  gate:\n", "  gate:\n    if: github.event.pull_request.draft == false\n", StringComparison.Ordinal),
            ["job:needs"] = BaseWorkflow.Replace(
                "  gate:\n", "  gate:\n    needs: [guarded]\n", StringComparison.Ordinal),
            ["job:defaults"] = BaseWorkflow.Replace(
                "  gate:\n", "  gate:\n    defaults:\n      run:\n        shell: bash\n", StringComparison.Ordinal),
            ["job:env"] = BaseWorkflow.Replace(
                "  gate:\n", "  gate:\n    env:\n      VSTestSetting: ci.runsettings\n", StringComparison.Ordinal),
            ["job:steps"] = BaseWorkflow.Replace(
                "  gate:\n    runs-on: ubuntu-latest\n    steps:", "  gate:\n    runs-on: ubuntu-latest\n    not_steps:", StringComparison.Ordinal),
            ["step:run"] = BaseWorkflow.Replace("      - name: Gates\n        run:", "      - name: Gates\n        not_run:", StringComparison.Ordinal),
            ["step:if"] = BaseWorkflow.Replace(
                "      - name: Gates\n", "      - name: Gates\n        if: always()\n", StringComparison.Ordinal),
            ["step:env"] = BaseWorkflow.Replace(
                "      - name: Gates\n", "      - name: Gates\n        env:\n          VSTestSetting: ci.runsettings\n", StringComparison.Ordinal),
            ["step:continue-on-error"] = BaseWorkflow.Replace(
                "      - name: Gates\n", "      - name: Gates\n        continue-on-error: true\n", StringComparison.Ordinal),
        };

        var data = new TheoryData<string, string>();

        foreach (var (key, mutated) in cases)
        {
            data.Add(key, mutated);
        }

        return data;
    }

    /// <summary>
    /// The protections this gate is required to have are exactly the keys the
    /// table marks <c>Read</c>.
    /// </summary>
    /// <remarks>
    /// This is the half that cannot be derived, and saying so is the point. The
    /// IL audit holds that a label matches the reader, which is symmetric —
    /// deleting a protection and relabelling the key <c>Dismissed</c> makes both
    /// sides agree at the lower value. Which keys MUST be read is a decision
    /// about what this gate protects, so it is STATED, in the case list above,
    /// and crossed with two things that are not stated: the table's labels here,
    /// and the reader's behaviour there. Dropping a protection then fails both.
    /// <para>
    /// <b>What this does NOT hold, stated because it has been misread as
    /// holding it.</b> Both sets here are sets of keys marked <c>Read</c>, so a
    /// key marked <c>Dismissed</c> is in neither, and nothing on this test
    /// notices when the reader starts acting on one. That is entirely the
    /// derivation's job — which is why an edge the derivation's walk cannot
    /// follow is refused by name in
    /// <see cref="EveryYamlRead_GoesThroughASurfaceAccessor"/> rather than
    /// skipped, and why "the other audit would catch it" is not an argument
    /// available here.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheKeysTheGateMustRead_AreExactlyThoseMarkedRead()
    {
        var required = KeysThatMustChangeTheReading()
            .Select(row => (string)row[0])
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        var marked = DraftProofJob.RecognizedKeys
            .Where(entry => entry.Value.ReadByTheGate)
            .Select(entry => entry.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            required.SequenceEqual(marked, StringComparer.Ordinal),
            "The keys this gate is required to read and the keys it says it reads differ.\n"
            + "  required, not marked Read: " + Show(required.Except(marked, StringComparer.Ordinal))
            + "\n  marked Read, not required: " + Show(marked.Except(required, StringComparer.Ordinal))
            + "\nA protection dropped shows up on the first line; a key claimed and unheld on the second.");
    }

    // ---- the guard grammar --------------------------------------------------

    /// <summary>
    /// Every cell of the guard grammar, with the axis DERIVED from the reader's
    /// own patterns rather than listed here: each recognised form's operator and
    /// value alternations are read out of the regex source and crossed.
    /// </summary>
    /// <remarks>
    /// This is what makes the classification falsifiable. Three mutations
    /// survived without it — deleting the continuation arm, and inverting
    /// polarity for one operator each — because nothing asserted what any
    /// conjunct MEANS, only that the committed corpus happened to classify. A
    /// new operator added to a pattern creates cells with no expectation and
    /// fails here rather than being classified by whatever the arm happens to
    /// do.
    /// </remarks>
    [Theory]
    [MemberData(nameof(GuardGrammarCells))]
    public void EveryGuardForm_ClassifiesExactly(string conjunct, bool onDraft, bool onReady, bool continues)
    {
        var clause = DraftProofJob.Understand(conjunct);

        Assert.True(clause is not null, $"`{conjunct}` is a form this reader is meant to classify, and it refuses.");
        Assert.Equal(new DraftProofJob.Clause(onDraft, onReady, continues), clause!.Value);
    }

    /// <summary>
    /// What each cell of the grammar MEANS, written out rather than computed.
    /// </summary>
    /// <remarks>
    /// The axis is derived and the expectation is stated, which is the only
    /// split that can fail: computing the expectation from the same formula the
    /// reader uses gives two copies of one belief, and a conceptual error moves
    /// both together. A cell the axis produces with no entry here fails as a
    /// missing expectation, so a new operator cannot be classified by whatever
    /// the arm happens to do.
    /// </remarks>
    private static readonly Dictionary<string, (bool OnDraft, bool OnReady)> GuardMeanings = new(StringComparer.Ordinal)
    {
        // A guard says which heads the job RUNS on. `draft == false` is the
        // ordinary draft guard: ready only. Its negation runs on drafts only.
        ["github.event.pull_request.draft == false"] = (false, true),
        ["github.event.pull_request.draft != false"] = (true, false),
        ["github.event.pull_request.draft == true"] = (true, false),
        ["github.event.pull_request.draft != true"] = (false, true),

        // An event test cannot separate a draft head from a ready one: both are
        // `pull_request`. It answers the same for either.
        ["github.event_name == 'pull_request'"] = (true, true),
        ["github.event_name != 'pull_request'"] = (false, false),
        ["github.event_name == 'push'"] = (false, false),
        ["github.event_name != 'push'"] = (true, true),
    };

    public static TheoryData<string, bool, bool, bool> GuardGrammarCells()
    {
        var data = new TheoryData<string, bool, bool, bool>();

        foreach (var form in DraftProofJob.ContinuationForms)
        {
            data.Add(form, true, true, true);
        }

        foreach (var op in Alternatives(DraftProofJob.DraftTest, "op"))
        {
            foreach (var value in Alternatives(DraftProofJob.DraftTest, "value"))
            {
                var cell = Stated($"github.event.pull_request.draft {op} {value}");
                data.Add(cell.Conjunct, cell.OnDraft, cell.OnReady, cell.Continues);
            }
        }

        // The event group is a character class rather than an alternation, so
        // its axis is the one distinction this reader draws: the event that
        // carries a draft flag, and any other.
        foreach (var op in Alternatives(DraftProofJob.EventNameTest, "op"))
        {
            foreach (var name in new[] { "pull_request", "push" })
            {
                var cell = Stated($"github.event_name {op} '{name}'");
                data.Add(cell.Conjunct, cell.OnDraft, cell.OnReady, cell.Continues);
            }
        }

        return data;
    }

    /// <summary>One derived cell, crossed with what this file says it means.</summary>
    private static (string Conjunct, bool OnDraft, bool OnReady, bool Continues) Stated(string conjunct)
    {
        Assert.True(
            GuardMeanings.ContainsKey(conjunct),
            $"The grammar accepts `{conjunct}` and nothing here says what it means. A new operator or "
            + "value in the reader's patterns adds cells; state each one in GuardMeanings rather than "
            + "letting the arm that happens to match decide.");

        var (onDraft, onReady) = GuardMeanings[conjunct];
        return (conjunct, onDraft, onReady, false);
    }

    /// <summary>
    /// The literal alternatives a named group of a pattern accepts, read from
    /// the pattern's own source.
    /// </summary>
    private static string[] Alternatives(Regex pattern, string group)
    {
        var match = Regex.Match(pattern.ToString(), @"\(\?<" + Regex.Escape(group) + @">([^)]*)\)");

        Assert.True(match.Success, $"The pattern declares no group '{group}' to derive an axis from.");
        Assert.Contains(group, pattern.GetGroupNames());

        var alternatives = match.Groups[1].Value.Split('|');

        Assert.All(alternatives, alternative =>
            Assert.DoesNotMatch(@"[\[\]\\+*?{}]", alternative));

        return alternatives;
    }

    /// <summary>A form outside the vocabulary refuses; this is the fallthrough.</summary>
    [Theory]
    [InlineData("success()")]
    [InlineData("failure()")]
    [InlineData("(github.event.pull_request.draft == false)")]
    [InlineData("!(github.event.pull_request.draft)")]
    [InlineData("contains(github.event.pull_request.labels.*.name, 'ci')")]
    [InlineData("github.repository == 'trulic/trulic'")]
    [InlineData("github.event.pull_request.draft")]
    public void AGuardFormOutsideTheVocabulary_Refuses(string conjunct) =>
        Assert.Null(DraftProofJob.Understand(conjunct));

    // ---- the needs closure --------------------------------------------------

    /// <summary>
    /// The dependency closure, exercised against synthetic workflows because
    /// the committed corpus reaches none of its arms.
    /// </summary>
    /// <remarks>
    /// GitHub's rule: a job whose dependency was skipped is skipped too, unless
    /// its own condition causes it to continue. The corpus declares one
    /// <c>needs</c> edge, on a job that skips drafts anyway, so every arm here
    /// would otherwise be code no committed input executes — and a model of
    /// somebody else's propagation rule that nothing runs is a liability rather
    /// than a gate.
    /// </remarks>
    [Theory]
    [InlineData("needs: [guarded]", "", 0)]
    [InlineData("needs: guarded", "", 0)]
    [InlineData("needs: [guarded]", "    if: always()\n", 1)]
    [InlineData("needs: [guarded]", "    if: ${{ !cancelled() }}\n", 1)]
    [InlineData("", "", 1)]
    public void ASkippedDependency_SkipsTheJobUnlessItsConditionContinues(
        string needs, string guard, int expected)
    {
        var reading = DraftProofJob.Of([("probe.yml", $"""
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              guarded:
                if: github.event.pull_request.draft == false
                runs-on: ubuntu-latest
                steps:
                  - run: echo guarded
              gate:
            {guard}    {needs}
                runs-on: ubuntu-latest
                steps:
                  - run: echo gate
            """)]);

        Assert.Empty(reading.Refusals);
        Assert.Equal(expected, reading.JobsOnADraft.Count(job => job.EndsWith("gate", StringComparison.Ordinal)));
    }

    [Fact]
    public void ADependencyTheWorkflowDoesNotDeclare_Refuses()
    {
        var reading = DraftProofJob.Of([("probe.yml", """
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              gate:
                needs: [does-not-exist]
                runs-on: ubuntu-latest
                steps:
                  - run: echo gate
            """)]);

        Assert.Contains(reading.Refusals, refusal => refusal.Contains("does-not-exist", StringComparison.Ordinal));
    }

    [Fact]
    public void ADependencyCycle_Refuses()
    {
        var reading = DraftProofJob.Of([("probe.yml", """
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              first:
                needs: [second]
                runs-on: ubuntu-latest
                steps:
                  - run: echo first
              second:
                needs: [first]
                runs-on: ubuntu-latest
                steps:
                  - run: echo second
            """)]);

        Assert.Contains(reading.Refusals, refusal => refusal.Contains("cycle", StringComparison.Ordinal));
    }

    // ---- the command --------------------------------------------------------

    /// <summary>
    /// A command the shell would never run is not a command. Text after a
    /// <c>#</c> is a comment, and crediting it lets the one job a draft runs go
    /// green as a no-op while every gate believes it was selected.
    /// </summary>
    [Fact]
    public void ACommentedOutCommand_IsNotCredited()
    {
        var reading = DraftProofJob.Of([("probe.yml", """
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              gate:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      # dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X'
                      echo nothing
            """)]);

        Assert.Empty(reading.Refusals);
        Assert.Empty(reading.Selections);
    }

    /// <summary>
    /// An argument outside the proven vocabulary refuses. <c>--settings</c> is
    /// the measured instance: a runsettings <c>TestCaseFilter</c> is ANDed with
    /// <c>--filter</c>, so it carries the exclusion clause the filter reader
    /// refuses, from outside the string that reader inspects.
    /// </summary>
    [Theory]
    [InlineData("--settings ci.runsettings")]
    [InlineData("-s ci.runsettings")]
    [InlineData("--blame-hang")]
    [InlineData("--diag diagnostics.txt")]
    public void AnArgumentOutsideTheVocabulary_Refuses(string argument)
    {
        var reading = DraftProofJob.Of([("probe.yml", $"""
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              gate:
                runs-on: ubuntu-latest
                steps:
                  - run: dotnet test src/Some.Tests/Some.Tests.csproj {argument} --filter 'FullyQualifiedName~X' -- RunConfiguration.TreatNoTestsAsError=true
            """)]);

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains($"passes `{argument.Split(' ')[0]}`", StringComparison.Ordinal));
    }

    /// <summary>
    /// A draft-reachable <c>dotnet test</c> whose run nothing outside it can
    /// vouch for refuses — in each of the eight shapes that leaves the evidence
    /// untied to the invocation that was supposed to produce it.
    /// </summary>
    /// <remarks>
    /// This is the one failure mode no assertion in the assembly can report,
    /// because the assembly is what does not run: <c>IsTestProject=false</c>
    /// leaves <c>dotnet test</c> exiting zero having started no test host, with
    /// <c>TreatNoTestsAsError</c> never consulted. The refusal is therefore
    /// about the JOB.
    /// <para>
    /// The first version of it asked only that a later step MENTION the result
    /// file, and it was satisfied by a step whose whole body was
    /// <c>echo "checked gates.trx"</c> — the rule was weaker than both the
    /// reason written beside it and the positive case in this very fixture.
    /// The cases below are what hold the stronger rule: two for the shape of
    /// the command, four for the two steps that must exist and consume, and two
    /// for their ORDER, because a clearing step after the run deletes the
    /// evidence and a proof step before it reads a file from last time.
    /// </para>
    /// </remarks>
    [Theory]
    [MemberData(nameof(UnvouchedRuns))]
    public void ATestRunNothingOutsideItCanVouchFor_Refuses(string steps, string expected)
    {
        var reading = DraftProofJob.Of([("probe.yml", GateJob(steps))]);

        Assert.DoesNotContain(
            reading.Refusals,
            refusal => refusal.Contains("cannot be read as YAML", StringComparison.Ordinal));

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains(expected, StringComparison.Ordinal));
    }

    private const string Clear = "- run: rm -rf gate-results";

    private const string Proof = "- run: test -f gate-results/gates.trx";

    private const string Gates =
        "- run: dotnet test src/Some.Tests/Some.Tests.csproj --results-directory gate-results "
        + "--logger 'trx;LogFileName=gates.trx' --filter 'FullyQualifiedName~X' "
        + "-- RunConfiguration.TreatNoTestsAsError=true";

    /// <summary>The same job, with only its steps varying.</summary>
    private static string GateJob(string steps) =>
        """
        on:
          pull_request:
            types: [opened, synchronize, ready_for_review]
        jobs:
          gate:
            runs-on: ubuntu-latest
            steps:
        """
        + "\n"
        + string.Join('\n', steps.Split('\n').Select(line => "          " + line));

    public static TheoryData<string, string> UnvouchedRuns()
    {
        const string NoDirectory =
            "- run: dotnet test src/Some.Tests/Some.Tests.csproj "
            + "--logger 'trx;LogFileName=gates.trx' --filter 'FullyQualifiedName~X' "
            + "-- RunConfiguration.TreatNoTestsAsError=true";

        const string NoLogger =
            "- run: dotnet test src/Some.Tests/Some.Tests.csproj --results-directory gate-results "
            + "--filter 'FullyQualifiedName~X' -- RunConfiguration.TreatNoTestsAsError=true";

        const string Missing =
            "the step immediately after it is not exactly `test -f gate-results/gates.trx`";
        const string Unclear =
            "the step immediately before it is not exactly `rm -rf gate-results`";

        return new TheoryData<string, string>
        {
            // the command: results land where the reader cannot name them
            { Clear + "\n" + NoDirectory + "\n" + Proof, "without `--results-directory`" },
            { Clear + "\n" + NoLogger + "\n" + Proof, "without a `--logger trx;LogFileName=…` result file" },

            // the proof step: absent, or present and not consuming
            { Clear + "\n" + Gates, Missing },
            { Clear + "\n" + Gates + "\n- run: echo \"checked gate-results/gates.trx\"", Missing },
            { Clear + "\n" + Gates + "\n- run: test -f gate-results/gates.trx || true", Missing },

            // the clearing step: absent, or present and not clearing
            { Gates + "\n" + Proof, Unclear },
            { "- run: echo clearing\n" + Gates + "\n" + Proof, Unclear },

            // order: clearing after the run deletes the evidence; proving
            // before it reads whatever was there already
            { Gates + "\n" + Clear + "\n" + Proof, Unclear },
            { Clear + "\n" + Proof + "\n" + Gates, Missing },

            // a step BETWEEN either neighbour and the run. The first puts back
            // what the clearing removed; the second writes the file the run did
            // not. Both are why the neighbours are immediate rather than eventual.
            { Clear + "\n- run: touch gate-results/gates.trx\n" + Gates + "\n" + Proof, Unclear },
            { Clear + "\n" + Gates + "\n- run: touch gate-results/gates.trx\n" + Proof, Missing },

            // and neither neighbour may be skipped or tolerated
            { "- run: rm -rf gate-results\n  if: ${{ false }}\n" + Gates + "\n" + Proof,
              "clears the results directory carries `if`" },
            { Clear + "\n" + Gates + "\n- run: test -f gate-results/gates.trx\n  continue-on-error: true",
              "proves the gate run happened carries `continue-on-error`" },
        };
    }

    /// <summary>
    /// The other direction: the committed shape — clear, run, consume — is not
    /// refused, so the refusals above are about evidence untied to the run
    /// rather than about writing a result file at all.
    /// </summary>
    [Fact]
    public void ARunWhoseEvidenceIsItsOwn_IsNotRefused()
    {
        var reading = DraftProofJob.Of([("probe.yml", GateJob(Clear + "\n" + Gates + "\n" + Proof))]);

        Assert.Empty(reading.Refusals);
    }

    /// <summary>
    /// A proof step that can be skipped, or whose failure is tolerated, proves
    /// nothing: the job concludes green with the evidence unexamined.
    /// </summary>
    [Theory]
    [InlineData("if", "if: github.event.pull_request.draft == false")]
    [InlineData("continue-on-error", "continue-on-error: true")]
    public void AProofStepThatCanBeSkippedOrTolerated_Refuses(string key, string line)
    {
        var reading = DraftProofJob.Of([("probe.yml", GateJob(
            Clear + "\n" + Gates + "\n- name: Proof\n  " + line + "\n  run: test -f gate-results/gates.trx"))]);

        Assert.DoesNotContain(
            reading.Refusals,
            refusal => refusal.Contains("cannot be read as YAML", StringComparison.Ordinal));

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains($"proves the gate run happened carries `{key}`", StringComparison.Ordinal));
    }

    /// <summary>
    /// A test step that can be skipped, or whose failure is tolerated, leaves
    /// the job green having run nothing — the state this whole gate exists to
    /// make impossible.
    /// </summary>
    [Theory]
    [InlineData("if", "if: github.event.pull_request.draft == false")]
    [InlineData("continue-on-error", "continue-on-error: true")]
    public void ATestStepThatCanBeSkippedOrTolerated_Refuses(string key, string line)
    {
        var reading = DraftProofJob.Of([("probe.yml", $"""
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              gate:
                runs-on: ubuntu-latest
                steps:
                  - name: Gates
                    {line}
                    run: dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X' -- RunConfiguration.TreatNoTestsAsError=true
            """)]);

        Assert.DoesNotContain(
            reading.Refusals,
            refusal => refusal.Contains("cannot be read as YAML", StringComparison.Ordinal));

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains($"carries `{key}`", StringComparison.Ordinal));
    }

    /// <summary>
    /// A line that NAMES the test command without running it is refused rather
    /// than ignored: <c>echo dotnet test …</c> carries the same words and runs
    /// nothing, and crediting its project and filter reports on a selection that
    /// never happens.
    /// </summary>
    [Fact]
    public void ACommandThatOnlyNamesDotnetTest_Refuses()
    {
        var reading = DraftProofJob.Of([("probe.yml", """
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              gate:
                runs-on: ubuntu-latest
                steps:
                  - run: echo dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X'
            """)]);

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains("cannot say executes it", StringComparison.Ordinal));
    }

    /// <summary>
    /// A command that narrows the selection must also carry the guard that makes
    /// an empty selection fail, or a filter matching nothing exits zero and the
    /// job reports green having run no test at all.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(" -- RunConfiguration.TreatNoTestsAsError=false")]
    public void AFilteringCommandWithoutTheEmptyRunGuard_Refuses(string tail)
    {
        var reading = DraftProofJob.Of([("probe.yml", $"""
            on:
              pull_request:
                types: [opened, synchronize, ready_for_review]
            jobs:
              gate:
                runs-on: ubuntu-latest
                steps:
                  - run: dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X'{tail}
            """)]);

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains("would then exit zero", StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>on: pull_request</c> and <c>on: [push, pull_request]</c> are legal and
    /// name the trigger with no mapping to look under. Reading them as "no
    /// pull_request trigger" would drop a whole workflow out of the population in
    /// silence, which is the one direction that cannot be allowed to be quiet.
    /// </summary>
    [Theory]
    [InlineData("on: pull_request")]
    [InlineData("on: [push, pull_request]")]
    public void ATriggerWrittenWithoutAMapping_Refuses(string trigger)
    {
        var reading = DraftProofJob.Of([("probe.yml", $"""
            {trigger}
            jobs:
              gate:
                runs-on: ubuntu-latest
                steps:
                  - run: echo gate
            """)]);

        Assert.Contains(
            reading.Refusals,
            refusal => refusal.Contains("rather than a mapping", StringComparison.Ordinal));
    }

    // ---- the readings the whole file rests on -------------------------------

    /// <summary>
    /// The bound under all three readings the draft-proof set rests on — the job
    /// guards, the <c>needs</c> closure, and the commands a draft-reachable step
    /// runs — plus the keys and arguments each of them reads.
    /// </summary>
    [Fact]
    public void EveryShapeTheDraftProofSetRestsOn_IsOneThisReaderUnderstands()
    {
        var refusals = DraftProofJob.Refusals();

        Assert.True(
            refusals.Count == 0,
            "The set of jobs a draft pull request runs, and what they select, rests on shapes this "
            + "reader cannot classify:\n" + string.Join('\n', refusals)
            + "\nTeach the reader the shape, or the set is a guess.");
    }

    /// <summary>
    /// The claim the whole file rests on, re-taken over every pull-request
    /// workflow rather than over the one this class reads by name.
    /// </summary>
    [Fact]
    public void ExactlyOneJob_RunsOnADraftPullRequest()
    {
        var running = DraftProofJob.JobsRunningOnADraft();

        Assert.True(
            running.Count == 1,
            "Exactly one job in .github/workflows/ is meant to run on a draft pull request, and "
            + running.Count + " do: " + string.Join(", ", running)
            + ". A second one reports a real result on a draft that no gate here reads; none at all "
            + "means a draft head carries only skipped-and-satisfying checks.");

        Assert.Equal("dotnet-tests.yml: workflow-gates", running[0]);
    }

    /// <summary>
    /// A job that runs on a draft and not on a ready pull request never reports
    /// a real result on the head a merge reads, so it cannot stand in for a ready
    /// run — it inverts the mitigation the rest of this file rests on.
    /// </summary>
    [Fact]
    public void NoJob_RunsOnlyOnDrafts()
    {
        var inverted = DraftProofJob.JobsSkippingReadyPullRequests();

        Assert.True(
            inverted.Count == 0,
            "These jobs run on a draft pull request and skip a ready one: "
            + string.Join(", ", inverted)
            + ". A job guarded that way is skipped on the head a merge reads, and a skipped job "
            + "satisfies a required status check, so its real result never reaches a merge.");
    }

    /// <summary>
    /// The draft guard and the trigger list are one mitigation, and this holds
    /// the half that fails OPEN.
    ///
    /// <para>A guarded job is skipped on a draft, and a skipped job satisfies a
    /// required status check — so a draft head carries a full set of greens over
    /// having run nothing. <c>ready_for_review</c> is the only event that
    /// produces a run once the pull request stops being a draft. Drop it and
    /// those greens stand into a merge, with no run to replace them and nothing
    /// red anywhere.</para>
    ///
    /// <para>Losing any other trigger fails the other way — no run at all, so a
    /// required check never reports — which is why this names one event rather
    /// than pinning the list. Naming <c>types</c> AT ALL replaces GitHub's
    /// defaults, and those do not carry <c>ready_for_review</c>, so an absent
    /// list is the same escape.</para>
    /// </summary>
    [Fact]
    public void TheDraftMitigation_KeepsTheEventThatEndsIt()
    {
        var guarded = Jobs()
            .Select(job => (Name: ((YamlScalarNode)job.Key).Value, Guard: WorkflowYaml.Scalar(job.Value, "if")))
            .Where(job => job.Guard is not null
                && DraftProofJob.Understand(DraftProofJob.Normalize(job.Guard)) is null or { OnDraft: false })
            .Select(job => job.Name!)
            .ToList();

        Assert.True(
            guarded.Count > 0,
            "No job in " + DraftProofJob.TestWorkflowPath + " skips drafts any more, so the mitigation "
            + "this asserts has no subject. Delete this gate with the guards, or say which job still "
            + "needs it.");

        var pullRequest = WorkflowYaml.Child(
            WorkflowYaml.Child(WorkflowYaml.Root(DraftProofJob.TestWorkflowPath), "on"), "pull_request");

        Assert.True(
            pullRequest is not null,
            DraftProofJob.TestWorkflowPath + " no longer triggers on 'pull_request' at all. That is the "
            + "fail-SAFE direction — no run means a required check never reports and a merge is blocked "
            + "— but it is not the mitigation this asserts, so restore the trigger before reading this.");

        Assert.True(
            WorkflowYaml.Child(pullRequest, "types") is YamlSequenceNode,
            DraftProofJob.TestWorkflowPath + " lists no 'on.pull_request.types', so GitHub's defaults "
            + "apply and they do not carry 'ready_for_review'. These jobs skip drafts and are skipped "
            + "on a draft head: " + string.Join(", ", guarded) + ". Nothing would then run when the "
            + "pull request leaves draft, and a merge reads the checks that head already carries.");

        var listed = ((YamlSequenceNode)WorkflowYaml.Child(pullRequest, "types")!).Children
            .OfType<YamlScalarNode>()
            .Select(type => type.Value!)
            .ToList();

        Assert.True(
            listed.Contains("ready_for_review", StringComparer.Ordinal),
            DraftProofJob.TestWorkflowPath + " triggers on " + string.Join(", ", listed) + ", which does "
            + "not include 'ready_for_review'. These jobs skip drafts and are skipped on a draft head: "
            + string.Join(", ", guarded) + ". Nothing then runs when the pull request leaves draft, so a "
            + "merge reads the checks that head already carries — which, on the assumption stated in "
            + "this class's 'What it does not hold', is what lets it through.");
    }

    private static IEnumerable<KeyValuePair<YamlNode, YamlNode>> Jobs()
    {
        var jobs = (YamlMappingNode)WorkflowYaml.Child(
            WorkflowYaml.Root(DraftProofJob.TestWorkflowPath), "jobs")!;

        Assert.NotEmpty(jobs.Children);
        return jobs.Children;
    }

    /// <summary>
    /// A workflow whose draft-running job, or that job's test step, carries one
    /// key. Used to ask what this reader does about a key it may never have met.
    /// </summary>
    private static string SyntheticWorkflow(string surface, string key)
    {
        var command = "dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X'"
            + " -- RunConfiguration.TreatNoTestsAsError=true";

        return surface == "job"
            ? $"""
                on:
                  pull_request:
                    types: [opened, synchronize, ready_for_review]
                jobs:
                  gate:
                    {key}: probe
                    runs-on: ubuntu-latest
                    steps:
                      - run: {command}
                """
            : $"""
                on:
                  pull_request:
                    types: [opened, synchronize, ready_for_review]
                jobs:
                  gate:
                    runs-on: ubuntu-latest
                    steps:
                      - {key}: probe
                        run: {command}
                """;
    }
}
