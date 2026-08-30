using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads the GitHub workflows and reports every job that runs <c>dotnet test</c>
/// but cannot produce a crash dump. Backs the CI gate in
/// <see cref="WorkflowCrashDumpTests"/>.
/// </summary>
/// <remarks>
/// <para>Three rules, all derived from the files.</para>
/// <list type="number">
/// <item>A workflow with a <c>dotnet test</c> job must enable crash dumps.</item>
/// <item>Each such job must create the dump directory before its first test
/// step.</item>
/// <item>Each such job must upload that directory after its last test step.</item>
/// </list>
/// <para>
/// <b>The gate checks that a create and an upload exist in the right order. It
/// does not check where the create lands.</b> Every path is compared as exact
/// literal text. A path needing resolution is refused and reported, never
/// resolved. Verifying the location needs a real shell reader, and that is
/// tracked separately.
/// </para>
/// <para>
/// <b>Not every carrier a job runs is refused, and a decline is SILENT.</b> A
/// declined carrier is left as it stands, so a job whose command was behind one
/// is not judged and no line is written: the report is empty and the job is
/// gone from the gated set, with only the census naming it. That is what
/// declining costs, and this paragraph used to name the forms without naming
/// the price.
/// </para>
/// <para>
/// Every declining form is FORCED, and the two ways it is forced are worth
/// telling apart. Eight of the eleven are held by a committed job: turning any
/// of them into a refusal reds
/// <c>CommittedWorkflows_EveryDotnetTestJobCanProduceACrashDump</c>. The other
/// three — <c>braced:runner</c>, <c>assigned:script-produced</c> and
/// <c>bound:script-produced</c> — are held by a rule this class states rather
/// than by a file: the braced and bare spellings of a name must agree, and a
/// binding arm must answer as the carrier that reads it does. Both were
/// measured by flipping every entry to every other action, one at a time, and
/// this paragraph says eight-and-three rather than "each of them" because that
/// is what the flips show.
/// </para>
/// <para>
/// Which forms those are is <see cref="RecognizedCarriers"/>'s answer rather
/// than a sentence here. This paragraph has twice carried a count of them and
/// been wrong twice — once claiming none was silent, once claiming one was — so
/// it carries none now. <c>WorkflowCrashDumpTests.TheCarrierForms_AreExactly</c>
/// holds which forms exist, <c>EveryCarrierFormActsAsTheTableSays</c> holds
/// what each does, and <c>TheFormsThatCanHideACommand_AreExactly</c> pins and
/// MEASURES the ones that go quiet, so a decline arriving or leaving fails a
/// test rather than ageing a sentence.
/// </para>
/// <para>
/// <b>What the reader accepts not seeing.</b> Two summaries have been tried
/// here and both failed to discriminate: "the command text is not in this file"
/// is false of an assignment the file spells and true of a name the gate
/// refuses, and "who supplies the value" does not separate
/// <c>pkg=$(ls src)</c> from a <c>GITHUB_ENV</c> write either. There is no
/// third sentence, because the distinction is not one distinction:
/// <see cref="RecognizedCarriers"/> holds it as one entry per arm and supplier,
/// each saying what the gate does and why, and that table is the answer rather
/// than a summary of it.
/// </para>
/// <para>
/// <b>Outside the carriers, three shapes hide a command in another file. Two of
/// them are refused.</b> A step running an action in this repository
/// (<c>uses: ./.github/actions/test</c>) and a job calling a workflow outside
/// this directory are both exactly detectable, and
/// <see cref="CommandsInAnotherFile"/> refuses each by name at every position
/// in the job — including a job the gate never gated, which is the only place
/// this shape ever appears. A call to a workflow in this directory is not
/// refused: that file is read as its own workflow and its jobs are judged
/// there.
/// </para>
/// <para>
/// The cost of those two refusals is ZERO jobs, and it is re-taken rather than
/// recorded: no committed workflow holds either shape, and
/// <c>WorkflowCrashDumpTests.NoCommittedJobRunsACommandInAFileTheGateDoesNotRead</c>
/// fails the day one arrives. An earlier revision of this paragraph carried a
/// cost of nine jobs across five workflows for refusing all three; that number
/// was not reproducible against these shapes and was withdrawn rather than
/// restated.
/// </para>
/// <para>
/// The third shape stays open, and it is the one that cannot be closed. A
/// script file is not detectable at all — <c>run: make test</c> hides a command
/// exactly as <c>run: ./scripts/test.sh</c> does — so a refusal written to fire
/// on it fires on every job that runs anything. That is the accepted limit
/// here, and it is one shape rather than a family.
/// </para>
/// <para>
/// <b>A job is credited only on keys the gate has classified.</b> Any other key
/// on the job, on one of its steps, or on its container refuses the job, and
/// the refusal names every one of them. The set is
/// <see cref="RecognizedKeys"/>, and it is narrower than the workflow schema
/// rather than a copy of it, so a key nobody has read about stops the gate
/// instead of falling through it.
/// </para>
/// <para>
/// That reaches keys, and only keys. What a value says is the separate question
/// the rules above answer, at the shapes they state: a <c>run:</c> script is
/// matched as literal text, and <c>with:</c> is read for <c>path</c> alone.
/// </para>
/// <para>
/// <b>A <c>run:</c> script this file spells cannot take its job out of the
/// gated set.</b> Which jobs the gate judges is decided by walking the job's
/// whole node graph for a <c>run:</c> value, matching the script as written AND
/// with every reference the file spells substituted in: a matrix cell, an
/// <c>env:</c> value at any of the three scopes layered the way GitHub layers
/// them, and a literal assignment earlier in the same script. The two are a
/// UNION, so substitution can only add a command, never rewrite one away. A
/// <c>dotnet test</c> under <c>parallel:</c>, under a nesting key the schema has
/// not grown yet, behind <c>${{ matrix.cmd }}</c>, behind <c>$SUITE</c>, or
/// inside <c>${FLAG:+…}</c> still gates its job (#847).
/// </para>
/// <para>
/// The claim is about a <c>run:</c> value and no wider. A command spelled under
/// some other key is not read as one — the walk reaches its command reader by
/// the key name <c>run</c> — and the sentence above says <c>run:</c> for that
/// reason. What separates a refusal from a decline is <b>who supplies the
/// value</b>: a supplier this reader reads (a matrix, an <c>env:</c> block, an
/// assignment already made) that does not answer is a refusal by name, which is
/// what stops a command carried in through <c>GITHUB_ENV</c> from reading as a
/// job that runs nothing; a supplier that produces the value while the job runs
/// is the accepted limit the paragraph above states.
/// </para>
/// <para>
/// The ordering rules read the flat <c>steps:</c> list, and a command outside it
/// has no position among them, so such a job is refused by name rather than
/// read. The nesting and ordering keys the schema defines on a step are left
/// unclassified deliberately, which is what makes that refusal fire.
/// <b>That is a decline, not an impossibility.</b> The schema gives a
/// <c>parallel:</c> group an implicit wait at its end, so the group holds one
/// position in the flat list and a create before it does run before every
/// member. What the file does not settle is order <i>within</i> a group — and
/// every member runs as a background step, which the gate refuses on its own
/// key. Reading half the family while refusing the other half is what the
/// decline avoids.
/// </para>
/// <para>
/// <b>An action step before the tests is refused unless the gate can account
/// for it.</b> A <c>uses:</c> step can write <c>GITHUB_ENV</c> and the file
/// never says so, so the run-script check above cannot see it.
/// <see cref="AccountedActions"/> names the references a gated job may run
/// before its last test step; any other is reported as unaccounted-for, with no
/// exception and no prefix. That account was read from each action's shipped
/// bundle and no test re-takes it, so it is the gate's weakest claim: it says
/// none of these writes a crash-dump key, not that none writes to
/// <c>GITHUB_ENV</c> at all, it says nothing about what an action does to the
/// workspace, and it is keyed on a reference rather than on the bytes a moving
/// tag resolves to. The remarks on that table carry all four.
/// </para>
/// <para>
/// One reader is still a pattern: the <c>dotnet test</c> match that selects
/// which jobs to gate. Every other reader classifies, and a classifier that
/// cannot decide exactly refuses, because a false report is loud. A detector
/// cannot use that rule. Refusing an ambiguous job would fire on every job
/// that calls a script, including the many that run no tests. Under-detection
/// drops a job, and over-detection gates one that then fails loudly. Neither
/// can credit a job as covered, which is why the rule does not reach here.
/// </para>
/// </remarks>
internal static class WorkflowCrashDumps
{
    private const string EnableKey = "DOTNET_DbgEnableMiniDump";
    private const string DumpNameKey = "DOTNET_DbgMiniDumpName";
    private const string UploadAction = "actions/upload-artifact";
    private const string UnknownMarker = "\u0002";

    /// <summary>
    /// The one dump-name spelling the gate reads: the workspace, then one plain
    /// directory segment, then a file name.
    /// </summary>
    /// <remarks>
    /// Any other spelling is refused. An absolute path, a nested directory, or
    /// an expression the gate cannot resolve all fall outside this shape.
    /// </remarks>
    private const string DumpNameShape =
        @"^\$\{\{\s*github\.workspace\s*\}\}/([A-Za-z0-9_.\-]+)/[^/\\]+$";

