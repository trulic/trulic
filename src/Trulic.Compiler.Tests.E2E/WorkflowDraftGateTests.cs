using System.Reflection;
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
/// One surface more, and it is not GitHub's: a project can name a
/// <c>.runsettings</c> through <c>RunSettingsFilePath</c> in its own MSBuild
/// file, which reaches the runner without appearing on any command line. Every
/// reader here reads workflows, so that route is outside all of them.
/// <c>WorkflowMutationHonestyTests</c> states its GitHub-owned facts the same
/// way.</para>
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

        foreach (var key in WorkflowSchema.DeclaredKeys()
            .Where(key => key.StartsWith("job:", StringComparison.Ordinal)
                || key.StartsWith("step:", StringComparison.Ordinal)))
        {
            data.Add(key);
        }

        return data;
    }

    /// <summary>
    /// The read set is exactly this. A table that grew silently would refuse
    /// less each time it grew, and a refusal that refuses nothing passes
    /// whatever it is handed.
    /// </summary>
    /// <remarks>
    /// Both halves are pinned. Whether an entry is READ is as much the contract
    /// as whether it is present: marking a key read exempts it from the
    /// staleness guard below, and moves it from "cannot matter" to "is read".
    /// </remarks>
    [Fact]
    public void TheReadSet_IsExactly()
    {
        string[] keys =
        [
            "job:defaults", "job:if", "job:needs", "job:runs-on", "job:steps", "job:strategy",
            "step:env", "step:if", "step:name", "step:run", "step:timeout-minutes", "step:uses",
            "step:with",
            "workflow:concurrency", "workflow:env", "workflow:jobs", "workflow:name", "workflow:on",
        ];

        string[] read =
        [
            "job:defaults", "job:if", "job:needs", "job:steps",
            "step:if", "step:run",
            "workflow:jobs", "workflow:on",
        ];

        string[] arguments =
        [
            "--", "--configuration", "--filter", "--no-build", "--settings", "-c", "-s",
            "runsettings:RunConfiguration.TreatNoTestsAsError",
        ];

        Assert.Equal(keys, DraftProofJob.RecognizedKeys.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(
            read,
            DraftProofJob.RecognizedKeys.Where(entry => entry.Value.ReadByTheGate)
                .Select(entry => entry.Key).OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(
            arguments,
            DraftProofJob.RecognizedArguments.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    /// <summary>Every entry names a surface this reader meets and gives a reason.</summary>
    [Fact]
    public void EveryEntryInTheReadSet_NamesASurfaceAndAnswers()
    {
        foreach (var (key, disposition) in DraftProofJob.RecognizedKeys)
        {
            Assert.True(
                key.StartsWith("workflow:", StringComparison.Ordinal)
                || key.StartsWith("job:", StringComparison.Ordinal)
                || key.StartsWith("step:", StringComparison.Ordinal),
                key + " names no surface this reader reads.");
            Assert.False(string.IsNullOrWhiteSpace(disposition.Reason), key + " carries no reason.");
        }

        foreach (var (key, disposition) in DraftProofJob.RecognizedArguments)
        {
            Assert.False(string.IsNullOrWhiteSpace(disposition.Reason), key + " carries no reason.");
        }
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
                var wantsDraft = (value == "true") == (op == "==");
                data.Add($"github.event.pull_request.draft {op} {value}", wantsDraft, !wantsDraft, false);
            }
        }

        // The event group is a character class rather than an alternation, so
        // its axis is the one distinction this reader draws: the event that
        // carries a draft flag, and any other.
        foreach (var op in Alternatives(DraftProofJob.EventNameTest, "op"))
        {
            foreach (var name in new[] { "pull_request", "push" })
            {
                var wanted = (name == "pull_request") == (op == "==");
                data.Add($"github.event_name {op} '{name}'", wanted, wanted, false);
            }
        }

        return data;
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
    [InlineData("--logger trx")]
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
                  - run: dotnet test src/Some.Tests/Some.Tests.csproj {argument} --filter 'FullyQualifiedName~X'
            """)]);

        Assert.NotEmpty(reading.Refusals);
    }

    /// <summary>
    /// A test step that can be skipped, or whose failure is tolerated, leaves
    /// the job green having run nothing — the state this whole gate exists to
    /// make impossible.
    /// </summary>
    [Theory]
    [InlineData("    if: github.event.pull_request.draft == false\n")]
    [InlineData("    continue-on-error: true\n")]
    public void ATestStepThatCanBeSkippedOrTolerated_Refuses(string key)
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
            {key}        run: dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X'
            """)]);

        Assert.NotEmpty(reading.Refusals);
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
        var command = "dotnet test src/Some.Tests/Some.Tests.csproj --filter 'FullyQualifiedName~X'";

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
