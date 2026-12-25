using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace Trulic.Verification.Tests.Smt;

/// <summary>A random state machine as Trulic source, and as a model that takes each of its steps in C#. Every type is so
/// small that the model tries all inputs, so it knows the answer to each proof, claim and row.</summary>
internal sealed class StateMachineProgram
{
    internal sealed record State(string Case, int Held = 0);

    /// <summary>The value a step starts from. A union machine has the state alone.</summary>
    internal sealed record Host(State At, int N, int M, bool On);

    internal abstract record Step
    {
        internal sealed record Moved(Host To) : Step;
        internal sealed record Rejected(string Error, int? By) : Step;
        internal sealed record NotAllowed : Step;
        /// <summary>The step makes values that their type refuses, or a record that fails its check.</summary>
        internal sealed record Broken(ImmutableArray<string> Places) : Step;
    }

    /// <summary>What the model knows of a claim: whether an input reaches it, whether one holds, and one that breaks it.</summary>
    internal sealed record Truth(bool Reached, bool Held, string? Broken)
    {
        public bool Holds => Held && Broken is null;
    }

    // Each name has a number, and a Boolean is 0 or 1.
    private sealed record Scope(State At, ImmutableDictionary<string, int> Values);
    private sealed record Number(string Text, Func<Scope, int> Of);
    private sealed record Condition(string Text, Func<Scope, bool> Of);
    private sealed record Refusal(string Error, Number? By)
    {
        public string Text => By is null ? $"Refusal.{Error}" : $"Refusal.{Error}({By.Text})";
        public Step Of(Scope scope) => new Step.Rejected(Error, By?.Of(scope));
    }

    private sealed record Names(ImmutableArray<string> Numbers, ImmutableArray<string> Flags, bool State);
    private sealed record Input(string Name, bool Flag);
    private sealed record Arrow(ImmutableArray<string> From, bool Binds, string? To, Number? Payload, Condition? Guard,
        ImmutableArray<(Condition Holds, Refusal Else)> Checks, Number? N, Number? M, Condition? On)
    {
        public int Line { get; set; }
        public int LineOfN { get; set; }
        public int LineOfM { get; set; }
    }

    private sealed record Command(string Name, ImmutableArray<Input> Inputs, ImmutableArray<Arrow> Arrows, Refusal? Otherwise);

    private const string Bound = "n";
    private static readonly string[] Cases = ["Idle", "Open", "Done", "Held", "Lent"];
    private static readonly State[] States =
        [.. Cases.SelectMany(c => Holds(c) ? new[] { new State(c, 0), new State(c, 1), new State(c, 2) } : [new State(c)])];

    private readonly Random _random;
    private readonly bool _record;
    private readonly bool _readsState;
    private readonly bool _binds;
    private readonly Condition? _check;
    private readonly ImmutableArray<Command> _commands;
    private readonly StringBuilder _text = new();
    private readonly Dictionary<string, Truth> _claims = [];
    private int _line = 1;

    // What some valid input breaks: a value by its line, or the record check by the command and the arrow.
    private readonly HashSet<string> _broken;

    // The arrows and the `otherwise` clauses that some valid input reaches.
    private readonly HashSet<string> _reached;

    public StateMachineProgram(Random random)
    {
        _random = random;
        _record = random.Next(4) > 0;
        _readsState = _record && random.Next(3) > 0;
        // The proof tier refuses each claim over a machine that binds a payload.
        _binds = random.Next(2) == 0;
        if (_record && random.Next(4) > 0)
            _check = Compare(2, new(["N", "M"], ["On"], _readsState));
        _commands = [.. Enumerable.Range(0, random.Next(1, 3)).Select(i => NewCommand("Go" + i))];
        Write();
        Source = _text.ToString();
        (_broken, _reached) = TryEachStep();
    }

    public string Source { get; }

    /// <summary>The answer to each claim, by its label.</summary>
    public IReadOnlyDictionary<string, Truth> Claims => _claims;