    /// <summary>
    /// The ways a <c>run:</c> script names a value elsewhere: a workflow
    /// expression, the two plain shell spellings of a variable, and a braced
    /// expansion carrying a shell operator.
    /// </summary>
    /// <remarks>
    /// The operated arms are matched so the construct can be answered rather
    /// than substituted. <c>${FLAG:+dotnet test …}</c> runs the command bash
    /// builds from the operand, not the variable's value, so replacing the
    /// whole construct with that value deletes a command the job runs. The
    /// reader does not evaluate shell operators: a spliced expansion is
    /// refused on every supplier, a stripped one on every supplier but the
    /// runner's own names, and the raw script is matched beside the expanded
    /// one, which is what keeps the operand's command visible either way.
    /// Which spellings each arm admits is <see cref="Operators"/>'s to say.
    /// </remarks>
    /// <summary>
    /// The operator set each operated arm admits, by arm name.
    /// </summary>
    /// <remarks>
    /// The pattern is built from this, so the pairing between an arm and its
    /// spellings has one owner. A rule stated over an arm is stated against
    /// this mapping too: <c>EveryOperatorAnArmAdmits_FollowsThatArmsRule</c>
    /// ranges over these keys and fails by name on an arm with no rule, which
    /// is the property <see cref="CarrierArms"/> already gives the arms
    /// themselves.
    /// </remarks>
    public static readonly FrozenDictionary<string, FrozenSet<string>> ArmOperators =
        new Dictionary<string, FrozenSet<string>>(StringComparer.Ordinal)
        {
            ["spliced"] = Operators.Splicing,
            ["stripped"] = Operators.Stripping,
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly Regex Reference = new(
        @"\$\{\{(?<expression>[^}]*)\}\}"
        + @"|\$\{(?<braced>" + ShellName + @")\}"
        + string.Concat(ArmOperators
            .OrderBy(arm => arm.Key, StringComparer.Ordinal)
            .Select(arm => @"|\$\{(?<" + arm.Key + ">" + ShellName + @")(?:"
                + Alternation(arm.Value) + @")[^}]*\}"))
        + @"|\$(?<bare>" + ShellName + @")",
        RegexOptions.Compiled);

    private const string ShellName = "[A-Za-z_][A-Za-z0-9_]*";

    /// <summary>
    /// One alternation over a set of operator spellings, longest first so a
    /// two-character operator is not read as its one-character prefix.
    /// </summary>
    private static string Alternation(IEnumerable<string> operators) =>
        string.Join(
            "|",
            operators.OrderByDescending(spelling => spelling.Length)
                .ThenBy(spelling => spelling, StringComparer.Ordinal)
                .Select(Regex.Escape));

    /// <summary>
    /// The shell operators each braced arm admits, by what the construct can
    /// put on the command line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The arms are built from these sets and so are the fixtures that witness
    /// them, so an operator added here widens the pattern and every probe at
    /// once. Spelling an arm one way in the reader and one way in the tests is
    /// how <c>/</c> sat in the stripping set while the rule said stripping
    /// <i>can only shorten or recase</i>: the probe and the rule both witnessed
    /// <c>#</c>, agreed with each other, and neither could see the hole.
    /// </para>
    /// <para>
    /// <c>/</c> is a SPLICING operator. A pattern replacement puts its
    /// replacement text on the command line —
    /// <c>${GITHUB_REF_NAME/*/dotnet}</c> yields <c>dotnet</c> — so it emits
    /// text the reader never read, which is the whole of what separates the two
    /// sets.
    /// </para>
    /// </remarks>
    public static class Operators
    {
        /// <summary>Operators whose result can contain text from the operand.</summary>
        public static readonly FrozenSet<string> Splicing =
            new[] { ":-", ":+", ":=", ":?", "-", "+", "=", "?", "/", "//", "/#", "/%" }
                .ToFrozenSet(StringComparer.Ordinal);

        /// <summary>
        /// Operators whose result is a part of the value, or the value recased.
        /// Nothing the reader has not already read can appear.
        /// </summary>
        public static readonly FrozenSet<string> Stripping =
            new[] { "#", "##", "%", "%%", "^", "^^", ",", ",," }
                .ToFrozenSet(StringComparer.Ordinal);

        /// <summary>
        /// Separators that keep the same shell and run what follows
        /// unconditionally, so a binding after one certainly happened.
        /// </summary>
        public static readonly FrozenSet<string> Sequencing =
            new[] { ";", "&" }.ToFrozenSet(StringComparer.Ordinal);

        /// <summary>
        /// Separators that keep the same shell and run what follows only if the
        /// command before them exited a particular way, so a binding after one
        /// may not have happened.
        /// </summary>
        /// <remarks>
        /// <c>false &amp;&amp; VERB=build</c> never runs, so a reader that treats
        /// the binding as the last one answers from a value the shell does not
        /// have. Whether it ran is the exit status of another command, which is
        /// not in this file, so the carrier is refused rather than guessed.
        /// </remarks>
        public static readonly FrozenSet<string> Guarding =
            new[] { "&&", "||" }.ToFrozenSet(StringComparer.Ordinal);

        /// <summary>
        /// The separator that ends a command and does NOT keep the same shell,
        /// so a binding after it does not reach the parent.
        /// </summary>
        /// <remarks>
        /// It is a separate set because it answers only one of the two
        /// questions: it breaks a command, so
        /// <see cref="WorkflowCrashDumps.CommandBreak"/> holds it, and it does
        /// not carry a binding, so <c>ScriptBinder</c> does not.
        /// </remarks>
        public static readonly FrozenSet<string> Piping =
            new[] { "|" }.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Any braced shell expansion at all, so the grammar's own coverage can be
    /// checked rather than assumed.
    /// </summary>
    /// <remarks>
    /// <see cref="CarrierArms"/> enumerates the arms the patterns DECLARE, not
    /// the spellings they MATCH, so a form outside the grammar had no arm, no
    /// entry, no disposition and no refusal — <c>${!NAME}</c> is the measured
    /// instance and it is executable. A <c>${…}</c> no arm claims is refused,
    /// which gives the grammar the property the arms already have: a spelling
    /// nobody has classified fails the first time it appears.
    /// </remarks>
    private static readonly Regex AnyBracedExpansion = new(
        @"\$\{[^{][^}]*\}|\$\{\}", RegexOptions.Compiled);

    /// <summary>
    /// The two ways a script introduces a name of its own that this reader
    /// reads: an assignment, and a <c>for</c> loop over a word list. Each
    /// carries the text it binds, in a group with no name because a capture
    /// that decides nothing is not an arm.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A value stops at a command separator, at the end of the line, or at the
    /// next <c>NAME=</c> word. Running it to the end of the line read
    /// <c>VERB=test; dotnet $VERB</c> as binding the whole rest of the line —
    /// which contains a <c>$</c>, so the binding was declined and the command
    /// went unread. <c>export A=1 B=2</c> binds two names the same way.
    /// </para>
    /// <para>
    /// The positions before a binding are the list operators that keep the same
    /// shell — <see cref="Operators.Sequencing"/> and
    /// <see cref="Operators.Guarding"/>, so a separator added to either set
    /// widens the pattern and the fixtures that witness it at once. A lone
    /// <c>|</c> or <c>(</c> opens a subshell, whose binding does not reach the
    /// parent, so it is not a binding this reader records and the name keeps
    /// whatever the parent last bound — or reaches the refusal when the parent
    /// bound nothing.
    /// </para>
    /// <para>
    /// Which of the two sets a binding sits behind is read by
    /// <see cref="GuardedBinding"/> from the separator the match already
    /// carries, not by a group of its own: a named group here would enter the
    /// arm population, and a prefix that names nothing is not an arm.
    /// </para>
    /// </remarks>
    private static readonly Regex ScriptBinder = new(
        @"(?:^|\s*(?:" + Alternation(Operators.Guarding) + @"|"
        + Alternation(Operators.Sequencing) + @")\s*|^\s*)"
        + @"(?:(?:export|local|declare|readonly)\s+)?"
        + @"(?<assigned>[A-Za-z_][A-Za-z0-9_]*)=([^;&|\r\n]*?)"
        + @"(?=\s+[A-Za-z_][A-Za-z0-9_]*=|[;&|\r\n]|$)"
        + @"|(?:\s*(?:" + Alternation(Operators.Guarding) + @")\s*)?"
        + @"\bfor\s+(?<bound>[A-Za-z_][A-Za-z0-9_]*)\s+in\s+([^;&|\r\n]*?)(?=[;&|\r\n]|$)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// Where one command ends and the next begins: a line break, or a
    /// separator from any of the three sets that end a command.
    /// </summary>
    private static readonly Regex CommandBreak = new(
        @"[\r\n]+|\s*(?:" + Alternation(Operators.Guarding) + @"|"
        + Alternation(Operators.Sequencing) + @"|" + Alternation(Operators.Piping)
        + @")\s*", RegexOptions.Compiled);

    /// <summary>
    /// The one command a carrier at this position sits in, trimmed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked so a name with several candidate values can be told from a name
    /// spliced into a longer command. The question used to be asked of the
    /// WHOLE script — <c>match.Length != script.Trim().Length</c> — so one
    /// unrelated line above the command made the reference stop being the
    /// command, and the job left the gated set with nothing said. A script is
    /// not a command, and a two-line script is the ordinary case.
    /// </para>
    /// <para>
    /// The separators come from <see cref="Operators"/>, so a spelling added
    /// there ends a command here on the same day.
    /// </para>
    /// </remarks>
    private static string CommandAround(string script, int index, int length)
    {
        var start = 0;
        var end = script.Length;

        foreach (Match separator in CommandBreak.Matches(script))
        {
            if (separator.Index + separator.Length <= index)
            {
                start = separator.Index + separator.Length;
            }
            else if (separator.Index >= index + length)
            {
                end = separator.Index;
                break;
            }
        }

        return script[start..end].Trim();
    }

    /// <summary>
    /// Whether a binding sits behind a guard, read off the separator the binder
    /// match begins with.
    /// </summary>
    /// <remarks>
    /// The match starts at its separator, so the answer is already in the text
    /// the binder matched and needs no second scan of the script.
    /// </remarks>
    private static readonly Regex GuardedBinding = new(
        @"^\s*(?:" + Alternation(Operators.Guarding) + @")", RegexOptions.Compiled);

    /// <summary>
    /// The spellings whose shell value is the text itself: word characters and
    /// the punctuation a command line carries, optionally inside one pair of
    /// quotes that wraps the whole value.
    /// </summary>
    /// <remarks>
    /// An allowlist rather than a list of forbidden characters, because the
    /// claim is positive — this text IS what bash will produce. A denylist of
    /// <c>$</c> and a backtick let <c>VERB=te\st</c> through as the literal
    /// <c>te\st</c> while bash produces <c>test</c>: determined positively and
    /// wrong, which is worse than declining and is the one outcome a
    /// refuse-by-default table exists to make impossible. Concatenated quotes
    /// (<c>a"b"c</c>) fall outside it for the same reason.
    /// </remarks>
    /// <summary>
    /// What makes a binding's value the shell's to compute rather than the
    /// file's to spell: an expansion, or a command substitution.
    /// </summary>
    private static readonly Regex ComputedByTheShell = new(@"[$`]", RegexOptions.Compiled);

    private static readonly Regex SpelledExactly = new(
        @"^(?:[A-Za-z0-9 ._/:=+,@%-]*|""[A-Za-z0-9 ._/:=+,@%-]*""|'[A-Za-z0-9 ._/:=+,@%-]*')$",
        RegexOptions.Compiled);

    /// <summary>
    /// Joins the values one matrix key can take. A match may not span two of
    /// them, and this is not the unknown marker, so a marker reaching the text
    /// still means one thing.
    /// </summary>
    private const string CandidateSeparator = "\n\u0003\n";

    /// <summary>
    /// Opens the one refusal no entry asked for: the table reads a pairing and
    /// the supplier handed back nothing. Marked rather than worded, so a report
    /// and a test can tell it from a refusal an entry chose.
    /// </summary>
    public const string ContradictionMarker = "the table and the supplier disagree:";

    /// <summary>
    /// How many substitutions one command may need. Text still moving after
    /// them is refused, not handed back: the reader did not finish reading it.
    /// </summary>
    /// <remarks>
    /// The loop spends one further iteration observing that the text has
    /// settled, so this is the number of substitutions and not the number of
    /// iterations. Counting the observation against the bound refused a chain
    /// the reader had in fact resolved.
    /// </remarks>
    private const int ExpansionPasses = 3;

    /// <summary>
    /// The two expression forms this file undertakes to spell: one matrix
    /// value, or one name from an <c>env:</c> block.
    /// </summary>
    /// <remarks>
    /// An expression outside these forms — a <c>github</c> or <c>secrets</c>
    /// reference, a step output, a function call, anything compound — is
    /// computed while the job runs, so the file spells no value for it and the
    /// reader declines rather than refusing. That decline is the accepted limit
    /// the class remarks state, and it is the same one a script file is
    /// accepted under. A reference in one of these two forms that the file does
    /// not answer is the opposite case, and it refuses the job.
    /// </remarks>
    private static readonly Regex SpelledExpression = new(
        @"^(?<context>matrix|env)\.([A-Za-z_][A-Za-z0-9_.\-]*)$",
        RegexOptions.Compiled);

    /// <summary>
    /// The runner-set names this reader has read, which is a SUBSET of the ones
    /// the runner sets rather than a definition of them.
    /// </summary>
    /// <remarks>
    /// The distinction matters because a name outside this set, and outside the
    /// ones its own script introduces, refuses the job — so a runner variable
    /// nobody has read yet does not pass, it fails naming the member to edit.
    /// That refusal is what keeps a command carried in through
    /// <c>GITHUB_ENV</c> from reading as a job that runs nothing.
    /// <para>
    /// GitHub owns this set, not this repository, so no committed file keeps
    /// it. Six of the seven are names the committed workflows use;
    /// <c>GITHUB_ENV</c> is here because the gate has its own rule about a step
    /// that writes it, and refusing the reference would report the wrong fault.
    /// Membership is pinned exactly instead, so it cannot grow in silence.
    /// </para>
    /// </remarks>
    public static readonly FrozenSet<string> RunnerVariables =
        new[]
        {
            "GITHUB_ENV", "GITHUB_OUTPUT", "GITHUB_PATH", "GITHUB_REF_NAME",
            "GITHUB_REPOSITORY", "GITHUB_STEP_SUMMARY", "HOME",
        }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// The directory whose files this gate reads, spelled the way a workflow
    /// spells a local call.
    /// </summary>
    /// <remarks>
    /// <see cref="ReadWorkflows"/> reads exactly this directory, and
    /// <see cref="NamesAWorkflowTheGateReads"/> asks whether a call points into
    /// it. Both come from here, so a gate that started reading somewhere else
    /// cannot leave the refusal pointing at the old place.
    /// </remarks>
    private const string WorkflowDirectory = ".github/workflows";

    /// <summary>The extensions <see cref="ReadWorkflows"/> picks up.</summary>
    private static readonly FrozenSet<string> WorkflowExtensions =
        new[] { ".yml", ".yaml" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Whether a <c>uses:</c> value names a file this gate already reads — a
    /// call to a workflow in this repository's own workflow directory, which
    /// the gate judges as its own file.
    /// </summary>
    private static bool NamesAWorkflowTheGateReads(string uses) =>
        uses.StartsWith("./" + WorkflowDirectory + "/", StringComparison.Ordinal)
        && WorkflowExtensions.Contains(Path.GetExtension(uses));

    /// <summary>
    /// Every place a job could run a command in a file this gate does not read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both shapes are exactly detectable, which is what separates them from
    /// the third member of their family: a <c>run:</c> that invokes a script
    /// file cannot be told from any other <c>run:</c>, because
    /// <c>run: make test</c> hides a command exactly as
    /// <c>run: ./scripts/test.sh</c> does, and a refusal written to fire on it
    /// fires on every job that runs anything.
    /// </para>
    /// <para>
    /// This is not the <see cref="AccountedActions"/> question. That account
    /// asks what a PUBLISHED action writes to <c>GITHUB_ENV</c> before the
    /// tests, and it was read once from each action's shipped bundle. An action
    /// in this repository can change in the same commit as the account, and its
    /// steps can run the tests at any position rather than only before them, so
    /// no account stands in for reading the file.
    /// </para>
    /// <para>
    /// The refusal is fail-closed rather than final. A composite action's
    /// <c>action.yml</c> is a file in this repository, so a later round could
    /// read its <c>runs.steps</c> the way this one reads a job's, and that
    /// would turn the refusal into a judgement. Until it does, a job carrying
    /// one is named rather than credited, and nothing here claims the shape is
    /// unreadable in principle — only that this reader does not read it.
    /// </para>
    /// </remarks>
    private static List<string> CommandsInAnotherFile(Job job)
    {
        var elsewhere = new List<string>();

        if (job.Uses is not null && !NamesAWorkflowTheGateReads(job.Uses))
        {
            elsewhere.Add("it calls the workflow `" + job.Uses + "`, which is not a file in "
                + WorkflowDirectory + " here");
        }

        elsewhere.AddRange(job.Steps
            .Where(step => step.Uses is not null
                && step.Uses.StartsWith("./", StringComparison.Ordinal))
            .Select(step => "it runs the action at `" + step.Uses + "` (" + step.Site
                + "), whose own steps are in another file"));

        return elsewhere;
    }

    /// <summary>
    /// Reports one line for each job that runs <c>dotnet test</c> and cannot
    /// produce a dump, and one for each job that could run it in a file this
    /// gate does not read. An empty string means neither is true of any job.
    /// </summary>
    public static string UncoveredJobReport(IEnumerable<(string Workflow, string Yaml)> workflows)
    {
        var lines = new List<string>();

        foreach (var (name, yaml) in workflows)
        {
            var workflow = Workflow.Parse(yaml);
            if (workflow.Unreadable is not null)
            {
                lines.Add(name + " cannot be read as YAML: " + workflow.Unreadable);
                continue;
            }

            // Ahead of the gated set, and deliberately: a job whose command
            // is in another file never enters it, which is the whole shape
            // this pull request is about one altitude down.
            foreach (var job in workflow.Jobs)
            {
                var elsewhere = CommandsInAnotherFile(job);
                if (elsewhere.Count > 0)
                {
                    lines.Add(Name(name, job)
                        + " may run `dotnet test` where the gate cannot see it: "
                        + string.Join(" and ", elsewhere)
                        + ". Spell the command in a `run:` in this file, or call a workflow in "
                        + WorkflowDirectory + ", which the gate judges as its own file");
                }
            }

            var jobs = workflow.Jobs.Where(job => job.RunsTests).ToList();
            if (jobs.Count == 0)
            {
                continue;
            }

            foreach (var job in jobs)
            {
                var faults = Faults(job, workflow);
                if (faults.Count > 0)
                {
                    lines.Add(Name(name, job) + (job.UnreadableCommands.Count > 0
                        ? " may run `dotnet test`, and "
                        : " runs `dotnet test`, but ") + string.Join(" and ", faults));
                }
            }
        }

        return string.Join("\n", lines);
    }

    private static string Name(string workflow, Job job) => workflow + " job '" + job.Name + "'";

    /// <summary>
    /// Every key the gated jobs, their containers and their steps declare,
    /// tagged by the scope that declares it. The keys come from the committed
    /// workflows, not from this reader, so a key the reader never mentions
    /// still appears.
    /// </summary>
    /// <remarks>
    /// The completeness check over this reader's own members cannot see a key
    /// the reader never reads. No mention, no member, and so no missing row.
    /// This is the other side of that comparison, and it comes from the files.
    /// <para>
    /// Every job the gate judges is here, not only the jobs under a workflow
    /// that enables crash dumps. A job that enables them itself is judged the
    /// same way, so reading its keys at workflow scope alone would hide every
    /// key it declares.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> KeysOnGatedJobs(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        KeysByGatedJob(workflows)
            .SelectMany(entry => entry.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The same keys, kept per job rather than merged. A caller asking whether
    /// the reader still reads a job must ask it of that job: a union over
    /// several is non-empty while one of them is dark.
    /// </summary>
    public static IReadOnlyList<(string Job, IReadOnlyList<string> Keys)> KeysByGatedJob(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Jobs
                .Where(job => job.RunsTests)
                .Select(job => (Name(entry.Workflow, job), (IReadOnlyList<string>)SurfaceKeys(job))))
            .ToList();

    /// <summary>
    /// Every key one job declares, tagged by the surface that declares it: the
    /// job, its container, and each of its steps.
    /// </summary>
    private static List<string> SurfaceKeys(Job job) =>
        job.Keys
            .Select(key => "job:" + key)
            .Concat(job.ContainerKeys.Select(key => "container:" + key))
            .Concat(job.Steps.SelectMany(step => step.Keys.Select(key => "step:" + key)))
            .ToList();

    /// <summary>
    /// Names each job the gate checks, as <c>&lt;workflow&gt; job '&lt;name&gt;'</c>.
    /// An empty result means the gate asserts nothing, so callers must refuse it.
    /// </summary>
    public static IReadOnlyList<string> GatedJobs(IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Jobs
                .Where(job => job.RunsTests)
                .Select(job => Name(entry.Workflow, job)))
            .ToList();

    /// <summary>
    /// Reports whether the env mapping carries the crash-dump switch. Backs the
    /// per-workflow guard against a gate that quietly stops checking.
    /// A mention in a comment is not a setting, so the parsed mapping decides.
    /// </summary>
    public static bool NamesTheCrashDumpSwitch(string yaml) =>
        Workflow.Parse(yaml).NamesTheSwitch;

    /// <summary>
    /// Names every job the workflow declares, in file order.
    /// </summary>
    public static IReadOnlyList<string> JobNames(string yaml) =>
        Workflow.Parse(yaml).Jobs.Select(job => job.Name).ToList();

    /// <summary>
    /// Reads the directory the crash-dump file name points at. Returns
    /// <c>null</c> when crash dumps are off, or when the name has another shape.
    /// </summary>
    public static string? DumpDirectory(string yaml)
    {
        var workflow = Workflow.Parse(yaml);

        return workflow.CrashDumpsEnabled ? workflow.DumpDirectory : null;
    }

    /// <summary>
    /// Names what a job misses. Both checks are order, not presence.
    /// The create must run before the first test step.
    /// The upload must run after the last test step.
    /// </summary>
    /// <remarks>
    /// The switch and the dump name are read at the scope that declares them.
    /// GitHub lets a step, a job and a workflow each set an env value, and the
    /// closest one wins. A scope this reader cannot resolve is refused. No job
    /// is credited on a setting the gate did not read.
    /// </remarks>
    private static List<string> Faults(Job job, Workflow workflow)
    {
        var faults = new List<string>();
        var testSteps = job.TestSteps.Select(index => job.Steps[index]).ToList();

        // A script the reader cannot resolve could run anything, including the
        // tests. Reading it as running nothing is the credit-by-default the
        // whole gate refuses.
        if (job.UnreadableCommands.Count > 0)
        {
            faults.Add("the gate cannot tell: " + string.Join(", ", job.UnreadableCommands)
                + ". Spell the value in an `env:` block or a matrix this file declares, or "
                + "read the name in WorkflowCrashDumps.RunnerVariables");
            return faults;
        }

        // Before and after are positions in the flat step list. A command the
        // reader cannot place there has no position, so neither rule can run.
        if (job.UnplacedTestCommands.Count > 0)
        {
            faults.Add("it runs the command at " + string.Join(", ", job.UnplacedTestCommands)
                + ", which is not one of the job's own steps, so the gate cannot place it "
                + "before a create or after an upload");
            return faults;
        }

        // A key outside the proven set could do anything, including move the
        // dump. Falling through it would credit the job on what it did not read.
        var unclassified = Unclassified(job);
        if (unclassified.Count > 0)
        {
            faults.Add("it declares " + string.Join(", ", unclassified)
                + ", which the gate has never classified, so the job cannot be credited. "
                + "Read each one in WorkflowCrashDumps.RecognizedKeys, or say there why it "
                + "cannot move the dump");
            return faults;
        }

        // Every scope must be readable before any of them can be resolved.
        if (workflow.Env is null || job.Env is null || testSteps.Any(step => step.Env is null))
        {
            faults.Add("an env block cannot be read, "
                + "so the crash-dump setting cannot be resolved");
            return faults;
        }

        // A step can write a fourth scope while the job runs, and it then wins
        // over all three written here. Reading it needs a shell, not a parser.
        if (job.Steps.Take(job.LastTestStep).Any(WritesToGithubEnv))
        {
            faults.Add("a step writes to GITHUB_ENV before the tests, "
                + "so the crash-dump setting cannot be read");
            return faults;
        }

        // An action writes that fourth scope from code no file here shows, so
        // the check above cannot see it. Only an accounted-for one is credited.
        var unaccounted = UnaccountedActions(job);
        if (unaccounted.Count > 0)
        {
            faults.Add("it runs " + string.Join(", ", unaccounted)
                + " before its last test step, and the gate has no account of what that writes to "
                + "GITHUB_ENV, so the crash-dump setting cannot be read. Account for it in "
                + "WorkflowCrashDumps.AccountedActions, or move the step after the last "
                + "test step");
            return faults;
        }

        // A dump the job never writes cannot be captured by any later step.
        // The report names the scope that decided, which is the one to edit.
        var dark = testSteps
            .Where(step => !IsEnabled(Effective(EnableKey, step, job, workflow)))
            .ToList();

        if (dark.Count > 0)
        {
            var closerThanTheWorkflow = dark.Any(step =>
                AtScope(step.Env!, EnableKey) is not null
                || AtScope(job.Env!, EnableKey) is not null);

            faults.Add(closerThanTheWorkflow
                ? "crash dumps are disabled at the job or the step, "
                    + "so a crash there writes no dump"
                : "the workflow does not enable crash dumps");
            return faults;
        }

        var directories = testSteps
            .Select(step => Workflow.DirectoryOf(Effective(DumpNameKey, step, job, workflow)))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (directories.Any(directory => directory is null))
        {
            faults.Add(DumpNameKey + " does not name a directory the gate can read");
            return faults;
        }

        // A step that continues on error keeps the job green, so `failure()`
        // is false and an upload guarded by it never runs.
        var continues = testSteps.Any(ContinuesOnError);

        // A default working directory moves the create somewhere the gate
        // cannot follow, so it is reported rather than resolved.
        if (workflow.WorkingDirectory is not null || job.WorkingDirectory is not null)
        {
            faults.Add("a default working directory is set, so the create cannot be read");
        }
        else
        {
            faults.AddRange(directories
                .Where(directory => !job.Steps.Take(job.FirstTestStep)
                    .Any(step => Creates(step, directory!)))
                .Select(directory =>
                    "no step before the first test step runs exactly `mkdir -p " + directory + "`"));
        }

        foreach (var directory in directories)
        {
            var after = job.Steps.Skip(job.LastTestStep + 1).ToList();
            if (after.Any(step => Uploads(step, directory!, continues)))
            {
                continue;
            }

            faults.Add(continues && after.Any(step => Uploads(step, directory!, false))
                ? "the test step continues on error, so the upload must run under "
                    + "`always()` or `!cancelled()`"
                : "it does not upload " + directory + "/ after the last test step, on failure");
        }

        return faults;
    }

    /// <summary>
    /// The value of an env key at the scope that wins. GitHub lets the step,
    /// the job and the workflow each set one, and the closest wins.
    /// </summary>
    private static string? Effective(string key, Step step, Job job, Workflow workflow) =>
        AtScope(step.Env!, key) ?? AtScope(job.Env!, key) ?? AtScope(workflow.Env!, key);

    /// <summary>
    /// A step that writes <c>GITHUB_ENV</c> sets a scope for every later step.
    /// That scope wins over all three the gate reads. The name is matched
    /// anywhere in the script, because any mention means the gate cannot tell.
    /// </summary>
    private static bool WritesToGithubEnv(Step step) =>
        step.Run is not null && step.Run.Contains("GITHUB_ENV", StringComparison.Ordinal);

    /// <summary>
    /// Every key the gate has classified, at the three surfaces it reads: the
    /// job, its steps, and the job's container. The value says what the gate
    /// does about that key.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A key outside this set refuses the job. The gate holds no copy of the
    /// workflow schema and needs none, because it does not have to know what an
    /// unclassified key means. It has to know it never classified it.
    /// </para>
    /// <para>
    /// A key enters by being read here, or by reaching a committed gated job
    /// and being dismissed with the reason it cannot move the dump. The
    /// container surface is the exception, and the only one: no committed job
    /// declares a container, so its three keys are dismissed on this reader's
    /// own reasoning and no file keeps them. The set is narrower than the
    /// workflow schema, and a key added there later stops the gate rather than
    /// passing through it.
    /// </para>
    /// </remarks>
    public static readonly FrozenDictionary<string, Disposition> RecognizedKeys =
        new Dictionary<string, Disposition>(StringComparer.Ordinal)
        {
            ["job:container"] = Read("a container key that can move the workspace is refused"),
            ["job:defaults"] = Read("a default working directory is refused"),
            ["job:env"] = Read("the switch and the dump name at job scope"),
            ["job:if"] = Dismissed("skips the whole job (a draft pull request, or an event "
                + "the job does not run on); a job that does not run writes no dump, so "
                + "this cannot move one"),
            ["job:permissions"] = Dismissed("grants token scopes, and moves no file"),
            ["job:runs-on"] = Dismissed(
                "picks the runner; the create is read as literal text, never run (#833)"),
            ["job:steps"] = Read("the steps are the gate's subject"),
            ["job:strategy"] = Dismissed("expands the matrix; each cell runs these same steps"),
            ["step:continue-on-error"] = Read("a step that continues on error keeps the job green"),
            ["step:env"] = Read("the dump name and the switch are read at this scope"),
            ["step:id"] = Dismissed("names the step for a later reference"),
            ["step:if"] = Read("the upload condition, and the create must carry none"),
            ["step:name"] = Dismissed("display only"),
            ["step:run"] = Read("the create command, and the `dotnet test` match"),
            ["step:timeout-minutes"] = Dismissed(
                "marks the step failed on timeout, which `failure()` covers"),
            ["step:uses"] = Read(
                "the upload action, and the account for an action that runs before the tests"),
            ["step:with"] = Read("the upload path"),
            ["step:working-directory"] = Read("refused, because the create cannot be followed"),
            ["container:credentials"] = Dismissed("authenticates the image pull, and mounts nothing"),
            ["container:env"] = Dismissed(
                "sets env inside the container, and the three scopes above override it"),
            ["container:image"] = Dismissed("names the image, and mounts nothing"),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Every action reference a gated job may run before its last test step,
    /// and what the gate is accounting for when it credits the job anyway.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <c>uses:</c> step runs code this repository does not hold, and that
    /// code can write <c>GITHUB_ENV</c> without the workflow file saying a word.
    /// Refusing every such step is not available — every committed gated job
    /// runs two of them before its tests — so an action is either accounted for
    /// here or reported as unaccounted-for, and the naive alternative refuses
    /// the whole repository.
    /// </para>
    /// <para>
    /// <b>These are not actions that leave the environment alone.</b>
    /// <c>setup-dotnet</c> exports one, which is why the account states what
    /// each one writes rather than claiming none of them writes anything. The
    /// claim is the narrow one: none of these writes
    /// <see cref="EnableKey"/> or <see cref="DumpNameKey"/>.
    /// </para>
    /// <para>
    /// <b>The account is about <c>GITHUB_ENV</c> and nothing else.</b> It says
    /// what an action writes to that file. It says nothing about what the same
    /// action does to the workspace: <c>actions/checkout</c> defaults
    /// <c>clean: true</c>, and a checkout between the create and the tests
    /// would remove the directory the create made while this table still read
    /// "accounted for". Reading a workspace effect is the resolution this gate
    /// declines everywhere, so "accounted for" must not be read as "cannot
    /// break the gate".
    /// </para>
    /// <para>
    /// <b>What no test re-takes.</b> Each account was read from the action's
    /// shipped bundle at the major named here — every <c>exportVariable</c>
    /// call site, plus every direct write — and nothing in this repository
    /// re-takes that reading. The key is the reference as written, so a bump to
    /// a new major fails here and asks for the account again; a moving tag
    /// resolving to new bytes under the same reference is invisible. A step
    /// after the last test step is outside this table entirely: it cannot
    /// change the environment the tests already ran under.
    /// </para>
    /// </remarks>
    public static readonly FrozenDictionary<string, string> AccountedActions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["actions/checkout@v4"] =
                "clones the repository and reports the ref it checked out; it has no "
                + "`exportVariable` call site at all, so it writes nothing to GITHUB_ENV",
            ["actions/setup-dotnet@v4"] =
                "installs the SDK and adds it to GITHUB_PATH; its one `exportVariable` call "
                + "site writes DOTNET_ROOT, which is neither crash-dump key",
            ["actions/setup-node@v4"] =
                "installs Node and adds it to GITHUB_PATH; its two `exportVariable` call "
                + "sites write NODE_AUTH_TOKEN and NPM_CONFIG_USERCONFIG, neither of which "
                + "is a crash-dump key",
            ["actions/upload-artifact@v4"] =
                "collects files into an artifact; it has no `exportVariable` call site, so "
                + "it writes nothing to GITHUB_ENV. The upload rule matches this action at "
                + "any version, and this account does not",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Every action a job runs before its last test step that the gate has no
    /// account of, named with the step that runs it.
    /// </summary>
    /// <remarks>
    /// All of them, in file order, for the reason
    /// <see cref="Unclassified"/> gives: a report naming one at a time sends
    /// whoever reads it back for another round.
    /// </remarks>
    private static List<string> UnaccountedActions(Job job) =>
        job.Steps
            .Take(job.LastTestStep)
            .Where(step => step.Uses is not null && !AccountedActions.ContainsKey(step.Uses))
            .Select(step => step.Uses + " at " + step.Site)
            .ToList();

    /// <summary>
    /// Every action reference the committed gated jobs run, tagged by the job
    /// that runs it and by whether it runs before that job's last test step.
    /// Read from the files, so an action the account has never heard of still
    /// appears.
    /// </summary>
    /// <remarks>
    /// The window flag rather than a filter, because the two directions need
    /// different halves: what must be accounted for is the window, and what
    /// keeps an account from going stale is any use at all.
    /// </remarks>
    public static IReadOnlyList<(string Job, string Uses, bool BeforeTheTests)> ActionsInGatedJobs(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Jobs
                .Where(job => job.RunsTests)
                .SelectMany(job => job.Steps
                    .Select((step, index) => (step, index))
                    .Where(item => item.step.Uses is not null)
                    .Select(item => (
                        Name(entry.Workflow, job),
                        item.step.Uses!,
                        item.index < job.LastTestStep))))
            .ToList();

    /// <summary>
    /// What the gate does with one carrier. Three outcomes, three values: a
    /// label that cannot change one is not a disposition.
    /// </summary>
    /// <remarks>
    /// <c>Read</c> and <c>Refuse</c> used to be the same <c>Disposition</c>
    /// value, so flipping any entry between them left the suite green and every
    /// label in the table was inert. They are separate cases now and
    /// <c>Substitute</c> switches on them, so a flip changes an outcome and the
    /// pin catches it.
    /// </remarks>
    public enum CarrierAction
    {
        /// <summary>Substitute the supplier's value into the command.</summary>
        Read,

        /// <summary>Leave the carrier as it stands; a supplier outside this
        /// reader answers it.</summary>
        Decline,

        /// <summary>Refuse the job and name what could not be read.</summary>
        Refuse,
    }

    /// <summary>What the gate does about one carrier form, and why.</summary>
    /// <remarks>
    /// <para>
    /// <b>A DECLINE IS SILENT, and that is what it costs.</b> The carrier is
    /// left as it stands, so if the value behind it was a test command the job
    /// is not judged, no line is written, and the report is empty with the job
    /// gone from the gated set. The table said which forms decline; nothing
    /// said what declining does, and a reader met the list without meeting the
    /// price.
    /// </para>
    /// <para>
    /// Which forms those are is not a sentence here.
    /// <c>WorkflowCrashDumpTests.TheFormsThatCanHideACommand_AreExactly</c>
    /// pins the set and MEASURES it — a form whose probe leaves no gated job
    /// hides a command, whatever any label says — and it holds the relation
    /// this reader currently has: <b>a form hides a command exactly when it
    /// declines</b>. That is a property of <c>Substitute</c> rather than a
    /// coincidence, since a read substitutes the command in and a refusal names
    /// the job, so a carrying field would be a copy of <c>Action</c>.
    /// </para>
    /// <para>
    /// Had that pin existed while <c>/</c> sat in the stripping set,
    /// <c>stripped:runner</c> would have been on it, and a reviewer would have
    /// had to answer why a declining runner name was allowed to swallow a
    /// command. It cost three rounds to find instead.
    /// </para>
    /// </remarks>
    public sealed record CarrierDisposition(CarrierAction Action, string Reason);

    private static CarrierDisposition Reads(string reason) => new(CarrierAction.Read, reason);

    private static CarrierDisposition Declines(string reason) =>
        new(CarrierAction.Decline, reason);

    private static CarrierDisposition Refuses(string reason) => new(CarrierAction.Refuse, reason);

    /// <summary>
    /// Every supplier a carrier can be answered by, named once. The suppliers
    /// are constants rather than literals at the return sites so the population
    /// has an owner outside the table that answers for it.
    /// </summary>
    /// <remarks>
    /// The table's supplier side used to be compared against a hand-written
    /// array, so both sides of that pin were hand-written and a supplier added
    /// in the reader left it green. This type is what
    /// <c>WorkflowCrashDumpTests.EverySupplierTheReaderCanReach_IsInTheTable</c>
    /// reads, and no supplier reaches a carrier except through it.
    /// </remarks>
    public static class Suppliers
    {
        /// <summary>A matrix key this job declares.</summary>
        public const string Matrix = "matrix";

        /// <summary>A matrix value in a shape the reader cannot parse.</summary>
        public const string MatrixUnreadable = "matrix-unreadable";

        /// <summary>An `env:` value at a scope the reader has.</summary>
        public const string Env = "env";

        /// <summary>An `env:` value in a shape the reader cannot parse.</summary>
        public const string EnvUnreadable = "env-unreadable";

        /// <summary>A scope between the command and the value is unreadable.</summary>
        public const string ScopeUnreadable = "scope-unreadable";

        /// <summary>A name the runner sets before the step runs.</summary>
        public const string Runner = "runner";

        /// <summary>Text the script binds and this file spells exactly.</summary>
        public const string ScriptLiteral = "script-literal";

        /// <summary>A binding whose value the shell produces while it runs.</summary>
        public const string ScriptProduced = "script-produced";

        /// <summary>
        /// A binding whose text the shell rewrites into something else, so the
        /// text is not the value and the reader cannot say what is.
        /// </summary>
        public const string ScriptUnreadable = "script-unreadable";

        /// <summary>
        /// A binding the shell may not have run: it sits behind a condition, so
        /// whether it replaced the earlier value is not in the file.
        /// </summary>
        public const string ScriptConditional = "script-conditional";

        /// <summary>An expression the runner computes while the job runs.</summary>
        public const string Runtime = "runtime";

        /// <summary>Nothing this reader reads supplies it.</summary>
        public const string Unanswered = "unanswered";

        /// <summary>
        /// Several candidate values, spliced into a longer command rather than
        /// being the whole of it.
        /// </summary>
        public const string ManyValuesInPart = "many-values-in-part";
    }

    /// <summary>
    /// Every supplier the reader declares, read off the type that declares
    /// them. No supplier reaches a carrier any other way.
    /// </summary>
    public static IReadOnlyList<string> SupplierNames() =>
        typeof(Suppliers)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every arm the carrier regexes declare, read out of the regexes rather
    /// than listed.
    /// </summary>
    /// <remarks>
    /// A regex names its groups, so this is the population asked of its owner.
    /// The numbered groups every pattern carries are not arms and drop out.
    /// </remarks>
    public static IReadOnlyList<string> CarrierArms() =>
        new[] { Reference, ScriptBinder, SpelledExpression }
            .SelectMany(pattern => pattern.GetGroupNames())
            .Where(name => !int.TryParse(name, out _))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every way a command can carry a value in, as
    /// <c>&lt;arm&gt;:&lt;supplier&gt;</c>, and what the gate does about each.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The arms are the named groups of <see cref="Reference"/>,
    /// <see cref="ScriptBinder"/> and <see cref="SpelledExpression"/>, and the
    /// suppliers are the answers <c>Carrier</c> can reach. A pairing with no
    /// entry refuses, exactly as an unclassified key does one altitude up.
    /// </para>
    /// <para>
    /// <b>This is the population the reader creates rather than reads.</b> Four
    /// other populations here are pinned — the proven keys, the accounted
    /// actions, the runner variables, the schema's nesting keys — and each
    /// produced one finding and never recurred. This one was not, and every
    /// carrier defect since has landed in it: an arm added with no disposition,
    /// a supplier that could not be expressed, a decline that returned a value.
    /// A hand-listed population cannot report that it moved, so the arm side is
    /// DERIVED from the regexes and pinned by
    /// <c>WorkflowCrashDumpTests.TheCarrierForms_AreExactly</c>.
    /// </para>
    /// <para>
    /// <c>ReadByTheGate</c> means the reader substitutes the supplier's value.
    /// Otherwise the carrier is left as it stands — which is a decline when the
    /// entry says the value comes from outside this file, and a refusal when
    /// the entry has no value to give and says why.
    /// </para>
    /// </remarks>
    public static readonly FrozenDictionary<string, CarrierDisposition> RecognizedCarriers =
        new Dictionary<string, CarrierDisposition>(StringComparer.Ordinal)
        {
            ["expression:" + Suppliers.Matrix] = Reads("a matrix cell this job declares"),
            ["expression:" + Suppliers.MatrixUnreadable] =
                Refuses("the matrix cell is in a shape the gate does not read"),
            ["expression:" + Suppliers.Env] = Reads("an `env:` value at a scope the reader has"),
            ["expression:" + Suppliers.EnvUnreadable] =
                Refuses("the `env:` value is in a shape the gate does not read"),
            ["expression:" + Suppliers.ScopeUnreadable] =
                Refuses("a scope between the command and the value is unreadable"),
            ["expression:" + Suppliers.Runtime] = Declines(
                "the runner computes it while the job runs, so no key here spells it"),
            ["expression:" + Suppliers.Unanswered] =
                Refuses("the form is one this file spells, and nothing here answers it"),

            ["braced:" + Suppliers.Env] = Reads("an `env:` value at a scope the reader has"),
            ["braced:" + Suppliers.EnvUnreadable] =
                Refuses("the `env:` value is in a shape the gate does not read"),
            ["braced:" + Suppliers.ScopeUnreadable] =
                Refuses("a scope between the command and the value is unreadable"),
            ["braced:" + Suppliers.Runner] =
                Declines("the runner sets it, and no key here can change it"),
            ["braced:" + Suppliers.ScriptLiteral] =
                Reads("text the script binds and this file spells exactly"),
            ["braced:" + Suppliers.ScriptProduced] =
                Declines("the shell produces the value while the script runs"),
            ["braced:" + Suppliers.Unanswered] =
                Refuses("no scope, runner name or earlier binding supplies it"),

            ["bare:" + Suppliers.Env] = Reads("an `env:` value at a scope the reader has"),
            ["bare:" + Suppliers.EnvUnreadable] =
                Refuses("the `env:` value is in a shape the gate does not read"),
            ["bare:" + Suppliers.ScopeUnreadable] =
                Refuses("a scope between the command and the value is unreadable"),
            ["bare:" + Suppliers.Runner] =
                Declines("the runner sets it, and no key here can change it"),
            ["bare:" + Suppliers.ScriptLiteral] =
                Reads("text the script binds and this file spells exactly"),
            ["bare:" + Suppliers.ScriptProduced] =
                Declines("the shell produces the value while the script runs"),
            ["bare:" + Suppliers.Unanswered] =
                Refuses("no scope, runner name or earlier binding supplies it"),

            // A spliced expansion can emit its OPERAND, which is arbitrary text
            // this reader did not read — `${GITHUB_REF_NAME:+dotnet} test` and
            // `${HOME:+dotnet $VERB}` both run a command no value behind the
            // name contains. So it refuses on every supplier, the runner
            // included: the residual is command text in the operand, not what
            // the operator makes of the value.
            ["spliced:" + Suppliers.Env] =
                Refuses("the operand can emit text the gate has not read"),
            ["spliced:" + Suppliers.EnvUnreadable] =
                Refuses("the `env:` value is in a shape the gate does not read"),
            ["spliced:" + Suppliers.ScopeUnreadable] =
                Refuses("a scope between the command and the value is unreadable"),
            ["spliced:" + Suppliers.Runner] =
                Refuses("the operand can emit text the gate has not read"),
            ["spliced:" + Suppliers.ScriptLiteral] =
                Refuses("the operand can emit text the gate has not read"),
            ["spliced:" + Suppliers.ScriptProduced] =
                Refuses("the operand can emit text the gate has not read"),
            ["spliced:" + Suppliers.Unanswered] =
                Refuses("no scope, runner name or earlier binding supplies it"),

            // A stripped expansion can only shorten or recase the value, so it
            // emits no text the reader has not seen. That is what makes the
            // runner's names declinable here and not above, and it is why
            // `release.yml`'s `${GITHUB_REF_NAME#v}` stays green. Every other
            // supplier still refuses, because the result is a substring the
            // reader cannot compute.
            //
            // That sentence is a claim about the WHOLE of Operators.Stripping,
            // not about the spelling a fixture picks. It was false for four
            // rounds because `/` sat in that set and a pattern replacement
            // emits its replacement text; the probe and the rule both spelled
            // the arm `${NAME#x}`, so both witnessed `#` and agreed while the
            // arm had a hole. WorkflowCrashDumpTests
            //   .EveryOperatorAnArmAdmits_FollowsThatArmsRule
            // now crosses every spelling in the set against this rule, and
            // NoOperatorBelongsToTwoSets holds that no spelling follows two.
            ["stripped:" + Suppliers.Env] =
                Refuses("the operator decides which part of the value survives"),
            ["stripped:" + Suppliers.EnvUnreadable] =
                Refuses("the `env:` value is in a shape the gate does not read"),
            ["stripped:" + Suppliers.ScopeUnreadable] =
                Refuses("a scope between the command and the value is unreadable"),
            ["stripped:" + Suppliers.Runner] = Declines(
                "the runner sets the name and the operator can only shorten what it set, "
                + "so no text the gate has not read can appear"),
            ["stripped:" + Suppliers.ScriptLiteral] =
                Refuses("the operator decides which part of the assigned text survives"),
            ["stripped:" + Suppliers.ScriptProduced] =
                Refuses("the operator decides part of a value the shell produces"),
            ["stripped:" + Suppliers.Unanswered] =
                Refuses("no scope, runner name or earlier binding supplies it"),

            ["expression:" + Suppliers.ManyValuesInPart] = Declines(
                "several candidate values spliced into a longer command; the reader matches "
                + "text and would have to match each candidate separately"),
            ["braced:" + Suppliers.ManyValuesInPart] = Declines(
                "several candidate values spliced into a longer command"),
            ["bare:" + Suppliers.ManyValuesInPart] = Declines(
                "several candidate values spliced into a longer command"),
            ["spliced:" + Suppliers.ManyValuesInPart] =
                Refuses("the operand can emit text the gate has not read"),
            ["stripped:" + Suppliers.ManyValuesInPart] =
                Refuses("the operator decides which part of which value survives"),
            ["assigned:" + Suppliers.ScriptConditional] =
                Refuses("a binding behind a condition may not have run"),
            ["bound:" + Suppliers.ScriptConditional] =
                Refuses("a list behind a condition may not have run"),
            ["braced:" + Suppliers.ScriptConditional] =
                Refuses("the nearest binding may not have run, so the value is not in the file"),
            ["bare:" + Suppliers.ScriptConditional] =
                Refuses("the nearest binding may not have run, so the value is not in the file"),
            ["spliced:" + Suppliers.ScriptConditional] =
                Refuses("the operand can emit text the gate has not read"),
            ["stripped:" + Suppliers.ScriptConditional] =
                Refuses("the operator decides part of a value that may not have been set"),
            ["assigned:" + Suppliers.ScriptUnreadable] =
                Refuses("the shell rewrites the text, so the text is not the value"),
            ["bound:" + Suppliers.ScriptUnreadable] =
                Refuses("the shell rewrites a word, so the word is not the value"),
            ["braced:" + Suppliers.ScriptUnreadable] =
                Refuses("the binding's text is not the value the shell will produce"),
            ["bare:" + Suppliers.ScriptUnreadable] =
                Refuses("the binding's text is not the value the shell will produce"),
            ["spliced:" + Suppliers.ScriptUnreadable] =
                Refuses("the operand can emit text the gate has not read"),
            ["stripped:" + Suppliers.ScriptUnreadable] =
                Refuses("the operator decides part of a value the gate cannot read"),
            ["assigned:" + Suppliers.ScriptLiteral] =
                Reads("an assignment binding text this file spells exactly"),
            ["assigned:" + Suppliers.ScriptProduced] =
                Declines("an assignment binding something the shell runs for it"),
            ["bound:" + Suppliers.ScriptLiteral] =
                Reads("a `for` list of words this file spells, every one of them"),
            ["bound:" + Suppliers.ScriptProduced] =
                Declines("a `for` list the shell builds while the script runs"),
            ["context:" + Suppliers.Matrix] = Reads("names the matrix as an expression's supplier"),
            ["context:" + Suppliers.Env] =
                Reads("names an `env:` block as an expression's supplier"),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// What the gate does about one key. <c>Read</c> says this reader reads it.
    /// Otherwise the reason says why the key cannot move the dump.
    /// </summary>
    /// <remarks>
    /// The two are separate fields because they are separate facts. Carrying
    /// the category inside the reason would make a reworded sentence
    /// reclassify the key.
    /// </remarks>
    public sealed record Disposition(bool ReadByTheGate, string Reason);

    private static Disposition Read(string reason) => new(true, reason);

    private static Disposition Dismissed(string reason) => new(false, reason);

    /// <summary>
    /// Every key a gated job declares that the gate has never classified, at
    /// all three surfaces, tagged by the one that declares it.
    /// </summary>
    /// <remarks>
    /// All of them, not the first: a report that named one key at a time would
    /// send whoever reads it back for another round.
    /// </remarks>
    private static List<string> Unclassified(Job job) =>
        SurfaceKeys(job)
            .Where(key => !RecognizedKeys.ContainsKey(key))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    private static string? AtScope(Dictionary<string, string> env, string key) =>
        env.TryGetValue(key, out var value) ? value : null;

    /// <summary>
    /// Reads the crash-dump switch. An absent key is off, because nothing
    /// turned it on. A value the gate cannot read counts as on, so the job
    /// is checked rather than dropped.
    /// </summary>
    /// <remarks>
    /// An empty value is off. The runtime reads an empty variable as unset, so
    /// a crash writes no dump. That is a different answer from a shape the
    /// reader cannot parse, and the unknown marker keeps the two apart.
    /// </remarks>
    private static bool IsEnabled(string? value) =>
        value is not null
        && value.Length > 0
        && !value.Equals("0", StringComparison.Ordinal)
        && !value.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads <c>continue-on-error</c> on a step. Only the literal <c>false</c>
    /// keeps the ordinary failure path, so a value the gate cannot read counts
    /// as continuing. That refuses more rather than less.
    /// </summary>
    private static bool ContinuesOnError(Step step) =>
        step.ContinueOnError is not null
        && !step.ContinueOnError.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A create counts when the step runs exactly the one command. That step
    /// must carry no condition and no working directory of its own.
    /// </summary>
    /// <remarks>
    /// The whole script must equal the command. Containment would count a
    /// mention inside a quoted string. Reading through quoting is resolution,
    /// and this gate does not resolve.
    /// </remarks>
    private static bool Creates(Step step, string directory) =>
        step.If is null
        && step.WorkingDirectory is null
        && step.Run is not null
        && step.Run.Trim().Equals("mkdir -p " + directory, StringComparison.Ordinal);

    /// <summary>
    /// The action must be this one, at any version. A longer name is a
    /// different action, so a prefix is not enough.
    /// </summary>
    private static bool IsTheUploadAction(string? uses) =>
        uses is not null
        && (uses.Equals(UploadAction, StringComparison.Ordinal)
            || uses.StartsWith(UploadAction + "@", StringComparison.Ordinal));

    /// <summary>
    /// An upload counts when it names the directory as a whole literal line,
    /// under a condition that survives a failure.
    /// </summary>
    private static bool Uploads(Step step, string directory, bool withoutAFailure) =>
        IsTheUploadAction(step.Uses)
        && (withoutAFailure ? RunsWithoutAFailure(step.If) : RunsAfterAFailedStep(step.If))
        && step.Path is not null
        && step.Path.Split('\n')
            .Select(line => line.Trim())
            .Any(line => line.Equals(directory, StringComparison.Ordinal)
                || line.Equals(directory + "/**", StringComparison.Ordinal));

    /// <summary>
    /// The conditions the gate vouches for, each matched whole.
    /// </summary>
    /// <remarks>
    /// A condition the gate cannot classify exactly is one it cannot vouch for,
    /// so it is refused rather than read. A whitespace or bracket variant is
    /// therefore refused too. Reading an expression properly needs #833.
    /// </remarks>
    private static readonly HashSet<string> ConditionsThatSurviveAFailure = new(StringComparer.Ordinal)
    {
        "failure()",
        "always()",
        "!cancelled()",
        "${{ failure() }}",
        "${{ always() }}",
        "${{ !cancelled() }}",
    };

    /// <summary>
    /// The conditions that still run when nothing failed. A test step that
    /// continues on error keeps the job green, so only these reach the upload.
    /// </summary>
    private static readonly HashSet<string> ConditionsThatRunWithoutAFailure = new(StringComparer.Ordinal)
    {
        "always()",
        "!cancelled()",
        "${{ always() }}",
        "${{ !cancelled() }}",
    };

    /// <summary>
    /// A step with no condition is skipped once an earlier step failed, so an
    /// upload needs one the gate recognises.
    /// </summary>
    private static bool RunsAfterAFailedStep(string? condition) =>
        condition is not null && ConditionsThatSurviveAFailure.Contains(condition.Trim());

    private static bool RunsWithoutAFailure(string? condition) =>
        condition is not null && ConditionsThatRunWithoutAFailure.Contains(condition.Trim());

    /// <summary>
    /// A backslash continuation splits one command over two lines, so the lines
    /// join before the match. A commented-out command still counts: it adds a
    /// job to the gate, which fails loud rather than silent.
    /// </summary>
    private static bool RunsDotnetTest(string? script) =>
        script is not null && Regex.IsMatch(JoinContinuations(script), @"\bdotnet\s+test\b");

    private static string JoinContinuations(string script) =>
        Regex.Replace(script, @"\\[ \t]*\r?\n[ \t]*", " ");

    /// <summary>
    /// One step of a job's own sequence. <c>Site</c> is where it sits in the
    /// file, so a step's identity survives an entry the reader skipped.
    /// </summary>
    private sealed record Step(
        string Site,
        string? Uses,
        string? If,
        string? Run,
        string? Path,
        string? WorkingDirectory,
        string? ContinueOnError,
        Dictionary<string, string>? Env,
        List<string> Keys);

    /// <summary>
    /// One place a job spells a command, and what the gate made of it.
    /// <c>Unreadable</c> is <c>null</c> when the reader resolved the script and
    /// it runs <c>dotnet test</c>; otherwise it says what it could not read.
    /// </summary>
    private sealed record CommandSite(string Path, string? Unreadable);

    /// <summary>
    /// An env scope as the reader has it: the values in view, and whether a
    /// block between here and the command was in a shape it could not read.
    /// </summary>
    /// <remarks>
    /// The flag is the point. Without somewhere to put it, an unreadable block
    /// extended nothing and read exactly like a block that set nothing, so a
    /// value spelled further out answered as if it were not there.
    /// </remarks>
    private sealed record Scope(Dictionary<string, string> Values, bool Unreadable);

    private sealed record Job(
        string Name,
        string? Uses,
        List<Step> Steps,
        List<CommandSite> CommandSites,
        string? WorkingDirectory,
        List<string> ContainerKeys,
        Dictionary<string, string>? Env,
        List<string> Keys)
    {
        /// <summary>
        /// The steps whose own <c>run:</c> the reader resolved to
        /// <c>dotnet test</c>, by index. Placement is by YAML path, so a step
        /// that reaches the command through a matrix cell or an env value is
        /// one of these, and the ordering rules read it like any other.
        /// </summary>
        public List<int> TestSteps { get; } = Placed(Steps, CommandSites);

        public int FirstTestStep => TestSteps.Count > 0 ? TestSteps[0] : -1;

        public int LastTestStep => TestSteps.Count > 0 ? TestSteps[^1] : -1;

        /// <summary>
        /// Whether the gate judges this job. The answer comes from the whole
        /// node graph, so no key can hide a command that puts a job here, and
        /// a script the reader could not read puts it here too.
        /// </summary>
        public bool RunsTests => CommandSites.Count > 0;

        /// <summary>
        /// Every command the reader could not read, so it cannot say whether
        /// the job runs the tests at all.
        /// </summary>
        public List<string> UnreadableCommands { get; } = CommandSites
            .Where(site => site.Unreadable is not null)
            .Select(site => site.Unreadable + ", at " + site.Path)
            .ToList();

        /// <summary>
        /// Every <c>dotnet test</c> in the job that is not one of the steps the
        /// reader placed in <see cref="Steps"/>.
        /// </summary>
        public List<string> UnplacedTestCommands { get; } = Unplaced(Steps, CommandSites);
    }

    /// <summary>
    /// The indices of the steps whose own <c>run:</c> is a resolved test
    /// command, in file order.
    /// </summary>
    private static List<int> Placed(List<Step> steps, List<CommandSite> sites)
    {
        var tests = TestSites(sites);

        return steps
            .Select((step, index) => (step, index))
            .Where(entry => tests.Contains(entry.step.Site + ".run"))
            .Select(entry => entry.index)
            .ToList();
    }

    /// <summary>
    /// The sites the flat step reader did not place. The two sides are compared
    /// by path, not by count: an equal count of different sites is not a match.
    /// </summary>
    private static List<string> Unplaced(List<Step> steps, List<CommandSite> sites)
    {
        var placed = steps.Select(step => step.Site + ".run").ToHashSet(StringComparer.Ordinal);

        return TestSites(sites).Where(site => !placed.Contains(site))
            .OrderBy(site => site, StringComparer.Ordinal)
            .ToList();
    }

    private static HashSet<string> TestSites(List<CommandSite> sites) =>
        sites.Where(site => site.Unreadable is null)
            .Select(site => site.Path)
            .ToHashSet(StringComparer.Ordinal);

    private sealed record Workflow(
        bool CrashDumpsEnabled,
        string? DumpDirectory,
        string? WorkingDirectory,
        List<Job> Jobs,
        string? Unreadable,
        bool NamesTheSwitch,
        Dictionary<string, string>? Env)
    {
        /// <summary>
        /// Reads a workflow with a real YAML parser. Comments, quoting, key
        /// order, flow style and block scalars are its problem.
        /// </summary>
        public static Workflow Parse(string yaml)
        {
            var stream = new YamlStream();
            try
            {
                stream.Load(new StringReader(yaml));
            }
            catch (YamlException error)
            {
                // A stack trace is not a refusal. The gate must name the file.
                return new Workflow(false, null, null, [], OneLine(error.Message), false, []);
            }

            var root = stream.Documents.Count > 0
                ? stream.Documents[0].RootNode as YamlMappingNode
                : null;

            if (root is null)
            {
                return new Workflow(false, null, null, [], null, false, []);
            }

            var env = EnvMap(root);
            var enable = env is not null && env.TryGetValue(EnableKey, out var value) ? value : null;

            var jobs = new List<Job>();
            foreach (var (key, node) in Entries(Map(root, "jobs")))
            {
                if (node is YamlMappingNode job)
                {
                    jobs.Add(new Job(
                        key,
                        Scalar(job, "uses"),
                        ReadSteps(job),
                        CommandSitesIn(job, "", new Scope(env ?? [], env is null), MatrixValues(job)),
                        DefaultWorkingDirectory(job),
                        ContainerKeysOf(job),
                        EnvMap(job),
                        KeysOf(job)));
                }
            }

            return new Workflow(
                IsEnabled(enable),
                DirectoryOf(env is not null && env.TryGetValue(DumpNameKey, out var name) ? name : null),
                DefaultWorkingDirectory(root),
                jobs,
                null,
                enable is not null,
                env);
        }

        /// <summary>The first line of a parser message, for one report line.</summary>
        private static string OneLine(string message) =>
            message.Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal)
                .Trim();

        /// <summary>
        /// Reads <c>defaults.run.working-directory</c>. GitHub allows it at the
        /// workflow, the job and the step, and the nearest one wins.
        /// </summary>
        private static string? DefaultWorkingDirectory(YamlMappingNode node) =>
            Scalar(Map(Map(node, "defaults"), "run"), "working-directory");

        /// <summary>Every key a mapping declares, in file order.</summary>
        private static List<string> KeysOf(YamlMappingNode node) =>
            Entries(node).Select(entry => entry.Key).ToList();

        /// <summary>
        /// Reads the <c>env</c> mapping a node declares. An absent block gives
        /// an empty map. A value the reader cannot parse keeps the unknown
        /// marker, rather than dropping out.
        /// </summary>
        /// <remarks>
        /// A key that is present but unreadable must not look like a key that
        /// is absent. One means the gate cannot tell. The other means nothing
        /// set it, and only that one is safe to treat as a default.
        /// </remarks>
        private static Dictionary<string, string>? EnvMap(YamlMappingNode node)
        {
            if (!node.Children.TryGetValue(new YamlScalarNode("env"), out var child))
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            if (child is not YamlMappingNode mapping)
            {
                return null;
            }

            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in Entries(mapping))
            {
                env[key] = value is YamlScalarNode { Value: not null } scalar
                    ? scalar.Value
                    : UnknownMarker;
            }

            return env;
        }

        /// <summary>Every key the job's <c>container</c> declares, in file order.</summary>
        /// <remarks>
        /// A container key outside the proven set can move the workspace mount,
        /// so the job is refused. Presence is the whole test: reading a docker
        /// option to find <c>--workdir</c>, or a volume to find the workspace,
        /// would be resolution, and this gate does not resolve.
        /// </remarks>
        private static List<string> ContainerKeysOf(YamlMappingNode node) =>
            Entries(Map(node, "container")).Select(entry => entry.Key).ToList();

        /// <summary>
        /// Every place in a job's subtree that spells a command, as a YAML path
        /// such as <c>steps[3].parallel[0].run</c>.
        /// </summary>
        /// <remarks>
        /// The walk is over the node graph the parser built, not over the keys
        /// this reader knows, so the population is the parser's rather than the
        /// gate's. A key that nests steps can therefore move a command out of
        /// the reader's reach, but never out of its sight.
        /// <para>
        /// The env scopes are threaded the way GitHub layers them: a mapping
        /// that declares <c>env:</c> extends the scope for its own subtree, so
        /// a step's block wins over its job's and the job's over the workflow's.
        /// </para>
        /// </remarks>
        private static List<CommandSite> CommandSitesIn(
            YamlNode node,
            string path,
            Scope env,
            Dictionary<string, List<string>> matrix)
        {
            var sites = new List<CommandSite>();

            switch (node)
            {
                case YamlMappingNode mapping:
                    var scope = Extend(env, EnvMap(mapping));
                    foreach (var (key, child) in Entries(mapping))
                    {
                        // `defaults.run` says how scripts are run. It is the one
                        // `run` in the graph that is not a script — at the scope
                        // GitHub defines it, which is the job's own mapping. The
                        // same key deeper in is somebody's data, and skipping it
                        // by name at any depth carves one spelling out of the
                        // refusal every other one gets.
                        if (key.Equals("defaults", StringComparison.Ordinal) && path.Length == 0)
                        {
                            continue;
                        }

                        var here = path.Length == 0 ? key : path + "." + key;

                        if (key.Equals("run", StringComparison.Ordinal))
                        {
                            var site = ReadCommand(here, child, scope, matrix);
                            if (site is not null)
                            {
                                sites.Add(site);
                            }
                        }

                        sites.AddRange(CommandSitesIn(child, here, scope, matrix));
                    }

                    break;

                case YamlSequenceNode sequence:
                    for (var index = 0; index < sequence.Children.Count; index++)
                    {
                        sites.AddRange(CommandSitesIn(
                            sequence.Children[index], path + "[" + index + "]", env, matrix));
                    }

                    break;
            }

            return sites;
        }

        /// <summary>
        /// One env scope layered over another. The inner block wins, which is
        /// the order GitHub resolves them in.
        /// </summary>
        /// <remarks>
        /// An <c>env:</c> block the reader cannot parse does not extend
        /// nothing. It marks the scope unreadable from here down, because it
        /// could have set the name a command below reads, or any other. Reading
        /// it as absent let a value spelled further out answer as if the block
        /// were not there, which is the credit-by-default this reader refuses
        /// everywhere else — and <c>EnvMap</c> had computed the refusal already,
        /// with nowhere to put it.
        /// </remarks>
        private static Scope Extend(Scope outer, Dictionary<string, string>? inner)
        {
            if (inner is null)
            {
                return outer with { Unreadable = true };
            }

            if (inner.Count == 0)
            {
                return outer;
            }

            var values = new Dictionary<string, string>(outer.Values, StringComparer.Ordinal);
            foreach (var (key, value) in inner)
            {
                values[key] = value;
            }

            return outer with { Values = values };
        }

        /// <summary>
        /// What the gate makes of one <c>run:</c> value: a <c>dotnet test</c>
        /// it read, a value it could not read, or nothing.
        /// </summary>
        /// <remarks>
        /// A sequence is read as its lines, which is what <see cref="Scalar"/>
        /// does, so a shape the reader used to gate a job on still gates it.
        /// Any other shape carries the unknown marker and is refused rather
        /// than read as a script that runs nothing.
        /// </remarks>
        private static CommandSite? ReadCommand(
            string path,
            YamlNode node,
            Scope env,
            Dictionary<string, List<string>> matrix)
        {
            var script = node switch
            {
                YamlScalarNode { Value: not null } scalar => scalar.Value,
                YamlSequenceNode sequence => Lines(sequence),
                _ => UnknownMarker,
            };

            if (script.Contains(UnknownMarker, StringComparison.Ordinal))
            {
                return new CommandSite(path, "its `run:` is in a shape the gate does not read");
            }

            // A backslash continuation is one command over two lines, so the
            // lines are joined before anything reads positions in them. A
            // committed `for … in \` list is otherwise read as binding the
            // backslash, which is a word no spelling makes a value.
            script = JoinContinuations(script);

            // Substitution may only ADD test sites, so the raw script and the
            // expanded one are a union. Expansion still runs on a script that
            // already matches: returning early on the raw match dropped every
            // refusal the rest of that script would have raised.
            var (expanded, unreadable) = Expand(script, env, matrix);

            if (unreadable is not null)
            {
                return new CommandSite(path, unreadable);
            }

            return RunsDotnetTest(script) || RunsDotnetTest(expanded)
                ? new CommandSite(path, null)
                : null;
        }

        /// <summary>
        /// The script with every reference this file spells substituted in, or
        /// the first reference the reader can neither resolve nor decline.
        /// </summary>
        /// <remarks>
        /// A substituted value can carry a reference of its own — a job's
        /// <c>env:</c> written as <c>${{ matrix.tz }}</c> is the committed
        /// instance — so the substitution repeats until it settles. A declined
        /// reference is left verbatim, which is what makes it settle.
        /// <para>
        /// Running out of passes is not settling. Text that still moves after
        /// the last one is text the reader did not finish reading, so it is
        /// refused rather than handed back as an answer.
        /// </para>
        /// </remarks>
        private static (string Text, string? Unreadable) Expand(
            string script,
            Scope env,
            Dictionary<string, List<string>> matrix)
        {
            var text = script;

            // One iteration per substitution, plus the one that observes the
            // text has settled. Spending a substitution on that observation
            // refused chains the reader had in fact resolved.
            for (var pass = 0; pass <= ExpansionPasses; pass++)
            {
                var (next, unreadable) = Substitute(text, env, matrix);
                if (unreadable is not null)
                {
                    return (next, unreadable);
                }

                if (next.Equals(text, StringComparison.Ordinal))
                {
                    return (next, null);
                }

                text = next;
            }

            return (text, "the command is still being substituted after " + ExpansionPasses
                + " substitutions, so the gate stopped before reading it");
        }

        /// <summary>
        /// One pass of substitution. Every carrier is looked up in
        /// <see cref="RecognizedCarriers"/> by the arm that matched it and the
        /// supplier that answered, and the entry's action decides; a pairing
        /// with no entry refuses rather than falling through.
        /// </summary>
        /// <remarks>
        /// The grammar is checked before the arms are: a <c>${…}</c> no arm
        /// claims is a spelling nobody has classified, and it refuses. Without
        /// that, a form outside the patterns had no arm and so no disposition,
        /// which is the one way this population could move that nothing here
        /// could report.
        /// </remarks>
        private static (string Text, string? Unreadable) Substitute(
            string script,
            Scope env,
            Dictionary<string, List<string>> matrix)
        {
            var claimed = Reference.Matches(script).Select(match => match.Index).ToHashSet();
            foreach (Match brace in AnyBracedExpansion.Matches(script))
            {
                if (!claimed.Contains(brace.Index))
                {
                    return (script, "the command carries `" + brace.Value
                        + "`, a shell expansion no carrier arm matches");
                }
            }

            string? unreadable = null;
            var binders = BindersIn(script);

            var text = Reference.Replace(script, match =>
            {
                if (unreadable is not null)
                {
                    return match.Value;
                }

                var (arm, supplier, value, detail) = Carrier(match, env, matrix, binders);

                // A name with several candidate values is read only when it IS
                // the command it sits in. Spliced into a longer one, matching
                // the joined candidates would ask whether the command runs with
                // all of them at once, which is a question nobody asked.
                if (value is not null
                    && value.Contains(CandidateSeparator, StringComparison.Ordinal)
                    && !string.Equals(
                        match.Value,
                        CommandAround(script, match.Index, match.Length),
                        StringComparison.Ordinal))
                {
                    supplier = Suppliers.ManyValuesInPart;
                    value = null;
                }

                var form = arm + ":" + supplier;

                if (!RecognizedCarriers.TryGetValue(form, out var disposition))
                {
                    unreadable = "the command carries a value as " + form
                        + ", which the gate has never classified";

                    return match.Value;
                }

                switch (disposition.Action)
                {
                    case CarrierAction.Decline:
                        return match.Value;

                    case CarrierAction.Read when value is not null:
                        return value;

                    case CarrierAction.Read:
                        // The table reads this pairing and the supplier handed
                        // back nothing. That is a disagreement between the two,
                        // not a refusal an entry asked for, and it says so in
                        // its own words: borrowing the entry's reason here made
                        // Read and Refuse one outcome wherever no value exists,
                        // which left half the table's labels unenforced.
                        unreadable = ContradictionMarker + " " + form
                            + " reads a supplier that gave no value";

                        return match.Value;

                    default:
                        // The entry's own reason travels with every refusal it
                        // causes. It used to be reached only where `detail` was
                        // null, so thirty-eight entries carried a reason and a
                        // handful of reports showed one: the field could be
                        // blanked and no report moved.
                        // WorkflowCrashDumpTests
                        //   .EveryRefusingCarrierForm_PutsItsReasonInTheReport
                        // crosses the whole table against what the reports say.
                        unreadable = (detail ?? ("the command at "
                            + match.Value.Split('\n')[0] + " carries a value"))
                            + " (" + form + ": " + disposition.Reason + ")";

                        return match.Value;
                }
            });

            return (text, unreadable);
        }

        /// <summary>
        /// Which arm matched, which supplier answers it, the value when the
        /// supplier gave one, and what to say when it did not.
        /// </summary>
        /// <remarks>
        /// The supplier is decided here and nowhere else, so every arm asks the
        /// same question, and every supplier comes from <see cref="Suppliers"/>
        /// rather than a literal, so the population has an owner to ask.
        /// </remarks>
        private static (string Arm, string Supplier, string? Value, string? Detail) Carrier(
            Match match,
            Scope env,
            Dictionary<string, List<string>> matrix,
            List<(string Arm, string Name, int Index, string Supplier, string? Value)> binders)
        {
            if (match.Groups["expression"].Success)
            {
                return Expression(match.Groups["expression"].Value.Trim(), env, matrix);
            }

            var arm = match.Groups["braced"].Success ? "braced"
                : match.Groups["spliced"].Success ? "spliced"
                : match.Groups["stripped"].Success ? "stripped"
                : "bare";
            var name = match.Groups[arm].Value;

            if (env.Unreadable)
            {
                return (arm, Suppliers.ScopeUnreadable, null, "a scope between the command and `"
                    + name + "` is in a shape the gate does not read");
            }

            // The script's own binding is asked FIRST. An assignment shadows
            // whatever a scope or the runner set, for every command after it,
            // and asking the scope first answered from a value the shell had
            // already replaced — the same mistake the last-binding rule fixed
            // one level down, made again one level up.
            var (bound, binding, supplier, assigned) = BinderAt(binders, name, match.Index);
            if (bound)
            {
                // Two entries decide this carrier: the binding's, which said
                // whether the bound text is a value at all, and the carrier's,
                // which Substitute names. The binding's used to be named by
                // nothing, so the four entries that only ever refuse a binding
                // were held by a probe's outcome and could say anything at all.
                return (arm, supplier, assigned, "the command reads `" + name
                    + "`, whose binding the gate cannot read" + Names(binding, supplier));
            }

            if (env.Values.TryGetValue(name, out var value))
            {
                return value.Contains(UnknownMarker, StringComparison.Ordinal)
                    ? (arm, Suppliers.EnvUnreadable, null, "the command reads `" + name
                        + "`, whose `env:` value is in a shape the gate does not read")
                    : (arm, Suppliers.Env, value, null);
            }

            if (RunnerVariables.Contains(name))
            {
                return (arm, Suppliers.Runner, null, null);
            }

            return (arm, Suppliers.Unanswered, null, "the command at "
                + match.Value.Split('\n')[0] + " names no value this file spells");
        }

        /// <summary>
        /// The supplier behind one workflow expression, on the same axis the
        /// shell arms use. The context arm decides which supplier is asked, and
        /// its own entry has to say the context is read.
        /// </summary>
        private static (string Arm, string Supplier, string? Value, string? Detail) Expression(
            string expression, Scope env, Dictionary<string, List<string>> matrix)
        {
            var spelled = SpelledExpression.Match(expression);
            if (!spelled.Success)
            {
                return ("expression", Suppliers.Runtime, null, null);
            }

            // .NET numbers the unnamed captures first, so the key is group 1
            // and `context` sits after it whatever its position in the pattern.
            var context = spelled.Groups["context"].Value;
            var name = spelled.Groups[1].Value;

            if (!RecognizedCarriers.TryGetValue("context:" + context, out var reading)
                || reading.Action != CarrierAction.Read)
            {
                return ("expression", Suppliers.Runtime, null, null);
            }

            if (context.Equals(Suppliers.Matrix, StringComparison.Ordinal))
            {
                if (!matrix.TryGetValue(name, out var values))
                {
                    return ("expression", Suppliers.Unanswered, null, "the command reads `matrix."
                        + name + "`, which this job's matrix does not declare");
                }

                var joined = string.Join(CandidateSeparator, values);

                return joined.Contains(UnknownMarker, StringComparison.Ordinal)
                    ? ("expression", Suppliers.MatrixUnreadable, null, "the command reads `matrix."
                        + name + "`, whose value is in a shape the gate does not read")
                    : ("expression", Suppliers.Matrix, joined, null);
            }

            if (env.Unreadable)
            {
                return ("expression", Suppliers.ScopeUnreadable, null, "a scope between the "
                    + "command and `env." + name + "` is in a shape the gate does not read");
            }

            if (!env.Values.TryGetValue(name, out var value))
            {
                return ("expression", Suppliers.Unanswered, null, "the command reads `env." + name
                    + "`, which no `env:` block here declares");
            }

            return value.Contains(UnknownMarker, StringComparison.Ordinal)
                ? ("expression", Suppliers.EnvUnreadable, null, "the command reads `env." + name
                    + "`, whose value is in a shape the gate does not read")
                : ("expression", Suppliers.Env, value, null);
        }

        /// <summary>
        /// Every name the script binds, where it binds it, and the text it
        /// binds when the file spells that text exactly.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Positions rather than a set, because bash resolves a name to the
        /// LAST binding before the use. A set answered one disposition for a
        /// whole script: a binding at the bottom declined a read at the top,
        /// and a first binding answered a use the shell would have taken a
        /// later one for.
        /// </para>
        /// <para>
        /// Which of the two answers a binding gets is
        /// <see cref="RecognizedCarriers"/>' to give, on the <c>assigned</c>
        /// and <c>bound</c> arms, so those entries decide something rather than
        /// existing to satisfy a pin.
        /// </para>
        /// </remarks>
        private static List<(string Arm, string Name, int Index, string Supplier, string? Value)>
            BindersIn(
            string script) =>
            ScriptBinder.Matches(script)
                .Select(match => match.Groups["assigned"].Success
                    ? Binding("assigned", match.Groups["assigned"].Value, match.Index,
                        match.Groups[1].Value, LiteralValue(match.Groups[1].Value),
                        GuardedBinding.IsMatch(match.Value))
                    : Binding("bound", match.Groups["bound"].Value, match.Index,
                        match.Groups[2].Value, WordList(match.Groups[2].Value),
                        GuardedBinding.IsMatch(match.Value)))
                .ToList();

        /// <summary>
        /// One binding, with the value kept only where the table says that arm
        /// reads the supplier its text answers to.
        /// </summary>
        private static (string Arm, string Name, int Index, string Supplier, string? Value) Binding(
            string arm, string name, int index, string text, string? spelled, bool guarded)
        {
            var supplier = guarded ? Suppliers.ScriptConditional
                : spelled is not null ? Suppliers.ScriptLiteral
                : ComputedByTheShell.IsMatch(text) ? Suppliers.ScriptProduced
                : Suppliers.ScriptUnreadable;

            return RecognizedCarriers.TryGetValue(arm + ":" + supplier, out var disposition)
                && disposition.Action == CarrierAction.Read
                ? (arm, name, index, supplier, spelled)
                : (arm, name, index, supplier, null);
        }

        /// <summary>
        /// The binding in force for a name at one position: the last one before
        /// it, or none.
        /// </summary>
        private static (bool Bound, string Arm, string Supplier, string? Value) BinderAt(
            List<(string Arm, string Name, int Index, string Supplier, string? Value)> binders,
            string name,
            int position)
        {
            var bound = false;
            var arm = "assigned";
            var supplier = Suppliers.ScriptProduced;
            string? value = null;

            foreach (var binder in binders)
            {
                if (binder.Index < position && binder.Name.Equals(name, StringComparison.Ordinal))
                {
                    bound = true;
                    arm = binder.Arm;
                    supplier = binder.Supplier;
                    value = binder.Value;
                }
            }

            return (bound, arm, supplier, value);
        }

        /// <summary>
        /// How a report names the entry that decided one step of a carrier: its
        /// form, and the reason that entry gives.
        /// </summary>
        private static string Names(string arm, string supplier)
        {
            var form = arm + ":" + supplier;

            return RecognizedCarriers.TryGetValue(form, out var disposition)
                ? " (" + form + ": " + disposition.Reason + ")"
                : " (" + form + ", which the gate has never classified)";
        }

        /// <summary>
        /// A <c>for</c> loop's word list as one value per word, or <c>null</c>
        /// when the shell builds the list while the script runs.
        /// </summary>
        /// <remarks>
        /// A word list and a matrix key are the same shape — every value the
        /// name can take, any one of which running the command means the job
        /// runs it — so they are joined the same way. Declining a list the file
        /// spells was the false half of a discriminator: the shell supplies
        /// <c>test</c> in <c>for v in test</c> no more than it supplies it in
        /// <c>VERB=test</c>, and this round reads both.
        /// </remarks>
        private static string? WordList(string list)
        {
            var words = list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            return words.Length > 0 && Array.TrueForAll(words, word => LiteralValue(word) is not null)
                ? string.Join(CandidateSeparator, words.Select(word => LiteralValue(word)!))
                : null;
        }

        /// <summary>
        /// The text a binding binds when the shell will produce exactly that
        /// text, with one wrapping pair of quotes removed; <c>null</c> when it
        /// will not.
        /// </summary>
        /// <remarks>
        /// The test is positive — <see cref="SpelledExactly"/> lists the
        /// spellings whose value is their own text — because the claim being
        /// made is positive. A denylist of <c>$</c> and a backtick admitted
        /// <c>VERB=te\st</c>, whose shell value is <c>test</c>, and answered
        /// with <c>te\st</c>: determined positively and wrong, which is the one
        /// outcome a refuse-by-default table exists to make impossible.
        /// </remarks>
        private static string? LiteralValue(string assigned)
        {
            var text = assigned.Trim();
            if (!SpelledExactly.IsMatch(text))
            {
                return null;
            }

            return text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0]
                ? text[1..^1]
                : text;
        }

        /// <summary>
        /// The matrix values a job declares, by the dotted path an expression
        /// names them with. A key under <c>include</c> is one of them.
        /// </summary>
        /// <remarks>
        /// Every value a key can take is kept, because any cell running the
        /// command means the job runs it. They are joined by
        /// <see cref="CandidateSeparator"/> so no match spans two of them, and
        /// that is not the unknown marker, so a marker in expanded text still
        /// means the one thing it means.
        /// </remarks>
        private static Dictionary<string, List<string>> MatrixValues(YamlMappingNode job)
        {
            var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var matrix = Map(Map(job, "strategy"), "matrix");

            foreach (var (key, node) in Entries(matrix))
            {
                var rows = key is "include" or "exclude";
                foreach (var entry in node is YamlSequenceNode sequence ? sequence.Children : [node])
                {
                    Collect(values, rows ? "" : key, entry);
                }
            }

            return values;
        }

        private static void Collect(
            Dictionary<string, List<string>> values, string prefix, YamlNode node)
        {
            switch (node)
            {
                case YamlScalarNode { Value: not null } scalar when prefix.Length > 0:
                    Add(values, prefix, scalar.Value);
                    break;

                case YamlMappingNode mapping:
                    foreach (var (key, child) in Entries(mapping))
                    {
                        Collect(values, prefix.Length == 0 ? key : prefix + "." + key, child);
                    }

                    break;

                // A value in any other shape is not no value. Dropping it left
                // the key answering with the cells it could read.
                default:
                    if (prefix.Length > 0)
                    {
                        Add(values, prefix, UnknownMarker);
                    }

                    break;
            }
        }

        private static void Add(Dictionary<string, List<string>> values, string key, string value)
        {
            if (!values.TryGetValue(key, out var list))
            {
                values[key] = list = [];
            }

            list.Add(value);
        }

        private static List<Step> ReadSteps(YamlMappingNode job)
        {
            var steps = new List<Step>();
            if (job.Children.TryGetValue(new YamlScalarNode("steps"), out var node)
                && node is YamlSequenceNode sequence)
            {
                steps.AddRange(sequence.Children
                    .Select((entry, index) => (Node: entry as YamlMappingNode, Index: index))
                    .Where(item => item.Node is not null)
                    .Select(item => ReadStep(item.Node!, "steps[" + item.Index + "]")));
            }

            return steps;
        }

        /// <summary>
        /// One step, tagged with where it sits. The tag comes from the position
        /// in the file rather than in the list this reader keeps, so an entry
        /// the reader skips does not renumber the ones after it.
        /// </summary>
        private static Step ReadStep(YamlMappingNode entry, string site) =>
            new(
                site,
                Scalar(entry, "uses"),
                Scalar(entry, "if"),
                Scalar(entry, "run"),
                Scalar(Map(entry, "with"), "path"),
                Scalar(entry, "working-directory"),
                Scalar(entry, "continue-on-error"),
                EnvMap(entry),
                KeysOf(entry));

        /// <summary>
        /// The directory segment of the dump file name, or <c>null</c> when the
        /// name has any other shape.
        /// </summary>
        public static string? DirectoryOf(string? dumpName)
        {
            if (dumpName is null)
            {
                return null;
            }

            var match = Regex.Match(dumpName, DumpNameShape);
            if (!match.Success)
            {
                return null;
            }

            var directory = match.Groups[1].Value;

            return directory.Trim('.').Length == 0 ? null : directory;
        }

        private static YamlMappingNode? Map(YamlMappingNode? node, string key) =>
            node is not null && node.Children.TryGetValue(new YamlScalarNode(key), out var child)
                ? child as YamlMappingNode
                : null;

        /// <summary>
        /// Reads the value under a key. A scalar gives its text. A sequence
        /// gives one line for each entry, which is how an upload path is often
        /// written. Any other shape gives the unknown marker, never null.
        /// </summary>
        /// <remarks>
        /// Null means the key is absent. A present key the reader cannot parse
        /// must not look like a missing one. The gate would otherwise guess.
        /// </remarks>
        private static string? Scalar(YamlMappingNode? node, string key)
        {
            if (node is null || !node.Children.TryGetValue(new YamlScalarNode(key), out var child))
            {
                return null;
            }

            return child switch
            {
                YamlScalarNode scalar => scalar.Value ?? UnknownMarker,
                YamlSequenceNode sequence => Lines(sequence),
                _ => UnknownMarker,
            };
        }

        /// <summary>
        /// One line for each scalar entry. A non-scalar entry adds the unknown
        /// marker, so a sequence the reader only partly understands still says so.
        /// </summary>
        private static string Lines(YamlSequenceNode sequence) =>
            string.Join(
                "\n",
                sequence.Children.Select(entry =>
                    entry is YamlScalarNode { Value: not null } scalar ? scalar.Value : UnknownMarker));

        private static IEnumerable<(string Key, YamlNode Node)> Entries(YamlMappingNode? node) =>
            node is null
                ? []
                : node.Children
                    .Where(entry => entry.Key is YamlScalarNode { Value: not null })
                    .Select(entry => (((YamlScalarNode)entry.Key).Value!, entry.Value));
    }

    /// <summary>
    /// Reads every workflow file in <c>.github/workflows/</c> under the repo root.
    /// </summary>
    public static IReadOnlyList<(string Workflow, string Yaml)> ReadWorkflows(string repoRoot) =>
        Directory
            .EnumerateFiles(Path.Combine(repoRoot, WorkflowDirectory))
            .Where(file => WorkflowExtensions.Contains(Path.GetExtension(file)))
            .OrderBy(file => file, StringComparer.Ordinal)
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file, Encoding.UTF8)))
            .ToList();
}
