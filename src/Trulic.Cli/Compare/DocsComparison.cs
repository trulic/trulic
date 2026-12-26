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
/// <param name="Rewritten">The rules whose text differs.</param>
/// <param name="Notes">What the files cannot show.</param>
internal sealed record DocsComparison(IReadOnlyList<ComparisonEntry> Entries, int Kept, int Added, IReadOnlyList<string> Rewritten, IReadOnlyList<string> Notes)
{
    public int Count(ComparisonGroup group) => Entries.Count(entry => entry.Group == group);

    internal static string Number(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    public static DocsComparison Of(DocsEvidence before, DocsEvidence after) => new Comparer(before, after).Run();

    private sealed class Comparer(DocsEvidence before, DocsEvidence after)
    {
        private static readonly ImmutableDictionary<string, string> SameNames = ImmutableDictionary<string, string>.Empty;

        private readonly List<ComparisonEntry> _entries = [];
        private readonly List<string> _notes = [];
        private readonly HashSet<Owner> _changed = [];
        private readonly HashSet<string> _changedDomains = new(StringComparer.Ordinal);
        private readonly List<(Claim Before, Claim After, bool IsKept)> _laws = [];
        private readonly HashSet<Claim> _narrowed = [];
        private int _kept;
        private int _added;

        public DocsComparison Run()
        {
            foreach (var (key, old) in before.Owners)
                if (after.Owners.TryGetValue(key, out var now) && !SameMeaning(old, now))
                {
                    _changed.Add(old);
                    if (!SameValues(old, now)) _changedDomains.Add(old.FullName);
                }

            foreach (var (key, now) in after.Owners)
                if (!before.Owners.ContainsKey(key)) _added += now.Claims.Count;
            foreach (var module in before.Owners.Where(each => !after.Owners.ContainsKey(each.Key)).Select(each => each.Value).GroupBy(owner => owner.Module))
                Missing(module.Key, [.. module]);
            foreach (var (key, old) in before.Owners)
                if (after.Owners.TryGetValue(key, out var now))
                    Shared(old, now);
            foreach (var (key, old) in before.Owners)
                if (_changedDomains.Contains(old.FullName) && after.Owners.TryGetValue(key, out var now))
                    Values(old, now);
            Measurements();

            if (before.Settings is null)
                _notes.Add($"The old file does not state the settings of its build.");
            if (before.NumericModel != after.NumericModel)
                _notes.Add($"The builds calculate with different number models: {before.NumericModel}, then {after.NumericModel}.");
            var rewritten = _changed.Where(owner => owner.Kind == "function" && after.Owners[(owner.Kind, owner.FullName)].Rule != owner.Rule).Select(owner => owner.FullName);
            return new([.. _entries.OrderBy(entry => entry.Group)], _kept, _added, [.. rewritten.Order(StringComparer.Ordinal)], _notes);
        }

        private static bool SameMeaning(Owner old, Owner now) => old.Rule == now.Rule && SameValues(old, now);

        /// <summary>Whether the two declarations accept the same values.</summary>
        private static bool SameValues(Owner old, Owner now) => old.BaseType == now.BaseType
            && Difference(Checks(old, now), now.Checks).Count == 0 && Difference(now.Checks, Checks(old, now)).Count == 0
            && old.Members.Count == now.Members.Count && old.Members.All(member => now.Members.TryGetValue(member.Key, out var type) && type == member.Value);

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
                if (before.Source != after.Source)
                    _notes.Add($"{old.FullName} is protected. The files count its results and hide the rest, so another change to it does not show here.");
            }
            else
            {
                Claims(old, now, [.. old.Claims.Where(claim => !claim.IsLaw)], [.. now.Claims.Where(claim => !claim.IsLaw)]);
                Claims(old, now, [.. old.Claims.Where(claim => claim.IsLaw)], [.. now.Claims.Where(claim => claim.IsLaw)]);
            }

            if (before.Source != after.Source && old.Claims.Exists(claim => claim.IsProtected))
                _notes.Add($"The claims of {old.FullName} have protected values. The files hide them, so a change to one does not show here.");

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
                if (scoped.Count == 0 && same.Count > 1)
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
            foreach (var group in unmatched.Where(claim => Subject(claim).Length != 0 && !claim.IsProtected).GroupBy(Subject).ToList())
            {
                var others = free.Where(claim => Subject(claim) == group.Key && (!claim.IsLaw || group.All(each => ScopeOf(each, claim).IsSame))).ToList();
                // A law must say one thing in each build. The examples of one input can say several.
                if (others.Count == 0 || group.First().IsLaw && (others.Count > 1 || group.Count() > 1)) continue;
                var lost = Policy.Weaker(group.MaxBy(each => Strength(each.Standing))!.Standing, others.MaxBy(each => Strength(each.Standing))!.Standing);
                Add(lost ? ComparisonGroup.Lost : ComparisonGroup.Changed, group.First(), others[0],
                    [$"Now: {string.Join("; ", others.Select(each => each.ExpectedText))}", .. group.Skip(1).Select(each => $"Before, also: {each.ExpectedText}"),
                        .. lost ? new[] { Verdicts(group.First(), others[0]) } : []]);
                unmatched.RemoveAll(group.Contains);
                free.RemoveAll(others.Contains);
            }

            unmatched.RemoveAll(claim => claim.Standing is Standing.Variants.Open);
            _added += free.Count;
            if (unmatched.Count == 0) return;
            var kind = unmatched[0].IsLaw ? "law" : "example";
            _entries.Add(new(free.Count == 0 ? ComparisonGroup.Lost : ComparisonGroup.Unmatched, old.FullName,
                [$"{Number(unmatched.Count, kind)} of the old build {(unmatched.Count == 1 ? "is" : "are")} not in the new one:", .. unmatched.Select(claim => $"  {claim.Title}   ({claim.Result})"),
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
            if (old.IsLaw) _laws.Add((old, now, kept));
            if (kept)
            {
                _kept++;
                return;
            }
            Add(finding is Finding.Unmatched ? ComparisonGroup.Unmatched : ComparisonGroup.Lost, old, now,
                [Verdicts(old, now), .. scope.Differences, .. assumes ? new[] { $"The proof now assumes: {now.Assumptions}" } : []]);
        }

        private static string Verdicts(Claim old, Claim now) => old.Result == now.Result ? $"The law is {now.Result} in both builds."
            : $"{Capital(old.Result)} before, {now.Result} now." + string.Concat(Sentence(now.Reason).Select(reason => " " + reason));

        private void Add(ComparisonGroup group, Claim old, Claim now, IReadOnlyList<string> details)
        {
            var rule = _changed.Contains(old.Owner) && old.Owner.Kind == "function" && old.Owner.Rule != now.Owner.Rule;
            _entries.Add(new(group, $"{old.Owner.FullName} {old.Title}", [.. details, .. rule ? new[] { $"The rule of {old.Owner.Name} changed too." } : []], old.Place, now.Place));
        }

        /// <summary>The inputs of a law in the new build against those in the old one.</summary>
        private (Domain Domain, bool IsSame, IReadOnlyList<string> Differences) ScopeOf(Claim old, Claim now)
        {
            if (!old.IsLaw) return (Domain.Same, true, []);
            var differences = new List<string>();
            var comparable = true;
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
                    if (type is not null && other.Type is not null && Unwraps(after, now.Owner.Module, other.Type, type)) narrower++;
                    else if (type is not null && other.Type is not null && Unwraps(before, old.Owner.Module, type, other.Type)) wider++;
                    else comparable = false;
                }
            }
            if (old.Bindings.Count != now.Bindings.Count) comparable = false;

            if (old.NarrowedBy is { } calls && now.NarrowedBy is { } others)
            {
                var newCalls = others.Except(calls, StringComparer.Ordinal).ToList();
                differences.AddRange(newCalls.Select(call => $"Now limited to inputs that {call} accepts."));
                narrower += newCalls.Count;
                wider += calls.Except(others, StringComparer.Ordinal).Count();
            }

            var called = before.Reach(old.Conditions, old.Owner.Module).Where(owner => owner.Kind is "function" or "const" && _changed.Contains(owner)).ToList();
            if (called.Count != 0)
            {
                differences.AddRange(called.Select(owner => $"The condition depends on {owner.FullName}, which changed."));
                comparable = false;
            }
            var domain = Policy.DomainOf(comparable, narrower, wider);
            return (domain, domain is Domain.Same, comparable || differences.Count != 0 ? differences : ["The two laws take different inputs."]);
        }

        /// <summary>Whether <paramref name="name"/> is an alias over <paramref name="type"/>, so it has some of its values.</summary>
        private static bool Unwraps(DocsEvidence evidence, string module, string name, string type)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (seen.Add(name) && evidence.Reach([name], module).FirstOrDefault(owner => owner.Name == name && owner.BaseType is not null) is { } alias)
            {
                if (alias.BaseType == type) return true;
                (name, module) = (alias.BaseType!, alias.Module);
            }
            return false;
        }

