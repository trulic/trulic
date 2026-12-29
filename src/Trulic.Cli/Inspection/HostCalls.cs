using Mono.Cecil;
using Mono.Cecil.Cil;
using Trulic.Cli.Commands;
using Trulic.Cli.InspectionPolicy;
using Trulic.Cli.Packages;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Runtime.Internal;

namespace Trulic.Cli.Inspection;

internal sealed record AssemblyInput(string Name, string Sha256, BuildStamp? Stamp);
internal sealed record SearchScope(AssemblyInput[] Assemblies, string[] Roots, string[] Unknown);
internal sealed record HostScope(string ApplicationRevision, SearchScope Production, SearchScope? Tests)
{
    public const string Limit = "Possible calls in the selected assemblies only. A path does not show what ran. Other consumers can call a library.";
    public string Scope { get; } = Limit;
}
internal sealed record CallPath(string Status, string[]? Call, string[]? Check, string? Reason);
internal sealed record RulePaths(CallPath Production, CallPath? Tests);

/// <summary>Reads IL only from the selected files. Cecil's default resolver would also search the machine.</summary>
internal sealed class HostCalls : IDisposable
{
    private sealed record Image(AssemblyDefinition Assembly, AssemblyInput Input, bool Test);
    private sealed record Rule(Target Target, BuildStamp? Stamp, bool Question);
    private sealed record Step(MethodDefinition Method, Step? Previous)
    {
        public string[] Path()
        {
            var names = new List<string>();
            for (Step? step = this; step is not null; step = step.Previous)
                names.Add(Label(step.Method));
            names.Reverse();
            return [.. names];
        }
    }

    private readonly Dictionary<string, Image> _images = new(StringComparer.Ordinal);
    private readonly Dictionary<MethodDefinition, Rule> _rules = [];
    private readonly Dictionary<Target, HashSet<Image>> _implementations = [];

    public void Dispose()
    {
        foreach (var image in _images.Values) image.Assembly.Dispose();
    }

