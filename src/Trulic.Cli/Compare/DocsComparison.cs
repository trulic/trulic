using System.Collections.Immutable;
using Trulic.Cli.ComparePolicy;
using static Trulic.Cli.Compare.DocsEvidence;
using Policy = Trulic.Cli.ComparePolicy.ComparePolicyFunctions;

namespace Trulic.Cli.Compare;

internal enum ComparisonGroup { Lost, Changed, Unmatched }

/// <summary>One thing that the author must look at.</summary>
internal sealed record ComparisonEntry(ComparisonGroup Group, string Title, IReadOnlyList<string> Details, Place? Before, Place? After);

/// <summary>What a new build lost or changed against an old one.</summary>
/// <param name="Kept">The number of claims whose evidence stayed.</param>
/// <param name="Added">The number of claims that only the new build has.</param>
/// <param name="Rules">The rules whose own code differs.</param>
/// <param name="Values">The constants and the named examples with another value.</param>
/// <param name="Notes">What the files cannot show.</param>
internal sealed record DocsComparison(IReadOnlyList<ComparisonEntry> Entries, int Kept, int Added, IReadOnlyList<string> Rules, IReadOnlyList<string> Values, IReadOnlyList<string> Notes)
{
    public int Count(ComparisonGroup group) => Entries.Count(entry => entry.Group == group);