    /// <summary>Whether <paramref name="proof"/> must succeed, or null for a kind that this model does not know.</summary>
    public bool? MustHold(VerificationResult proof)
    {
        var name = proof.EntryName.Split('.');
        return proof.Claim switch
        {
            ModuleVcClaim.TransitionArrowReachability or ModuleVcClaim.TransitionFallthrough => _reached.Contains(string.Join('.', name[3..])),
            ModuleVcClaim.InvariantPreservation => !_broken.Contains($"{name[3]}.{name[4]}"),
            ModuleVcClaim.AliasLanding => !_broken.Contains($"line {proof.Line}"),
            ModuleVcClaim.CheckSatisfiability => name[2] == "Small" || Hosts().Any(),
            _ => null,
        };
    }

    private static bool Holds(string state) => state is "Held" or "Lent";

    private T Pick<T>(params ReadOnlySpan<T> from) => from[_random.Next(from.Length)];

    // ── Expressions ──────────────────────────────────────────────────────────────────────────────────────────

    private Number Value(int depth, Names names)
    {
        if (depth <= 0 || _random.Next(3) == 0)
        {
            if (names.Numbers.Length > 0 && _random.Next(4) > 0)
            {
                var name = Pick(names.Numbers.AsSpan());
                return new($"{name}.Value", scope => scope.Values[name]);
            }
            var literal = _random.Next(-1, 4);
            return new($"{literal}", _ => literal);
        }

        var (a, b) = (Value(depth - 1, names), Value(depth - 1, names));
        switch (_random.Next(5))
        {
            case 0 or 1: return new($"({a.Text} + {b.Text})", scope => a.Of(scope) + b.Of(scope));
            case 2: return new($"({a.Text} - {b.Text})", scope => a.Of(scope) - b.Of(scope));
            case 3: return new($"({a.Text} * {b.Text})", scope => a.Of(scope) * b.Of(scope));
            default:
                var test = Compare(depth - 1, names with { State = false });
                return new($"({test.Text} ? {a.Text} : {b.Text})", scope => test.Of(scope) ? a.Of(scope) : b.Of(scope));
        }
    }

    private Condition Compare(int depth, Names names)
    {
        if (depth <= 0 && names.Flags.Length > 0 && _random.Next(5) > 0)
        {
            var flag = Pick(names.Flags.AsSpan());
            return new(flag, scope => scope.Values[flag] != 0);
        }
        if (depth > 0 && _random.Next(3) == 0)
        {
            var (x, y) = (Compare(depth - 1, names), Compare(depth - 1, names));
            return _random.Next(4) switch
            {
                0 => new($"({x.Text} && {y.Text})", scope => x.Of(scope) && y.Of(scope)),
                1 => new($"({x.Text} || {y.Text})", scope => x.Of(scope) || y.Of(scope)),
                2 => new($"(!{x.Text})", scope => !x.Of(scope)),
                _ => new($"({x.Text} == {y.Text})", scope => x.Of(scope) == y.Of(scope)),
            };
        }
        if (names.State && _random.Next(3) == 0)
            return ReadState(depth, names);

        var (a, b) = (Value(depth - 1, names), Value(depth - 1, names));
        return _random.Next(6) switch
        {
            0 => new($"({a.Text} < {b.Text})", scope => a.Of(scope) < b.Of(scope)),
            1 => new($"({a.Text} <= {b.Text})", scope => a.Of(scope) <= b.Of(scope)),
            2 => new($"({a.Text} > {b.Text})", scope => a.Of(scope) > b.Of(scope)),
            3 => new($"({a.Text} >= {b.Text})", scope => a.Of(scope) >= b.Of(scope)),
            4 => new($"({a.Text} == {b.Text})", scope => a.Of(scope) == b.Of(scope)),
            _ => new($"({a.Text} != {b.Text})", scope => a.Of(scope) != b.Of(scope)),
        };
    }