        // ---- A type or a function that accepts other values than before.

        private void Values(Owner old, Owner now)
        {
            var checks = Checks(old, now);
            var added = Difference(now.Checks, checks);
            var removed = Difference(checks, now.Checks);
            var details = new List<string>();
            details.AddRange(added.Select(check => $"New check: {check}"));
            details.AddRange(removed.Select(check => $"Gone: check {check}"));
            var comparable = old.BaseType == now.BaseType;
            if (!comparable) details.Add($"The base type was {old.BaseType}, and is now {now.BaseType}.");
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

            var affected = _laws.Where(pair => pair.Before.Standing is not Standing.Variants.Open && (old.Kind == "function"
                ? pair.After.NarrowedBy is { } calls && calls.Contains(old.FullName) && pair.Before.NarrowedBy?.Contains(old.FullName) != false
                : before.Reach(pair.Before.Bindings.Select(binding => binding.Type ?? string.Join(" ", pair.Before.Owner.Parameters.Select(parameter => parameter.Type))), pair.Before.Owner.Module).Contains(old))).ToList();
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
                _ => "accepts other values",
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
                var same = old.Owner.Rule == now.Owner.Rule && old.Owner.Checks.SequenceEqual(now.Owner.Checks) && old.Outcomes.Count == now.Outcomes.Count;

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
