using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trulic.Cli.ComparePolicy;
using Trulic.Compiler.Docs;

namespace Trulic.Cli.Compare;

/// <summary>A <c>docs.json</c> that the command cannot compare.</summary>
internal sealed class UnusableDocsException(string message) : Exception(message);

/// <summary>What one build established, read from its <c>docs.json</c>. An earlier Trulic can have written the file, so each
/// part that a version may lack is optional here.</summary>
internal sealed partial class DocsEvidence
{
    /// <summary>A place on a page and in the source.</summary>
    internal sealed record Place(string Module, string Anchor, string DeclarationAnchor, string? SourceFile, int? Line);

    /// <summary>One example, or one assertion of a law.</summary>
    /// <param name="Arguments">The inputs of an example, or the left side of a law.</param>
    /// <param name="Context">What else fixes the inputs of an example: its start state, and the steps before it.</param>
    /// <param name="Expected">What the claim says about them.</param>
    internal sealed record Claim(Owner Owner, bool IsLaw, string Name, IReadOnlyList<(string Name, string Value)> Arguments, string Context,
        string Expected, string Text, string ExpectedText, Standing Standing, string Result, string? Reason, Place Place)
    {
        public IReadOnlyList<(string Name, string? Type)> Bindings { get; init; } = [];
        public IReadOnlyList<string> Conditions { get; init; } = [];
        /// <summary>The calls that must return for the law to apply. Null when the file does not say.</summary>
        public IReadOnlyList<string>? NarrowedBy { get; init; }
        /// <summary>The declarations that the types of a law, its condition, the inputs and the expectation name.</summary>
        public IReadOnlyList<string> BindingUses { get; init; } = [];
        public IReadOnlyList<string> WhereUses { get; init; } = [];
        public IReadOnlyList<string> InputUses { get; init; } = [];
        /// <summary>The names in the types and the texts of the inputs that hold no binding, such as <c>20</c> in <c>(20, n)</c>, when no
        /// other input has them.</summary>
        public IReadOnlySet<string> FixedNames { get; init; } = new HashSet<string>();
        public IReadOnlyList<string> ExpectedUses { get; init; } = [];
        /// <summary>The parts of the outcome that the claim fixes: <see cref="WholeResult"/>, each field that it names, the
        /// rejection or the events, and each of their fields. A bound such as <c>&lt; 5</c> fixes none.</summary>
        public IReadOnlyList<string> Fixes { get; init; } = [];
        /// <summary>Whether the claim is about the result for stated inputs. A law can also be one condition.</summary>
        public bool HasSubject { get; init; }
        public string? Where { get; init; }
        public string? Assumptions { get; init; }

        public bool IsProtected => Arguments.Select(argument => argument.Value).Append(Expected).Append(Context).Append(Where ?? "")
            .Any(text => text.Contains(RedactedValue, StringComparison.Ordinal) || text.Contains(RedactedPart, StringComparison.Ordinal));

        /// <summary>The inputs, under the parameter names of the other build.</summary>
        public string Subject(IReadOnlyDictionary<string, string> renamed) => Arguments.Count == 0 && Context.Length == 0 ? ""
            : string.Join(",", Arguments.Select(argument => (Name: Renamed(argument.Name, renamed), argument.Value)).OrderBy(argument => argument.Name, StringComparer.Ordinal)
                .Select(argument => $"{argument.Name}={argument.Value}")) + Context;

        public string Title => Name.Length == 0 ? Text : IsLaw
            ? $"\"{Name}\"{(Bindings.Count == 0 ? "" : $" forall ({string.Join(", ", Bindings.Select(b => b.Type is null ? b.Name : $"{b.Name}: {b.Type}"))})")}"
                + (Where is null ? "" : $" where {Where}") + $": {Text}"
            : $"\"{Name}\": {Text}";

        private static string Renamed(string path, IReadOnlyDictionary<string, string> renamed)
        {
            var end = path.IndexOfAny(['.', '[']);
            var name = end < 0 ? path : path[..end];
            return renamed.TryGetValue(name, out var other) ? other + path[name.Length..] : path;
        }
    }

    internal sealed record Outcome(string Obligation, bool IsOwed, int? Line)
    {
        public bool LacksExample => IsOwed && Obligation != nameof(DocCoverageKind.ByExample);
    }

    internal sealed record Variant(string Edit, VariantStanding Standing, string Verdict, string? Cause);

