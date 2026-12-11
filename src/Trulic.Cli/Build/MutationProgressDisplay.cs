using System.Globalization;
using System.Runtime.ExceptionServices;
using Spectre.Console;
using Trulic.Cli.Output;
using Trulic.Verification.Mutation;
using ProgressStyle = Trulic.Cli.OutputPolicy.ProgressStyle;

namespace Trulic.Cli.Build;

internal sealed record MutationReuse(int Variants, int Declarations);

internal sealed class MutationProgressDisplay
{
    private static readonly TimeSpan Refresh = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan FileRefresh = TimeSpan.FromSeconds(1);
    // ProgressPolicy.MutationProgressIsLive (Trulic.Lsp) reads a snapshot older than 30 s as stale.
    private static readonly TimeSpan FileHeartbeat = TimeSpan.FromSeconds(5);
    private const int SlowestShown = 5;
    private const int BarWidth = 12;
    private const int ReservedWidth = 21 + BarWidth + 4 + 1 + 5;

    private readonly IAnsiConsole _console;
    private readonly MutationProgressTally _tally;
    private readonly TimeProvider _time;
    private readonly ProgressStyle _style;
    private readonly bool _verbose;
    private readonly GitHubActions? _github;
    private readonly string? _progressRoot;
    private readonly MutationReuse _reuse;
    private readonly Func<MutationVariantResult, string> _survivorLine;

    private bool _planWritten;
    private int _linePhase = -1;
    private int _lineTenths;
    private TimeSpan _lastLine;
    private TimeSpan? _lastFile;
    private (string Phase, int Done, int Survived)? _fileState;
    private readonly Dictionary<int, string> _details = [];

    public MutationProgressDisplay(
        IAnsiConsole console,
        MutationProgressTally tally,
        TimeProvider time,
        ProgressStyle style,
        bool verbose,
        GitHubActions? github,
        string? progressRoot,
        MutationReuse reuse,
        Func<MutationVariantResult, string> survivorLine)
    {
        _console = console;
        _tally = tally;
        _time = time;
        _style = style;
        _verbose = verbose;
        _github = github;
        _progressRoot = progressRoot;
        _reuse = reuse;
        _survivorLine = survivorLine;
    }