    private Condition ReadState(int depth, Names names)
    {
        var state = Pick(Cases);
        if (!Holds(state))
            return _random.Next(2) == 0
                ? new($"(At == Stage.{state})", scope => scope.At.Case == state)
                : new($"(At != Stage.{state})", scope => scope.At.Case != state);

        var inner = Compare(Math.Min(depth, 1), new(names.Numbers.Add("z"), names.Flags, State: false));
        var other = _random.Next(2) == 0;
        return new($"(match At {{\n {state}(z) => {inner.Text}\n _ => {Text(other)}\n }})", scope => scope.At.Case == state
            ? inner.Of(scope with { Values = scope.Values.SetItem("z", scope.At.Held) })
            : other);
    }

    // A value for a Small: a name that is one already, or an expression that must land in it.
    private Number Small(Names names)
    {
        if (names.Numbers.Length == 0 || _random.Next(3) == 0)
            return Value(1, names);
        var name = Pick(names.Numbers.AsSpan());
        return new(name, scope => scope.Values[name]);
    }

    private Refusal Refuse(Names names) => _random.Next(2) == 0 ? new("Low", null) : new("Off", Value(1, names));

    // ── Commands ─────────────────────────────────────────────────────────────────────────────────────────────

    private Command NewCommand(string name)
    {
        var inputs = ImmutableArray.CreateBuilder<Input>();
        if (_random.Next(4) > 0) inputs.Add(new("p", Flag: true));
        if (_random.Next(4) > 0) inputs.Add(new("q", Flag: false));

        // An arrow after one with no guard, from the same state, is an error.
        var closed = new HashSet<string>();
        var arrows = new List<Arrow>();
        for (var i = _random.Next(1, 5); i > 0; i--)
        {
            var open = Cases.Where(c => !closed.Contains(c)).OrderBy(_ => _random.Next()).ToArray();
            if (open.Length == 0)
                break;
            var from = open.Contains("Held") && open.Contains("Lent") && _random.Next(3) == 0
                ? ["Held", "Lent"]
                : open.Take(_random.Next(1, 3)).ToImmutableArray();
            var arrow = NewArrow(inputs, from, guarded: _random.Next(5) > 0);
            arrows.Add(arrow);
            if (arrow.Guard is null)
                closed.UnionWith(from);
        }

        // A state whose arrows all have a guard needs a last answer.
        var left = arrows.SelectMany(a => a.From).Distinct().Where(c => !closed.Contains(c)).ToImmutableArray();
        Refusal? otherwise = null;
        if (left.Length > 0 && _random.Next(2) == 0)
            otherwise = Refuse(InScope(inputs, binds: false));
        else if (left.Length > 0)
            arrows.Add(NewArrow(inputs, left, guarded: false));
        return new(name, inputs.ToImmutable(), [.. arrows], otherwise);
    }

    private Names InScope(IEnumerable<Input> inputs, bool binds) => new(
        [.. inputs.Where(i => !i.Flag).Select(i => i.Name), .. _record ? ["N", "M"] : Array.Empty<string>(), .. binds ? [Bound] : Array.Empty<string>()],
        [.. inputs.Where(i => i.Flag).Select(i => i.Name), .. _record ? ["On"] : Array.Empty<string>()],
        State: false);

    private Arrow NewArrow(IEnumerable<Input> inputs, ImmutableArray<string> from, bool guarded)
    {
        var binds = _binds && from.All(Holds) && _random.Next(3) > 0;
        var names = InScope(inputs, binds);
        var reads = names with { State = _readsState };
        var to = _random.Next(5) == 0 ? null : Pick(Cases);
        var updates = _record && _random.Next(2) == 0;
        return new(from, binds, to,
            Payload: to is not null && Holds(to) ? Small(names) : null,
            Guard: guarded ? Compare(_random.Next(1, 3), reads) : null,
            Checks: [.. Enumerable.Range(0, _random.Next(4) == 0 ? _random.Next(1, 3) : 0)
                .Select(_ => (Compare(_random.Next(1, 3), reads), Refuse(names)))],
            N: updates && _random.Next(2) == 0 ? Small(names) : null,
            M: updates && _random.Next(2) == 0 ? Small(names) : null,
            On: updates ? Compare(1, names) : null);
    }

    // ── The model ────────────────────────────────────────────────────────────────────────────────────────────

