using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Trulic.Runtime;

if (args.Length != 1 || args[0] is not ("environment-one" or "environment-true" or "runtime-switch"))
{
    Console.Error.WriteLine("Expected one invariant globalization mode.");
    return 2;
}

var mode = args[0];
if (mode == "runtime-switch") AppContext.SetSwitch("System.Globalization.Invariant", true);

try
{
    return Probe(mode);
}
catch (Exception error)
{
    Console.Error.WriteLine(error.GetType().FullName + ": " + error.Message);
    return 3;
}

// Keep dependency-load failures inside the outer handler.
[MethodImpl(MethodImplOptions.NoInlining)]
static int Probe(string mode)
{
    var runtime = typeof(Collation).Assembly;
    Collation collation;
    try
    {
        collation = Collation.For("sv-SE");
    }
    catch (Exception error)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Mode = mode,
            ProcessId = Environment.ProcessId,
            InvariantEnvironment = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"),
            ExceptionType = error.GetType().FullName,
            error.Message,
            RuntimePath = runtime.Location,
            RuntimeMvid = runtime.ManifestModule.ModuleVersionId,
            RuntimeSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(runtime.Location))),
        }));
        return 0;
    }
    collation.Dispose();
    Console.Error.WriteLine("Collation.For unexpectedly returned in invariant globalization mode.");
    return 1;
}
