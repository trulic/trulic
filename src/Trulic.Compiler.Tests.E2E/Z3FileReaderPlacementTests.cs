using System.Reflection;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Z3's path-based readers open the file through the C runtime, whose handle a child process started in the
/// meantime inherits and keeps. On Windows the file then cannot be deleted until that child exits. So code that
/// runs in a process which may start children (Trulic.Verification, and the Trulic.Cli process that starts the
/// proof workers) reads the file itself and hands Z3 the text. Only <c>InternalProofWorker</c>, the code that
/// runs inside the worker child, may pass Z3 a path.
/// </summary>
public sealed class Z3FileReaderPlacementTests
{
    private const string WorkerType = "Trulic.Cli.ProofChecking.InternalProofWorker";

    [Fact]
    public void HostCode_NeverCallsAZ3PathReader()
    {
        var verification = typeof(ProofLogInspector).Assembly;
        var cli = Assembly.Load(new AssemblyName("trulic"));
        var worker = cli.GetType(WorkerType, throwOnError: true)!;
        var z3 = Assembly.Load(verification.GetReferencedAssemblies().Single(name => name.Name == "Microsoft.Z3"));
        var readers = z3.GetExportedTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => method.Name.Contains("file", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(Key, method => $"{method.DeclaringType!.Name}.{method.Name}");
        Assert.Contains("Solver.FromFile", readers.Values);
        Assert.Contains("Context.ParseSMTLIB2File", readers.Values);
        Assert.Contains("Native.Z3_solver_from_file", readers.Values);

        var calls = new[] { verification, cli }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsNested)
            .SelectMany(type => IlProbe.DeclaredMethodsDeep(type).Select(method => (Root: type, Method: method)))
            .SelectMany(owner => IlProbe.Callees(owner.Method).Select(callee => (owner.Root, Caller: owner.Method, Callee: callee)))
            .ToList();

        var pathReads = calls
            .Where(call => call.Root != worker && readers.ContainsKey(Key(call.Callee)))
            .Select(call => $"{call.Caller.DeclaringType!.FullName}.{call.Caller.Name} -> {readers[Key(call.Callee)]}")
            .ToList();
        Assert.True(pathReads.Count == 0, "Host code passes Z3 a path: " + string.Join("; ", pathReads));

        Assert.Contains(calls, call => call.Root == worker && readers.ContainsKey(Key(call.Callee)));
        var inspectorCalls = calls
            .Where(call => call.Root == typeof(ProofLogInspector))
            .Select(call => $"{call.Callee.DeclaringType!.Name}.{call.Callee.Name}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("Context.ParseSMTLIB2String", inspectorCalls);
        Assert.Contains("Solver.FromString", inspectorCalls);
    }

    private static (Module, int) Key(MethodBase method) => (method.Module, method.MetadataToken);
}