    private static ImmutableDictionary<string, int> Fields(Host host) => ImmutableDictionary<string, int>.Empty
        .Add("N", host.N).Add("M", host.M).Add("On", host.On ? 1 : 0);

    private bool IsValid(Host host) => _check is null || _check.Of(new(host.At, Fields(host)));

    private IEnumerable<Host> Hosts() => _record
        ? (from at in States from n in Small() from m in Small() from flag in new[] { false, true } select new Host(at, n, m, flag)).Where(IsValid)
        : States.Select(at => new Host(at, 0, 0, false));

    private static int[] Small() => [0, 1, 2];

    private static IEnumerable<ImmutableDictionary<string, int>> Arguments(IEnumerable<Input> inputs) =>
        inputs.Aggregate<Input, IEnumerable<ImmutableDictionary<string, int>>>([ImmutableDictionary<string, int>.Empty],
            (all, input) => [.. all.SelectMany(values => (input.Flag ? [0, 1] : Small()).Select(value => values.Add(input.Name, value)))]);

    /// <summary>Takes one step. <paramref name="reach"/> hears of each arrow or <c>otherwise</c> clause that decides it.</summary>
    private Step Take(Command command, Host host, ImmutableDictionary<string, int> arguments, Action<string>? reach = null)
    {
        var scope = new Scope(host.At, _record ? Fields(host).SetItems(arguments) : arguments);
        var place = -1;
        for (var i = 0; i < command.Arrows.Length; i++)
        {
            var arrow = command.Arrows[i];
            if (!arrow.From.Contains(host.At.Case))
                continue;
            place++;
            var inside = arrow.Binds ? scope with { Values = scope.Values.SetItem(Bound, host.At.Held) } : scope;
            if (arrow.Guard is { } guard && !guard.Of(inside))
                continue;
            reach?.Invoke($"{command.Name}.{host.At.Case}.{place}");
            foreach (var (holds, otherwise) in arrow.Checks)
                if (!holds.Of(inside))
                    return otherwise.Of(inside);
            return Land(command, i, host, inside);
        }
        if (place < 0)
            return new Step.NotAllowed();
        reach?.Invoke($"{command.Name}.{host.At.Case}");
        return command.Otherwise!.Of(scope);
    }

    private Step Land(Command command, int index, Host host, Scope scope)
    {
        var arrow = command.Arrows[index];
        var broken = ImmutableArray.CreateBuilder<string>();
        int Fit(Number? value, int line, int otherwise)
        {
            var number = value?.Of(scope) ?? otherwise;
            if (number is < 0 or > 2)
                broken.Add($"line {line}");
            return number;
        }

        var held = Fit(arrow.Payload, arrow.Line, 0);
        var next = new Host(arrow.To is null ? host.At : new State(arrow.To, held),
            Fit(arrow.N, arrow.LineOfN, host.N), Fit(arrow.M, arrow.LineOfM, host.M), arrow.On?.Of(scope) ?? host.On);
        if (broken.Count == 0 && !IsValid(next))
            broken.Add($"{command.Name}.{index}");
        return broken.Count > 0 ? new Step.Broken(broken.ToImmutable()) : new Step.Moved(next);
    }

    private (HashSet<string> Broken, HashSet<string> Reached) TryEachStep()
    {
        var (broken, reached) = (new HashSet<string>(), new HashSet<string>());
        foreach (var command in _commands)
            foreach (var host in Hosts())
                foreach (var arguments in Arguments(command.Inputs))
                    if (Take(command, host, arguments, place => reached.Add(place)) is Step.Broken step)
                        broken.UnionWith(step.Places);
        return (broken, reached);
    }

    // ── The source ───────────────────────────────────────────────────────────────────────────────────────────

    private static string Text(bool value) => value ? "true" : "false";

    private static string Text(State state) => Holds(state.Case) ? $"{state.Case}({state.Held})" : state.Case;

    private string Fields(string at, string n, string m, string on) => $"{{ At: Stage.{at}, N: {n}, M: {m}, On: {on} }}";

