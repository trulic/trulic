using System.Collections;
using System.Numerics;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification.Smt;

/// <summary>
/// The lowered program a sampler runs a claim over (ADR-0049): the modules the claim's typed IR was built over, lowered
/// once and kept for the next claim over the same modules. A lowered program is read-only; each run takes its own
/// evaluator.
/// </summary>
internal sealed class SampleProgram
{
    private const int Kept = 16;
    private static readonly object Gate = new();
    private static readonly LinkedList<(ModuleDecl[] Modules, SampleProgram Program)> Recent = new();
    private static readonly LinkedList<(ModuleDecl[] Modules, BoundFunctionDecl Extra, SampleProgram Program)> RecentExtra = new();

    private SampleProgram(CoreProgram program)
    {
        Program = program;
        Sites = CoreBranchSites.Of(program);
    }

    public CoreProgram Program { get; }

    public CoreBranchSites Sites { get; }

    /// <summary>A new evaluator of the program, for one run on one thread.</summary>
    public CoreEvaluator Evaluator() => CoreEvaluator.Over(Program, Sites);

    /// <summary>The program of <paramref name="modules"/>.</summary>
    public static SampleProgram Of(IReadOnlyList<ModuleDecl> modules)
    {
        var key = modules.ToArray();
        lock (Gate)
        {
            for (var node = Recent.First; node is not null; node = node.Next)
            {
                if (!Same(node.Value.Modules, key))
                    continue;
                Recent.Remove(node);
                Recent.AddFirst(node);
                return node.Value.Program;
            }
        }
        var built = new SampleProgram(CoreProgram.Build(key, [.. key.Select(module => module.Name + ".trulic")], config: null));
        lock (Gate)
        {
            Recent.AddFirst((key, built));
            while (Recent.Count > Kept)
                Recent.RemoveLast();
        }
        return built;
    }

    /// <summary>The program a claim of <paramref name="hir"/> runs over: the modules its typed IR was built over, with
    /// <paramref name="function"/> in its module when no function of that name is there.</summary>
    public static SampleProgram For(BoundModule hir, FunctionDecl? function = null) => Of(ModulesFor(hir, function));

    /// <summary>The program a claim of <paramref name="hir"/> runs over, lowering <paramref name="function"/> directly
    /// as an extra function of <paramref name="hir"/> when it is synthesized or absent from its declarations.</summary>
    public static SampleProgram For(BoundModule hir, BoundFunctionDecl function)
    {
        if (!function.Synthesized
            && hir.DeclarationsOf<BoundFunctionDecl>().Any(each => string.Equals(each.Name, function.Name, StringComparison.Ordinal)))
            return Of(ModulesFor(hir, (FunctionDecl?)null));
        return OfExtra(hir, function);
    }

    private static SampleProgram OfExtra(BoundModule hir, BoundFunctionDecl function)
    {
        var syntaxKey = ModulesFor(hir, (FunctionDecl?)null).ToArray();
        lock (Gate)
        {
            for (var node = RecentExtra.First; node is not null; node = node.Next)
            {
                if (!Same(node.Value.Modules, syntaxKey) || !ReferenceEquals(node.Value.Extra, function))
                    continue;
                RecentExtra.Remove(node);
                RecentExtra.AddFirst(node);
                return node.Value.Program;
            }
        }
        var boundModules = BoundModulesFor(hir);
        var built = new SampleProgram(CoreProgram.Build(boundModules, [(hir.Name, function)]));
        lock (Gate)
        {
            RecentExtra.AddFirst((syntaxKey, function, built));
            while (RecentExtra.Count > Kept)
                RecentExtra.RemoveLast();
        }
        return built;
    }

    private static List<BoundModule> BoundModulesFor(BoundModule hir)
    {
        var syntaxModules = hir.Analysis.BuiltOver.Count > 0 ? hir.Analysis.BuiltOver : [hir.Syntax];
        var result = new List<BoundModule>(syntaxModules.Count);
        var hasSelf = false;
        foreach (var module in syntaxModules)
        {
            if (string.Equals(module.Name, hir.Name, StringComparison.Ordinal))
            {
                result.Add(hir);
                hasSelf = true;
            }
            else
            {
                result.Add(hir.Declaring(module));
            }
        }
        if (!hasSelf)
            result.Add(hir);
        return result;
    }

