using System.Collections.Frozen;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Which jobs a draft pull request still runs, and what each of them selects.
/// </summary>
/// <remarks>
/// <b>The rule is refuse what has not been proven read, and it is applied to the
/// SET OF THINGS READ as much as to the values they carry.</b> Refusing an
/// unrecognised guard while silently ignoring every other key on the job leaves
/// the enumeration where it always was, one level up: each shape somebody thinks
/// of gets an arm, and everything nobody thought of is credited. So this reader
/// carries a disposition table — <see cref="RecognizedKeys"/> for the YAML keys,
/// <see cref="RecognizedArguments"/> for the words of a <c>dotnet test</c>
/// command — where every entry is <c>Read</c> or <c>Dismissed</c> with a reason,
/// and anything absent refuses by name. <c>WorkflowCrashDumps.RecognizedKeys</c>
/// is the same shape over the same files, and it is the reason a
/// <c>continue-on-error</c> planted on the gates step is caught while a
/// <c>step:if</c> was not.
/// <para>
/// <b>The three readings.</b> A guard is split on <c>&amp;&amp;</c> and each
/// conjunct classified for what it does to two questions — does the job run on a
/// DRAFT pull request, and on a READY one. Polarity comes from the operator, so
/// <c>draft == true</c> is read as running on drafts, which is what it does.
/// <c>needs</c> is resolved as a closure, because GitHub skips a job whose
/// dependencies were skipped unless its condition continues it. A
/// <c>--filter</c> is evaluated only as a single <c>FullyQualifiedName~</c>
/// clause; VSTest's grammar also has <c>!~</c>, <c>&amp;</c> and <c>|</c>, and a
/// reader that scrapes inclusion clauses out of an expression it does not
/// evaluate reports on a filter that is not the committed one.
/// </para>
/// <para>
/// <b>Scope of each reading.</b> Workflow and job keys are classified on every
/// job of every workflow a pull request triggers, because the draft-reachable
/// set is computed over all of them. Step keys and command arguments are
/// classified only on the jobs that reach a draft head, because only those
/// steps' commands are ever credited — a filter on a job a draft skips selects
/// nothing on a draft head.
/// </para>
/// <para>
/// <b>What the reading cannot see.</b> A step that hides its command behind
/// <c>uses:</c> or a script file yields no command, which fails
/// <see cref="AssertSelects"/> rather than passing it. Every route a selection
/// property is known to take is read: the command line, the project and the
/// files a build implicitly imports, and the environment at all three workflow
/// scopes — MSBuild imports environment variables as properties, so the last of
/// those is the same route arriving from outside the project. An <c>Import</c>
/// is refused rather than followed.
/// <para>
/// <b>What stays outside is one thing, and it is judgement:</b> a property
/// reaching the runner under a name carrying none of the family's tokens.
/// MSBuild has no closed set of property names, so that bound cannot be derived
/// — it is the load-bearing judgement of this whole reading, and it has been
/// wrong twice: once at one token, once at two.
/// </para>
/// </para>
/// </remarks>
internal static class DraftProofJob
{
    /// <summary>The workflow whose own triggers this repository reasons about by name.</summary>
    public const string TestWorkflowPath = ".github/workflows/dotnet-tests.yml";

    /// <summary>What this reader does about one key or argument.</summary>
    /// <remarks>
    /// <c>ReadByTheGate</c> and the reason are separate fields because they are
    /// separate facts: carrying the category inside the sentence would let a
    /// rewording reclassify the entry.
    /// </remarks>
    public sealed record Disposition(bool ReadByTheGate, string Reason, bool TakesAValue = false);

    private static Disposition Read(string reason, bool takesAValue = false) => new(true, reason, takesAValue);

    private static Disposition Dismissed(string reason, bool takesAValue = false) => new(false, reason, takesAValue);