    /// <summary>A declaration that holds claims, rules or checks.</summary>
    internal sealed class Owner(string module, string name, string kind, Place place)
    {
        public string Module { get; } = module;
        public string Name { get; } = name;
        public string Kind { get; } = kind;
        public Place Place { get; } = place;
        public string FullName => $"{Module}.{Name}";
        /// <summary>The rule without positions, documentation and evidence.</summary>
        public string Rule { get; set; } = "";
        /// <summary>The parts of a <c>transitions</c> block beside its transitions.</summary>
        public string Block { get; set; } = "";
        /// <summary>What the file shows of the fields, the cases and the checks.</summary>
        public string Shown { get; set; } = "";
        /// <summary>Whether the rule itself has a <c>reject</c>.</summary>
        public bool HasReject { get; set; }
        /// <summary>Whether the file leaves the rule out.</summary>
        public bool IsHidden { get; set; }
        /// <summary>Whether a call can reject instead of return.</summary>
        public bool Rejects { get; set; }
        /// <summary>The names in the <c>rejects</c> clause of a function.</summary>
        public HashSet<string> Rejections { get; } = new(StringComparer.Ordinal);
        public List<(string Name, string Type)> Parameters { get; } = [];
        public List<Claim> Claims { get; } = [];
        public List<string> Checks { get; } = [];
        /// <summary>The declarations that the conditions of the checks name.</summary>
        public List<string> CheckUses { get; } = [];
        /// <summary>The type below an alias.</summary>
        public string? BaseType { get; set; }
        /// <summary>The fields of a record, or the cases of a union, each with its type.</summary>
        public Dictionary<string, string> Members { get; } = new(StringComparer.Ordinal);
        /// <summary>The results of the claims that the file only counts, or null when it shows the claims.</summary>
        public List<(bool IsLaw, Standing Standing, string Result)>? Protected { get; set; }
        public List<(string Kind, string Subject, string? Reason)> Assumptions { get; } = [];
    }

    /// <summary>The own code of a declaration, a transition or a named example, and the declarations that it names.</summary>
    /// <param name="Local">The name below its module.</param>
    /// <param name="Digest">Null when the code holds a protected value.</param>
    /// <param name="Signature">The types of its parameters and of its result.</param>
    internal sealed record Code(string Name, string Local, IReadOnlyList<string> Kinds, string? Digest, IReadOnlyList<string> Uses, IReadOnlyList<string> Signature)
    {
        public bool IsType { get; } = Kinds.All(TypeKinds.Contains);
        /// <summary>Whether it is one value, which a check of its type cannot change.</summary>
        public bool IsValue { get; } = Kinds.All(kind => kind is "const" or "example");
    }

    /// <summary>The outcomes and the mutations of one rule.</summary>
    internal sealed record Measured(string Target, Owner? Owner, IReadOnlyList<Outcome> Outcomes, IReadOnlyDictionary<string, Variant>? Variants);

    internal static readonly string[] TypeKinds = ["alias", "enum", "union", "error", "shape", "entity", "trait"];

    private const string RedactedValue = "kind:\"redacted\"";
    private const string RedactedPart = "[redacted]";
    internal const string WholeResult = "result";

    /// <summary>The first format that states the settings, the release, the code of each declaration and what each claim uses.
    /// An earlier one gives 1.0.0.0 for each release.</summary>
    private static readonly Version StatesBuild = new(0, 74);

    private static readonly HashSet<string> Unstated = new(StringComparer.Ordinal)
    {
        "type", "inferred", "inputTypes", "taken", "checks", "example", "firstRow", "verificationDefault", "docs", "because", "reason",
        "line", "column", "row", "anchor", "fulfills", "references", "outcome", "thenOutcome", "elseOutcome", "test", "transitionBecause",
        "uses", "inputUses", "expectedUses", "bindingUses", "whereUses",
        "examples", "explored", "exploredRejection", "explorationFailed", "failureSteps",
    };

    /// <summary>The parts of a type that are not its fields, its cases or its checks.</summary>
    private static readonly HashSet<string> Beside = new(StringComparer.Ordinal)
    {
        "visibility", "tags", "examples", "transitionGraph", "transitionCoverage", "lifecycle", "verifications", "stringForm", "generated",
    };

    private static readonly string[] BlockParts = ["init", "initState", "handles", "capabilities", "decorates"];

    /// <summary>The parts that hold source.</summary>
    private static readonly HashSet<string> Sources = new(StringComparer.Ordinal) { "text", "when", "condition", "expression", "pattern", "rejects" };

