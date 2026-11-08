using System.Reflection;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Z3's path-based readers open the file through the C runtime, whose handle a child process started in the
/// meantime inherits and keeps. On Windows the file then cannot be deleted until that child exits, so host-side
/// verification code reads the file itself and hands Z3 the text. The proof workers in Trulic.Cli run in their
/// own child process and may still pass Z3 a path.
/// </summary>
public sealed class Z3FileReaderPlacementTests
{
    [Fact]
    public void VerificationAssembly_NeverCallsAZ3PathReader()
    {
        var verification = typeof(ProofLogInspector).Assembly;
        var z3 = Assembly.Load(verification.GetReferencedAssemblies().Single(name => name.Name == "Microsoft.Z3"));
        var readers = z3.GetExportedTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => method.Name.Contains("File", StringComparison.Ordinal))
            .ToDictionary(Key, method => $"{method.DeclaringType!.Name}.{method.Name}");
        Assert.Contains("Solver.FromFile", readers.Values);
        Assert.Contains("Context.ParseSMTLIB2File", readers.Values);

        var calls = verification.GetTypes()
            .Where(type => !type.IsNested)
            .SelectMany(IlProbe.DeclaredMethodsDeep)
            .SelectMany(method => IlProbe.Callees(method).Select(callee => (Caller: method, Callee: callee)))
            .ToList();

        var pathReads = calls
            .Where(call => readers.ContainsKey(Key(call.Callee)))
            .Select(call => $"{call.Caller.DeclaringType!.FullName}.{call.Caller.Name} -> {readers[Key(call.Callee)]}")
            .ToList();
        Assert.True(pathReads.Count == 0, "Host code passes Z3 a path: " + string.Join("; ", pathReads));
        var inspectorCalls = calls
            .Where(call => call.Caller.DeclaringType!.FullName!.StartsWith(typeof(ProofLogInspector).FullName!, StringComparison.Ordinal))
            .Select(call => $"{call.Callee.DeclaringType!.Name}.{call.Callee.Name}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("Context.ParseSMTLIB2String", inspectorCalls);
        Assert.Contains("Solver.FromString", inspectorCalls);
    }

    private static (Module, int) Key(MethodBase method) => (method.Module, method.MetadataToken);
}