    internal static IReadOnlyList<ModuleDecl> ModulesFor(BoundModule hir, FunctionDecl? function = null)
    {
        var modules = hir.Analysis.BuiltOver.Count > 0 ? hir.Analysis.BuiltOver.ToList() : [hir.Syntax];
        var at = modules.FindIndex(module => string.Equals(module.Name, hir.Name, StringComparison.Ordinal));
        if (at < 0)
        {
            modules.Add(hir.Syntax);
            at = modules.Count - 1;
        }
        if (function is not null
            && !modules[at].Declarations.OfType<FunctionDecl>().Any(each => string.Equals(each.Name, function.Name, StringComparison.Ordinal)))
            modules[at] = modules[at] with { Declarations = [.. modules[at].Declarations, function] };
        return modules;
    }

    private static bool Same(ModuleDecl[] left, ModuleDecl[] right)
    {
        if (left.Length != right.Length)
            return false;
        for (var i = 0; i < left.Length; i++)
        {
            if (!ReferenceEquals(left[i], right[i]))
                return false;
        }
        return true;
    }
}

/// <summary>
/// One sampler run over the evaluator: the run context the evaluator records calls and branches on, and the observer
/// that turns a failed check into the sampler's outcome. A failed check of the enclosing function itself, or of a
/// function that declares no rejection, stops the run with <see cref="SampleCheckRejectedException"/>; a failed
/// landing the enclosing body carries stops it with <see cref="SampleLandingRejectedException"/>. A nested function
/// that rejects returns its rejection, so its caller propagates it or a handling <c>match</c> takes it. A failed
/// landing nothing carries throws on, and <see cref="LandingOf"/> reads where it failed.
/// </summary>
internal sealed class SampleRun : IVerificationRunContext, ICoreRunObserver
{
    private readonly List<string> _calls = [];
    private readonly HashSet<(int Site, int Outcome)> _running = [];
    private readonly HashSet<(int Site, int Outcome)> _taken = [];
    private readonly Dictionary<Exception, SampleLanding> _landings = new(ReferenceEqualityComparer.Instance);
    private bool _runEntered;
    private bool _bodyEntered;

    public SampleRun(SampleProgram program, string enclosing, CancellationToken cancellationToken = default)
    {
        Program = program;
        Evaluator = program.Evaluator();
        Enclosing = enclosing;
        CancellationToken = cancellationToken;
    }

    public SampleProgram Program { get; }

    public CoreEvaluator Evaluator { get; }

    /// <summary>The target, <c>Module.Function</c>, whose body the run's branches and landings are read in.</summary>
    public string Enclosing { get; }

    /// <summary>Runs <paramref name="body"/> with this run as the context and the observer, its budget reset.</summary>
    public T Run<T>(Func<T> body)
    {
        var previous = VerificationContext.Current;
        VerificationContext.SetCurrent(this);
        Evaluator.Observer = this;
        Evaluator.BeginRun(CancellationToken);
        try
        {
            return body();
        }
        finally
        {
            Evaluator.Observer = null;
            VerificationContext.SetCurrent(previous);
            _calls.Clear();
        }
    }

    /// <summary>Starts a row: the branches it takes count only once <see cref="CommitRow"/> keeps them.</summary>
    public void BeginRow()
    {
        Evaluator.BeginRun(CancellationToken);
        _running.Clear();
        _runEntered = false;
        _calls.Clear();
    }

    /// <summary>Keeps the branches of the row that ran.</summary>
    public void CommitRow()
    {
        _taken.UnionWith(_running);
        _bodyEntered |= _runEntered;
        BeginRow();
    }

    /// <summary>The failed landing that threw <paramref name="thrown"/>, or null.</summary>
    public SampleLanding? LandingOf(Exception thrown) => _landings.TryGetValue(thrown, out var landing) ? landing : null;