    public T Run<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_github is not null) CliOutput.WriteUnwrapped(_console, GitHubActions.MutationGroupStart);
        try
        {
            T? result = default;
            ExceptionDispatchInfo? failure = null;
            var worker = new Thread(() =>
            {
                try { result = work(); }
#pragma warning disable CA1031 // The caller rethrows the worker's failure after joining.
                catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
#pragma warning restore CA1031
            }) { IsBackground = true, Name = "trulic mutation" };
            worker.Start();
            // A build with nothing to measure gets no live display.
            var done = false;
            while (!done && _tally.Snapshot().Planned is null) done = worker.Join(Refresh);
            if (_style is ProgressStyle.Variants.Live && _tally.Snapshot().Planned > 0)
            {
                // The loop below is the only writer: Spectre's own refresh thread stays off.
                _console.Progress()
                    .AutoClear(false)
                    .AutoRefresh(false)
                    .HideCompleted(false)
                    .Columns(
                        new TaskDescriptionColumn { Alignment = Justify.Left },
                        new ProgressBarColumn { Width = BarWidth },
                        new PercentageColumn(),
                        new SpinnerColumn(),
                        new DetailColumn(_details))
                    .Start(context =>
                    {
                        var rows = new List<ProgressTask>();
                        while (!worker.Join(Refresh)) LiveTick(context, rows);
                        _tally.Finish();
                        LiveTick(context, rows);
                    });
            }
            else
            {
                while (!worker.Join(Refresh)) Tick();
            }
            worker.Join();
            failure?.Throw();
            _tally.Finish();
            Tick();
            End(cancelled: false);
            return result!;
        }
        catch (OperationCanceledException)
        {
            _tally.Finish();
            Tick();
            End(cancelled: true);
            throw;
        }
        finally
        {
            if (_progressRoot is not null && _lastFile is not null) MutationProgressFile.DeleteOwn(_progressRoot);
            if (_github is not null) CliOutput.WriteUnwrapped(_console, GitHubActions.GroupEnd);
        }
    }

    internal void Tick()
    {
        var snapshot = _tally.Snapshot();
        if (snapshot.Planned is null) return;
        WritePlanAndSurvivors(snapshot);
        if (_style is ProgressStyle.Variants.Lines && snapshot.Planned > 0)
        {
            for (var index = Math.Max(_linePhase, 0); index < snapshot.Phases.Count; index++)
            {
                var phase = snapshot.Phases[index];
                if (index != _linePhase) { _linePhase = index; _lineTenths = 0; }
                var tenths = phase.Items == 0 ? 10 : phase.Done * 10 / phase.Items;
                if (OutputPolicy.OutputPolicyFunctions.HeartbeatDue(
                        (int)snapshot.Elapsed.TotalSeconds, tenths, _lineTenths, (int)(snapshot.Elapsed - _lastLine).TotalSeconds))
                {
                    _console.MarkupLine(Markup.Escape(HeartbeatLine(snapshot, phase)));
                    _lineTenths = tenths;
                    _lastLine = snapshot.Elapsed;
                }
                if (tenths > _lineTenths) break;
            }
        }
        WriteProgressFile(snapshot);
    }

    private void LiveTick(ProgressContext context, List<ProgressTask> rows)
    {
        var snapshot = _tally.Snapshot();
        WritePlanAndSurvivors(snapshot);
        for (var i = 0; i < snapshot.Phases.Count; i++)
        {
            var phase = snapshot.Phases[i];
            if (i == rows.Count)
                rows.Add(context.AddTask(LiveDescription(phase.Phase), maxValue: Math.Max(1, phase.Items)));
            var row = rows[i];
            row.Value = phase.Items == 0 ? 1 : phase.Done;
            lock (_details) _details[row.Id] = LiveDetail(phase, snapshot);
            // Stops the row's spinner; its time comes from the tally either way.
            if (phase.Finished && row.StopTime is null) row.StopTask();
        }
        context.Refresh();
        WriteProgressFile(snapshot);
    }

    private void WritePlanAndSurvivors(MutationProgressSnapshot snapshot)
    {
        if (!_planWritten)
        {
            _planWritten = true;
            _lastLine = snapshot.Elapsed;
            if (snapshot.Planned > 0) _console.MarkupLine(Markup.Escape(PlanLine(snapshot.Planned!.Value, snapshot.Declarations, _reuse)));
        }
        if (!_verbose) return;
        foreach (var survivor in _tally.TakeSurvivors())
            _console.MarkupLine(Markup.Escape(_survivorLine(survivor)));
    }

    private void WriteProgressFile(MutationProgressSnapshot snapshot)
    {
        if (_progressRoot is null || snapshot.Planned is not > 0 || snapshot.Current is not { } phase) return;
        var verb = Verb(phase.Phase);
        var state = (verb, phase.Done, snapshot.Survived);
        var since = _lastFile is { } last ? snapshot.Elapsed - last : TimeSpan.MaxValue;
        if (since < FileRefresh || (since < FileHeartbeat && state == _fileState)) return;
        MutationProgressFile.Write(_progressRoot, MutationProgressFile.ForCurrentProcess(
            _time.GetUtcNow(), verb, phase.Done, phase.Items, snapshot.Survived, snapshot.Targets));
        _lastFile = snapshot.Elapsed;
        _fileState = state;
    }

    internal void End(bool cancelled)
    {
        var snapshot = _tally.Snapshot();
        if (cancelled)
        {
            var line = CancelLine(snapshot);
            _console.MarkupLine(Markup.Escape(line));
            _github?.AppendStepSummary("### Mutation analysis\n\n" + line + "\n\n");
            return;
        }
        if (!_verbose || snapshot.Planned is not > 0) return;
        _console.MarkupLine(Markup.Escape(PhaseTimesLine(snapshot)));
        if (_tally.Evaluator is { } evaluator)
        {
            foreach (var line in EvaluatorLines(evaluator))
                _console.MarkupLine(Markup.Escape(line));
        }
        _console.MarkupLine("Slowest declarations:");
        foreach (var (target, spent, variants) in Slowest())
            _console.MarkupLine(Markup.Escape($"  {Duration(spent),7}  {target}, {variants} variant(s)"));
    }

    public IReadOnlyList<(string Target, TimeSpan Spent, int Variants)> Slowest() => _tally.Slowest(SlowestShown);

    internal static string PlanLine(int variants, int declarations, MutationReuse reuse) =>
        $"Mutation: measuring {variants} variant(s) in {declarations} declaration(s)"
        + (reuse.Variants > 0 ? $", reusing {reuse.Variants} from {reuse.Declarations} unchanged declaration(s)" : "")
        + ".";

    internal static string Verb(MutationPhase phase) => phase switch
    {
        MutationPhase.Prepare => "preparing",
        MutationPhase.Lookup => "looking up",
        MutationPhase.Check => "checking",
        MutationPhase.Execute => "running",
        MutationPhase.Assess => "assessing",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
    };

    private static string Unit(MutationPhase phase) => phase == MutationPhase.Check ? "scope(s)" : "variant(s)";

    internal static string HeartbeatLine(MutationProgressSnapshot snapshot, MutationPhaseProgress phase)
    {
        var percent = phase.Items == 0 ? 100 : phase.Done * 100 / phase.Items;
        var line = $"Mutation: {Verb(phase.Phase)} {phase.Done}/{phase.Items} {Unit(phase.Phase)} ({percent}%)";
        if (phase.Phase == MutationPhase.Execute && phase.Cached > 0) line += $", {phase.Cached} cached";
        if (snapshot.Assessed > 0) line += "; " + Tally(snapshot);
        line += $"; {Duration(snapshot.Elapsed)} elapsed";
        if (Remaining(phase) is { } left) line += $", about {Duration(left)} left in this phase";
        return line + ".";
    }

    internal static string LiveDescription(MutationPhase phase)
    {
        var verb = Verb(phase);
        return char.ToUpperInvariant(verb[0]) + verb[1..] + " " + Unit(phase);
    }

    internal static string LiveDetail(MutationPhaseProgress phase, MutationProgressSnapshot snapshot)
    {
        var text = Duration(phase.Elapsed);
        if (Remaining(phase) is { } left) text += $", about {Duration(left)} left";
        if (phase.Phase == MutationPhase.Execute && phase.Cached > 0) text += $" · {phase.Cached} cached";
        // Survivors first: on a narrow terminal the count a user acts on is the last to go.
        if (phase.Phase == MutationPhase.Assess && snapshot.Assessed > 0)
            text += $" · {snapshot.Survived} survived, {snapshot.Killed} killed, {snapshot.Equivalent} equivalent";
        return text;
    }

    private sealed class DetailColumn(Dictionary<int, string> details) : ProgressColumn
    {
        protected override bool NoWrap => true;

        // A fixed width, so a long detail is cut instead of squeezing the bar.
        public override int? GetColumnWidth(Spectre.Console.Rendering.RenderOptions options) =>
            Math.Max(8, options.ConsoleSize.Width - ReservedWidth);

        public override Spectre.Console.Rendering.IRenderable Render(
            Spectre.Console.Rendering.RenderOptions options, ProgressTask task, TimeSpan deltaTime)
        {
            string? text;
            lock (details) details.TryGetValue(task.Id, out text);
            text ??= "";
            // Spectre wraps text at word breaks whatever its overflow, so the cut is made here.
            var width = GetColumnWidth(options)!.Value;
            if (text.Length > width) text = text[..(width - 1)] + "…";
            return new Text(text);
        }
    }

    internal static string CancelLine(MutationProgressSnapshot snapshot)
    {
        if (snapshot.Planned is null || snapshot.Current is not { } phase)
            return "Mutation cancelled before it measured a variant.";
        return $"Mutation cancelled while {Verb(phase.Phase)} {phase.Done}/{phase.Items} {Unit(phase.Phase)}; "
            + $"{snapshot.Assessed} of {snapshot.Planned} variant(s) assessed"
            + (snapshot.Assessed > 0 ? $" ({Tally(snapshot)})" : "")
            + ". The outcome cache keeps the finished runs it can key for the next build.";
    }

    /// <summary>How the run used the Core-IR evaluator (ADR-0049): one summary line, then each baseline row whose evidence
    /// differed from the emitted C#, each baseline row the evaluator refused, and each variant that fell back to compiled
    /// C#.</summary>
    internal static IReadOnlyList<string> EvaluatorLines(MutationEvaluatorUse use)
    {
        var lines = new List<string>
        {
            $"Mutation evaluator: {use.Variants} variant(s) ran on the Core-IR evaluator, "
            + $"{use.Fallbacks.Count} fell back to compiled C#; {use.Refusals.Count} baseline row(s) refused, "
            + $"{use.Disagreements.Count} difference(s) from the emitted C#.",
        };
        Add("differs", use.Disagreements);
        Add("refused", use.Refusals);
        Add("fell back", use.Fallbacks);
        lines.Add($"Mutation analysis: {use.IncrementalAnalyses} variant(s) analyzed over their changed function only, "
            + $"the others in full.");
        Add("in full", use.FullAnalyses);
        return lines;

        void Add(string label, IReadOnlyList<string> items)
        {
            lines.AddRange(items.Take(EvaluatorLinesShown).Select(item => $"  {label}: {item}"));
            if (items.Count > EvaluatorLinesShown)
                lines.Add($"  {label}: {items.Count - EvaluatorLinesShown} more");
        }
    }

    private const int EvaluatorLinesShown = 10;

    internal static string PhaseTimesLine(MutationProgressSnapshot snapshot) =>
        "Mutation phases: " + string.Join(", ", snapshot.Phases.Select(p => $"{Verb(p.Phase)} {Duration(p.Elapsed)}")) + ".";

    private static string Tally(MutationProgressSnapshot snapshot) =>
        $"{snapshot.Killed} killed, {snapshot.Survived} survived, {snapshot.Equivalent} equivalent";

    private static TimeSpan? Remaining(MutationPhaseProgress phase) =>
        phase.Finished || phase.Done == 0 || phase.Done >= phase.Items || phase.Elapsed < TimeSpan.FromSeconds(5)
            ? null
            : TimeSpan.FromTicks(phase.Elapsed.Ticks / phase.Done * (phase.Items - phase.Done));

    internal static string Duration(TimeSpan time) =>
        time.TotalHours >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}h{time.Minutes:00}m")
        : time.TotalMinutes >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalMinutes}m{time.Seconds:00}s")
        : string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalSeconds}s");
}
