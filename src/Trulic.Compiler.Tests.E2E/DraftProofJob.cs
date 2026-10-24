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
/// <see cref="AssertSelects"/> rather than passing it. Every route a property
/// takes into the build is read — the command line, the project, the files a
/// build implicitly imports, and the environment at all three workflow scopes,
/// since MSBuild imports the environment as properties — and an <c>Import</c>
/// or a <c>Target</c>, which would carry the question somewhere this reader
/// does not evaluate, is refused rather than followed.
/// <para>
/// <b>What no reading here can reach.</b> Every claim in this file is asserted
/// by a test inside the assembly the gate job runs, so every one of them
/// presupposes that the assembly runs at all. It need not: <c>dotnet test</c>
/// exits ZERO having started no test host when the project stops being a test
/// project, and <c>TreatNoTestsAsError</c> is never consulted, because it is
/// the runner that never starts. That one failure is therefore answered from
/// outside the assembly — the job writes a result file and a later step fails
/// for its absence — and <see cref="ProofOfTheRun"/> is what keeps that step
/// in the job.
/// </para>
/// <para>
/// What the property reading covers, and what stays outside it, is stated on
/// <see cref="RecognizedMsBuildProperties"/> rather than restated here.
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
    public sealed record Disposition(
        bool ReadByTheGate, string Reason, bool TakesAValue = false, string? RequiredValue = null);

    private static Disposition Read(string reason, bool takesAValue = false, string? requiredValue = null) =>
        new(true, reason, takesAValue, requiredValue);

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
                "MSBuild imports environment variables as properties, so a variable set here reaches "
                + "the runner as the property of that name would, and is answered in the same table"),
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
            ["--results-directory"] = Read(
                "the directory the run writes its result file to. The proof step names that path, so "
                + "moving it moves what the proof looks at",
                takesAValue: true),
            ["--logger"] = Read(
                "it names the result file the job then checks, which is how a run that never started is "
                + "told from one that passed",
                takesAValue: true),
            [EmptyRunGuardEntry] = Read(
                "the empty-run guard: a filtering command must carry it set to true, or a selection matching "
                + "nothing exits zero"),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Every name that reaches a build of a draft-reachable project as an
    /// MSBuild property — set in the project, in a file it implicitly imports,
    /// or in the environment a draft-reachable command runs under. A name absent
    /// from this table refuses.
    /// </summary>
    /// <remarks>
    /// <b>This is where the property reading's bound is stated.</b> Four other
    /// surfaces described it in their own words, and when the bound changed
    /// three were corrected and the fourth was not, because nothing counts how
    /// many places a claim lives in. The others now cite this one. A change to
    /// what this reading covers belongs here, and only here.
    /// <para>
    /// <b>Refuse-by-default over the whole population, not over a family.</b>
    /// Three rounds of this reading were bounded by a token list —
    /// <c>RunSettingsFilePath</c>, then <c>VSTest</c> beside it, then
    /// <c>TestingPlatform</c> beside that — and each bound was defeated by a name
    /// outside it: a synonym, another runner, and finally
    /// <c>IsTestProject</c>, which carries none of the tokens and stops the
    /// runner from starting at all. A token list is a guess about which names
    /// matter. The population is instead every property these files declare,
    /// which is finite and small, and each one is answered.
    /// </para>
    /// <para>
    /// Environment values are in the same table because MSBuild imports the
    /// environment as properties: a variable named like a property IS that
    /// property. One population, read from two places.
    /// </para>
    /// <para>
    /// <b>The cost, stated.</b> A property added to the project or to
    /// <c>src/Directory.Build.props</c> — which every project shares — reddens
    /// this gate until it is answered here. That is the same contract
    /// <c>WorkflowCrashDumps.RecognizedKeys</c> holds over workflow keys, and it
    /// is the price of not guessing which names matter.
    /// </para>
    /// <para>
    /// <b>What stays outside.</b> A property arriving from the runner image's
    /// own environment rather than from anything this repository commits.
    /// Nothing here can name it, and nothing here claims to.
    /// </para>
    /// </remarks>
    public static readonly FrozenDictionary<string, Disposition> RecognizedMsBuildProperties =
        new Dictionary<string, Disposition>(StringComparer.Ordinal)
        {
            ["AnalysisLevel"] = Dismissed(
                "which analyzer rules the COMPILER runs; the runner is downstream of it"),
            ["AnalysisLevelReliability"] = Dismissed(
                "which analyzer rules the compiler runs"),
            ["AnalysisLevelSecurity"] = Dismissed(
                "which analyzer rules the compiler runs"),
            ["Authors"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["CentralPackageVersionOverrideEnabled"] = Dismissed(
                "whether a project may override a central version"),
            ["Company"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["ContinuousIntegrationBuild"] = Dismissed(
                "makes the build deterministic; it selects nothing"),
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = Dismissed(
                "turns SDK telemetry off"),
            ["DOTNET_DbgEnableMiniDump"] = Dismissed(
                "makes the runtime write a crash dump on a native fault"),
            ["DOTNET_DbgMiniDumpName"] = Dismissed(
                "where the runtime writes a crash dump"),
            ["DOTNET_DbgMiniDumpType"] = Dismissed(
                "which kind of crash dump the runtime writes"),
            ["DOTNET_NOLOGO"] = Dismissed(
                "suppresses the SDK banner"),
            ["EmbedUntrackedSources"] = Dismissed(
                "what Source Link embeds in the symbols"),
            ["EnableCodeCoverage"] = Dismissed(
                "whether coverage is collected during a run; it selects no test"),
            ["EnableNETAnalyzers"] = Dismissed(
                "whether the compiler runs analyzers"),
            ["EnforceCodeStyleInBuild"] = Dismissed(
                "whether style rules fail the compile"),
            ["GenerateDocumentationFile"] = Dismissed(
                "whether the compiler emits an XML doc file"),
            ["ImplicitUsings"] = Dismissed(
                "which usings the compiler adds"),
            ["IncludeSymbols"] = Dismissed(
                "decides whether a symbol package is produced"),
            ["IsPackable"] = Dismissed(
                "decides whether a package is produced, after any test run"),
            ["LangVersion"] = Dismissed(
                "which C# version the compiler accepts"),
            ["MIN_BRANCH_COVERAGE"] = Dismissed(
                "a threshold another job reads from the environment"),
            ["MIN_LINE_COVERAGE"] = Dismissed(
                "a threshold another job reads from the environment"),
            ["ManagePackageVersionsCentrally"] = Dismissed(
                "where package versions come from"),
            ["MinVerTagPrefix"] = Dismissed(
                "where the version number comes from"),
            ["Net11ReferencePackVersion"] = Dismissed(
                "which net11.0 reference assemblies the E2E project downloads for the C# host axis; "
                + "it selects no test"),
            ["NoWarn"] = Dismissed(
                "which compiler warnings are suppressed"),
            ["NuGetAudit"] = Dismissed(
                "whether restore audits packages"),
            ["NuGetAuditLevel"] = Dismissed(
                "which advisories the audit reports"),
            ["NuGetAuditMode"] = Dismissed(
                "which packages the audit covers"),
            ["Nullable"] = Dismissed(
                "the nullable context the compiler uses"),
            ["PackageLicenseExpression"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["PackageProjectUrl"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["PackageRequireLicenseAcceptance"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["Product"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["PublishRepositoryUrl"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["RepositoryType"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["RepositoryUrl"] = Dismissed(
                "packaging metadata; it reaches no runner"),
            ["RootNamespace"] = Dismissed(
                "the default namespace for new files; it renames no compiled type"),
            ["SymbolPackageFormat"] = Dismissed(
                "the symbol package's format"),
            ["TargetFramework"] = Dismissed(
                "which framework the assembly is built for; a mismatch fails the build rather than narrowing a run"),
            ["TRULIC_GRIDS"] = Dismissed(
                "which rows of a sampled grid's theory run (GridSample); every test class still "
                + "runs, so it selects no class and stops no runner"),
            ["TrulicRunsInHostCompiler"] = Dismissed(
                "which Roslyn a project builds against (src/Directory.Packages.props); it selects no test"),
            ["TreatWarningsAsErrors"] = Dismissed(
                "whether a compiler warning fails the build; a build that fails runs no tests, which is the safe direction"),
            ["WarningsNotAsErrors"] = Dismissed(
                "which warnings are exempt from the above"),
            ["RunSettingsFilePath"] = Read(
                "it names a runsettings file, whose TestCaseFilter is ANDed with --filter"),
            ["TestingPlatformCommandLineArguments"] = Read(
                "it passes arguments to that runner, a filter among them"),
            ["TestingPlatformDotnetTestSupport"] = Read(
                "it switches `dotnet test` onto the other runner, whose arguments this reader does not evaluate"),
            ["VSTestSetting"] = Read(
                "it is the property the SDK's own test targets read for --settings, so it names a runsettings file by the other documented spelling"),
            ["VSTestTestCaseFilter"] = Read(
                "it is the property --filter itself maps to, so it narrows the run directly"),
            ["IsTestProject"] = Read(
                "it decides whether the test SDK runs at all; false leaves `dotnet test` succeeding without running a test",
                requiredValue: "true"),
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
    public sealed record Selection(
        string Workflow, string Job, string Project, string? Term,
        string? ResultFile = null, string? ResultDirectory = null);

    /// <summary>The file a <c>--logger trx</c> value names.</summary>
    private static readonly Regex TrxFileName = new(
        @"^trx;LogFileName=(?<file>[A-Za-z0-9_.-]+)$", RegexOptions.Compiled);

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
    /// it has not classified, one it has classified as reaching the runner, or
    /// an <c>Import</c> or <c>Target</c> carrying the question somewhere this
    /// reader does not follow.
    /// </summary>
    /// <remarks>
    /// The file is PARSED rather than searched: a comment naming a property is
    /// prose, and this repository already carries such a comment. Only the
    /// children of a <c>PropertyGroup</c> are properties; an <c>ItemGroup</c>
    /// declares no property, and the two elements that could set one somewhere
    /// this reader does not look — an <c>Import</c> and a <c>Target</c> — are
    /// refused rather than passed over.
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
                    + "reader does not follow. A property set in the imported file would arrive unseen.";
                continue;
            }

            if (string.Equals(name, "Target", StringComparison.Ordinal))
            {
                yield return $"{where} runs a project whose {fileName} declares a `Target`. A target can "
                    + "assign a property while the build runs, which this reader does not evaluate.";
                continue;
            }

            if (element.Parent?.Name.LocalName != "PropertyGroup")
            {
                continue;
            }

            foreach (var refusal in RefusalsForProperty(
                name, element.Value, $"{where} runs a project whose {fileName}"))
            {
                yield return refusal;
            }
        }
    }

    /// <summary>
    /// One name that reaches the build as a property, answered against the
    /// table. A name with no entry refuses; one marked read refuses on presence,
    /// or on any value but the one it requires.
    /// </summary>
    private static IEnumerable<string> RefusalsForProperty(string name, string value, string where)
    {
        if (!RecognizedMsBuildProperties.TryGetValue(name, out var disposition))
        {
            yield return $"{where} sets `{name}`, which this reader has never classified. Answer it in "
                + "DraftProofJob.RecognizedMsBuildProperties: say how it reaches what the runner runs, "
                + "or why it cannot.";
            yield break;
        }

        if (!disposition.ReadByTheGate)
        {
            yield break;
        }

        if (disposition.RequiredValue is null)
        {
            yield return $"{where} sets `{name}` — {disposition.Reason}. That changes what the runner "
                + "runs without appearing on the command line this reader evaluates.";
        }
        else if (!string.Equals(value.Trim(), disposition.RequiredValue, StringComparison.OrdinalIgnoreCase))
        {
            yield return $"{where} sets `{name}` to `{value.Trim()}` rather than "
                + $"`{disposition.RequiredValue}` — {disposition.Reason}.";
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

        foreach (var name in KeysOf(env))
        {
            refusals.AddRange(RefusalsForProperty(
                name, ScalarUnder(env, name), $"{where} sets, in {scope}'s environment, a value that"));
        }
    }

    /// <summary>One environment value, as text.</summary>
    private static string ScalarUnder(YamlNode? env, string name) =>
        EnvironmentNamed(env, name) is YamlScalarNode scalar ? scalar.Value ?? string.Empty : string.Empty;

    /// <summary>
    /// One environment value by name — a DATA lookup, like a job name: the
    /// variable names are the workflow author's, not a schema's.
    /// </summary>
    private static YamlNode? EnvironmentNamed(YamlNode? node, string name) => WorkflowYaml.Child(node, name);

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

        var steps = ((JobValue(job, "steps") as YamlSequenceNode)?.Children ?? []).ToList();
        var index = -1;

        foreach (var step in steps)
        {
            index++;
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
                var selection = ReadCommand(workflow, name, command, refusals);
                selections.Add(selection);
                ProofOfTheRun(steps, index, workflow, name, selection, refusals);
            }
        }
    }

    /// <summary>
    /// Whether anything OUTSIDE the run can say that THIS invocation happened.
    /// </summary>
    /// <remarks>
    /// Every other shape this reader refuses leaves the test host running and
    /// the assertions free to speak. This one does not: a project that stops
    /// being a test project — <c>IsTestProject=false</c> is one spelling, and
    /// it is not the only one — leaves <c>dotnet test</c> exiting ZERO having
    /// started no test host at all. <c>TreatNoTestsAsError</c> cannot fire,
    /// because it is the runner that never starts, and no assertion inside the
    /// assembly can report it, because the assembly is what did not run.
    /// <para>
    /// <b>The evidence has to belong to this invocation, at both ends.</b> An
    /// earlier version asked only that some later step MENTION the result file,
    /// and that a file of that name be found anywhere under the project. Both
    /// halves were satisfiable without a run: a step whose whole body was
    /// <c>echo "checked gates.trx"</c> mentions it, and a result file committed
    /// to the repository is found. A proof that reads as verification and
    /// cannot fail is worse than an admitted gap, so what is required now is
    /// four things, each an EXACT shape rather than an appearance:
    /// </para>
    /// <list type="number">
    /// <item>the command names the directory it writes results to, so the path
    /// is one the run was given rather than one a search happens upon;</item>
    /// <item>the command names a trx file inside it;</item>
    /// <item>the step IMMEDIATELY BEFORE it removes that directory, so no
    /// file that predates the run can satisfy the proof;</item>
    /// <item>the step IMMEDIATELY AFTER it consumes the file — its whole
    /// command is <c>test -f &lt;dir&gt;/&lt;file&gt;</c>, which exits non-zero
    /// when the file is absent;</item>
    /// <item>and neither of those two steps can be skipped or tolerated.
    /// </item>
    /// </list>
    /// <para>
    /// Whole-command equality is what keeps the last two from being the
    /// mention rule again. A vocabulary of permitted verbs would admit the
    /// step that a committed file walks past; requiring one exact command
    /// admits nothing else, and an <c>echo</c> is a different word in the
    /// position the comparison starts at.
    /// </para>
    /// <para>
    /// <b>Immediately, not eventually.</b> "A later step" is the mention rule
    /// one field over. With it, a step between the run and the proof could
    /// <c>touch</c> the file the run failed to write, and a step between the
    /// clearing and the run could put back what the clearing removed; either
    /// leaves the proof true over nothing run. Neither neighbour is a place
    /// where anything may be inserted, so neither is described as a search.
    /// </para>
    /// </remarks>
    private static void ProofOfTheRun(
        List<YamlNode> steps,
        int at,
        string workflow,
        string name,
        Selection selection,
        List<string> refusals)
    {
        var where = $"  {workflow}: job '{name}'";

        if (selection.ResultDirectory is not { } directory)
        {
            refusals.Add(
                $"{where} runs `dotnet test` without `--results-directory`, so the results land where "
                + "the runner chooses. A proof that goes looking for a file it was not given the path "
                + "to can find one this run did not write.");
            return;
        }

        if (selection.ResultFile is not { } file)
        {
            refusals.Add(
                $"{where} runs `dotnet test` without a `--logger trx;LogFileName=…` result file. A run "
                + "that never starts exits zero, and nothing inside the assembly can say so, because "
                + "the assembly is what did not run.");
            return;
        }

        var path = directory + "/" + file;
        var clearing = at == 0 ? null : steps.Skip(at - 1).FirstOrDefault();
        var proof = steps.Skip(at + 1).FirstOrDefault();

        if (clearing is null || !IsExactly(clearing, ["rm", "-rf", directory]))
        {
            refusals.Add(
                $"{where} runs `dotnet test` into `{directory}`, and the step immediately before it is "
                + $"not exactly `rm -rf {directory}`. A result file committed to the repository, left "
                + "by an earlier attempt, or written by a step standing between the clearing and the "
                + "run, would satisfy the proof below over a run that never happened.");
        }
        else
        {
            Unskippable(clearing, workflow, name, "clears the results directory", refusals);
        }

        if (proof is null || !IsExactly(proof, ["test", "-f", path]))
        {
            refusals.Add(
                $"{where} writes its results to `{path}`, and the step immediately after it is not "
                + $"exactly `test -f {path}`. Naming the file is not consuming it, and a step standing "
                + "between the run and the proof can create the file the run did not write.");
            return;
        }

        Unskippable(proof, workflow, name, "proves the gate run happened", refusals);
    }

    /// <summary>
    /// One of the two steps the proof rests on, refused if the job can conclude
    /// without it having run or having mattered.
    /// </summary>
    /// <remarks>
    /// The two keys are asked for one literal at a time rather than in a loop:
    /// a surface accessor called with a variable hides the key from the
    /// disposition audit, which is a rule this file holds over itself and which
    /// caught this method when it was first written as a loop.
    /// </remarks>
    private static void Unskippable(
        YamlNode step, string workflow, string job, string does, List<string> refusals)
    {
        if (StepValue(step, "if") is not null)
        {
            refusals.Add(Unskippably(workflow, job, does, "if"));
        }

        if (StepValue(step, "continue-on-error") is not null)
        {
            refusals.Add(Unskippably(workflow, job, does, "continue-on-error"));
        }
    }

    private static string Unskippably(string workflow, string job, string does, string key) =>
        $"  {workflow}: the step of job '{job}' that {does} carries `{key}`, so it can be skipped or "
        + "its failure ignored, which leaves the job green over a run that never started.";

    /// <summary>
    /// Whether a step's <c>run</c> is exactly this one command and nothing
    /// else — not a command among others, and not a line that contains it.
    /// </summary>
    private static bool IsExactly(YamlNode step, string[] words)
    {
        if ((StepValue(step, "run") as YamlScalarNode)?.Value is not { } run)
        {
            return false;
        }

        var commands = ShellScript.Commands(run).ToList();

        return commands.Count == 1 && ShellScript.Words(commands[0]).SequenceEqual(words, StringComparer.Ordinal);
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
        string? resultFile = null;
        string? resultDirectory = null;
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

            if (word == "--results-directory")
            {
                resultDirectory = value;
                continue;
            }

            if (word == "--logger")
            {
                if (TrxFileName.Match(value) is { Success: true } logger)
                {
                    resultFile = logger.Groups["file"].Value;
                }
                else
                {
                    refusals.Add(
                        $"{where} logs with `{value}`, which this reader cannot read as a trx file name. "
                        + "The job establishes that its run happened by finding that file, so a logger "
                        + "spelling this reader cannot name is a proof it cannot check.");
                }

                continue;
            }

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

        return new Selection(workflow, name, project ?? string.Empty, term, resultFile, resultDirectory);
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