    /// <summary>The outcomes of <paramref name="function"/>'s decision sites the kept rows took in its body, or null
    /// when no kept row entered its body.</summary>
    public IReadOnlyList<Coverage.OutcomeKey>? Taken(BoundFunctionDecl function)
    {
        if (!_bodyEntered)
            return null;
        var sites = Coverage.BoundDecisionSites.Of(function);
        var table = Evaluator.BranchTables.TryGetValue(Enclosing, out var found) ? found : [];
        var byId = new Dictionary<int, Compiler.Lowering.EmittedBranchSite>();
        foreach (var site in table)
            byId.TryAdd(site.BranchId, site);
        return [.. _taken
            .Where(taken => byId.ContainsKey(taken.Site))
            .Select(taken => Coverage.OutcomeKey.At(byId[taken.Site].Location, byId[taken.Site].Kind, taken.Outcome))
            .Distinct()
            .Where(key => sites.IndexOf(key) is not null)
            .OrderBy(key => key.Line).ThenBy(key => key.Column).ThenBy(key => key.Kind).ThenBy(key => key.OutcomeId)];
    }

    private bool InEnclosingBody => _calls.Count == 1 && string.Equals(_calls[0], Enclosing, StringComparison.Ordinal);

    // ── ICoreRunObserver ────────────────────────────────────────────────────────────────────────────────────────

    public void FunctionCheckFailed(CoreProgramFunction function, int clause, Func<object?> rejection)
    {
        if (!function.Rejects || (InEnclosingBody && string.Equals(function.Target, Enclosing, StringComparison.Ordinal)))
            throw new SampleCheckRejectedException(function, clause, rejection);
    }

    public void ValueCheckFailed(CoreValueCheckFailure failure) =>
        _landings[failure.Thrown] = new SampleLanding(failure, InEnclosingBody);

    public void ValueCheckCarried(Exception thrown)
    {
        if (_calls.Count == 0 || InEnclosingBody)
            throw new SampleLandingRejectedException(LandingOf(thrown)?.Failure
                ?? throw new InvalidOperationException("a carried landing that failed no observed check"));
    }

    // ── IVerificationRunContext ─────────────────────────────────────────────────────────────────────────────────

    public DateTimeOffset Now => CanonicalCapabilityDefaults.Moment;

    public Guid CauseId => CanonicalCapabilityDefaults.CauseId;

    public Collation Collation => CanonicalCapabilityDefaults.Collation;

    public ulong Seed => CanonicalCapabilityDefaults.Seed;

    public CancellationToken CancellationToken { get; }

    public bool CapturesBindings => false;

    public void Pass()
    {
    }

    public void Fail(string actual, string expected, string? message = null)
    {
    }

    public void Unverified(string reason)
    {
    }

    public void Refused(string reason)
    {
    }

    public void RecordBranch(int branchId, int outcomeId)
    {
        if (InEnclosingBody)
            _running.Add((branchId, outcomeId));
    }

    public void RecordBinding(int bindingId, string name, string renderedValue, bool pii)
    {
    }

    public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities)
    {
        if (_calls.Count == 0 && string.Equals(function, Enclosing, StringComparison.Ordinal))
            _runEntered = true;
        _calls.Add(function);
        return _calls.Count - 1;
    }

    public void ExitCall(int call, int stage, int line, CallExit exit, object? value)
    {
        if (call >= 0 && call < _calls.Count)
            _calls.RemoveRange(call, _calls.Count - call);
    }
}

/// <summary>A failed check of an alias or a record, and whether it failed in the enclosing body itself.</summary>
internal sealed record SampleLanding(CoreValueCheckFailure Failure, bool InEnclosingBody)
{
    /// <summary>The landing failed outside every function body: in a binding, a <c>where</c>, or a row's own
    /// inputs or expected value.</summary>
    public bool OutsideBodies => Failure.Function is null;
}

/// <summary>A check of <see cref="Function"/> failed: the sample is outside its domain.</summary>
internal sealed class SampleCheckRejectedException : Exception
{
    public SampleCheckRejectedException(CoreProgramFunction function, int clause, Func<object?> rejection)
        : base("sample rejected by check precondition")
    {
        Function = function;
        Clause = clause;
        Rejection = rejection;
    }

    public CoreProgramFunction Function { get; }

    public int Clause { get; }

    public CheckClause Check => Function.Declared.Checks[Clause].Written;

    /// <summary>Evaluates the value the failed clause rejects with.</summary>
    public Func<object?> Rejection { get; }
}

