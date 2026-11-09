using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Z3's path readers and log openers open the file through the C runtime, whose handle a child process started
/// in the meantime inherits and keeps. On Windows the file then cannot be deleted until that child exits. So
/// Trulic code reads the file itself and hands Z3 the text. Only <c>InternalProofWorker</c>, the code that runs
/// inside the proof-worker child, may call a Z3 path reader or log opener.
/// </summary>
/// <remarks>
/// The scanned assemblies are every Trulic assembly in this test's output folder whose metadata references
/// Microsoft.Z3. An assembly outside this project's dependency closure is not in that folder and is not scanned.
/// The opener set is not derived: it is Z3's public methods picked by a name rule (a name holding <c>file</c> or
/// <c>open_log</c>, and <c>Log.Open</c>). The anchors only show that the rule still reaches those five, so a Z3
/// opener named some other way is not in the set and a call to it passes.
/// Z3 can also open a path through parameters: <c>Global.SetParameter</c> / <c>Native.Z3_global_param_set</c>,
/// <c>Params.Add</c>, <c>Solver.Parameters</c>, and <c>new Context(Dictionary)</c>. The worker uses
/// <c>Global.SetParameter</c> for the proof log. This test does not inspect parameters.
/// </remarks>
public sealed class Z3FileReaderPlacementTests
{
    private const string WorkerType = "Trulic.Cli.ProofChecking.InternalProofWorker";

    [Fact]
    public void TrulicCode_NeverCallsAZ3PathOpener()
    {
        var population = Z3ReferencingTrulicAssemblies();
        Assert.Contains("Trulic.Verification", population);
        Assert.Contains("trulic", population);
        var assemblies = population.Select(name => Assembly.Load(new AssemblyName(name))).ToList();
        var worker = assemblies.Single(assembly => assembly.GetName().Name == "trulic").GetType(WorkerType, throwOnError: true)!;

        var z3 = Assembly.Load(new AssemblyName("Microsoft.Z3"));
        var openers = z3.GetExportedTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(OpensAPath)
            .ToDictionary(Key, method => $"{method.DeclaringType!.Name}.{method.Name}");
        Assert.Contains("Solver.FromFile", openers.Values);
        Assert.Contains("Context.ParseSMTLIB2File", openers.Values);
        Assert.Contains("Native.Z3_solver_from_file", openers.Values);
        Assert.Contains("Log.Open", openers.Values);
        Assert.Contains("Native.Z3_open_log", openers.Values);

        var calls = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsNested)
            .SelectMany(type => IlProbe.DeclaredMethodsDeep(type).Select(method => (Root: type, Method: method)))
            .SelectMany(owner => IlProbe.Callees(owner.Method).Select(callee => (owner.Root, Caller: owner.Method, Callee: callee)))
            .ToList();

        var pathCalls = calls
            .Where(call => call.Root != worker && openers.ContainsKey(Key(call.Callee)))
            .Select(call => $"{call.Caller.DeclaringType!.FullName}.{call.Caller.Name} -> {openers[Key(call.Callee)]}")
            .ToList();
        Assert.True(pathCalls.Count == 0, "Trulic code passes Z3 a path: " + string.Join("; ", pathCalls));

        Assert.Contains(calls, call => call.Root == worker && openers.ContainsKey(Key(call.Callee)));
        var inspectorCalls = calls
            .Where(call => call.Root == typeof(ProofLogInspector))
            .Select(call => $"{call.Callee.DeclaringType!.Name}.{call.Callee.Name}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("Context.ParseSMTLIB2String", inspectorCalls);
        Assert.Contains("Solver.FromString", inspectorCalls);
    }

    private static bool OpensAPath(MethodInfo method) =>
        method.Name.Contains("file", StringComparison.OrdinalIgnoreCase)
        || method.Name.Contains("open_log", StringComparison.OrdinalIgnoreCase)
        || method.DeclaringType!.Name == "Log" && method.Name == "Open";

    private static HashSet<string> Z3ReferencingTrulicAssemblies()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
        {
            if (!Path.GetFileName(path).StartsWith("trulic", StringComparison.OrdinalIgnoreCase))
                continue;
            using var pe = new PEReader(File.OpenRead(path));
            if (!pe.HasMetadata)
                continue;
            var metadata = pe.GetMetadataReader();
            if (!metadata.IsAssembly)
                continue;
            if (metadata.AssemblyReferences.Any(handle =>
                    metadata.GetString(metadata.GetAssemblyReference(handle).Name) == "Microsoft.Z3"))
                names.Add(metadata.GetString(metadata.GetAssemblyDefinition().Name));
        }
        return names;
    }

    private static (Module, int) Key(MethodBase method) => (method.Module, method.MetadataToken);
}