    /// <summary>
    /// Every workflow, job and step key this reading depends on, and every key
    /// it has decided cannot affect the answer. A key absent from this table
    /// refuses the whole reading by name.
    /// </summary>
    public static readonly FrozenDictionary<string, Disposition> RecognizedKeys =
        new Dictionary<string, Disposition>(StringComparer.Ordinal)
        {
            ["workflow:on"] = Read("the triggers decide whether a draft reaches this file at all"),
            ["workflow:jobs"] = Read("the jobs it declares are what this reader classifies"),
            ["on:pull_request"] = Read("the only trigger a draft pull request can fire"),
            ["pull_request:types"] = Read(
                "the events listed decide whether a pushed draft head reaches this file, and whether the "
                + "head that ends the draft produces a run at all"),
            ["workflow:name"] = Dismissed("display only"),
            ["workflow:concurrency"] = Dismissed(
                "cancels a superseded run of the same ref; it cannot change which jobs THIS run contains"),

            ["job:if"] = Read("the guard, classified for a draft head and a ready one"),
            ["job:needs"] = Read("a skipped dependency skips the job, with no guard to inspect"),
            ["job:steps"] = Read("the steps carry the commands"),
            ["job:runs-on"] = Dismissed("picks the runner; the command is read as literal text, never run"),
            ["job:strategy"] = Dismissed(
                "expands the job into cells that run these same steps, so every cell answers alike"),
            ["job:defaults"] = Read("refused on a draft-reachable job, because a default shell or directory moves what its command means"),
            ["step:run"] = Read("the command"),
            ["step:if"] = Read("refused on a step that runs the tests: the job stays green with the step skipped"),
            ["step:continue-on-error"] = Read(
                "refused on a step that runs the tests: a tolerated failure is a skipped result wearing "
                + "another hat, and the job concludes green either way"),
            ["step:uses"] = Dismissed(
                "runs an action rather than a shell command, so it yields no command to credit"),
            ["step:with"] = Dismissed("configures the action a `uses` step runs"),
            ["step:name"] = Dismissed("display only"),
            ["workflow:env"] = Read(
                "MSBuild imports environment variables as properties, so a name in the selection family "
                + "set here reaches the runner exactly as the property would"),
            ["job:env"] = Read("the same route, at job scope"),
            ["step:env"] = Read("the same route, at the scope closest to the command"),
            ["step:timeout-minutes"] = Dismissed("marks the step failed on timeout, which is a red"),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Every word of a <c>dotnet test</c> command on a draft-reachable job that
    /// this reading depends on or has decided cannot affect it. A word absent
    /// from this table refuses by name — which is what makes the NEXT runner
    /// argument fail loudly rather than silently.
    /// </summary>
    public static readonly FrozenDictionary<string, Disposition> RecognizedArguments =
        new Dictionary<string, Disposition>(StringComparer.Ordinal)
        {
            ["--filter"] = Read("the selection; only a single FullyQualifiedName~ clause is evaluated", takesAValue: true),
            ["--settings"] = Read(
                "refused: a runsettings TestCaseFilter is ANDed with --filter, so it carries the exclusion "
                + "clause --filter refuses, from outside the string --filter inspects",
                takesAValue: true),
            ["-s"] = Read("refused: the short spelling of --settings", takesAValue: true),
            ["-c"] = Dismissed("chooses the build configuration; it selects no tests", takesAValue: true),
            ["--configuration"] = Dismissed("chooses the build configuration; it selects no tests", takesAValue: true),
            ["--no-build"] = Dismissed("skips the build; it selects no tests"),
            ["--"] = Read("everything after it is a RunSettings argument, read below"),
            [EmptyRunGuardEntry] = Read(
                "the empty-run guard: a filtering command must carry it set to true, or a selection matching "
                + "nothing exits zero"),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Every MSBuild property in the selection family this reader has a reason
    /// for. Every family property is refused; this supplies the reason for the
    /// ones that have been looked into, and a family member absent from it is
    /// refused as unclassified.
    /// </summary>
    /// <remarks>
    /// A REASONS table rather than a disposition table, deliberately. The other
    /// two tables carry a <c>Read</c>/<c>Dismissed</c> flag because the reader
    /// branches on the name — some keys and arguments genuinely cannot change
    /// the answer. Here the reader branches on the FAMILY, and every member of
    /// it is refused, so a per-entry flag would have exactly one value and
    /// nothing could contradict it. Adding one was tried: the theory holding it
    /// derived its own cases from the flag under test, so relabelling an entry
    /// removed the case that would have caught it. An inert flag is the defect
    /// this pull request spent a round removing; the honest shape here is no
    /// flag.
    /// <para>
    /// The day a family property genuinely cannot reach the selection, it gets a
    /// permitted set of its own, and the reader branches on membership of THAT —
    /// a claim with two sides.
    /// </para>
    /// </remarks>
    public static readonly FrozenDictionary<string, string> RecognizedMsBuildProperties =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RunSettingsFilePath"] =
                "it names a runsettings file, whose TestCaseFilter is ANDed with --filter",
            ["VSTestSetting"] =
                "it is the property the SDK's own test targets read for --settings, so it names a "
                + "runsettings file by the other documented spelling",
            ["VSTestTestCaseFilter"] =
                "it is the property --filter itself maps to, so it narrows the run directly",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The conjunct spellings that make a job survive a skipped dependency.
    /// Named rather than matched, so the pin can cross them with the rest of the
    /// grammar.
    /// </summary>
    public static readonly FrozenSet<string> ContinuationForms =
        new[] { "always()", "!cancelled()", "! cancelled()" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>A test of the pull request's draft flag.</summary>
    public static readonly Regex DraftTest = new(
        @"^github\.event\.pull_request\.draft (?<op>==|!=) (?<value>true|false)$", RegexOptions.Compiled);

    /// <summary>A test of the event that started the run.</summary>
    public static readonly Regex EventNameTest = new(
        @"^github\.event_name (?<op>==|!=) '(?<event>[A-Za-z_]+)'$", RegexOptions.Compiled);

    /// <summary>The files MSBuild and NuGet import into a project without being asked.</summary>
    private static readonly string[] ImplicitlyImported =
        ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    /// <summary>The RunSettings key that makes an empty selection fail the run.</summary>
    private const string EmptyRunGuard = "RunConfiguration.TreatNoTestsAsError";

    private const string EmptyRunGuardEntry = "runsettings:" + EmptyRunGuard;

    /// <summary>
    /// The MSBuild property names that can reach a test runner's selection. A
    /// name carrying any of these tokens belongs to the family, and a family
    /// member the reasons table has not classified is refused rather than
    /// credited.
    /// </summary>
    /// <remarks>
    /// <b>Three tokens, one per runner surface.</b> <c>RunSettings</c> and
    /// <c>VSTest</c> cover the VSTest route — <c>RunSettingsFilePath</c> was
    /// once the only name spelled here, and <c>VSTestSetting</c> reproduced the
    /// whole escape one synonym over. <c>TestingPlatform</c> covers the other
    /// runner: <c>dotnet test</c> switches onto Microsoft.Testing.Platform
    /// through <c>TestingPlatformDotnetTestSupport</c>, and
    /// <c>TestingPlatformCommandLineArguments</c> then passes a filter from the
    /// project file carrying neither VSTest token.
    /// <para>
    /// <b>This set is judgement, and it is the load-bearing judgement of the
    /// whole MSBuild reading.</b> MSBuild has no closed set of property names to
    /// derive from, so a refuse-by-default over ALL properties would refuse
    /// every project in the tree. The bound is therefore a token list, and the
    /// honest statement of it is that a route carrying a filter under a name
    /// with none of these tokens is outside every reader here.
    /// </para>
    /// </remarks>
    private static readonly Regex SelectionPropertyFamily = new(
        "RunSettings|VSTest|TestingPlatform", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The whole value of a <c>--filter</c> argument this reader evaluates.</summary>
    private static readonly Regex UnderstoodFilter = new(
        @"^FullyQualifiedName~[A-Za-z0-9_.]+$", RegexOptions.Compiled);

    /// <summary>What one conjunct of a guard says about the two heads that matter.</summary>
    public readonly record struct Clause(bool OnDraft, bool OnReady, bool ContinuesPastSkippedNeeds);

    /// <summary>
    /// One <c>dotnet test</c> command in a job a draft pull request runs: the
    /// project it names and the filter it passes. <c>Term</c> is null when the
    /// command passes no filter, which selects every test the project has.
    /// </summary>
    /// <remarks>
    /// Project and term travel TOGETHER because "selected by" is one question.
    /// Read separately, a job repointed at another project still answers yes to
    /// a term matched somewhere else in the file.
    /// </remarks>
    public sealed record Selection(string Workflow, string Job, string Project, string? Term);

    /// <summary>Everything one pass over a set of workflows concluded.</summary>
    public sealed record Reading(
        IReadOnlyList<string> Refusals,
        IReadOnlyList<Selection> Selections,
        IReadOnlyList<string> JobsOnADraft,
        IReadOnlyList<string> JobsOnlyOnDrafts);

    private readonly record struct JobFacts(
        bool OnDraft, bool OnReady, bool ContinuesPastSkippedNeeds, List<string> Needs);

    /// <summary>
    /// The committed workflows, read through the one enumerator this assembly
    /// has for that directory.
    /// </summary>
    /// <remarks>
    /// <c>WorkflowCrashDumps.ReadWorkflows</c> already answers "which files are
    /// the workflows", and it answers it for both extensions GitHub loads. A
    /// second, narrower enumerator here would be two readers disagreeing about
    /// one population, with the narrower one making the claim — which is the
    /// defect <see cref="WorkflowYaml"/> exists to prevent.
    /// </remarks>
    public static Reading Committed()
    {
        var reading = Of(WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));
        var refusals = reading.Refusals.ToList();

        foreach (var selection in reading.Selections.Where(selection => selection.Project.Length > 0))
        {
            refusals.AddRange(SelectionNamedByTheProject(selection));
        }

        return reading with { Refusals = refusals };
    }

    /// <summary>
    /// The second route to the runner's selection: named by the project rather
    /// than on the command line.
    /// </summary>
    /// <remarks>
    /// <c>--settings</c> is refused on argv, and a runsettings
    /// <c>TestCaseFilter</c> is ANDed with <c>--filter</c> — so a project that
    /// names one through MSBuild removes tests from this job, and from every
    /// other job running that project, with the committed command line
    /// untouched. Nothing in the tree sets any such property today, so the whole
    /// reading is inert on arrival, which is the point.
    /// <para>
    /// The bound: the project file and the directory files MSBuild and NuGet
    /// import implicitly, from the project's directory up to the repository
    /// root. An <c>Import</c> element is NOT followed, and is refused rather
    /// than passed over, so a property one file further out cannot arrive
    /// unseen.
    /// </para>
    /// </remarks>
    private static IEnumerable<string> SelectionNamedByTheProject(Selection selection)
    {
        var root = GoldenFile.RepoRoot();
        var project = Path.Combine(root, selection.Project.Replace('/', Path.DirectorySeparatorChar));
        var where = $"  {selection.Workflow}: job '{selection.Job}'";

        if (!File.Exists(project))
        {
            yield return $"{where} runs `{selection.Project}`, which this repository does not contain, "
                + "so what it configures is not read.";
            yield break;
        }

        foreach (var file in MsBuildFilesFor(project, root))
        {
            foreach (var refusal in RefusalsInMsBuildFile(where, Path.GetFileName(file), File.ReadAllText(file)))
            {
                yield return refusal;
            }
        }
    }

    /// <summary>
    /// What one MSBuild file says that this reader must not credit: a property
    /// in the selection family it has not classified, one it has classified as
    /// reaching the runner, or an <c>Import</c> carrying the question somewhere
    /// this reader does not follow.
    /// </summary>
    /// <remarks>
    /// The file is PARSED rather than searched. A comment mentioning one of
    /// these words is not a property, and a reader that matched text would
    /// refuse on prose — this repository already carries such a comment.
    /// </remarks>
    public static IEnumerable<string> RefusalsInMsBuildFile(string where, string fileName, string xml)
    {
        var document = Parsed(xml, out var unreadable);

        if (document is null)
        {
            yield return $"{where} runs a project whose {fileName} cannot be read as XML — {unreadable}";
            yield break;
        }

        foreach (var element in document.Descendants())
        {
            var name = element.Name.LocalName;

            if (string.Equals(name, "Import", StringComparison.Ordinal))
            {
                yield return $"{where} runs a project whose {fileName} carries an `Import`, which this "
                    + "reader does not follow. A property reaching the runner from the imported file "
                    + "would arrive unseen.";
                continue;
            }

            if (!SelectionPropertyFamily.IsMatch(name))
            {
                continue;
            }

            yield return RecognizedMsBuildProperties.TryGetValue(name, out var reason)
                ? $"{where} runs a project whose {fileName} sets `{name}` — {reason}. That selects tests "
                    + "without appearing on the command line this reader evaluates."
                : $"{where} runs a project whose {fileName} sets `{name}`, a property in the runsettings "
                    + "family this reader has never classified. Answer it in "
                    + "DraftProofJob.RecognizedMsBuildProperties, or move it out of the family.";
        }
    }

    private static XDocument? Parsed(string xml, out string? unreadable)
    {
        try
        {
            unreadable = null;
            return XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException error)
        {
            unreadable = error.Message;
            return null;
        }
    }

    /// <summary>
    /// The project, and the directory files a build of it imports without being
    /// asked: MSBuild's two, and NuGet's central-package file.
    /// </summary>
    /// <remarks>
    /// These three names are MSBuild's and NuGet's own implicit-import contract,
    /// not files somebody remembered. Everything else arrives through an
    /// <c>Import</c>, and an <c>Import</c> is refused rather than followed.
    /// </remarks>
    private static IEnumerable<string> MsBuildFilesFor(string project, string root)
    {
        yield return project;

        for (var directory = Path.GetDirectoryName(project);
            directory is not null && directory.StartsWith(root, StringComparison.Ordinal);
            directory = Path.GetDirectoryName(directory))
        {
            foreach (var implicitFile in ImplicitlyImported)
            {
                var properties = Path.Combine(directory, implicitFile);
                if (File.Exists(properties))
                {
                    yield return properties;
                }
            }
        }
    }

    /// <summary>One pass over workflows given as text, so the reading is testable.</summary>
    public static Reading Of(IEnumerable<(string Workflow, string Yaml)> workflows)
    {
        var refusals = new List<string>();
        var selections = new List<Selection>();
        var onADraft = new List<string>();
        var onlyOnDrafts = new List<string>();

        foreach (var (name, yaml) in workflows)
        {
            if (WorkflowYaml.Parse(yaml, out var unreadable) is not { } document)
            {
                refusals.Add($"  {name}: cannot be read as YAML — {unreadable}");
                continue;
            }

            if (WorkflowValue(document, "on") is not { } triggers)
            {
                refusals.Add($"  {name}: has no top-level `on:` key, so which events reach it is not read.");
                continue;
            }

            // `on: pull_request` and `on: [push, pull_request]` are both legal
            // and both name the trigger without a mapping to look under. Asking
            // a scalar or a sequence for a child yields nothing, which would
            // read as "this workflow has no pull_request trigger" — the one
            // answer that removes a whole file from the population in silence.
            if (triggers is not YamlMappingNode)
            {
                refusals.Add(
                    $"  {name}: writes `on:` as a {(triggers is YamlSequenceNode ? "sequence" : "scalar")} "
                    + "rather than a mapping. This reader looks up the pull_request trigger under a "
                    + "mapping, so that spelling would drop the whole workflow out of the population.");
                continue;
            }

            if (OnValue(triggers, "pull_request") is not { } trigger)
            {
                continue;
            }

            Classify(document, "workflow", name, refusals);

            if (!ReachesAPushedHead(trigger, name, refusals))
            {
                continue;
            }

            if (WorkflowValue(document, "jobs") is not YamlMappingNode declared)
            {
                refusals.Add($"  {name}: declares no jobs mapping.");
                continue;
            }

            var jobs = new Dictionary<string, JobFacts>(StringComparer.Ordinal);

            foreach (var entry in declared.Children)
            {
                var job = ((YamlScalarNode)entry.Key).Value!;
                Classify(entry.Value, "job", $"{name}: job '{job}'", refusals);
                var clause = ClassifyGuard((JobValue(entry.Value, "if") as YamlScalarNode)?.Value, name, job, refusals);
                jobs[job] = new JobFacts(
                    clause.OnDraft, clause.OnReady, clause.ContinuesPastSkippedNeeds, Needs(entry.Value));
            }

            // Every needs edge is validated for every job, independently of
            // whether reachability short-circuits: a continuation arm or an
            // early false would otherwise skip the very edge that is broken.
            foreach (var (job, facts) in jobs)
            {
                foreach (var need in facts.Needs.Where(need => !jobs.ContainsKey(need)))
                {
                    refusals.Add($"  {name}: job '{job}' needs '{need}', which the workflow does not declare.");
                }
            }

            foreach (var cycle in Cycles(jobs))
            {
                refusals.Add($"  {name}: jobs {cycle} form a `needs` cycle, which this reader does not resolve.");
            }

            foreach (var job in jobs.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                if (jobs[job].OnDraft && !jobs[job].OnReady)
                {
                    onlyOnDrafts.Add($"{name}: {job}");
                }

                if (!RunsOnADraft(job, jobs, []))
                {
                    continue;
                }

                onADraft.Add($"{name}: {job}");
                EnvironmentRefusals(WorkflowValue(document, "env"), $"  {name}", "the workflow", refusals);
                ReadJob(JobNamed(declared, job)!, name, job, selections, refusals);
            }
        }

        return new Reading(refusals, selections, onADraft, onlyOnDrafts);
    }

    // ---- the surfaces --------------------------------------------------------

    /// <summary>
    /// One accessor per surface, so that asking for a key NAMES the surface it
    /// is asked of.
    /// </summary>
    /// <remarks>
    /// The receiver's type cannot say which surface it is — a job and a step are
    /// both mappings — so a single accessor would leave "which keys does this
    /// reader read" answerable only as a set of bare names, and <c>job:if</c>
    /// could then be relabelled while <c>step:if</c> covered for it. Each
    /// accessor's name carries the surface, and
    /// <see cref="WorkflowDraftGateTests.EveryDisposition_MatchesWhatTheReaderActuallyReads"/>
    /// reads the pairs out of the IL.
    /// </remarks>
    private static YamlNode? WorkflowValue(YamlNode? node, string key) => WorkflowYaml.Child(node, key);

    private static YamlNode? OnValue(YamlNode? node, string key) => WorkflowYaml.Child(node, key);

    private static YamlNode? PullRequestValue(YamlNode? node, string key) => WorkflowYaml.Child(node, key);

    private static YamlNode? JobValue(YamlNode? node, string key) => WorkflowYaml.Child(node, key);

    private static YamlNode? StepValue(YamlNode? node, string key) => WorkflowYaml.Child(node, key);

    /// <summary>
    /// One job by name — a DATA lookup rather than a vocabulary one.
    /// </summary>
    /// <remarks>
    /// The two kinds of mapping lookup are different questions and the audit
    /// separates them by the call site. A <c>…Value</c> accessor asks for a
    /// schema key, so its key must be a literal and carries a disposition. A
    /// <c>…Named</c> accessor asks for a key the workflow author chose — a job
    /// name here — so its key must NOT be a literal, and there is no vocabulary
    /// to dispose of. Indexing the mapping directly would be neither, and
    /// <see cref="WorkflowDraftGateTests.EveryYamlRead_GoesThroughASurfaceAccessor"/>
    /// forbids it.
    /// </remarks>
    private static YamlNode? JobNamed(YamlNode? node, string name) => WorkflowYaml.Child(node, name);

    /// <summary>
    /// Environment values set at one scope a draft-reachable command runs under.
    /// </summary>
    /// <remarks>
    /// MSBuild imports the process environment as properties, so a variable
    /// named like a selection property IS that property — the same route as the
    /// project file, arriving from outside it. Measured: <c>env: VSTestSetting:</c>
    /// on the gates step removes the whole gate class from the job with every
    /// gate green.
    /// </remarks>
    private static void EnvironmentRefusals(YamlNode? env, string where, string scope, List<string> refusals)
    {
        if (env is not YamlMappingNode)
        {
            return;
        }

        foreach (var name in KeysOf(env).Where(name => SelectionPropertyFamily.IsMatch(name)))
        {
            refusals.Add($"{where} sets `{name}` in {scope}'s environment. MSBuild imports environment "
                + "variables as properties, so that selects tests without appearing on the command line "
                + "this reader evaluates"
                + (RecognizedMsBuildProperties.TryGetValue(name, out var reason) ? " — " + reason + "." : "."));
        }
    }

    /// <summary>The keys of a mapping, read through the one navigation this reader has.</summary>
    private static IEnumerable<string> KeysOf(YamlNode? node) =>
        node is YamlMappingNode mapping
            ? mapping.Children.Keys.OfType<YamlScalarNode>().Select(scalar => scalar.Value!)
            : [];

    // ---- the disposition table ---------------------------------------------

    /// <summary>
    /// Every key a node declares, answered against the table. A key with no
    /// entry refuses, because a key nobody has read about can do anything.
    /// </summary>
    private static void Classify(YamlNode node, string surface, string where, List<string> refusals)
    {
        if (node is not YamlMappingNode mapping)
        {
            return;
        }

        foreach (var key in mapping.Children.Keys.OfType<YamlScalarNode>().Select(scalar => scalar.Value!))
        {
            if (!RecognizedKeys.ContainsKey(surface + ":" + key))
            {
                refusals.Add(
                    $"  {where} declares `{key}`, which this reader has never classified, so the job "
                    + $"cannot be credited on it. Answer `{surface}:{key}` in DraftProofJob.RecognizedKeys: "
                    + "read it, or say why it cannot change which jobs a draft runs or what they select.");
            }
        }
    }

    /// <summary>
    /// Whether a pushed draft head reaches this workflow at all. A <c>types</c>
    /// list that is present in any shape other than a sequence naming
    /// <c>synchronize</c> is refused rather than read either way.
    /// </summary>
    private static bool ReachesAPushedHead(YamlNode trigger, string name, List<string> refusals)
    {
        var types = PullRequestValue(trigger, "types");

        if (types is null)
        {
            return true;
        }

        if (types is not YamlSequenceNode sequence)
        {
            refusals.Add(
                $"  {name}: on.pull_request.types is not a sequence, so which events reach this file is "
                + "not something this reader can say.");
            return false;
        }

        if (!Sequence(sequence).Contains("synchronize", StringComparer.Ordinal))
        {
            refusals.Add(
                $"  {name}: on.pull_request.types omits 'synchronize', so whether its jobs reach a pushed "
                + "draft head is not something this reader can say.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// One draft-reachable job: its step keys, the shapes that would let it
    /// report green having run nothing, and the commands it credits.
    /// </summary>
    private static void ReadJob(
        YamlNode job, string workflow, string name, List<Selection> selections, List<string> refusals)
    {
        if (JobValue(job, "defaults") is not null)
        {
            refusals.Add(
                $"  {workflow}: job '{name}' runs on a draft head and sets `defaults`, which moves the "
                + "shell or directory its commands run in; the commands are read as literal text.");
        }

        EnvironmentRefusals(JobValue(job, "env"), $"  {workflow}", $"job '{name}'", refusals);

        foreach (var step in (JobValue(job, "steps") as YamlSequenceNode)?.Children ?? [])
        {
            Classify(step, "step", $"{workflow}: a step of job '{name}'", refusals);
            EnvironmentRefusals(StepValue(step, "env"), $"  {workflow}", $"a step of job '{name}'", refusals);

            if ((StepValue(step, "run") as YamlScalarNode)?.Value is not { } run)
            {
                continue;
            }

            var lines = ShellScript.Commands(run).Select(ShellScript.Words).ToList();

            foreach (var mentioned in lines.Where(words => MentionsDotnetTest(words) && !RunsDotnetTest(words)))
            {
                refusals.Add(
                    $"  {workflow}: a step of job '{name}' names `dotnet test` in a command this reader "
                    + $"cannot say executes it: `{string.Join(' ', mentioned)}`. Crediting the project and "
                    + "filter of a line the shell does not run reports on a selection that never happens.");
            }

            var commands = lines.Where(RunsDotnetTest).ToList();

            if (commands.Count == 0)
            {
                continue;
            }

            // A test step that can be skipped, or whose failure is tolerated,
            // leaves the job green having run nothing — which is the state this
            // whole gate exists to make impossible.
            if (StepValue(step, "if") is not null)
            {
                refusals.Add(SkippableTestStep(workflow, name, "if"));
            }

            if (StepValue(step, "continue-on-error") is not null)
            {
                refusals.Add(SkippableTestStep(workflow, name, "continue-on-error"));
            }

            foreach (var command in commands)
            {
                selections.Add(ReadCommand(workflow, name, command, refusals));
            }
        }
    }

    private static string SkippableTestStep(string workflow, string job, string key) =>
        $"  {workflow}: the step of job '{job}' that runs `dotnet test` carries `{key}`, so the job can "
        + "conclude green with the tests skipped or their failure ignored.";

    /// <summary>
    /// A command this reader can say RUNS the tests: <c>dotnet test</c> is the
    /// command, not a word inside one.
    /// </summary>
    /// <remarks>
    /// <c>echo dotnet test …</c> carries the same words in the same order and
    /// runs nothing. Position is the only thing separating them, so position is
    /// what is read; a line that names the pair anywhere else is refused rather
    /// than ignored, because the difference between "no command here" and "a
    /// command whose execution this reader cannot establish" is the whole
    /// question.
    /// </remarks>
    private static bool RunsDotnetTest(List<string> words) =>
        words.Count > 1 && words[0] == "dotnet" && words[1] == "test";

    private static bool MentionsDotnetTest(List<string> words)
    {
        var at = words.IndexOf("test");
        return at > 0 && words[at - 1] == "dotnet";
    }

    /// <summary>
    /// The project and filter of one <c>dotnet test</c> command. Every word is
    /// answered against <see cref="RecognizedArguments"/>, so an argument that
    /// can reach the runner without this reader knowing refuses by name.
    /// </summary>
    private static Selection ReadCommand(
        string workflow, string name, List<string> words, List<string> refusals)
    {
        var where = $"  {workflow}: job '{name}'";
        var arguments = words[(words.IndexOf("test") + 1)..];
        string? project = null;
        string? term = null;
        string? guard = null;
        var afterSeparator = false;

        for (var index = 0; index < arguments.Count; index++)
        {
            var word = arguments[index];

            if (afterSeparator)
            {
                var key = word.Split('=')[0];
                if (!RecognizedArguments.ContainsKey("runsettings:" + key))
                {
                    refusals.Add(
                        $"{where} passes the RunSettings argument `{key}`, which this reader has never "
                        + "classified. Answer `runsettings:" + key + "` in DraftProofJob.RecognizedArguments.");
                }

                if (key == EmptyRunGuard)
                {
                    guard = word[(key.Length + 1)..];
                }

                continue;
            }

            if (!word.StartsWith('-'))
            {
                if (word.EndsWith(".csproj", StringComparison.Ordinal))
                {
                    project = word;
                    continue;
                }

                refusals.Add($"{where} passes `{word}`, which is neither a project nor an argument this reader reads.");
                continue;
            }

            if (!RecognizedArguments.TryGetValue(word, out var disposition))
            {
                refusals.Add(
                    $"{where} passes `{word}`, which this reader has never classified, so what the runner "
                    + "selects is not what this reader read. Answer it in "
                    + "DraftProofJob.RecognizedArguments: read it, or say why it cannot change the selection.");
                continue;
            }

            if (word == "--")
            {
                afterSeparator = true;
                continue;
            }

            if (word is "--settings" or "-s")
            {
                refusals.Add(
                    $"{where} passes `{word}`. " + disposition.Reason);
            }

            if (!disposition.TakesAValue)
            {
                continue;
            }

            if (index + 1 >= arguments.Count)
            {
                refusals.Add($"{where} passes `{word}` with no value.");
                continue;
            }

            var value = arguments[++index];

            if (word == "--filter")
            {
                if (!UnderstoodFilter.IsMatch(value))
                {
                    refusals.Add(
                        $"{where} filters on `{value}`, which is not a single `FullyQualifiedName~` clause. "
                        + "VSTest also has `!~`, `&`, `|` and other properties, and this reader evaluates "
                        + "none of them — an exclusion beside the anchor takes the gate out of the job with "
                        + "nothing red.");
                    continue;
                }

                term = value["FullyQualifiedName~".Length..];
            }
        }

        if (project is null)
        {
            refusals.Add($"{where} runs `dotnet test` naming no .csproj, so which assembly it runs is not read.");
        }

        // A filter that matches nothing exits zero unless the runner is told
        // otherwise, so a command that narrows the selection must also carry the
        // guard that makes an empty selection fail. Recognising the argument's
        // NAME is not enough: deleting it, or setting it false, leaves this job
        // green over a run that selected no test at all.
        if (term is not null && !string.Equals(guard, "true", StringComparison.OrdinalIgnoreCase))
        {
            refusals.Add(
                $"{where} filters the run and passes `{EmptyRunGuard}"
                + (guard is null ? "` nowhere" : "=" + guard + "`")
                + ". A filter matching nothing would then exit zero, and this job would report green "
                + "having run no test at all.");
        }

        return new Selection(workflow, name, project ?? string.Empty, term);
    }

    // ---- the guard grammar --------------------------------------------------

    /// <summary>
    /// One guard, as its conjuncts. An unwrapped expression and a
    /// <c>${{ … }}</c> one are the same guard; a conjunct outside the vocabulary
    /// refuses the whole job rather than being dropped from the conjunction,
    /// which would read as permission.
    /// </summary>
    private static Clause ClassifyGuard(string? guard, string workflow, string job, List<string> refusals)
    {
        var permissive = new Clause(OnDraft: true, OnReady: true, ContinuesPastSkippedNeeds: false);

        if (guard is null)
        {
            return permissive;
        }

        var expression = Normalize(guard);

        if (expression.Contains("||", StringComparison.Ordinal))
        {
            refusals.Add($"  {workflow}: job '{job}' has `if: {guard}` — a disjunction, which this reader does not evaluate.");
            return permissive;
        }

        var clause = permissive;

        foreach (var conjunct in expression.Split("&&", StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()))
        {
            if (Understand(conjunct) is not { } understood)
            {
                refusals.Add($"  {workflow}: job '{job}' has `if: {guard}` — this reader cannot classify `{conjunct}`.");
                return permissive;
            }

            clause = new Clause(
                clause.OnDraft && understood.OnDraft,
                clause.OnReady && understood.OnReady,
                clause.ContinuesPastSkippedNeeds || understood.ContinuesPastSkippedNeeds);
        }

        return clause;
    }

    /// <summary>A guard with its expression wrapper and line folding removed.</summary>
    public static string Normalize(string guard) =>
        Regex.Replace(
            Regex.Replace(guard.Trim(), @"^\$\{\{(.*)\}\}$", "$1", RegexOptions.Singleline).Trim(),
            @"\s+",
            " ");

    /// <summary>
    /// The conjunct vocabulary: what a conjunct does to a draft head, to a ready
    /// one, and whether it makes the job survive a skipped dependency. Null is a
    /// refusal, and it is the fallthrough.
    /// </summary>
    public static Clause? Understand(string conjunct)
    {
        if (ContinuationForms.Contains(conjunct))
        {
            return new Clause(OnDraft: true, OnReady: true, ContinuesPastSkippedNeeds: true);
        }

        if (DraftTest.Match(conjunct) is { Success: true } draft)
        {
            var wantsDraft = (draft.Groups["value"].Value == "true") == (draft.Groups["op"].Value == "==");
            return new Clause(wantsDraft, !wantsDraft, ContinuesPastSkippedNeeds: false);
        }

        if (EventNameTest.Match(conjunct) is { Success: true } named)
        {
            var wanted = (named.Groups["event"].Value == "pull_request") == (named.Groups["op"].Value == "==");
            return new Clause(wanted, wanted, ContinuesPastSkippedNeeds: false);
        }

        return null;
    }

    /// <summary>
    /// Whether a job survives to a draft head, dependencies included.
    /// </summary>
    /// <remarks>
    /// GitHub's rule: "If a job fails or is skipped, all jobs that need it are
    /// skipped unless the jobs use a conditional expression that causes the job
    /// to continue" — <c>docs.github.com/en/actions/using-jobs/using-jobs-in-a-workflow</c>.
    /// The continuation arm is <see cref="ContinuationForms"/>. Both halves are
    /// exercised by <see cref="WorkflowDraftGateTests"/> against synthetic
    /// workflows rather than only by the committed corpus, which declares one
    /// <c>needs</c> edge and reaches none of the arms.
    /// </remarks>
    private static bool RunsOnADraft(string name, Dictionary<string, JobFacts> jobs, HashSet<string> visiting)
    {
        if (!jobs.TryGetValue(name, out var job) || !job.OnDraft)
        {
            return false;
        }

        if (job.ContinuesPastSkippedNeeds || job.Needs.Count == 0)
        {
            return true;
        }

        if (!visiting.Add(name))
        {
            return false;
        }

        var reached = job.Needs.All(need => RunsOnADraft(need, jobs, visiting));
        visiting.Remove(name);
        return reached;
    }

    /// <summary>Every <c>needs</c> cycle, named by its members.</summary>
    private static SortedSet<string> Cycles(Dictionary<string, JobFacts> jobs)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var start in jobs.Keys)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>();
            stack.Push(start);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (!jobs.TryGetValue(current, out var facts))
                {
                    continue;
                }

                foreach (var need in facts.Needs)
                {
                    if (need == start)
                    {
                        found.Add(string.Join(" and ", new[] { start, current }.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)));
                    }
                    else if (seen.Add(need))
                    {
                        stack.Push(need);
                    }
                }
            }
        }

        return found;
    }

    private static List<string> Needs(YamlNode job) =>
        JobValue(job, "needs") switch
        {
            YamlSequenceNode sequence => Sequence(sequence),
            YamlScalarNode { Value: not null } scalar => [scalar.Value],
            _ => [],
        };

    private static List<string> Sequence(YamlSequenceNode node) =>
        [.. node.Children.OfType<YamlScalarNode>().Select(child => child.Value!)];

    // ---- what the gates ask -------------------------------------------------

    /// <summary>Every shape the readers met and could not classify, named.</summary>
    public static IReadOnlyList<string> Refusals() => Committed().Refusals;

    /// <summary>Every <c>dotnet test</c> command a draft pull request still reaches.</summary>
    public static IReadOnlyList<Selection> Selections() => Understood().Selections;

    /// <summary>Every job a draft pull request runs, as <c>workflow: job</c>.</summary>
    public static IReadOnlyList<string> JobsRunningOnADraft() => Understood().JobsOnADraft;

    /// <summary>Jobs that run on a draft pull request but not on a ready one.</summary>
    public static IReadOnlyList<string> JobsSkippingReadyPullRequests() => Understood().JobsOnlyOnDrafts;

    private static Reading Understood()
    {
        var reading = Committed();

        Assert.True(
            reading.Refusals.Count == 0,
            "The draft-proof set rests on shapes this reader cannot classify, so it is a guess:\n"
            + string.Join('\n', reading.Refusals)
            + "\nTeach the reader the shape, or the set below is not derived.");

        return reading;
    }

    /// <summary>
    /// The membership pin one gate class takes out on itself, asking both halves
    /// of "selected by" AT ONCE: a single <c>dotnet test</c> command that both
    /// runs this class's assembly and selects it by its class name alone.
    /// </summary>
    public static void AssertSelects(Type gate)
    {
        var selections = Selections();
        var assembly = gate.Assembly.GetName().Name!;

        Assert.True(
            selections.Count > 0,
            "No job that a draft pull request runs invokes `dotnet test` at all, so whatever '"
            + gate.Name + "' is called, the decision it holds runs only in jobs a draft skips.");

        var forThisAssembly = selections
            .Where(selection => ProjectName(selection.Project).Equals(assembly, StringComparison.Ordinal))
            .ToList();

        Assert.True(
            forThisAssembly.Count > 0,
            "No job a draft pull request runs tests '" + assembly + "'. Those jobs run: "
            + string.Join(", ", selections.Select(selection => ProjectName(selection.Project)))
            + ". A job repointed at another project matches the same filter and runs none of these tests.");

        Assert.True(
            forThisAssembly.Any(selection => Matches(selection, ClassNameView(gate))),
            $"The class '{gate.Name}' is not selected by its CLASS name. The commands a draft pull "
            + "request reaches filter on: "
            + string.Join(", ", forThisAssembly.Select(selection => selection.Term ?? "(no filter)"))
            + ". The decision this class holds would then run only in jobs a draft skips. Rename the "
            + "class back into the convention, or move the decision to a job that runs.");
    }

    /// <summary>
    /// Every test in the assembly a draft-proof command selects WITHOUT its class
    /// being selected — that is, by its own method name.
    /// </summary>
    public static List<string> EntrantsByMethodName(Assembly assembly, out int inspected)
    {
        var selections = For(assembly);
        var entrants = new List<string>();
        var count = 0;

        foreach (var type in assembly.GetTypes())
        {
            var byClassName = ClassNameView(type);
            var selected = selections.Any(selection => Matches(selection, byClassName));

            foreach (var method in TestMethods(type))
            {
                count++;

                if (!selected && selections.Any(selection => Matches(selection, byClassName + method.Name)))
                {
                    entrants.Add(byClassName + method.Name);
                }
            }
        }

        inspected = count;
        return entrants;
    }

    /// <summary>Every test class in the assembly a draft-proof command selects whole.</summary>
    public static List<Type> SelectedTypes(Assembly assembly)
    {
        var selections = For(assembly);

        return [.. assembly.GetTypes()
            .Where(type => TestMethods(type).Any())
            .Where(type => selections.Any(selection => Matches(selection, ClassNameView(type))))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)];
    }