    private string Text(Host host) => _record ? "Order " + FieldsOf(host) : Text(host.At);

    private string FieldsOf(Host host) => Fields(Text(host.At), $"{host.N}", $"{host.M}", Text(host.On));

    private int Line(string text)
    {
        var at = _line;
        _text.Append(text).Append('\n');
        _line += text.Count(c => c == '\n') + 1;
        return at;
    }

    private void Write()
    {
        Line("module Generated.Machine");
        Line("error Refusal { Range, Low, Off(By: Integer) }");
        Line("type Small: Integer");
        Line("  check value >= 0 && value <= 2 rejects Refusal.Range");
        Line("union Stage {\n  Idle\n  Open\n  Done\n  Held(By: Small)\n  Lent(To: Small)");
        if (_record)
        {
            Line("}\nshape Order {\n  At: Stage\n  N: Small\n  M: Small\n  On: Boolean");
            if (_check is not null)
                Line($"  check {_check.Text} rejects Refusal.Range");
        }
        Line(_record ? "  transitions on At {" : "  transitions {");
        foreach (var command in _commands)
            Write(command);
        WriteRows();
        for (var i = 0; i < 4; i++)
            WriteClaim("claim" + i);
        Line("  }\n}");
    }

    // One value in a line: a proof of a landing is then known by its line.
    private void Write(Command command)
    {
        var inputs = string.Join(", ", command.Inputs.Select(i => $"{i.Name}: {(i.Flag ? "Boolean" : "Small")}"));
        Line($"    {command.Name}{(inputs.Length > 0 ? $"({inputs})" : "")} {{");
        foreach (var arrow in command.Arrows)
        {
            var from = string.Join(", ", arrow.From.Select(c => arrow.Binds ? $"{c}({Bound})" : c));
            var to = arrow.To is null ? "unchanged" : arrow.Payload is null ? arrow.To : $"{arrow.To}({arrow.Payload.Text})";
            arrow.Line = Line($"      {(arrow.From.Length > 1 ? $"[{from}]" : from)} => {to}{(arrow.Guard is null ? "" : $" when {arrow.Guard.Text}")}");
            foreach (var (holds, otherwise) in arrow.Checks)
                Line($"        check {holds.Text} rejects {otherwise.Text}");
            if (arrow.On is null)
                continue;
            Line("        with {");
            if (arrow.N is not null) arrow.LineOfN = Line($"          N: {arrow.N.Text},");
            if (arrow.M is not null) arrow.LineOfM = Line($"          M: {arrow.M.Text},");
            Line($"          On: {arrow.On.Text}\n        }}");
        }
        if (command.Otherwise is not null)
            Line($"      otherwise rejects {command.Otherwise.Text}");
        Line("    }");
    }

    private void WriteRows()
    {
        Line("    verify \"rows\" {");
        foreach (var command in _commands)
        {
            var steps = (from host in Hosts() from arguments in Arguments(command.Inputs) select (host, arguments))
                .OrderBy(_ => _random.Next()).Take(8).ToList();
            foreach (var (host, arguments) in steps)
            {
                var expected = Take(command, host, arguments) switch
                {
                    Step.Moved(var to) => _record && _random.Next(2) == 0 ? $" is {FieldsOf(to)}" : $" == {(_record ? "" : "Stage.")}{Text(to)}",
                    Step.Rejected(var error, var by) => $" rejects Refusal.{error}{(by is null ? "" : $"({by})")}",
                    Step.NotAllowed => " rejects NotAllowed",
                    _ => null,
                };
                if (expected is not null)
                    Line($"      {Call(command, Text(host), input => input.Flag ? Text(arguments[input.Name] != 0) : $"{arguments[input.Name]}")}{expected}");
            }
        }
        Line("    }");
    }

    private static string Call(Command command, string host, Func<Input, string> argument) =>
        $"{command.Name}({string.Join(", ", [host, .. command.Inputs.Select(argument)])})";

