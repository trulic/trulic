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
    public const string Limit = "Possible calls in the selected assemblies only. A path does not show what ran. Other consumers can call a library. Framework and Trulic runtime internals, including callbacks, are outside this search.";
    public string Scope { get; } = Limit;
    public HostObservations? Observations { get; init; }
}
internal sealed record CallPath(string Status, string[]? Call, string[]? Check, string? Reason);
internal sealed record RulePaths(CallPath Production, CallPath? Tests);

/// <summary>Reads IL only from the selected files. Cecil's default resolver would also search the machine.</summary>
internal sealed class HostCalls : IDisposable
{
    private sealed record Image(AssemblyDefinition Assembly, AssemblyInput Input, bool Test);
    private sealed record Rule(Target Target, BuildStamp? Stamp, bool Question);
    private sealed record Step(MethodDefinition Method, Step? Previous, bool Checking)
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

    internal bool Implements(Declaration item, string domain) =>
        _rules.Any(pair => !pair.Value.Question && pair.Value.Target == item.Target && pair.Value.Stamp == item.Revision &&
            _images[pair.Key.Module.Assembly.Name.FullName] is { Test: false } image && image.Input.Sha256 == domain);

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
        // Test SDKs can supply an empty Main. Only a selected test method establishes a test root.
        HashSet<MethodDefinition> roots = test ? [] : starts.Select(i => i.Assembly.EntryPoint).OfType<MethodDefinition>().ToHashSet();
        foreach (var entry in entries)
        {
            var matches = starts.SelectMany(Methods).Where(m => Name(m) == entry || Signature(m) == entry || Label(m) == entry).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException(matches.Length == 0 ? "No such entry point." :
                    $"Ambiguous entry point. Choose one of {string.Join(", ", matches.Select(Label).Order(StringComparer.Ordinal))}.");
            roots.Add(matches[0]);
        }
        var queue = new Queue<Step>();
        var seen = new HashSet<(MethodDefinition, bool)>();
        void Visit(MethodDefinition method, Step? previous)
        {
            // A decorated transition can evaluate a union's transition in another library.
            var checking = previous?.Checking == true && !method.IsConstructor;
            if (_rules.TryGetValue(method, out var marker))
                checking = marker.Question || (checking && marker.Target.Kind == "transition");
            if (seen.Add((method, checking))) queue.Enqueue(new(method, previous, checking));
        }
        var ordered = roots.OrderBy(Label, StringComparer.Ordinal).ToArray();
        foreach (var root in ordered) Visit(root, null);
        var inputs = _images.Values.Where(i => test || !i.Test).Select(i => i.Input).OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
        var search = new Search();
        foreach (var image in starts)
            if (!roots.Any(root => root.Module.Assembly == image.Assembly))
                search.Unknown.Add(test ? $"{image.Assembly.Name.Name} has no selected test. Use --test-entry." :
                    $"{image.Assembly.Name.Name} has no selected entry point. A library can have external consumers.");
        while (queue.TryDequeue(out var step))
        {
            token.ThrowIfCancellationRequested();
            var method = step.Method;
            void Unknown(string reason) => search.Unknown.Add($"{Label(method)} — {reason}");
            if (_rules.TryGetValue(method, out var rule))
            {
                // CanPay calls Pay to compute a Boolean. Its guards can still call functions.
                search.Found.TryAdd(step.Checking ? rule with { Question = true } : rule, step);
                if (rule.Stamp is null) Unknown("unstamped rule");
            }
            void Initialize(TypeDefinition? type)
            {
                if (type?.Methods.FirstOrDefault(m => m.IsConstructor && m.IsStatic) is { } initializer)
                    Visit(initializer, step);
            }
            Initialize(method.Module.GetType("<Module>"));
            if (step.Previous is null && !method.IsStatic && !method.IsConstructor)
            {
                foreach (var constructor in method.DeclaringType.Methods.Where(m => m.IsConstructor))
                    Visit(constructor, step);
            }
            else if (method.IsStatic || method.IsConstructor || method.DeclaringType.IsValueType)
                Initialize(method.DeclaringType);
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
                if (code is Code.Ldsfld or Code.Ldsflda or Code.Stsfld)
                {
                    var type = ((FieldReference)instruction.Operand).DeclaringType;
                    if (Owner(type) is { } owner)
                    {
                        Initialize(owner.Module.GetType("<Module>"));
                        Initialize(owner);
                    }
                    else if (!ExternalRuntime(type.Scope)) Unknown($"unresolved initializer for {type.FullName}");
                    continue;
                }
                if (code is Code.Calli or Code.Ldvirtftn) { Unknown("indirect call or delegate"); continue; }
                if (code is not (Code.Call or Code.Callvirt or Code.Newobj or Code.Jmp or Code.Ldftn)) continue;
                var reference = (MethodReference)instruction.Operand;
                var called = Resolve(reference);
                if (called is null)
                {
                    var type = reference.DeclaringType.FullName;
                    if (type.StartsWith("System.Reflection.", StringComparison.Ordinal) || type is "System.Type" or "System.Activator")
                        Unknown("reflection");
                    else if (code == Code.Callvirt && !KnownReceiver(reference, method, rule)) Unknown("unresolved dispatch");
                    else if (!ExternalRuntime(reference.DeclaringType.Scope))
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

    private static bool KnownReceiver(MethodReference call, MethodDefinition caller, Rule? rule)
    {
        if (!Framework(call.DeclaringType.Scope)) return false;
        var type = call.DeclaringType.GetElementType().FullName;
        if (type == "System.String") return true;
        if (type is "System.Threading.Tasks.Task" or "System.Threading.Tasks.Task`1" && call.Name == "GetAwaiter") return true;
        // The generated event filter comes from the wrapper. Its method reference is already an edge.
        return rule is { Stamp: not null, Target.Kind: "transition" } && type == "System.Func`2" &&
            call.Name == "Invoke" && caller.Parameters.FirstOrDefault() is { Name: "__emit" } filter &&
            SameType(filter.ParameterType, call.DeclaringType);
    }

    private static bool Framework(IMetadataScope scope) =>
        scope is AssemblyNameReference { Name: "System.Runtime" or "System.Private.CoreLib" or "mscorlib" or "netstandard" };

    private static bool ExternalRuntime(IMetadataScope scope) => Framework(scope) || scope.Name == "Trulic.Runtime";

    private TypeDefinition? Owner(TypeReference reference)
    {
        var type = reference.GetElementType();
        var module = type.Scope switch
        {
            ModuleDefinition local => local,
            AssemblyNameReference scope => _images.GetValueOrDefault(scope.FullName)?.Assembly.MainModule,
            _ => null,
        };
        return module?.GetType(type.FullName);
    }

    private MethodDefinition? Resolve(MethodReference reference)
    {
        var method = reference.GetElementMethod();
        if (method is MethodDefinition definition) return definition;
        if (Owner(method.DeclaringType) is not { } owner) return null;
        var matches = owner.Methods.Where(candidate => candidate.Name == method.Name &&
            candidate.HasThis == method.HasThis && candidate.GenericParameters.Count == method.GenericParameters.Count &&
            candidate.Parameters.Count == method.Parameters.Count && SameType(candidate.ReturnType, method.ReturnType) &&
            candidate.Parameters.Zip(method.Parameters).All(pair => SameType(pair.First.ParameterType, pair.Second.ParameterType)))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool SameType(TypeReference left, TypeReference right)
    {
        // A member reference uses generic parameter positions, even on a constructed declaring type.
        if (left is GenericParameter a && right is GenericParameter b)
            return a.Type == b.Type && a.Position == b.Position;
        if (left is GenericInstanceType x && right is GenericInstanceType y)
            return SameType(x.ElementType, y.ElementType) && x.GenericArguments.Count == y.GenericArguments.Count &&
                x.GenericArguments.Zip(y.GenericArguments).All(pair => SameType(pair.First, pair.Second));
        if (left is ArrayType l && right is ArrayType r)
            return l.Rank == r.Rank && l.IsVector == r.IsVector && SameType(l.ElementType, r.ElementType);
        if (left is ByReferenceType or PointerType && left.GetType() == right.GetType())
            return SameType(((TypeSpecification)left).ElementType, ((TypeSpecification)right).ElementType);
        static string Scope(TypeReference t) => t.Scope is ModuleDefinition m ? m.Assembly.Name.FullName : t.Scope.ToString()!;
        return left.FullName == right.FullName &&
            ((Framework(left.Scope) && Framework(right.Scope)) || Scope(left) == Scope(right));
    }
}