    /// <summary>
    /// As much of a fully-qualified name as a filter can read without a method:
    /// the namespace, the class, and the dot that separates them from one.
    /// </summary>
    /// <remarks>
    /// A term found here selects every method the class has, so membership is the
    /// class's and entire. The term is a SUBSTRING, not a class-name match: a
    /// nested namespace whose text carries the term selects its classes too,
    /// whatever they are called. That direction only adds, and
    /// <see cref="WorkflowDraftGateTests.EverySelectedClass_PinsItsOwnMembership"/>
    /// names what arrives that way rather than blessing it.
    /// </remarks>
    public static string ClassNameView(Type type) => type.FullName + ".";

    /// <summary>
    /// A type's test methods, asked of the attribute xUnit itself dispatches on
    /// rather than of a list of attribute names.
    /// </summary>
    public static IEnumerable<MethodInfo> TestMethods(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttributes(inherit: true).OfType<FactAttribute>().Any());

    private static List<Selection> For(Assembly assembly) =>
        [.. Selections().Where(selection =>
            ProjectName(selection.Project).Equals(assembly.GetName().Name, StringComparison.Ordinal))];

    /// <summary>What the committed filter does to one fully-qualified name.</summary>
    private static bool Matches(Selection selection, string fullyQualified) =>
        selection.Term is null || fullyQualified.Contains(selection.Term, StringComparison.Ordinal);

    private static string ProjectName(string project) =>
        Path.GetFileNameWithoutExtension(project.Replace('\\', '/'));
}