    private Image Add(string path, bool test)
    {
        var bytes = File.ReadAllBytes(Path.GetFullPath(path, CommandInput.StartDirectory));
        AssemblyDefinition assembly;
        try { assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(bytes)); }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException("Expected a managed assembly.", ex);
        }
        var image = new Image(assembly, new(assembly.Name.FullName, Digest.Of(bytes), PackageFile.StampOf(bytes)), test);
        if (!_images.TryAdd(image.Input.Name, image))
        {
            assembly.Dispose();
            throw new InvalidDataException("Select each assembly identity only once.");
        }
        foreach (var method in Methods(image))
        {
            foreach (var attribute in method.CustomAttributes)
            {
                if (attribute.AttributeType.FullName != typeof(TrulicRuleAttribute).FullName ||
                    attribute.AttributeType.Scope.Name != typeof(TrulicRuleAttribute).Assembly.GetName().Name) continue;
                var args = attribute.ConstructorArguments;
                if (args.Count != 4 || args[0].Value is not string module || args[2].Value is not string key ||
                    args[3].Value is not bool question) throw new InvalidDataException("Invalid Trulic rule metadata.");
                var owner = (string?)args[1].Value;
                var target = new Target(module, owner is null ? "function" : "transition", owner, key);
                if (!_rules.TryAdd(method, new(target, image.Input.Stamp, question))) throw new InvalidDataException("Duplicate Trulic rule metadata.");
                if (!_implementations.TryGetValue(target, out var images)) _implementations.Add(target, images = []);
                images.Add(image);
            }
        }
        return image;
    }

    private static IEnumerable<MethodDefinition> Methods(Image image) =>
        image.Assembly.MainModule.GetTypes().SelectMany(t => t.Methods);

    private static string Name(MethodDefinition method) => $"{method.DeclaringType.FullName}.{method.Name}";
    private static string Signature(MethodDefinition method) =>
        $"{Name(method)}({string.Join(",", method.Parameters.Select(p => p.ParameterType.FullName))})";
    private static string Label(MethodDefinition method) => $"{method.Module.Assembly.Name.Name}::{Signature(method)}";

    private sealed class Search
    {
        public Dictionary<Rule, Step> Found { get; } = [];
        public SortedSet<string> Unknown { get; } = new(StringComparer.Ordinal);
        public SearchScope Scope { get; set; } = new([], [], []);

        public CallPath Result(Declaration item, IEnumerable<Image> images)
        {
            var call = Found.GetValueOrDefault(new(item.Target, item.Revision, false));
            var check = Found.GetValueOrDefault(new(item.Target, item.Revision, true));
            var current = images.Any(i => i.Input.Stamp == item.Revision);
            var status = InspectionPolicyFunctions.ReachOf(current, call is not null, Unknown.Count == 0);
            return new(DocJson.NameOf(status), call?.Path(), check?.Path(), current ? null :
                images.Any(i => i.Input.Stamp is not null) ? "Rule revision differs." : "No stamped method for this rule.");
        }
    }

    public HostScope Inspect(MapOptions options, List<Declaration> declarations, CancellationToken token)
    {
        var app = Add(options.App!, false);
        foreach (var file in options.Assemblies) Add(file, false);
        var production = Walk([app], options.Entries, false, token);
        var tests = options.Tests.Select(path => Add(path, true)).ToArray();
        var testing = tests.Length == 0 ? null : Walk(tests, options.TestEntries, true, token);
        for (var i = 0; i < declarations.Count; i++)
        {
            var item = declarations[i];
            if (item.Target.Kind is not ("function" or "transition")) continue;
            var images = _implementations.GetValueOrDefault(item.Target) ?? [];
            declarations[i] = item with { Paths = new(production.Result(item, images.Where(i => !i.Test)), testing?.Result(item, images)) };
        }
        var revision = Digest.OfParts(production.Scope.Assemblies.Select(a => a.Sha256));
        return new(revision, production.Scope, testing?.Scope);
    }

    private Search Walk(Image[] starts, string[] entries, bool test, CancellationToken token)
    {
        var roots = starts.Select(i => i.Assembly.EntryPoint).OfType<MethodDefinition>().ToHashSet();
        foreach (var entry in entries)
        {
            var matches = starts.SelectMany(Methods).Where(m => Name(m) == entry || Signature(m) == entry || Label(m) == entry).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException(matches.Length == 0 ? "No such entry point." :
                    $"Ambiguous entry point. Choose one of {string.Join(", ", matches.Select(Label).Order(StringComparer.Ordinal))}.");
            roots.Add(matches[0]);
        }
        var queue = new Queue<Step>();
        var seen = new HashSet<MethodDefinition>();
        void Visit(MethodDefinition method, Step? previous)
        {
            if (seen.Add(method)) queue.Enqueue(new(method, previous));
        }
        var ordered = roots.OrderBy(Label, StringComparer.Ordinal).ToArray();
        foreach (var root in ordered) Visit(root, null);
        var inputs = _images.Values.Where(i => test || !i.Test).Select(i => i.Input).OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
        var search = new Search();
        foreach (var image in starts)
            if (!roots.Any(root => root.Module.Assembly == image.Assembly))
                search.Unknown.Add($"{image.Assembly.Name.Name} has no selected entry point. A library can have external consumers.");
        while (queue.TryDequeue(out var step))
        {
            token.ThrowIfCancellationRequested();
            var method = step.Method;
            void Unknown(string reason) => search.Unknown.Add($"{Label(method)} — {reason}");
            if (_rules.TryGetValue(method, out var rule))
            {
                search.Found.TryAdd(rule, step);
                // CanPay calls Pay to compute a Boolean. It is not a payment path.
                if (rule.Question) continue;
                if (rule.Stamp is null) Unknown("unstamped rule");
            }
            if (!method.HasBody) { Unknown("no managed body"); continue; }
            foreach (var attribute in method.CustomAttributes)
            {
                if (attribute.AttributeType.FullName is not ("System.Runtime.CompilerServices.AsyncStateMachineAttribute"
                    or "System.Runtime.CompilerServices.IteratorStateMachineAttribute"
                    or "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute")) continue;
                if (attribute.AttributeType.Name == "AsyncStateMachineAttribute" &&
                    attribute.ConstructorArguments[0].Value is TypeReference state &&
                    method.Module.GetType(state.FullName)?.Methods.FirstOrDefault(m => m.Name == "MoveNext") is { } move)
                    Visit(move, step);
                else Unknown("indirect state machine");
            }
            foreach (var instruction in method.Body.Instructions)
            {
                var code = instruction.OpCode.Code;
                if (code is Code.Calli or Code.Ldftn or Code.Ldvirtftn) { Unknown("indirect call or delegate"); continue; }
                if (code is not (Code.Call or Code.Callvirt or Code.Newobj or Code.Jmp)) continue;
                var reference = (MethodReference)instruction.Operand;
                var called = Resolve(reference);
                if (called is null)
                {
                    var type = reference.DeclaringType.FullName;
                    if (type.StartsWith("System.Reflection.", StringComparison.Ordinal) || type is "System.Type" or "System.Activator")
                        Unknown("reflection");
                    else if (code == Code.Callvirt) Unknown("unresolved dispatch");
                    else if (reference.DeclaringType.Scope.Name is not ("System.Runtime" or "System.Private.CoreLib" or "mscorlib" or "Trulic.Runtime"))
                        Unknown($"unresolved call to {type}.{reference.Name}");
                    continue;
                }
                if (code == Code.Callvirt && called.IsVirtual && !called.IsFinal && !called.DeclaringType.IsSealed)
                {
                    Unknown("virtual dispatch");
                    continue;
                }
                Visit(called, step);
            }
        }
        search.Scope = new(inputs, [.. ordered.Select(Label)], [.. search.Unknown]);
        return search;
    }

    private MethodDefinition? Resolve(MethodReference reference)
    {
        var method = reference.GetElementMethod();
        if (method is MethodDefinition definition) return definition;
        var type = method.DeclaringType.GetElementType();
        var module = type.Scope switch
        {
            ModuleDefinition local => local,
            AssemblyNameReference scope => _images.GetValueOrDefault(scope.FullName)?.Assembly.MainModule,
            _ => null,
        };
        var owner = module?.GetType(type.FullName);
        if (owner is null) return null;
        var matches = owner.Methods.Where(candidate => candidate.Name == method.Name &&
            candidate.HasThis == method.HasThis && candidate.GenericParameters.Count == method.GenericParameters.Count &&
            candidate.FullName == method.FullName && SameTypes(candidate, method)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool SameTypes(MethodReference left, MethodReference right)
    {
        static IEnumerable<string> Scopes(TypeReference type)
        {
            if (type is GenericParameter) yield break;
            if (type is TypeSpecification specification)
            {
                foreach (var scope in Scopes(specification.ElementType)) yield return scope;
                if (type is GenericInstanceType instance)
                    foreach (var argument in instance.GenericArguments)
                        foreach (var scope in Scopes(argument)) yield return scope;
            }
            else yield return type.Scope is ModuleDefinition module ? module.Assembly.Name.FullName : type.Scope.ToString()!;
        }
        static IEnumerable<string> All(MethodReference m) =>
            m.Parameters.Select(p => p.ParameterType).Prepend(m.ReturnType).SelectMany(Scopes);
        return All(left).SequenceEqual(All(right));
    }
}