    internal static string Number(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    public static DocsComparison Of(DocsEvidence before, DocsEvidence after) => new Comparer(before, after).Run();

    private sealed class Comparer(DocsEvidence before, DocsEvidence after)
    {
        private static readonly ImmutableDictionary<string, string> SameNames = ImmutableDictionary<string, string>.Empty;

        private readonly List<ComparisonEntry> _entries = [];
        private readonly List<string> _notes = [];
        private readonly bool _isSameSource = before.Source == after.Source;
        /// <summary>Whether both files state their code and what each claim uses.</summary>
        private readonly bool _isTraced = before.StatesCode && after.StatesCode;
        /// <summary>The declarations of the old build whose own code is gone, or is other code now.</summary>
        private readonly HashSet<string> _changed = new(StringComparer.Ordinal);
        /// <summary>The new names of the declarations that only moved to another module.</summary>
        private readonly Dictionary<string, string> _moved = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _reached = new(StringComparer.Ordinal);
        private readonly List<(Claim Before, Claim After, bool IsKept)> _laws = [];
        private readonly HashSet<Claim> _narrowed = [];
        private int _kept;
        private int _added;

        public DocsComparison Run()
        {
            var shared = before.Owners.Where(each => after.Owners.ContainsKey(each.Key)).Select(each => (Old: each.Value, Now: after.Owners[each.Key])).ToList();
            FindChanges(shared);
            var domains = shared.Select(pair => (pair.Old, pair.Now, Causes: DomainCauses(pair.Old, pair.Now))).Where(each => each.Causes.Count != 0 || !SameValues(each.Old, each.Now)).ToList();

            foreach (var (key, now) in after.Owners)
                if (!before.Owners.ContainsKey(key)) _added += now.Claims.Count;
            foreach (var module in before.Owners.Where(each => !after.Owners.ContainsKey(each.Key)).Select(each => each.Value).GroupBy(owner => owner.Module))
                Missing(module.Key, [.. module]);
            foreach (var (old, now) in shared)
                Shared(old, now);
            foreach (var (old, now, causes) in domains)
                Values(old, now, causes);
            Measurements();

            if (!_isSameSource && !_isTraced) Untraced(shared);
            if (before.Settings is null)
                _notes.Add("The old file does not state the settings of its build.");
            if (before.NumericModel != after.NumericModel)
                _notes.Add($"The builds calculate with different number models: {before.NumericModel}, then {after.NumericModel}.");
            if (_isTraced && before.Implementations != after.Implementations)
                _notes.Add("The C# code behind the extern declarations differs, and the files do not show how.");
            Protected(shared);
            return new([.. _entries.OrderBy(entry => entry.Group)], _kept, _added,
                Changed(name => before.Owners.GetValueOrDefault(("function", name)) is { } owner ? HasOtherRule(owner)
                    : before.Declarations.TryGetValue(name, out var code) ? code.Kinds.Any(kind => kind is "function" or "transition" or "transitions") : before.Owners.ContainsKey(("transition", name))),
                Changed(name => before.Declarations.TryGetValue(name, out var code) ? code.IsValue : before.Owners.ContainsKey(("const", name)) || before.Owners.ContainsKey(("example", name))), _notes);

            List<string> Changed(Func<string, bool> isListed) => [.. _changed.Where(name => !IsGone(name) && isListed(name)).Order(StringComparer.Ordinal)];
        }

        // ---- What changed below the claims.

        private void FindChanges(List<(Owner Old, Owner Now)> shared)
        {
            if (_isSameSource) return;
            if (!_isTraced)
            {
                _changed.UnionWith(shared.Where(pair => !pair.Old.IsHidden && !pair.Now.IsHidden && (pair.Old.Rule != pair.Now.Rule || !SameValues(pair.Old, pair.Now))).Select(pair => pair.Old.FullName));
                return;
            }
            var arrived = after.Declarations.Values.Where(code => code.Digest is not null && !before.Declarations.ContainsKey(code.Name)).ToLookup(code => (code.Local, code.Digest));
            foreach (var code in before.Declarations.Values.Where(code => !after.Declarations.ContainsKey(code.Name)))
                if (arrived[(code.Local, code.Digest)].ToList() is [var moved])
                    _moved[code.Name] = moved.Name;
            foreach (var code in before.Declarations.Values)
                if (IsGone(code.Name) || IsOther(code, after.Declarations[Now(code.Name)]) || IsRebound(code.Name))
                    _changed.Add(code.Name);
        }

        /// <summary>Whether the two builds have other code. Without a digest, only what the files show can tell.</summary>
        private bool IsOther(Code old, Code now)
        {
            if (old.Digest is not null && now.Digest is not null) return old.Digest != now.Digest;
            const string Block = ".transitions";
            if (old.Name.EndsWith(Block, StringComparison.Ordinal))
                return before.TypeOwner(old.Name[..^Block.Length])?.Block != after.TypeOwner(now.Name[..^Block.Length])?.Block;
            return old.Kinds.Any(kind => before.Owners.TryGetValue((kind, old.Name), out var was) && after.Owners.TryGetValue((kind, now.Name), out var other)
                && (was.Shown != other.Shown || !SameValues(was, other) || !TypeKinds.Contains(kind) && was.Rule != other.Rule));
        }

        private string Now(string name) => _moved.GetValueOrDefault(name, name);

        private bool IsGone(string name) => _isTraced && !after.Declarations.ContainsKey(Now(name));

        /// <summary>Whether the same words of a declaration now name something else, as after a change of an import.</summary>
        private bool IsRebound(string name) => before.Declarations.TryGetValue(name, out var old) && after.Declarations.TryGetValue(Now(name), out var now)
            && (Rebound(old.Uses, now.Uses, !IsOther(old, now)).Any() || Rebound(old.Signature, now.Signature, !IsOther(old, now)).Any());

        /// <summary>The names that mean another declaration now. When the text is the same, a name can also move to a declaration
        /// that the text named before, or keep the old meaning in another place.</summary>
        private IEnumerable<(string Old, string Now)> Rebound(IReadOnlyList<string> olds, IReadOnlyList<string> nows, bool isSameText)
        {
            if (_isSameSource) yield break;
            var kept = olds.Select(Now).ToHashSet(StringComparer.Ordinal);
            foreach (var old in olds.Where(old => !nows.Contains(Now(old))))
                if (nows.Where(now => (isSameText || !kept.Contains(now)) && after.Declarations[now].Local == before.Declarations[old].Local).OrderBy(kept.Contains).FirstOrDefault() is { } other)
                    yield return (old, other);
            foreach (var now in isSameText ? nows.Where(now => !kept.Contains(now)) : [])
                if (olds.FirstOrDefault(old => nows.Contains(Now(old)) && before.Declarations[old].Local == after.Declarations[now].Local) is { } old)
                    yield return (old, now);
        }

        private IEnumerable<string> Rebound(string what, IReadOnlyList<string> olds, IReadOnlyList<string> nows, bool isSameText = true) =>
            Rebound(olds, nows, isSameText).Select(pair => $"{what} used {pair.Old} before, and uses {pair.Now} now.");

        /// <summary>The declaration and each other one that can decide what it does or which values it has. A type that a function
        /// only takes or returns is not among them when both files show it: <see cref="Values"/> reports that one.</summary>
        private HashSet<string> Reach(string name)
        {
            if (_reached.TryGetValue(name, out var known)) return known;
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var open = new Stack<string>([name]);
            while (open.TryPop(out var each))
            {
                if (!before.Declarations.TryGetValue(each, out var code) || !reached.Add(each)) continue;
                var passed = code.IsType || code.IsValue ? [] : Types(code.Signature);
                foreach (var next in code.Uses.Where(next => !before.Declarations[next].IsType || !code.IsValue && !(passed.Contains(next) && IsShown(next))))
                    open.Push(next);
            }
            return _reached[name] = reached;
        }

        /// <summary>What decides the values that <paramref name="names"/> give. The type of a stated value does not.</summary>
        private IEnumerable<string> ReachValues(IEnumerable<string> names) =>
            _changed.Count == 0 || !_isTraced ? [] : names.Where(name => before.Declarations.TryGetValue(name, out var code) && !code.IsType).SelectMany(Reach).Distinct(StringComparer.Ordinal);

        /// <summary>The types that make up <paramref name="names"/>.</summary>
        private HashSet<string> Types(IEnumerable<string> names)
        {
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var open = new Stack<string>(names);
            while (open.TryPop(out var name))
                if (before.Declarations.TryGetValue(name, out var code) && code.IsType && reached.Add(name))
                    foreach (var next in code.Uses)
                        open.Push(next);
            return reached;
        }

        /// <summary>Whether both files show the type, and a change to it. The docs hold no type of a referenced project.</summary>
        private bool IsShown(string type) => before.TypeOwner(type) is { } old && after.TypeOwner(type) is { } now && (!_changed.Contains(type) || old.Shown != now.Shown && !IsRebound(type));

        /// <summary>Whether the declaration, or something that it uses, changed.</summary>
        private bool IsAltered(Owner owner) => Own(owner).Any(name => _changed.Contains(name) || _isTraced && Reach(name).Overlaps(_changed));

        /// <summary>Whether the files state the code of the declaration, and of all that it uses.</summary>
        private bool HasDigests(Owner owner) => _isTraced && Own(owner).SelectMany(Reach).All(name => before.Declarations[name].Digest is not null && after.Declarations.GetValueOrDefault(Now(name))?.Digest is not null);

        /// <summary>The names of a declaration and of its transitions.</summary>
        private IEnumerable<string> Own(Owner owner) => owner.Kind is not ("union" or "shape" or "entity") ? [owner.FullName]
            : before.Declarations.Values.Where(code => code.Name.StartsWith(owner.FullName + ".", StringComparison.Ordinal) && code.Kinds.Any(kind => kind is "transition" or "transitions")).Select(code => code.Name)
                .Concat(before.Owners.Keys.Where(key => key.Kind == "transition" && key.Name.StartsWith(owner.FullName + ".", StringComparison.Ordinal)).Select(key => key.Name)).Append(owner.FullName).Distinct();

        private IEnumerable<string> Causes(string what, IEnumerable<string> used) => used.Where(_changed.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(name => $"{what} depends on {name}, which {(IsGone(name) ? "is not in the new build" : "changed")}.");

        /// <summary>Whether more changed than the checks, which the files show.</summary>
        private bool HasOtherRule(Owner old) => _changed.Contains(old.FullName) && after.Owners.TryGetValue((old.Kind, old.FullName), out var now)
            && (old.IsHidden || now.IsHidden || old.Rule != now.Rule || _isTraced && (old.Shown == now.Shown || IsRebound(old.FullName)));

        /// <summary>Whether the two declarations state the same checks, fields and cases.</summary>
        private static bool SameValues(Owner old, Owner now) => old.BaseType == now.BaseType
            && Difference(Checks(old, now), now.Checks).Count == 0 && Difference(now.Checks, Checks(old, now)).Count == 0
            && old.Members.Count == now.Members.Count && old.Members.All(member => now.Members.TryGetValue(member.Key, out var type) && type == member.Value);

        /// <summary>Why a declaration with the same checks can accept other values than before.</summary>
        private List<string> DomainCauses(Owner old, Owner now)
        {
            if (!_isTraced || _changed.Count == 0) return [];
            List<string> causes = [.. Causes("The check", ReachValues(old.CheckUses)), .. Rebound("The check", old.CheckUses, now.CheckUses, SameValues(old, now))];
            if (causes.Count == 0 && TypeKinds.Contains(old.Kind) && _changed.Contains(old.FullName) && !IsShown(old.FullName)) causes.Add("Its code changed, and the files do not show how.");
            if (!RejectsInside(before, old) && !RejectsInside(after, now)) return causes;
            if (HasOtherRule(old)) causes.Add("The rule changed, and it can reject inputs.");
            return [.. causes, .. Causes("The rule", Reach(old.FullName).Where(name => name != old.FullName)).Where(cause => !causes.Contains(cause.Replace("The rule", "The check", StringComparison.Ordinal)))];
        }

        /// <summary>Whether a call can reject for another reason than the checks of the declaration.</summary>
        private static bool RejectsInside(DocsEvidence evidence, Owner owner) => owner.Rejects && (owner.IsHidden || owner.Kind == "transition" || owner.HasReject
            || evidence.Declarations.TryGetValue(owner.FullName, out var code) && code.Uses.Any(used => evidence.Declarations[used].Kinds.Contains("function")
                && (evidence.Owners.GetValueOrDefault(("function", used)) is not { Rejects: false, Checks.Count: 0 })));

        // ---- A claim whose declaration is gone.

        private void Missing(string module, IReadOnlyList<Owner> owners)
        {
            var claiming = owners.Where(owner => owner.Claims.Exists(claim => claim.Standing is not Standing.Variants.Open) || owner.Protected is { Count: > 0 }).ToList();
            if (claiming.Count == 0) return;
            var gone = !after.Owners.Keys.Any(key => after.Owners[key].Module == module);
            var details = new List<string>();
            foreach (var owner in claiming)
            {
                var laws = Results(owner).Count(result => result.IsLaw);
                details.Add($"{owner.FullName} had {Number(Results(owner).Count - laws, "example")} and {Number(laws, "law")}." + (Moved(owner) is { } other ? $" {other.FullName} now makes the same claims." : ""));
            }
            _entries.Add(new(ComparisonGroup.Unmatched, gone ? $"The module {module} is not in the new build" : claiming is [var single]
                ? $"{single.FullName} is not in the new build" : $"{claiming.Count} declarations of {module} are not in the new build", details, claiming[0].Place, null));
        }

        private Owner? Moved(Owner old)
        {
            var claims = old.Claims.Select(claim => (claim.IsLaw, claim.Subject(SameNames), claim.Expected)).ToHashSet();
            return after.Owners.Where(each => !before.Owners.ContainsKey(each.Key)).Select(each => each.Value)
                .FirstOrDefault(now => claims.Count != 0 && claims.IsSubsetOf(now.Claims.Select(claim => (claim.IsLaw, claim.Subject(SameNames), claim.Expected))));
        }

        // ---- The claims of a declaration that both builds have.

        private void Shared(Owner old, Owner now)
        {
            if (old.Protected is not null || now.Protected is not null)
            {
                Counted(old, now, Results(old), Results(now), "claims");
            }
            else
            {
                Claims(old, now, [.. old.Claims.Where(claim => !claim.IsLaw)], [.. now.Claims.Where(claim => !claim.IsLaw)]);
                Claims(old, now, [.. old.Claims.Where(claim => claim.IsLaw)], [.. now.Claims.Where(claim => claim.IsLaw)]);
            }

            foreach (var entry in now.Assumptions.Where(entry => !old.Assumptions.Exists(each => Basis(each) == Basis(entry))))
                _entries.Add(new(ComparisonGroup.Lost, old.FullName, [entry.Kind == "externReached"
                    ? $"The evidence now relies on {entry.Subject}, which host code supplies." : $"The examples \"{entry.Subject}\" now use a value of the build.", .. Sentence(entry.Reason)], old.Place, now.Place));

            // The label of an example block can change alone.
            static (string Kind, string? What) Basis((string Kind, string Subject, string? Reason) entry) => (entry.Kind, entry.Kind == "externReached" ? entry.Subject : entry.Reason);
        }

        private void Claims(Owner old, Owner now, List<Claim> olds, List<Claim> news)
        {
            var renamed = Renames(old, now);
            string Subject(Claim claim) => claim.Subject(claim.Owner == old ? renamed : SameNames);

            // The file shows no protected value, so two claims that read the same can differ.
            foreach (var hidden in olds.Where(claim => claim.IsProtected).GroupBy(claim => (Subject(claim), claim.Expected)).ToList())
            {
                var same = news.Where(claim => claim.IsProtected && (Subject(claim), claim.Expected) == hidden.Key).ToList();
                if (same.Count == 0) continue;
                Counted(old, now, [.. hidden.Select(claim => (claim.IsLaw, claim.Standing, claim.Result))], [.. same.Select(claim => (claim.IsLaw, claim.Standing, claim.Result))],
                    $"claims that read {hidden.First().Title}");
                olds.RemoveAll(claim => hidden.Contains(claim));
                news.RemoveAll(same.Contains);
            }

            var unmatched = new List<Claim>();
            var used = new HashSet<Claim>();
            foreach (var claim in olds)
            {
                var same = news.Where(each => each.Expected == claim.Expected && Subject(each) == Subject(claim)).ToList();
                var scoped = same.Where(each => ScopeOf(claim, each).IsSame).ToList();
                if (claim.IsLaw && scoped.Count == 0 && same.Count > 1)
                {
                    used.UnionWith(same);
                    Add(ComparisonGroup.Unmatched, claim, same[0], ["More than one law of the new build states this, each for other inputs.", .. same.Select(each => each.Title)]);
                }
                else if ((scoped.Count != 0 ? scoped : same).OrderByDescending(each => Strength(each.Standing)).FirstOrDefault() is { } match)
                {
                    used.UnionWith(scoped.Count != 0 ? scoped : same);
                    Pair(claim, match);
                }
                else
                {
                    unmatched.Add(claim);
                }
            }

            var free = news.Where(claim => !used.Contains(claim)).ToList();
            foreach (var group in unmatched.Where(claim => claim.HasSubject && !claim.IsProtected).GroupBy(Subject).ToList())
            {
                var others = free.Where(claim => claim.HasSubject && Subject(claim) == group.Key && group.All(each => ScopeOf(each, claim).IsSame)).ToList();
                // A law must say one thing in each build. The examples of one input can say several.
                if (others.Count == 0 || group.First().IsLaw && (others.Count > 1 || group.Count() > 1)) continue;
                Expectation(group.First(), others[0], group.All(claim => IsFixedBy(claim, others)),
                    Policy.Weaker(group.MaxBy(each => Strength(each.Standing))!.Standing, others.MaxBy(each => Strength(each.Standing))!.Standing),
                    [$"Now: {string.Join("; ", others.Select(each => each.ExpectedText))}", .. group.Skip(1).Select(each => $"Before, also: {each.ExpectedText}")]);
                if (group.First().IsLaw) _laws.Add((group.First(), others[0], false));
                unmatched.RemoveAll(group.Contains);
                free.RemoveAll(others.Contains);
            }

            unmatched.RemoveAll(claim => claim.Standing is Standing.Variants.Open);
            _added += free.Count;
            if (unmatched.Count == 0) return;
            var kind = unmatched[0].IsLaw ? "law" : "example";
            _entries.Add(new(free.Count == 0 ? ComparisonGroup.Lost : ComparisonGroup.Unmatched, old.FullName,
                [$"{Number(unmatched.Count, kind)} of the old build {(unmatched.Count == 1 ? "is" : "are")} not in the new one:", .. unmatched.Select(claim => $"  {claim.Title}   ({claim.Result})"),
                    .. unmatched.SelectMany(claim => InputCauses(claim, claim)).Distinct(),
                    .. free.Count == 0 ? Array.Empty<string>() : [$"The new build has {Number(free.Count, "other " + kind)}:", .. free.Take(MostShown).Select(claim => $"  {claim.Title}   ({claim.Result})"),
                        .. free.Count > MostShown ? new[] { $"  and {free.Count - MostShown} more" } : []]],
                unmatched[0].Place, free.Count == 0 ? now.Place : free[0].Place));
        }

        private const int MostShown = 10;

        private void Pair(Claim old, Claim now)
        {
            var scope = ScopeOf(old, now);
            var finding = Policy.FindingOf(scope.Domain, old.Standing, now.Standing);
            var assumes = old.Standing is Standing.Variants.Proven && now.Standing is Standing.Variants.Proven && now.Assumptions is not null && now.Assumptions != old.Assumptions;
            var kept = finding is Finding.Kept && !assumes;
            List<string> results = kept && old.Standing is not Standing.Variants.Open
                ? [.. Causes("The expectation", ReachValues(old.ExpectedUses).Except(Own(old.Owner)).Except(Settled(old))), .. Rebound("The expectation", old.ExpectedUses, now.ExpectedUses)] : [];
            if (old.IsLaw) _laws.Add((old, now, kept && results.Count == 0));
            if (results.Count != 0)
            {
                Expectation(old, now, IsFixedBy(old, [now]), false, results);
                return;
            }
            if (kept)
            {
                _kept++;
                return;
            }
            Add(finding is Finding.Unmatched ? ComparisonGroup.Unmatched : ComparisonGroup.Lost, old, now,
                [Verdicts(old, now), .. scope.Differences, .. assumes ? new[] { $"The proof now assumes: {now.Assumptions}" } : []]);
        }

        /// <summary>A claim that says something else about the same inputs than before.</summary>
        private void Expectation(Claim old, Claim now, bool fixesAsMuch, bool weaker, IReadOnlyList<string> details)
        {
            var altered = IsAltered(old.Owner);
            var finding = Policy.FindingOfExpectation(altered, fixesAsMuch, weaker);
            Add(finding switch { Finding.Lost => ComparisonGroup.Lost, Finding.Unmatched => ComparisonGroup.Unmatched, _ => ComparisonGroup.Changed }, old, now, [.. details, .. finding switch
            {
                Finding.Lost => new[] { Verdicts(old, now) },
                Finding.Unmatched when !altered && HasDigests(old.Owner) => [$"The rule of {old.Owner.Name} is the same, so the claim says something else about the same result."],
                Finding.Unmatched when !altered => [$"The files show no change to the rule of {old.Owner.Name}."],
                Finding.Unmatched => ["The claim does not fix all of the result, so it can say less than before."],
                _ => [],
            }]);
        }

        /// <summary>Whether the new claims fix each part of the outcome that the old one fixes.</summary>
        private static bool IsFixedBy(Claim old, IReadOnlyList<Claim> now)
        {
            var fixes = now.SelectMany(claim => claim.Fixes).ToHashSet(StringComparer.Ordinal);
            var ends = fixes.Contains(WholeResult) || fixes.Contains("rejection");
            return old.Fixes.Count != 0 && old.Fixes.All(part => fixes.Contains(part) || (part.IndexOf(':', StringComparison.Ordinal), part) switch
            {
                // Another case has other fields.
                (> 0 and var at, _) => part.IndexOf('.', at) is > 0 and var field ? !fixes.Contains(part[..field]) : ends || fixes.Contains(part[..at]),
                (_, "events") => fixes.Contains("rejection"),
                _ => ends,
            });
        }

        private IEnumerable<string> InputCauses(Claim old, Claim now) =>
            [.. Causes("The input", ReachValues(old.InputUses.Except(old.Owner.Kind == "function" ? [] : Own(old.Owner)))), .. Rebound("The input", old.InputUses, now.InputUses)];

        /// <summary>The types of a law whose change the files show, so <see cref="Values"/> judges them.</summary>
        private IEnumerable<string> Settled(Claim law) => Limits(law).Where(IsShown);

        /// <summary>The types that limit the values of a law: the types of its bindings, and each type whose checks decide whether
        /// the call returns. The cases of a type that an input names are no limit, and neither is the type of a fixed input.</summary>
        private HashSet<string> Limits(Claim law) => !law.IsLaw ? [] :
            [.. Types(law.BindingUses), .. Types(law.InputUses.Where(name => !law.FixedNames.Contains(before.Declarations[name].Local)).Concat((law.NarrowedBy ?? []).SelectMany(Rejecting))).Where(HasChecks)];

        /// <summary>The types that a function can reject for, such as <c>Weight</c> of <c>rejects Weight.TooMuch</c>.</summary>
        private IEnumerable<string> Rejecting(string function) => before.Owners.TryGetValue(("function", function), out var owner) && before.Declarations.TryGetValue(function, out var code)
            ? code.Uses.Where(name => HasChecks(name) && owner.Rejections.Contains(before.Declarations[name].Local)) : [];

        private bool HasChecks(string name) => before.Declarations[name].Kinds.All(kind => kind is "alias" or "shape" or "entity");

        private static string Verdicts(Claim old, Claim now) => old.Result == now.Result ? $"The {(old.IsLaw ? "law" : "example")} is {now.Result} in both builds."
            : $"{Capital(old.Result)} before, {now.Result} now." + string.Concat(Sentence(now.Reason).Select(reason => " " + reason));

        private void Add(ComparisonGroup group, Claim old, Claim now, IReadOnlyList<string> details)
        {
            var rule = old.Owner.Kind == "function" && HasOtherRule(old.Owner);
            _entries.Add(new(group, $"{old.Owner.FullName} {old.Title}", [.. details, .. rule ? new[] { $"The rule of {old.Owner.Name} changed too." } : []], old.Place, now.Place));
        }

        /// <summary>The inputs of a law in the new build against those in the old one.</summary>
        private (Domain Domain, bool IsSame, IReadOnlyList<string> Differences) ScopeOf(Claim old, Claim now)
        {
            var differences = InputCauses(old, now).ToList();
            var comparable = differences.Count == 0;
            if (!old.IsLaw) return (comparable ? Domain.Same : Domain.Unknown, comparable, differences);
            var added = Difference(now.Conditions, old.Conditions);
            var removed = Difference(old.Conditions, now.Conditions);
            differences.AddRange(added.Select(condition => $"Now limited to {condition}."));
            differences.AddRange(removed.Select(condition => $"No longer limited to {condition}."));

            var (narrower, wider) = (added.Count, removed.Count);
            foreach (var (name, type) in old.Bindings)
            {
                var other = now.Bindings.FirstOrDefault(binding => binding.Name == name);
                if (other.Name is null || type is null && !old.Owner.Parameters.Select(parameter => parameter.Type).SequenceEqual(now.Owner.Parameters.Select(parameter => parameter.Type)))
                    comparable = false;
                else if (type != other.Type)
                {
                    differences.Add($"{name} was {type ?? "of an unknown type"}, and is now {other.Type ?? "of an unknown type"}.");
                    if (type is not null && other.Type is not null && Unwraps(after, now.BindingUses, other.Type, type)) narrower++;
                    else if (type is not null && other.Type is not null && Unwraps(before, old.BindingUses, type, other.Type)) wider++;
                    else comparable = false;
                }
            }
            if (old.Bindings.Count != now.Bindings.Count) comparable = false;

            if (old.NarrowedBy is { } narrowing && now.NarrowedBy is { } others)
            {
                var newCalls = others.Except(narrowing, StringComparer.Ordinal).ToList();
                differences.AddRange(newCalls.Select(call => $"Now limited to inputs that {call} accepts."));
                narrower += newCalls.Count;
                wider += narrowing.Except(others, StringComparer.Ordinal).Count();
            }

            var settled = Settled(old).ToHashSet(StringComparer.Ordinal);
            var calls = old.NarrowedBy?.Intersect(now.NarrowedBy ?? []).Where(target => !before.Owners.ContainsKey(("function", target)) && !before.Owners.ContainsKey(("transition", target))) ?? [];
            List<string> causes =
            [
                // The docs hold no type and no function of a referenced project, so no other entry reports them.
                .. Causes("The domain", _changed.Count == 0 ? [] : Limits(old).Where(type => before.TypeOwner(type) is null).SelectMany(Reach).Except(settled)),
                .. Causes("The domain", _changed.Count == 0 ? [] : calls.SelectMany(Reach)),
                .. Rebound("The domain", old.BindingUses, now.BindingUses, old.Bindings.SequenceEqual(now.Bindings)),
                .. Causes("The condition", ReachValues(old.WhereUses).Except(settled)),
                .. Rebound("The condition", old.WhereUses, now.WhereUses, old.Where == now.Where),
            ];
            if (causes.Count != 0)
            {
                differences.AddRange(causes.Distinct());
                comparable = false;
            }
            var domain = Policy.DomainOf(comparable, narrower, wider);
            return (domain, domain is Domain.Same, comparable || differences.Count != 0 ? differences : ["The two laws take different inputs."]);
        }

        /// <summary>Whether <paramref name="name"/> is an alias over <paramref name="type"/>, so it has some of its values.</summary>
        private static bool Unwraps(DocsEvidence evidence, IReadOnlyList<string> uses, string name, string type)
        {
            var seen = new HashSet<Owner>();
            while (uses.Select(used => evidence.Owners.GetValueOrDefault(("alias", used))).FirstOrDefault(owner => owner?.Name == name) is { BaseType: { } below } alias && seen.Add(alias))
            {
                if (below == type) return true;
                (name, uses) = (below, evidence.Declarations[alias.FullName].Uses);
            }
            return false;
        }

        // ---- A type or a function that accepts other values than before.

        private void Values(Owner old, Owner now, List<string> causes)
        {
            var checks = Checks(old, now);
            var added = Difference(now.Checks, checks);
            var removed = Difference(checks, now.Checks);
            var details = new List<string>();
            details.AddRange(added.Select(check => $"New check: {check}"));
            details.AddRange(removed.Select(check => $"Gone: check {check}"));
            details.AddRange(causes);
            var comparable = old.BaseType == now.BaseType && causes.Count == 0;
            if (old.BaseType != now.BaseType) details.Add($"The base type was {old.BaseType}, and is now {now.BaseType}.");
            var (narrower, wider) = (added.Count, removed.Count);
            var cases = old.Kind is "union" or "enum";
            foreach (var (name, type) in old.Members)
                if (!now.Members.TryGetValue(name, out var other))
                {
                    details.Add(cases ? $"The case {name} is gone." : $"The field {name} is gone.");
                    if (cases) narrower++;
                }
                else if (other != type)
                {
                    details.Add(cases ? $"The case {name} had the fields ({type}), and now has ({other})." : $"{name} was {type}, and is now {other}.");
                    comparable = false;
                }
            foreach (var name in now.Members.Keys.Except(old.Members.Keys))
            {
                details.Add(cases ? $"The case {name} is new." : $"The field {name} is new.");
                wider++;
            }

            var affected = _laws.Where(pair => pair.Before.Standing is not Standing.Variants.Open && (old.Kind is "function" or "transition"
                ? pair.After.NarrowedBy is { } calls && calls.Contains(old.FullName) && pair.Before.NarrowedBy?.Contains(old.FullName) != false
                : Limits(pair.Before).Contains(old.FullName))).ToList();
            // The cases of an error are no inputs until a law takes them.
            if (affected.Count == 0 && old.Kind is "error" or "trait") return;
            // Without a law to judge, a rule that can reject is a rule with another text.
            if (affected.Count == 0 && SameValues(old, now) && causes.All(cause => cause.StartsWith("The rule", StringComparison.Ordinal))) return;
            var domain = Policy.DomainOf(comparable, narrower, wider);
            var group = affected.Count == 0 ? ComparisonGroup.Changed : domain switch
            {
                Domain.Narrower => ComparisonGroup.Lost,
                Domain.Unknown => ComparisonGroup.Unmatched,
                _ => ComparisonGroup.Changed,
            };
            var effect = old.Members.Count + now.Members.Count != 0 && !cases && added.Count + removed.Count == 0 ? "has other fields" : domain switch
            {
                Domain.Narrower => "accepts fewer values",
                Domain.Wider => "accepts more values",
                _ => causes.Count != 0 ? "can accept other values" : "accepts other values",
            };
            if (group != ComparisonGroup.Changed)
            {
                details.Add($"These laws are about {(domain is Domain.Narrower ? "the remaining values only" : "the values of the new build")}: "
                    + string.Join(", ", affected.Select(pair => $"{pair.Before.Owner.FullName} \"{pair.Before.Name}\"").Distinct()) + ".");
                _kept -= affected.Count(pair => pair.IsKept && _narrowed.Add(pair.Before));
            }
            _entries.Add(new(group, $"{old.FullName} {effect}", details, old.Place, now.Place));
        }

        // ---- What the build measured about each rule.

        private void Measurements()
        {
            var unmeasured = new List<string>();
            var credited = 0;
            foreach (var (target, old) in before.Rules)
            {
                credited += old.Variants?.Values.Count(variant => variant.Standing is VariantStanding.SampledCredit) ?? 0;
                if (!after.Rules.TryGetValue(target, out var now) || old.Owner is null || now.Owner is null) continue;
                var place = (Before: old.Owner.Place, After: now.Owner.Place);
                var same = !Own(old.Owner).Any(_changed.Contains) && old.Owner.Rule == now.Owner.Rule && old.Owner.Checks.SequenceEqual(now.Owner.Checks) && old.Outcomes.Count == now.Outcomes.Count;

                var lost = same
                    ? [.. now.Outcomes.Where((outcome, i) => outcome.LacksExample && !old.Outcomes[i].LacksExample)]
                    : now.Outcomes.Count(outcome => outcome.LacksExample) > old.Outcomes.Count(outcome => outcome.LacksExample) ? now.Outcomes.Where(outcome => outcome.LacksExample).ToList() : [];
                if (lost.Count != 0)
                {
                    var lines = lost.Select(outcome => outcome.Line).OfType<int>().Distinct().ToList();
                    _entries.Add(new(ComparisonGroup.Lost, target, [$"{Number(lost.Count, "outcome")} of the rule {(lost.Count == 1 ? "has" : "have")} no example"
                        + (lines.Count == 0 ? "." : $": line {string.Join(", ", lines)}.") + $" Before, {(old.Outcomes.Count(outcome => outcome.LacksExample) is var none and > 0 ? $"{none} had none." : "each outcome had one.")}"],
                        place.Before, place.After with { Line = lines.Count == 0 ? null : lines[0] }));
                }

                if (old.Variants is not { Count: > 0 } variants) continue;
                if (now.Variants is not { } others)
                {
                    unmeasured.Add(target);
                    continue;
                }
                var open = others.Values.Where(variant => variant.Standing is VariantStanding.Unresolved or VariantStanding.SampledCredit).ToList();
                var details = new List<string>();
                if (same)
                {
                    foreach (var (key, variant) in variants)
                        if (others.TryGetValue(key, out var other) && Policy.LosesVariant(variant.Standing, other.Standing))
                            details.Add($"The mutation {variant.Edit} was {Words(variant)}, and is now {Words(other)}.");
                }
                else if (open.Count > variants.Values.Count(variant => variant.Standing is VariantStanding.Unresolved or VariantStanding.SampledCredit))
                {
                    details.Add($"The rule changed, and {Number(open.Count, "mutation")} of the new one {(open.Count == 1 ? "is" : "are")} unresolved: {string.Join(", ", open.Select(variant => variant.Edit))}.");
                }
                if (details.Count != 0)
                    _entries.Add(new(ComparisonGroup.Lost, target, details, place.Before, place.After));
            }
            if (unmeasured.Count != 0)
                _entries.Add(new(ComparisonGroup.Lost, "Mutation results", [$"The new build did not try the mutations of {Number(unmeasured.Count, "rule")}: {string.Join(", ", unmeasured.Take(MostShown))}"
                    + (unmeasured.Count > MostShown ? $" and {unmeasured.Count - MostShown} more." : ".")], null, null));
            if (credited != 0)
                _notes.Add($"The old build counted {Number(credited, "mutation")} as equivalent after samples agreed. That is not a proof, so nothing is lost where the new build leaves {(credited == 1 ? "it" : "them")} unresolved.");
        }

        private static string Words(Variant variant) => variant.Standing switch
        {
            VariantStanding.Caught => "caught",
            VariantStanding.Equivalent => "equivalent to the rule",
            _ => "unresolved",
        } + (variant.Cause is { } cause ? $" ({cause})" : "");

        // ---- What the files cannot show.

        /// <summary>A build of an earlier Trulic. A claim of it can read the same as a new one and mean something else.</summary>
        private void Untraced(List<(Owner Old, Owner Now)> shared)
        {
            var hidden = shared.Where(pair => pair.Old.IsHidden || pair.Now.IsHidden).Select(pair => pair.Old.FullName);
            _entries.Add(new(ComparisonGroup.Unmatched, $"The {(before.StatesCode ? "new" : "old")} file does not state what each claim uses",
            [
                "An earlier Trulic wrote it. A claim can read the same in both files, and mean something else after a change below it.",
                "Compile that source with this Trulic, and compare its docs.json.", .. Listed("Declarations that differ", _changed), .. Listed("Rules that a file leaves out", hidden),
            ], null, null));
        }

        /// <summary>The digest of code with a protected value would let a reader try values, so the file omits it.</summary>
        private void Protected(List<(Owner Old, Owner Now)> shared)
        {
            if (_isSameSource) return;
            var names = before.Declarations.Values.Where(code => after.Declarations.TryGetValue(Now(code.Name), out var now) && (code.Digest is null || now.Digest is null)).Select(code => code.Name)
                .Concat(shared.Where(pair => pair.Old.Protected is not null || pair.Now.Protected is not null || pair.Old.Claims.Exists(claim => claim.IsProtected)).Select(pair => pair.Old.FullName));
            _notes.AddRange(Listed("The files hide protected values, so a change to one of them does not show here. Declarations with such values", names));
        }

        private static IEnumerable<string> Listed(string what, IEnumerable<string> names)
        {
            var all = names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            return all.Count == 0 ? [] : [$"{what}: {string.Join(", ", all.Take(MostShown))}{(all.Count > MostShown ? $" and {all.Count - MostShown} more" : "")}."];
        }

        // ---- Claims that the files only count.

        private static List<(bool IsLaw, Standing Standing, string Result)> Results(Owner owner) =>
            owner.Protected ?? [.. owner.Claims.GroupBy(claim => (claim.IsLaw, claim.Place.Anchor, claim.Name)).Select(group => (group.Key.IsLaw, group.First().Standing, group.First().Result))];

        private void Counted(Owner old, Owner now, List<(bool IsLaw, Standing Standing, string Result)> olds, List<(bool IsLaw, Standing Standing, string Result)> news, string what)
        {
            foreach (var isLaw in new[] { false, true })
            {
                var (left, right) = (Ordered(olds, isLaw), Ordered(news, isLaw));
                if (left.Where((result, i) => i >= right.Count ? result.Standing is not Standing.Variants.Open : Policy.Weaker(result.Standing, right[i].Standing)).Any())
                    _entries.Add(new(ComparisonGroup.Lost, old.FullName, [$"The file counts the {what}, because they hold a protected value.", $"Before: {Counts(left)}. Now: {Counts(right)}."], old.Place, now.Place));
                else
                    _kept += left.Count;
                _added += Math.Max(0, right.Count - left.Count);
            }

            static List<(bool IsLaw, Standing Standing, string Result)> Ordered(IEnumerable<(bool IsLaw, Standing Standing, string Result)> results, bool isLaw) =>
                [.. results.Where(result => result.IsLaw == isLaw).OrderByDescending(result => Strength(result.Standing))];
            static string Counts(IReadOnlyCollection<(bool IsLaw, Standing Standing, string Result)> results) =>
                results.Count == 0 ? "none" : string.Join(", ", results.GroupBy(result => result.Result).Select(group => $"{group.Count()} {group.Key}"));
        }

        private static int Strength(Standing standing) => standing switch
        {
            Standing.Variants.Proven or Standing.Variants.Checked => int.MaxValue,
            Standing.Variants.Sampled sampled => (int)sampled.Cases,
            _ => -1,
        };

        /// <summary>The new name of each parameter that only changed its name.</summary>
        private static Dictionary<string, string> Renames(Owner old, Owner now) => old.Parameters.Zip(now.Parameters)
            .Where(pair => pair.First.Type == pair.Second.Type && !now.Parameters.Exists(parameter => parameter.Name == pair.First.Name)
                && !old.Parameters.Exists(parameter => parameter.Name == pair.Second.Name))
            .ToDictionary(pair => pair.First.Name, pair => pair.Second.Name, StringComparer.Ordinal);

        /// <summary>The old checks under the new names of the parameters.</summary>
        private static List<string> Checks(Owner old, Owner now)
        {
            var names = Renames(old, now);
            return names.Count == 0 ? old.Checks : [.. old.Checks.Select(check => DocsEvidence.Rename(check, names))];
        }

        private static List<string> Difference(IReadOnlyList<string> first, IReadOnlyList<string> second)
        {
            var rest = second.ToList();
            return [.. first.Where(each => !rest.Remove(each))];
        }

        private static IEnumerable<string> Sentence(string? reason) => reason is null ? [] : [Capital(reason) + (reason.EndsWith('.') ? "" : ".")];

        private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