    private void WriteClaim(string label)
    {
        var command = Pick(_commands.AsSpan());
        var state = Pick(Cases);
        var inputs = command.Inputs;
        if (Holds(state)) inputs = inputs.Add(new("x", Flag: false));
        if (_record) inputs = inputs.AddRange(new("a", Flag: false), new("b", Flag: false), new("o", Flag: true));
        var names = new Names([.. inputs.Where(i => !i.Flag).Select(i => i.Name)], [.. inputs.Where(i => i.Flag).Select(i => i.Name)], State: false);
        var where = inputs.Length > 0 && _random.Next(3) > 0 ? Compare(2, names) : null;
        var (law, holds) = NewLaw(names);

        var at = Holds(state) ? $"{state}(x)" : state;
        var host = _record ? "Order " + Fields(at, "a", "b", "o") : at;
        Line($"    verify \"{label}\" forall ({string.Join(", ", inputs.Select(i => $"{i.Name}: {(i.Flag ? "Boolean" : "Small")}"))})"
            + $"{(where is null ? "" : $" where {where.Text}")} {{\n      {Call(command, host, input => input.Name)}{law}\n    }}");

        var truth = new Truth(Reached: false, Held: false, Broken: null);
        foreach (var values in Arguments(inputs))
        {
            var from = new Host(new(state, values.GetValueOrDefault("x")), values.GetValueOrDefault("a"), values.GetValueOrDefault("b"), values.GetValueOrDefault("o") != 0);
            var scope = new Scope(from.At, values);
            if (where?.Of(scope) == false || !IsValid(from))
                continue;
            var step = Take(command, from, command.Inputs.ToImmutableDictionary(i => i.Name, i => values[i.Name]));
            var answer = step is Step.Broken ? false : holds(scope, step);
            truth = new(Reached: true, truth.Held || answer == true, truth.Broken ?? (answer != false ? null
                : $"{string.Join(", ", inputs.Select(i => $"{i.Name} = {values[i.Name]}"))} gives {step}"));
        }
        _claims.Add(label, truth);
    }

    // A comparison says nothing of a step that rejects, so its answer there is null.
    private (string Text, Func<Scope, Step, bool?> Holds) NewLaw(Names names)
    {
        var errors = _commands.SelectMany(c => c.Arrows.SelectMany(a => a.Checks).Select(check => check.Else).Append(c.Otherwise))
            .OfType<Refusal>().Select(refusal => refusal.Error).ToArray();
        switch (_random.Next(6))
        {
            case 0: return (" never rejects", (_, step) => step is Step.Moved);
            case 1: return (" rejects NotAllowed", (_, step) => step is Step.NotAllowed);
            case 2 when errors.Length > 0:
                var error = Pick(errors);
                return ($" rejects Refusal.{error}", (_, step) => step is Step.Rejected rejected && rejected.Error == error);
        }

        var state = Pick(Cases);
        var held = Atom(names);
        var text = Holds(state) ? $"Stage.{state}({held.Text})" : $"Stage.{state}";
        bool IsState(Scope scope, State at) => at.Case == state && (!Holds(state) || at.Held == held.Of(scope));
        if (!_record)
            return ($" == {text}", (scope, step) => step is Step.Moved(var to) ? IsState(scope, to.At) : null);
        var n = Atom(names);
        return _random.Next(3) switch
        {
            0 => ($" is {{ At: {text} }}", (scope, step) => step is Step.Moved(var to) ? IsState(scope, to.At) : null),
            1 => ($" is {{ N: {n.Text} }}", (scope, step) => step is Step.Moved(var to) ? to.N == n.Of(scope) : null),
            _ => ($" is {{ At: {text}, N: {n.Text} }}", (scope, step) => step is Step.Moved(var to) ? IsState(scope, to.At) && to.N == n.Of(scope) : null),
        };
    }

    private Number Atom(Names names)
    {
        if (names.Numbers.Length > 0 && _random.Next(2) == 0)
        {
            var name = Pick(names.Numbers.AsSpan());
            return new(name, scope => scope.Values[name]);
        }
        var literal = _random.Next(3);
        return new($"{literal}", _ => literal);
    }
}
