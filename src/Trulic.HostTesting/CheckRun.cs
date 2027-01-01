using System.Collections.Immutable;
using Trulic.HostTesting.CheckPolicy;
using Policy = Trulic.HostTesting.CheckPolicy.CheckPolicyFunctions;

namespace Trulic.HostTesting;

internal sealed class CheckRun<TState, TStep>(IHostUnderTest<TState, TStep> host, Func<TState, TStep, RuleOutcome<TState>> rule)
    where TState : notnull
    where TStep : notnull
{
    private const string Events = "events";
    private const string Answers = "answers";
    private const string Details = "rejection details";

    private readonly List<string> _lines = [];
    private readonly Dictionary<Outcome, int> _verdicts = [];
    private readonly Dictionary<string, (int Compared, int Seen)> _parts = [];
    private Exception? _thrown;
    private bool _hidesState;
    private bool _missingField;

    private readonly List<string> _compared = [];
    private readonly List<string> _ignored = [];
    private string? _difference;

    public async Task<HostReport> RunAsync(IReadOnlyList<HostCase<TState, TStep>> cases)
    {
        var status = RunState.Passing;
        var records = new List<RecordedCase>();
        var commands = new Dictionary<Type, RecordedCommand?>();
        foreach (var @case in cases)
        {
            var heading = _lines.Count;
            var steps = @case.Steps.Select(step =>
            {
                var type = step.GetType();
                if (!commands.TryGetValue(type, out var command))
                    commands.Add(type, command = StartStates.Command(typeof(TState), type));
                return new RecordedStep(command, Verdict.NotRun, [], [], null);
            }).ToArray();
            var verdict = status == RunState.Stopped ? Outcome.NotRun : await RunCaseAsync(@case, steps);
            status = Policy.AfterCase(status, verdict, _missingField);
            records.Add(new(Recorded(verdict), steps));
            _verdicts[verdict] = _verdicts.GetValueOrDefault(verdict) + 1;
            _lines.InsertRange(heading, ["", $"{Policy.Heading(verdict)}: {@case.Name}"]);
        }

        var text = string.Join('\n', [$"Host check of {Values.NameOf(typeof(TState))}: {Summary()}.", .. _lines, "", .. Exposed()]);
        var report = new HostReport(text, typeof(TState).Assembly, [.. records]);
        return status == RunState.Passing
            ? report
            : throw new HostCheckException(report, _thrown);
    }

    private async Task<Outcome> RunCaseAsync(HostCase<TState, TStep> @case, RecordedStep[] records)
    {
        List<string> steps = [.. @case.Steps.Select((step, i) => $"{i + 1}. {Values.StepText(step)}")];
        var at = "Start";
        var ran = 0;
        try
        {
            StartStates.Require(@case.Start);
            _hidesState = StartStates.AreRedacted(@case.Start);
            await HostAsync(nameof(host.ResetAsync), async () => { await host.ResetAsync(@case.Start); return true; });
            RequireStart(@case.Start, await ObserveAsync());

            var state = @case.Start;
            var events = new List<object>();
            while (ran < steps.Count)
            {
                _compared.Clear();
                _ignored.Clear();
                _difference = null;
                at = steps[ran];
                var step = @case.Steps[ran++];
                var expected = Rule(state, step);
                state = expected.State;
                events.AddRange(expected.Events);

                var answer = await HostAsync(nameof(host.RunStepAsync), () => host.RunStepAsync(step));
                var observed = await ObserveAsync();
                var differences = Compare(expected.Rejection, answer);
                if (differences.Count > 0) _difference ??= Answers;
                differences.AddRange(Compare(state, observed.State));
                differences.AddRange(CompareEvents(events, observed.Events));
                var verdict = Policy.Step(compared: _compared.Count > 0, differs: differences.Count > 0);
                if (verdict == Outcome.NoVerdict)
                    throw new GapException("The host exposes no field, event or answer, so the check compared nothing.");

                records[ran - 1] = records[ran - 1] with
                {
                    Result = Recorded(verdict),
                    Compared = [.. _compared], Ignored = [.. _ignored], Difference = _difference,
                };
                at += expected.Rejection is { } rejection ? $": rejected with {RejectionText(rejection)}" : ": accepted";
                if (verdict == Outcome.Differs)
                {
                    _lines.AddRange([$"  {at}. The host differs:", .. differences.Select(difference => $"     {difference}"), .. NotRun()]);
                    return verdict;
                }
                _lines.Add($"  {at}");
            }
            return Outcome.Agrees;
        }
        catch (GapException gap)
        {
            if (ran > 0)
                records[ran - 1] = records[ran - 1] with { Result = Verdict.NoVerdict };
            _thrown ??= gap.InnerException;
            _lines.AddRange([$"  {at}: no verdict. {gap.Message}", .. NotRun()]);
            return Outcome.NoVerdict;
        }

        IEnumerable<string> NotRun() => ran < steps.Count ? [$"  Not run: {string.Join(", ", steps.Skip(ran))}"] : [];
    }

    private RuleOutcome<TState> Rule(TState state, TStep step)
    {
        try
        {
            return rule(state, step);
        }
        catch (Exception thrown)
        {
            throw new GapException($"The rule threw {thrown.GetType()}.", thrown);
        }
    }

    private static async Task<T> HostAsync<T>(string member, Func<Task<T>> call)
    {
        T result;
        try
        {
            result = await call();
        }
        catch (Exception thrown)
        {
            throw new GapException($"{member} threw {thrown.GetType()}.", thrown);
        }
        return result ?? throw new GapException($"{member} returned null.");
    }

    private async Task<HostObservation<TState>> ObserveAsync()
    {
        var observed = await HostAsync(nameof(host.ObserveAsync), host.ObserveAsync);
        var paths = observed.State.Readings.Select(reading => reading.Path).ToList();
        var missing = MissingFields(typeof(TState), [], paths).ToList();
        if (missing.Count == 0)
            return observed;

        _missingField = true;
        throw new GapException(
            "The observation does not name each field. Give its value with .Field, or accept the gap:"
            + string.Concat(missing.Select(path => $"\n     .NotExposed(state => state{string.Concat(path.Select(field => "." + field))})")));
    }

    private static IEnumerable<ImmutableArray<string>> MissingFields(
        Type type, ImmutableArray<string> at, List<ImmutableArray<string>> named)
    {
        if (named.Exists(path => path.AsSpan().SequenceEqual(at.AsSpan())))
            return [];
        return named.Exists(path => path.Length > at.Length && path.AsSpan(0, at.Length).SequenceEqual(at.AsSpan())) || at.IsEmpty && Values.FieldsOf(type).Count > 0
            ? Values.FieldsOf(type).SelectMany(field => MissingFields(type.GetProperty(field)!.PropertyType, at.Add(field), named))
            : [at];
    }

    private void RequireStart(TState start, HostObservation<TState> observed)
    {
        var differences = Compare(start, observed.State);
        differences.AddRange(CompareEvents([], observed.Events));
        if (differences.Count > 0)
            throw new GapException("ResetAsync did not put the host at the start:"
                + string.Concat(differences.Select(difference => $"\n     {difference}")));
    }

    private List<string> Compare(object? rejection, HostAnswer answer)
    {
        var check = Policy.CompareAnswer(rejection is not null, answer.Kind);
        Saw(Answers, check != AnswerCheck.Ignore);
        switch (check)
        {
            case AnswerCheck.Ignore:
            case AnswerCheck.Agree:
                return [];
            case AnswerCheck.UnexpectedRejection:
                return [$"answer: the rule accepts the step, the host rejects it{(answer.Rejection ?? answer.Name) switch
                {
                    null => "",
                    string reason => $" with {reason}",
                    var value => $" with {RejectionText(value)}",
                }}"];
            case AnswerCheck.UnexpectedAcceptance:
                return ["answer: the rule rejects the step, the host accepts it"];
            case AnswerCheck.NoReason:
                Saw(Details, compared: false);
                _ignored.Add("rejection name");
                return [];
            case AnswerCheck.CompareName:
                Saw(Details, compared: false);
                _compared.Add("rejection name");
                var name = Values.CaseOf(Values.ErrorOf(rejection!, _hidesState));
                if (answer.Name == name) return [];
                _difference = "rejection name";
                return [$"rejection: the rule has {name}, the host has {answer.Name}"];
            case AnswerCheck.CompareDetails:
                Saw(Details, compared: true);
                var differences = Values.Compare(Values.ErrorOf(rejection!, _hidesState), Values.ErrorOf(answer.Rejection!, _hidesState));
                if (differences.Count > 0) _difference = PartOf(differences[0], "rejection");
                return [.. differences.Select(difference => LineIn("rejection", difference))];
            default:
                throw new InvalidOperationException();
        }
    }

    private List<string> Compare(object? state, HostState<TState> observed)
    {
        var lines = new List<string>();
        foreach (var (path, exposure, given) in observed.Readings)
        {
            var label = FieldReading.Label(path, typeof(TState));
            var parts = path.IsEmpty && Values.FieldsOf(typeof(TState)) is { Count: > 0 } fields ? fields : [label];
            var (value, redacted) = Values.At(state, path);
            switch (exposure)
            {
                case Exposure.Value:
                    foreach (var part in parts)
                        Saw(part, compared: true);
                    var differences = Values.Compare(value, given, string.Join('.', path));
                    if (differences.Count > 0 && _difference is null)
                    {
                        var part = PartOf(differences[0]);
                        _difference = redacted || part.Length == 0 ? label : part;
                    }
                    lines.AddRange(redacted && differences.Count > 0
                        ? [Line(label, new Difference("", null, null))]
                        : differences.Select(difference => Line(difference.Path.Length == 0 ? label : difference.Path, difference)));
                    break;
                case Exposure.Case:
                    Saw($"{label} (case only)", compared: true);
                    var name = value is null ? Values.Text(null) : Values.CaseOf(value);
                    if (name != (string)given!)
                    {
                        _difference ??= label;
                        lines.Add(Line(label, redacted ? new Difference("", null, null) : new Difference("", name, (string)given!)));
                    }
                    break;
                default:
                    foreach (var part in parts)
                        Saw(part, compared: false);
                    break;
            }
        }
        return lines;
    }

    private List<string> CompareEvents(List<object> rule, IReadOnlyList<object>? observed)
    {
        Saw(Events, observed is not null);
        if (observed is null)
            return [];
        var equal = 0;
        IReadOnlyList<Difference> differences = [];
        while (equal < rule.Count && equal < observed.Count)
        {
            differences = Values.Compare(rule[equal], observed[equal]);
            if (differences.Count > 0) break;
            equal++;
        }
        var check = Policy.CompareEvents(equal < rule.Count, equal < observed.Count,
            differences.Count > 0 && Values.CaseOf(rule[equal]) == Values.CaseOf(observed[equal]));
        if (check == EventCheck.Agree)
            return [];
        var part = $"events[{equal + 1}]";
        if (check == EventCheck.Payload)
        {
            _difference ??= PartOf(differences[0], part);
            return [.. differences.Select(difference => LineIn($"event {equal + 1}", difference))];
        }
        _difference ??= part;
        var after = equal == 0 ? "" : $" after event {equal}";
        return [$"events: the rule has {EventsText(rule.Skip(equal))}{after}, the host has {EventsText(observed.Skip(equal))}"];
    }

    private static string PartOf(Difference difference, string? prefix = null)
    {
        // A subscript can contain an actual map key. Only the field path can leave the test.
        var path = difference.Path.Split('[')[0];
        return prefix is null ? path : path.Length == 0 ? prefix : $"{prefix}.{path}";
    }

    private static string EventsText(IEnumerable<object> events) =>
        string.Join(" then ", events.Select(Values.Text)) is { Length: > 0 } text ? text : "none";

    private static string LineIn(string part, Difference difference) =>
        Line(difference.Path.Length == 0 ? part : $"{part}, {difference.Path}", difference);

    private static string Line(string path, Difference difference) => difference is { Rule: { } rule, Host: { } host }
        ? $"{path}: the rule has {rule}, the host has {host}"
        : $"{path}: the values differ, and a tag redacts them";

    private string RejectionText(object rejection) => Values.Text(Values.ErrorOf(rejection, _hidesState));

    private void Saw(string part, bool compared)
    {
        (compared ? _compared : _ignored).Add(part);
        var (before, seen) = _parts.GetValueOrDefault(part);
        _parts[part] = (before + (compared ? 1 : 0), seen + 1);
    }

    // The CLI also compiles the report contract, without the private policies of this package.
    private static Verdict Recorded(Outcome outcome) => outcome switch
    {
        Outcome.Agrees => Verdict.Agrees,
        Outcome.Differs => Verdict.Differs,
        Outcome.NoVerdict => Verdict.NoVerdict,
        Outcome.NotRun => Verdict.NotRun,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    private string Summary() =>
        string.Join(", ", _verdicts.OrderBy(entry => entry.Key).Select(entry => Policy.Summary(entry.Key, entry.Value)));

    private IEnumerable<string> Exposed()
    {
        var compared = new List<string>();
        var hidden = new List<string>();
        foreach (var (name, counts) in _parts)
        {
            switch (Policy.ExposureOf(counts.Compared, counts.Seen))
            {
                case Scope.Hidden: hidden.Add(name); break;
                case Scope.Full: compared.Add(name); break;
                case Scope.Partial: compared.Add($"{name} ({counts.Compared} of {counts.Seen})"); break;
            }
        }
        if (compared.Count > 0)
            yield return $"Compared: {string.Join(", ", compared)}.";
        if (hidden.Count > 0)
            yield return $"Not exposed: {string.Join(", ", hidden)}.";
    }
}