/// <summary>A landing failed where the function that makes it carries the rejection: the sample is outside its
/// domain.</summary>
internal sealed class SampleLandingRejectedException : Exception
{
    public SampleLandingRejectedException(CoreValueCheckFailure failure)
        : base($"sample rejected by a landing at {failure.Type.Name}") => Failure = failure;

    public CoreValueCheckFailure Failure { get; }
}

/// <summary>
/// The one place sampler values and evaluator values meet. The sampler draws, shows and renders its own values
/// (<see cref="BigInteger"/> integers, <see cref="ConjectureSampler.RecordValue"/>,
/// <see cref="ConjectureSampler.VariantValue"/> and lists); the evaluator runs its own (ADR-0049).
/// </summary>
internal static class SampleValues
{
    /// <summary>The evaluator value of <paramref name="value"/> as a value of <paramref name="type"/>, read in
    /// <paramref name="module"/>: an alias's or a record's checks run on the way, and a failed one throws.</summary>
    public static object? ToEvaluator(CoreEvaluator evaluator, object? value, BoundType type, CoreProgramModule module, CoreNode at)
    {
        var analysis = module.Analysis;
        if (analysis.ResolveBaseType(type) is { AliasHops: > 0 } aliased)
            return evaluator.Land(type, ToEvaluator(evaluator, value, aliased.Base, module, at), module, at);
        switch (value)
        {
            case null:
                return null;
            case ConjectureSampler.RecordValue record:
                return evaluator.Record(type, module, (name, fieldType, fieldModule) =>
                    record.Fields.TryGetValue(name, out var field) && fieldType is not null
                        ? ToEvaluator(evaluator, field, fieldType, fieldModule, at)
                        : throw new InvalidOperationException($"the drawn {record.TypeName} has no value for `{name}`"), at);
            case ConjectureSampler.VariantValue { Payload: null or { Count: 0 } } variant:
                return evaluator.Member(type, variant.Variant, module, at);
            case ConjectureSampler.VariantValue variant:
                throw new InvalidOperationException($"the case {variant.Variant} carries a payload, which no sample draws");
            case string or bool:
                return value;
            case IList items when type.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } && type.TypeArguments.Count == 1:
                return TrulicList.Of([.. items.Cast<object?>().Select(item => ToEvaluator(evaluator, item, type.TypeArguments[0], module, at))]);
            case BigInteger integer:
                return evaluator.Land(type, (long)integer, module, at);
            default:
                return evaluator.Land(type, value, module, at);
        }
    }

    /// <summary>The sampler value of the evaluator value <paramref name="value"/>, as the sampler shows and compares
    /// it.</summary>
    public static object? FromEvaluator(object? value, CoreProgram? program = null) => value switch
    {
        null => null,
        long integer => new BigInteger(integer),
        int integer => new BigInteger(integer),
        EvaluatedAlias alias => FromEvaluator(alias.Value, program),
        // An inline case of the union names itself; every type case is named by the case that holds it, since two
        // type cases can hold equal values (two aliases of one base, or a member of another union).
        EvaluatedTypeUnion { Value: EvaluatedCase @case } union when string.Equals(@case.Owner, union.Declaration, StringComparison.Ordinal) =>
            FromEvaluator(@case, program),
        EvaluatedTypeUnion union => new ConjectureSampler.VariantValue(
            SimpleName(union.Declaration), union.CaseTag, [FromEvaluator(union.Value, program)!]),
        EvaluatedRejectionUnion union => FromEvaluator(union.Kind, program),
        EvaluatedRecord record => new ConjectureSampler.RecordValue(
            record.HostTypeName,
            record.FieldNames.Select((name, i) => (name, Value: FromEvaluator(record.Values[i], program)!))
                .ToDictionary(pair => pair.name, pair => pair.Value, StringComparer.Ordinal),
            program is null ? null : EqualityFieldsOf(record, program)),
        EvaluatedEnum member => new ConjectureSampler.VariantValue(SimpleName(member.Declaration), member.Member),
        EvaluatedCase @case => new ConjectureSampler.VariantValue(
            SimpleName(@case.Owner), @case.CaseName,
            @case.Values.Length == 0 ? null : [.. @case.Values.Select(each => FromEvaluator(each, program)!)]),
        EvaluatedInlineRejection inline => new ConjectureSampler.VariantValue(SimpleName(inline.Owner), inline.Variant),
        string => value,
        Option<object?> { IsSome: true } option => Option.Some(FromEvaluator(option.Value, program)),
        TrulicMap<object, object?> map => new ConjectureSampler.MapValue(
            [.. map.Select(entry => KeyValuePair.Create(FromEvaluator(entry.Key, program)!, FromEvaluator(entry.Value, program)))]),
        IEnumerable items => items.Cast<object?>().Select(item => FromEvaluator(item, program)!).ToList(),
        _ => value,
    };

    /// <summary>The kind identity of a rejection value, as <see cref="RejectionKind.Identity"/> spells it.</summary>
    public static string? IdentityOf(object? rejection) => rejection switch
    {
        EvaluatedRejectionUnion union => IdentityOf(union.Kind),
        EvaluatedCase @case => @case.Owner + "." + @case.CaseName,
        EvaluatedInlineRejection inline => inline.Owner + "." + inline.Variant,
        _ => null,
    };

    private static IReadOnlyList<string>? EqualityFieldsOf(EvaluatedRecord record, CoreProgram program)
    {
        var dot = record.Declaration.LastIndexOf('.');
        if (dot < 0)
            return null;
        var module = record.Declaration[..dot];
        var name = record.Declaration[(dot + 1)..];
        var declaration = program.Syntax.FirstOrDefault(each => string.Equals(each.Name, module, StringComparison.Ordinal))?
            .Declarations.FirstOrDefault(each => each is ShapeDecl shape ? shape.Name == name : each is EntityDecl entity && entity.Name == name);
        return declaration is null ? null : ConjectureSampler.EqualityFieldsOf(declaration);
    }

    private static string SimpleName(string qualified)
    {
        var dot = qualified.LastIndexOf('.');
        return dot < 0 ? qualified : qualified[(dot + 1)..];
    }
}