    public required string File { get; init; }
    public required string Source { get; init; }
    /// <summary>The digests of the C# files behind <c>impl</c> clauses.</summary>
    public required string Implementations { get; init; }
    /// <summary>Whether the format states the code of each declaration and what each claim uses.</summary>
    public required bool StatesCode { get; init; }
    /// <summary>The release that wrote the file, or null when the file does not state it.</summary>
    public required string? Toolchain { get; init; }
    public required string NumericModel { get; init; }
    /// <summary>The settings that differ from the default, or null when the file does not state them.</summary>
    public required IReadOnlyDictionary<string, string>? Settings { get; init; }
    public Dictionary<(string Kind, string Name), Owner> Owners { get; } = [];
    public Dictionary<string, Measured> Rules { get; } = new(StringComparer.Ordinal);

    /// <summary>The code of each declaration by its qualified name. A type and a function can share one.</summary>
    public required IReadOnlyDictionary<string, Code> Declarations { get; init; }

    public Owner? TypeOwner(string name) => TypeKinds.Select(kind => Owners.GetValueOrDefault((kind, name))).FirstOrDefault(owner => owner is not null);

    internal static DocsEvidence Read(string file, JsonElement validated) => new Reader(file, validated).Read();

    public static DocsEvidence Read(string file)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UnusableDocsException(e.Message);
        }
        catch (JsonException)
        {
            throw new UnusableDocsException("The file is not JSON.");
        }
        using (document)
            return new Reader(file, document.RootElement).Read();
    }

    /// <summary>The text with other names for the values that it reads.</summary>
    internal static string Rename(string text, IReadOnlyDictionary<string, string> names) =>
        Words().Replace(text, word => names.GetValueOrDefault(word.Value, word.Value));

    private static IEnumerable<string> NamesIn(string text) => Words().Matches(text).Select(word => word.Value);

    [GeneratedRegex("""
        "(?:[^"\\]|\\.)*"|\b[A-Za-z_]\w*
        """)]
    private static partial Regex Words();

    [GeneratedRegex(@"\s(?:\?|[=!<>]=|[-<>+*/%]|&&|\|\|)\s")]
    private static partial Regex Operators();

    private sealed class Reader(string file, JsonElement root)
    {
        private readonly List<Owner> _owners = [];
        private readonly Dictionary<(string Module, string Kind, string Name), string> _anchors = [];
        private string? _sourceFile;

        public DocsEvidence Read()
        {
            if (root.ValueKind != JsonValueKind.Object || Text(root, "version") is not { } stated || !Version.TryParse(stated, out var version)
                || Get(root, "modules") is not { ValueKind: JsonValueKind.Array } modules)
                throw new UnusableDocsException("The file is not a docs.json of Trulic.");
            if (version > Version.Parse(DocSystem.ArtifactVersion))
                throw new UnusableDocsException($"A later Trulic wrote the file: it has the format {stated}, and this Trulic reads formats up to {DocSystem.ArtifactVersion}.");
            if (Get(root, "build") is { } build && Text(build, "outcome") == "failed")
                throw new UnusableDocsException("The build that wrote the file failed" + string.Concat(Items(build, "reasons").Select((reason, i) => $"{(i == 0 ? ": " : "; ")}{reason.GetString()}")) + ".");
            if (Get(root, "revision") is not { } revision || Text(revision, "sourceDigest") is not { } source)
                throw new UnusableDocsException("The file does not name its source revision.");
            if (modules.GetArrayLength() == 0 || Text(revision, "evidenceRevision") is not { } verified)
                throw new UnusableDocsException("The file has no evidence, because the build that wrote it ran no claims.");
            if (verified != source || Is(revision, "staleEvidence"))
                throw new UnusableDocsException("The evidence in the file belongs to another source revision.");

            foreach (var module in modules.EnumerateArray())
                Module(module);

            var evidence = new DocsEvidence
            {
                File = file,
                Source = source,
                Implementations = string.Join(",", new[] { revision }.Concat(Items(revision, "projects")).Select(project => $"{Text(project, "project")}={Text(project, "implDigest")}")),
                StatesCode = version >= StatesBuild,
                Declarations = Items(root, "code").Select(code => (Name: Text(code, "name")!, Kind: Text(code, "kind")!, Element: code)).GroupBy(code => code.Name, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => new Code(group.Key, Local(group.Key, group.First().Kind), [.. group.Select(code => code.Kind)],
                        group.Any(code => Text(code.Element, "digest") is null) ? null : string.Join(",", group.Select(code => Text(code.Element, "digest"))),
                        [.. group.SelectMany(code => Strings(code.Element, "uses"))], [.. group.SelectMany(code => Strings(code.Element, "signature"))]), StringComparer.Ordinal),
                Toolchain = version < StatesBuild ? null : Text(revision, "toolchain"),
                NumericModel = Text(root, "numericModel") ?? "unknown",
                Settings = version < StatesBuild ? null : Items(revision, "settings").ToDictionary(
                    setting => (Text(setting, "project") is { } project ? project + ": " : "") + Text(setting, "name"), setting => Text(setting, "value") ?? "", StringComparer.Ordinal),
            };
            foreach (var owner in _owners)
                evidence.Owners.TryAdd((owner.Kind, owner.FullName), owner);
            foreach (var measured in modules.EnumerateArray().SelectMany(module => Items(module, "outcomeOwners")).Select(Rule))
                evidence.Rules.TryAdd(measured.Target, measured);
            return evidence;
        }

        private void Module(JsonElement module)
        {
            var name = Text(module, "name")!;
            _sourceFile = Text(module, "sourceFile");
            foreach (var links in Items(module, "declarationLinks"))
                if (Get(links, "target") is { } target)
                    _anchors[(name, Text(target, "kind") ?? "", Text(target, "name") ?? "")] = Text(target, "anchor") ?? "";

            var trust = Items(module, "trust").ToList();
            foreach (var constant in Items(module, "constants"))
            {
                var owner = Add(name, constant, "const");
                owner.Rule = Canonical(Get(constant, "value") ?? Get(constant, "definition"));
            }
            foreach (var function in Items(module, "functions"))
            {
                var owner = Add(name, function, "function");
                owner.Rule = Canonical(Get(function, "rule"));
                owner.HasReject = Texts(Get(function, "rule")).Any(text => Words().Matches(text).Any(word => word.Value == "reject"));
                owner.Rejections.UnionWith(Words().Matches(Text(function, "rejects") ?? "").Select(word => word.Value));
                owner.Rejects = owner.Rejections.Count != 0;
                owner.IsHidden = Get(function, "rule") is null && Get(function, "protected") is null && Text(function, "kind") != "extern";
                owner.Parameters.AddRange(Items(function, "params").Select(p => (Text(p, "name")!, Text(p, "type")!)));
                Checks(owner, function);
                if (Get(function, "protected") is { } counts)
                    owner.Protected = [.. new[] { (IsLaw: false, List: "examples"), (IsLaw: true, List: "forallClaims") }.SelectMany(kind =>
                        Items(counts, kind.List).SelectMany(entry => Enumerable.Repeat(Of(Get(entry, "result")!.Value), entry.GetProperty("count").GetInt32()))
                            .Select(result => (kind.IsLaw, result.Standing, result.Label)))];
                Claims(owner, function, "functions", trust);
            }
            foreach (var alias in Items(module, "types"))
            {
                var owner = Add(name, alias, "alias");
                owner.BaseType = Text(alias, "baseType");
                Checks(owner, alias);
                Claims(owner, alias, "types", trust);
            }
            foreach (var (kind, section) in new[] { ("union", "unions"), ("shape", "shapes"), ("entity", "entities"), ("error", "errors"), ("trait", "traits") })
                foreach (var type in Items(module, section))
                {
                    var owner = Add(name, type, kind);
                    foreach (var field in Items(type, "fields"))
                        owner.Members[Text(field, "name")!] = Text(field, "type")!;
                    foreach (var variant in Items(type, "variants"))
                        owner.Members[Text(variant, "name")!] = string.Join(", ", Items(variant, "fields").Select(field => $"{Text(field, "name")}: {Text(field, "type")}"));
                    Checks(owner, type);
                    foreach (var example in Items(type, "examples"))
                    {
                        _owners.Add(new Owner(name, $"{owner.Name}.{Text(example, "name")}", "example", owner.Place) { Rule = Canonical(Get(example, "assignments")) });
                    }
                    if (Get(type, "transitionGraph") is not { ValueKind: JsonValueKind.Object } graph) continue;
                    owner.Rule = string.Concat(graph.EnumerateObject().Where(part => part.Name is not ("verifications" or "forallClaims" or "never" or "rationale" or "decoratedBy"))
                        .OrderBy(part => part.Name, StringComparer.Ordinal).Select(part => part.Name + Canonical(part.Value)));
                    owner.Block = string.Concat(BlockParts.Select(part => part + Canonical(Get(graph, part))));
                    foreach (var arrows in Items(graph, "transitions").Concat(Items(graph, "commands")).GroupBy(arrow => Text(arrow, "name")!.Split('(', '@')[0], StringComparer.Ordinal))
                    {
                        var transition = new Owner(name, $"{owner.Name}.{arrows.Key}", "transition", owner.Place)
                        {
                            Rejects = true,
                            Rule = string.Concat(arrows.Select(arrow => Canonical(arrow))) + Canonical(Get(graph, "otherwise")),
                        };
                        foreach (var arrow in arrows)
                            Checks(transition, arrow);
                        _owners.Add(transition);
                    }
                    Claims(owner, graph, section, trust);
                    foreach (var never in Items(graph, "never"))
                    {
                        var text = Canonical(never);
                        var shown = $"never {string.Join(" | ", Items(never, "from").Select(from => from.ToString()))} => {Text(never, "to")}" + (Is(never, "ever") ? " ever" : "");
                        owner.Claims.Add(new(owner, IsLaw: true, "", [], "", text, shown, shown, Standing.Proven, "holds", null, owner.Place));
                    }
                }
            foreach (var shared in Items(module, "enums"))
            {
                var owner = Add(name, shared, "enum");
                foreach (var member in Items(shared, "members"))
                    owner.Members[member.ValueKind == JsonValueKind.String ? member.GetString()! : Text(member, "name")!] = "";
            }
        }

        private Owner Add(string module, JsonElement declaration, string kind)
        {
            var name = Text(declaration, "name")!;
            var anchor = _anchors.GetValueOrDefault((module, kind, name), "");
            var owner = new Owner(module, name, kind, new(module, anchor, anchor, _sourceFile, null));
            if (TypeKinds.Contains(kind))
                owner.Shown = string.Concat(declaration.EnumerateObject().Where(part => !Beside.Contains(part.Name) && !Unstated.Contains(part.Name)).Select(part => part.Name + Canonical(part.Value)));
            _owners.Add(owner);
            return owner;
        }

        private static void Checks(Owner owner, JsonElement declaration)
        {
            foreach (var check in Items(declaration, "checks"))
            {
                owner.Checks.Add(Text(check, "condition") ?? Canonical(Get(check, "condition")));
                owner.CheckUses.AddRange(Strings(check, "uses"));
                owner.Shown += $" check {owner.Checks[^1]} rejects {Text(check, "rejects")}";
            }
        }

        /// <summary>The name below the module, such as <c>Order.Pay</c> of <c>Shop.Orders.Order.Pay</c>.</summary>
        private static string Local(string name, string kind)
        {
            var at = name.LastIndexOf('.');
            return name[((kind is "transition" or "transitions" or "example" ? name.LastIndexOf('.', at - 1) : at) + 1)..];
        }

        private static void Claims(Owner owner, JsonElement host, string section, List<JsonElement> trust)
        {
            foreach (var entry in trust.Where(entry => Text(entry, "declaration") == owner.Name && Text(entry, "kind") is "externReached" or "contextualDefault"))
                owner.Assumptions.Add((Text(entry, "kind")!, Text(entry, "subject") ?? "", Text(entry, "reason")));

            foreach (var (block, index) in Items(host, "verifications").Select((block, i) => (block, i)))
            {
                var history = "";
                var earlier = new List<string>();
                foreach (var (row, at) in Items(block, "assertions").Select((row, i) => (row, i)))
                {
                    // A later step of a history starts where the steps before it end.
                    if (Get(row, "history") is not { } steps || Get(steps, "step") is not { } step || step.GetInt32() == 1) history = "";
                    var stated = Assertion(owner, row);
                    var example = Get(row, "example");
                    var (standing, label) = Of((example is { } ran ? Get(ran, "result") : null) ?? Get(block, "result")!.Value);
                    if (history.Length == 0) earlier.Clear();
                    owner.Claims.Add(stated with
                    {
                        Name = Text(block, "name") ?? "", Context = stated.Context + history, InputUses = [.. earlier, .. stated.InputUses], Standing = standing, Result = label,
                        Place = owner.Place with { Anchor = $"/{section}/{owner.Name}/verify/{index + 1}/row/{at + 1}", Line = example is { } where ? Number(where, "line") : null },
                    });
                    history += $";{string.Join(",", stated.Arguments.Select(argument => $"{argument.Name}={argument.Value}"))}{stated.Context}";
                    earlier.AddRange(stated.InputUses);
                }
            }

            foreach (var (law, index) in Items(host, "forallClaims").Select((law, i) => (law, i)))
            {
                var name = Text(law, "name") ?? "";
                var result = Get(law, "result")!.Value;
                var (standing, label) = Of(result);
                var reason = trust.Where(entry => Text(entry, "declaration") == owner.Name && Text(entry, "subject") == name && Text(entry, "kind") is "sampled" or "refused")
                    .Select(entry => Text(entry, "reason")).FirstOrDefault();
                foreach (var (row, at) in Items(law, "assertions").Select((row, i) => (row, i)))
                {
                    var inferred = Items(row, "inferred").GroupBy(value => Text(value, "value") ?? "", StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => Text(group.First(), "type"), StringComparer.Ordinal);
                    var stated = Assertion(owner, row);
                    var names = Items(law, "bindings").Select(binding => Text(binding, "name")!).ToHashSet(StringComparer.Ordinal);
                    var inputs = Items(row, "inputs").Zip(stated.Arguments, (input, argument) => NamesIn($"{Shown(Get(input, "value")!.Value)} "
                        + owner.Parameters.Where(parameter => parameter.Name == argument.Name).Select(parameter => parameter.Type).FirstOrDefault()).ToList()).ToLookup(names.Overlaps);
                    owner.Claims.Add(stated with
                    {
                        FixedNames = inputs[false].SelectMany(input => input).Except(inputs[true].SelectMany(input => input)).ToHashSet(StringComparer.Ordinal),
                        IsLaw = true, Name = name, Standing = standing, Result = label, Reason = reason,
                        Place = owner.Place with { Anchor = $"/{section}/{owner.Name}/forall/{index + 1}", Line = Number(law, "line") },
                        Bindings = [.. Items(law, "bindings").Select(binding => Text(binding, "name")!).Zip(Items(law, "bindings"), (binding, written) => (binding,
                            Text(written, "type") ?? inferred.GetValueOrDefault(binding)
                                ?? owner.Parameters.Where(parameter => parameter.Name == binding).Select(parameter => parameter.Type).FirstOrDefault()))],
                        BindingUses = Strings(law, "bindingUses"),
                        Where = Text(law, "where"),
                        WhereUses = Strings(law, "whereUses"),
                        Conditions = Conjuncts(Text(law, "where")),
                        NarrowedBy = Get(law, "narrowedBy") is null ? null
                            : [.. Items(law, "narrowedBy").Where(call => Number(call, "row") == at + 1).Select(call => Text(call, "target")!).Distinct().Order(StringComparer.Ordinal)],
                        Assumptions = Text(result, "assumptions"),
                    });
                }
            }
        }

        private Measured Rule(JsonElement measured)
        {
            var target = Text(measured, "target")!;
            var owner = _owners.Find(each => each.FullName == Text(measured, "declaration"));
            if (Get(measured, "evidence") is not { } evidence)
                return new(target, owner, [], null);
            var outcomes = Items(evidence, "outcomes").Select(outcome => (Id: Get(outcome, "id"), Outcome: outcome))
                .OrderBy(each => Place(each.Id, "line")).ThenBy(each => Place(each.Id, "column")).ThenBy(each => Place(each.Id, "ordinal"))
                .ThenBy(each => each.Id is { } id ? Text(id, "kind") : "", StringComparer.Ordinal)
                .Select(each => new Outcome(Text(each.Outcome, "obligation") ?? Text(each.Outcome, "evidence")!, Is(each.Outcome, "requiresEvidence"), Place(each.Id, "line")))
                .ToList();
            return new(target, owner, outcomes, Get(evidence, "variants") is not { ValueKind: JsonValueKind.Array } variants ? null
                : variants.EnumerateArray().GroupBy(variant => $"{Text(variant, "subject")} {Text(variant, "op")} {Text(variant, "edit")} {Number(variant, "occurrence")}", StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => new Variant(Text(group.First(), "edit")!, OfVariant(Text(group.First(), "verdict")!),
                        Text(group.First(), "verdict")!, Text(group.First(), "cause")), StringComparer.Ordinal));

            static int? Place(JsonElement? id, string name) => id is { } place ? Number(place, name) : null;
        }

        /// <summary>What a row states, without its name and its result.</summary>
        private static Claim Assertion(Owner owner, JsonElement row)
        {
            var inputs = Items(row, "inputs").Select((input, i) => (
                Path: Text(input, "path"),
                Name: Text(input, "path") ?? (owner.Kind == "function" && i < owner.Parameters.Count ? owner.Parameters[i].Name : i.ToString(CultureInfo.InvariantCulture)),
                Value: Get(input, "value")!.Value)).ToList();
            var expected = Get(row, "expected")!.Value;
            var kind = Text(expected, "kind");
            var flow = Get(row, "flow");
            var delivered = flow is { } after ? after.EnumerateObject().Where(part => part.Name is not ("given" or "trace")).ToList() : [];
            var given = flow is { } started ? Get(started, "given") : null;
            var query = Get(row, "history") is { } step && Text(step, "kind") == "query" ? Text(step, "name") : null;
            var shown = string.Join(", ", inputs.Select(input => (input.Path is null ? "" : input.Path + ": ") + Shown(input.Value)));
            var left = Text(row, "from") is { } from ? $"{from} -> {shown}" : owner.Kind == "function" || query is not null ? $"{query}({shown})" : shown;
            var right = Expectation(expected);
            var states = Canonical(expected) + string.Concat(delivered.Select(part => part.Name + Canonical(part.Value)));
            List<string> fixes = [.. kind switch
            {
                "compares" => Text(expected, "op") == "==" ? [WholeResult] : [],
                "rejects" => Payload(row, "rejection", [Shown(Get(expected, "value")!.Value)]),
                "matches" => Items(expected, "items").Select(item => Text(item, "kind") == "field" ? Text(item, "path")! : Canonical(item)),
                _ => Array.Empty<string>(),
            }, .. delivered.Select(part => part.Name), .. Payload(row, "events", [.. Items(expected, "emits").Select(emitted => emitted.ToString())])];
            var stated = new Claim(owner, false, "", [], "", states, right, right, Standing.Open, "", null, owner.Place)
            {
                InputUses = Strings(row, "inputUses"), ExpectedUses = Strings(row, "expectedUses"),
            };
            return kind == "law" ? stated : stated with
            {
                Arguments = [.. inputs.Select(input => (input.Name, Canonical(input.Value)))],
                Context = query + Canonical(Get(row, "from")) + Canonical(Get(row, "capabilities")) + Canonical(given), Text = $"{left} {right}", HasSubject = true, Fixes = fixes,
            };
        }

        /// <summary>What a row fixes of a rejection or of the events: each case, and each field of it that the row compares. Two
        /// events of one case count apart.</summary>
        private static IEnumerable<string> Payload(JsonElement row, string part, IReadOnlyList<string> cases)
        {
            if (cases.Count == 0) return [];
            var names = cases.Select(text => Words().Matches(text.Split('(', '{')[0]).LastOrDefault()?.Value ?? text).ToList();
            var heads = names.Select((name, i) => $"{name}#{names.Take(i).Count(other => other == name)}").ToList();
            var fields = Items(row, "checks").Where(check => Text(check, "by") is "value" or "identity").Select(check => Text(check, "path")!)
                .Where(path => path.StartsWith(part, StringComparison.Ordinal)).Select(path =>
                {
                    var index = path.IndexOf(']', StringComparison.Ordinal) is > 0 and var end ? int.Parse(path[(part.Length + 1)..end], CultureInfo.InvariantCulture) : 0;
                    return $"{part}:{heads[index]}{(path.IndexOf('.', StringComparison.Ordinal) is >= 0 and var at ? path[at..] : ".*")}";
                });
            return [part, .. heads.Select(head => $"{part}:{head}"), .. fields];
        }

        private static IEnumerable<string> Texts(JsonElement? element) => element switch
        {
            { ValueKind: JsonValueKind.Object } value => value.EnumerateObject().SelectMany(part =>
                part.Value.ValueKind == JsonValueKind.String ? Sources.Contains(part.Name) ? [part.Value.GetString()!] : [] : Texts(part.Value)),
            { ValueKind: JsonValueKind.Array } value => value.EnumerateArray().SelectMany(item => Texts(item)),
            _ => [],
        };

        private static string Expectation(JsonElement expected) => Text(expected, "kind") switch
        {
            "compares" => $"{Text(expected, "op")} {Operand(Shown(Get(expected, "value")!.Value))}" + Emits(expected),
            "matches" => "is { " + string.Join(", ", Items(expected, "items").Select(item => Text(item, "kind") == "field"
                ? $"{Text(item, "path")}: {Shown(Get(item, "value")!.Value)}" : Shown(Get(item, "condition")!.Value))) + " }" + Emits(expected),
            "rejects" => $"rejects {Shown(Get(expected, "value")!.Value)}",
            "neverRejects" => "never rejects",
            "law" => Shown(Get(expected, "condition")!.Value),
            _ => Canonical(expected),
        };

        private static string Emits(JsonElement expected) =>
            Get(expected, "emits") is { ValueKind: JsonValueKind.Array } emits ? $" emits [{string.Join(", ", emits.EnumerateArray().Select(each => each.ToString()))}]" : "";

        private static string Operand(string value) => Operators().IsMatch(value) ? $"({value})" : value;

        private static string Shown(JsonElement value) => Text(value, "kind") == "redacted" ? "[protected]" : Text(value, "text") ?? "";

        /// <summary>The content of an element, without types, positions, documentation and results.</summary>
        private static string Canonical(JsonElement? element) => element switch
        {
            null => "",
            { ValueKind: JsonValueKind.Object } value => "{" + string.Join(",", value.EnumerateObject()
                .Where(part => part.Value.ValueKind is not JsonValueKind.Null && !Unstated.Contains(part.Name))
                .OrderBy(part => part.Name, StringComparer.Ordinal).Select(part => $"{part.Name}:{Canonical(part.Value)}")) + "}",
            { ValueKind: JsonValueKind.Array } value => "[" + string.Join(",", value.EnumerateArray().Select(item => Canonical(item))) + "]",
            // Two versions can escape the same text in different ways.
            { ValueKind: JsonValueKind.String } value => JsonSerializer.Serialize(value.GetString()),
            { } value => value.GetRawText(),
        };

        /// <summary>The conditions that a filter joins with <c>&amp;&amp;</c>. A filter that has another operator of less
        /// strength is one condition.</summary>
        private static IReadOnlyList<string> Conjuncts(string? where)
        {
            if (where is null) return [];
            var parts = new List<string>();
            var (depth, start, quoted) = (0, 0, false);
            for (var i = 0; i < where.Length; i++)
            {
                var next = i + 1 < where.Length ? where[i + 1] : ' ';
                if (quoted && where[i] == '\\') i++;
                else if (where[i] == '"') quoted = !quoted;
                else if (quoted) continue;
                else if (where[i] is '(' or '[' or '{') depth++;
                else if (where[i] is ')' or ']' or '}') depth--;
                else if (depth == 0 && ((where[i], next) is ('|', '|') || where[i] == '?')) return [where];
                else if (depth == 0 && (where[i], next) is ('&', '&'))
                {
                    parts.Add(where[start..i].Trim());
                    start = i + 2;
                    i++;
                }
            }
            return [.. parts, where[start..].Trim()];
        }

        private static JsonElement? Get(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

        private static List<string> Strings(JsonElement element, string name) => [.. Items(element, name).Select(item => item.GetString()!)];

        private static string? Text(JsonElement element, string name) => Get(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

        private static int? Number(JsonElement element, string name) => Get(element, name) is { ValueKind: JsonValueKind.Number } value ? value.GetInt32() : null;

        private static bool Is(JsonElement element, string name) => Get(element, name) is { ValueKind: JsonValueKind.True };

        private static JsonElement.ArrayEnumerator Items(JsonElement element, string name) =>
            Get(element, name) is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : default;

        private static (Standing Standing, string Label) Of(JsonElement result) => Text(result, "kind") switch
        {
            "verified" => (Standing.Checked, "verified"),
            "proven" => (Standing.Proven, "proven"),
            "sampled" when Number(result, "cases") is { } cases => (Standing.Sampled(cases), $"sampled on {cases} inputs"),
            "notRun" => (Standing.Open, "not run"),
            "noResult" => (Standing.Open, "without a result"),
            var kind => (Standing.Open, kind ?? "unknown"),
        };

        // `EquivalentSampled` is a verdict of earlier versions.
        private static VariantStanding OfVariant(string verdict) => verdict switch
        {
            nameof(DocMutationVerdict.EquivalentProved) or nameof(DocMutationVerdict.EquivalentByExhaustion) => VariantStanding.Equivalent,
            "EquivalentSampled" => VariantStanding.SampledCredit,
            _ when verdict.StartsWith("Distinguished", StringComparison.Ordinal) => VariantStanding.Caught,
            _ => VariantStanding.Unresolved,
        };
    }
}