/// <summary>The defect a sampled run met, named by the site that raised it as the language names it: an exact number
/// that does not fit the Decimal or Integer it lands in is a non-representable conversion, the Decimal range the prover
/// states; any other overflow is an Integer overflow; a zero divisor is a division by zero. The evaluator runs the host
/// arithmetic, so the site is the method that threw.</summary>
internal static class SampleDefects
{
    public static DefectKind? KindOf(Exception raised) => raised switch
    {
        DivideByZeroException => DefectKind.DivisionByZero,
        OverflowException or InvalidOperationException when FromExactConversion(raised) => DefectKind.NonRepresentableConversion,
        OverflowException when FromHostNumber(raised) || FromBigInteger(raised) => DefectKind.NonRepresentableConversion,
        OverflowException => DefectKind.ArithmeticOverflow,
        _ => null,
    };

    /// <summary>The sentence a row carries for the defect <paramref name="kind"/> that <paramref name="raised"/> is:
    /// the language's own, never the host's.</summary>
    public static string Text(Exception raised, DefectKind kind) => kind switch
    {
        DefectKind.DivisionByZero => "divisor is zero",
        DefectKind.NonRepresentableConversion when FromExactConversion(raised) => raised.Message,
        DefectKind.NonRepresentableConversion => "the exact value is outside the range of its number type",
        DefectKind.ArithmeticOverflow => "the result exceeds the Integer range",
        _ => raised.Message,
    };

    /// <summary>An exact Rational's big numerator cast to an Integer: the evaluator's own Integer arithmetic is checked
    /// <see cref="long"/> arithmetic, so a <see cref="BigInteger"/> narrowing is an exact conversion out of range.</summary>
    private static bool FromBigInteger(Exception raised) => raised.TargetSite?.DeclaringType == typeof(BigInteger);

    private static bool FromExactConversion(Exception raised) => raised.TargetSite?.DeclaringType == typeof(Rational);

    /// <summary>Whether the host's Decimal raised <paramref name="raised"/>: its arithmetic and conversions throw from
    /// <c>System.Decimal</c> or <c>System.Number</c>, where a checked Integer operation throws from the JIT's helper.</summary>
    private static bool FromHostNumber(Exception raised) =>
        raised.TargetSite?.DeclaringType is { } site
        && (site == typeof(decimal) || site.DeclaringType == typeof(decimal)
            || (site.Assembly == typeof(decimal).Assembly && site.FullName == "System.Number"));
}
