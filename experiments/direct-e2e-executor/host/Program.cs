using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Trulic.Compiler.Tests.E2E;
using Xunit.Abstractions;
using Xunit.Sdk;

return await MainAsync(args);

static async Task<int> MainAsync(string[] args)
{
    try
    {
        if (args.Length == 2 && args[0] == "protocol") return ProtocolControl(args[1]);
        if (args.Length != 5 || args[0] is not ("prepare" or "serial" or "parallel"))
            throw new ArgumentException("Use prepare|serial|parallel ORIGINAL_IMAGE ACCEPTED_TRX OUTPUT_JSON local|cheap.");
        var image = Path.GetFullPath(args[1]);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var path = Path.Combine(image, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        var scope = args[4];
        if (scope is not ("local" or "cheap")) throw new ArgumentException("Unsupported complete theory.");
        return await ExecuteAsync(args[0], image, Path.GetFullPath(args[2]), Path.GetFullPath(args[3]), scope);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

static async Task<int> ExecuteAsync(string mode, string image, string acceptedTrx, string output, string scope)
{
    var type = scope == "local" ? typeof(IntrinsicReceiverGridTests.LocalBody) : typeof(IntrinsicReceiverGridTests);
    var methodName = scope == "local" ? "AnAliasIntrinsic_RunsLikeItsBase" : "AMemberTheReceiverDoesNotCarry_IsRefusedOnce";
    var providerName = scope == "local" ? "Cells" : "RefusedCells";
    var expectedCount = scope == "local" ? 756 : 1515;
    GuardShape(type, methodName, providerName, scope);
    var testAssembly = type.Assembly;
    if (Hash(testAssembly.Location) != Hash(Path.Combine(image, "Trulic.Compiler.Tests.E2E.dll")))
        throw new InvalidOperationException("The original unchanged test assembly is not loaded.");
    var accepted = XDocument.Load(acceptedTrx);
    XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    var prefix = type.FullName + "." + methodName;
    var acceptedRows = accepted.Descendants(ns + "UnitTestResult")
        .Where(row => ((string?)row.Attribute("testName"))?.StartsWith(prefix + "(", StringComparison.Ordinal) == true)
        .Select(row => new AcceptedRow((string)row.Attribute("testId")!, (string)row.Attribute("testName")!,
                                      (string)row.Attribute("outcome")!)).ToArray();
    if (acceptedRows.Length != expectedCount || acceptedRows.Any(row => row.Outcome != "Passed") ||
        acceptedRows.Select(row => row.Name).Distinct(StringComparer.Ordinal).Count() != expectedCount ||
        acceptedRows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != expectedCount)
        throw new InvalidOperationException("The accepted complete theory has missing, duplicate or nonpassing rows.");
    var cells = Cells(scope);
    if (cells.Count != expectedCount || cells.Select(row => TypedJson(row)).Distinct(StringComparer.Ordinal).Count() != expectedCount)
        throw new InvalidOperationException("The original MemberData argument population changed.");
    var images = LoadedImages(image);
    if (mode == "prepare")
    {
        var discovered = Discover(type, methodName);
        if (discovered.Count != expectedCount || !discovered.Select(row => row.DisplayName).Order(StringComparer.Ordinal)
                .SequenceEqual(acceptedRows.Select(row => row.Name).Order(StringComparer.Ordinal)))
            throw new InvalidOperationException("The original xUnit discovery no longer matches accepted row identities.");
        var byName = discovered.ToDictionary(row => row.DisplayName, StringComparer.Ordinal);
        var rows = acceptedRows.Select((row, index) =>
        {
            var testCase = byName[row.Name];
            var arguments = testCase.TestMethodArguments ?? throw new InvalidOperationException("A theory row has no typed arguments.");
            GuardArguments(arguments, scope);
            return new Row(index, row.Id, testCase.UniqueID, row.Name, ToArguments(arguments), "Passed");
        }).ToArray();
        if (!rows.Select(row => TypedJson(ToObjects(row.Arguments))).Order(StringComparer.Ordinal)
                .SequenceEqual(cells.Select(row => TypedJson(row)).Order(StringComparer.Ordinal)))
            throw new InvalidOperationException("xUnit arguments and MemberData cells disagree.");
        var ledger = new Ledger(scope, testAssembly.ManifestModule.ModuleVersionId.ToString(),
            Hash(testAssembly.Location), Hash(acceptedTrx), images, rows,
            "Accepted TRX publication order; execution-start order is not established. Preparation/discovery is excluded from repeated-run timing.");
        WriteNew(output, ledger);
        Console.WriteLine($"Prepared exact {expectedCount} typed rows; no test bodies executed. Runtime {RuntimeInformation.FrameworkDescription}");
        return 0;
    }
    var ledgerPath = Path.ChangeExtension(output, ".ledger.json");
    var ledgerInput = JsonSerializer.Deserialize<Ledger>(File.ReadAllText(ledgerPath))
        ?? throw new InvalidOperationException("Missing reviewed typed ledger.");
    if (ledgerInput.Scope != scope || ledgerInput.TestImageSha256 != Hash(testAssembly.Location) ||
        ledgerInput.TestMvid != testAssembly.ManifestModule.ModuleVersionId.ToString() || ledgerInput.AcceptedTrxSha256 != Hash(acceptedTrx) ||
        ledgerInput.Rows.Length != expectedCount || !ledgerInput.Rows.Select(row => (row.Id, row.Name, row.ExpectedOutcome))
            .SequenceEqual(acceptedRows.Select(row => (row.Id, row.Name, row.Outcome))) ||
        !ledgerInput.Rows.Select(row => TypedJson(ToObjects(row.Arguments))).Order(StringComparer.Ordinal)
            .SequenceEqual(cells.Select(row => TypedJson(row)).Order(StringComparer.Ordinal)))
        throw new InvalidOperationException("The persisted typed ledger is stale or changed its complete argument population.");
    foreach (var entry in ledgerInput.Images)
        if (!images.TryGetValue(entry.Key, out var actual) || actual != entry.Value)
            throw new InvalidOperationException("Loaded original image changed: " + entry.Key);
    if (ledgerInput.Rows.Select(row => row.XunitId).Distinct(StringComparer.Ordinal).Count() != expectedCount)
        throw new InvalidOperationException("The original xUnit case IDs are incomplete.");
    using var cancelled = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancelled.Cancel(); };
    var results = new ConcurrentDictionary<int, Result>();
    var journalPath = output + ".journal.jsonl";
    using var journal = new StreamWriter(new FileStream(journalPath, FileMode.CreateNew));
    var gate = new object();
    var preparedAt = Stopwatch.GetTimestamp();
    void Run(Row row)
    {
        if (cancelled.IsCancellationRequested) return;
        lock (gate) { journal.WriteLine(JsonSerializer.Serialize(new { row.Ordinal, row.Id, State = "Started" })); journal.Flush(); }
        var started = Stopwatch.GetTimestamp();
        var outcome = CaptureOutcome(() =>
        {
            var values = ToObjects(row.Arguments);
            GuardArguments(values, scope);
            if (scope == "local")
            {
                var instance = new IntrinsicReceiverGridTests.LocalBody();
                instance.AnAliasIntrinsic_RunsLikeItsBase((string)values[0], (string)values[1], (string)values[2],
                    (int)values[3], (string)values[4], (int)values[5], (string)values[6], (string)values[7]);
            }
            else
            {
                var instance = new IntrinsicReceiverGridTests();
                instance.AMemberTheReceiverDoesNotCarry_IsRefusedOnce((string)values[0], (string)values[1], (string)values[2]);
            }
        });
        var result = new Result(row.Ordinal, row.Id, row.XunitId, row.Name, row.Arguments, outcome.State,
                                Stopwatch.GetElapsedTime(started).TotalMilliseconds, outcome.Error);
        if (!results.TryAdd(row.Ordinal, result)) throw new InvalidOperationException("A case executed twice.");
        lock (gate) { journal.WriteLine(JsonSerializer.Serialize(result)); journal.Flush(); }
    }
    if (mode == "serial")
        foreach (var row in ledgerInput.Rows) Run(row);
    else
        await Task.Run(() => Parallel.ForEach(ledgerInput.Rows,
            new ParallelOptions { MaxDegreeOfParallelism = 2 }, Run));
    foreach (var row in ledgerInput.Rows)
        if (!results.ContainsKey(row.Ordinal))
            results[row.Ordinal] = new Result(row.Ordinal, row.Id, row.XunitId, row.Name, row.Arguments,
                                             "NotExecuted", 0, "Cancellation stopped before the next synchronous row.");
    var ordered = results.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
    var outcomes = new[] { "Passed", "Failed", "Error", "NotExecuted" }
        .ToDictionary(state => state, state => ordered.Count(result => result.Outcome == state), StringComparer.Ordinal);
    if (ordered.Length != expectedCount || outcomes.Values.Sum() != expectedCount ||
        !ordered.Select(row => (row.Id, row.Name)).SequenceEqual(acceptedRows.Select(row => (row.Id, row.Name))))
        throw new InvalidOperationException("The final result ledger lost identities or disagrees with its counters.");
    WriteNew(output, new { Scope = scope, Mode = mode, WorkerDegree = mode == "serial" ? 1 : 2,
        Complete = outcomes["NotExecuted"] == 0,
        Runtime = RuntimeInformation.FrameworkDescription, ServerGc = System.Runtime.GCSettings.IsServerGC,
        OriginalTestImageSha256 = Hash(testAssembly.Location), LedgerSha256 = Hash(ledgerPath),
        BodySweepMilliseconds = Stopwatch.GetElapsedTime(preparedAt).TotalMilliseconds,
        Outcomes = outcomes, Rows = ordered,
        Limits = "Source-image and Cells/typed-ledger checks occur inside the measured process. Synchronous rows cannot be interrupted safely; owned process job provides the hard timeout. xunit.assert and unchanged original test bodies remain. Two synchronous journal flushes per executed row are included." });
    Console.WriteLine(JsonSerializer.Serialize(new { scope, mode, Runtime = RuntimeInformation.FrameworkDescription, Outcomes = outcomes }));
    return outcomes["Passed"] == expectedCount ? 0 : 1;
}

static CapturedOutcome CaptureOutcome(Action body)
{
    try { body(); return new CapturedOutcome("Passed", null); }
    catch (Exception exception)
    {
        while (exception is TargetInvocationException { InnerException: { } inner }) exception = inner;
        return new CapturedOutcome(exception is XunitException ? "Failed" : "Error", exception.ToString());
    }
}

static int ProtocolControl(string output)
{
    var continued = false;
    Action[] actions = [() => Xunit.Assert.True(false),
        () => throw new TargetInvocationException(new XunitException("wrapped assertion control")),
        () => throw new InvalidOperationException("managed error control"), () => continued = true];
    var outcomes = actions.Select(CaptureOutcome).ToArray();
    if (!continued || !outcomes.Select(outcome => outcome.State).SequenceEqual(new[] { "Failed", "Failed", "Error", "Passed" }) ||
        outcomes.Take(3).Any(outcome => string.IsNullOrEmpty(outcome.Error)) || outcomes[3].Error is not null ||
        outcomes[1].Error!.Contains(nameof(TargetInvocationException), StringComparison.Ordinal))
        throw new InvalidOperationException("Failure mapping, exception unwrapping or continuation control failed.");
    WriteNew(output, new { Control = "Private runner protocol only; no original test body executes.", Complete = true,
        Runtime = RuntimeInformation.FrameworkDescription, Outcomes = outcomes });
    return 0;
}

static void GuardShape(Type type, string methodName, string providerName, string scope)
{
    var constructors = type.GetConstructors();
    var method = type.GetMethod(methodName)!;
    var expected = scope == "local" ? new[] { typeof(string), typeof(string), typeof(string), typeof(int), typeof(string), typeof(int), typeof(string), typeof(string) }
        : new[] { typeof(string), typeof(string), typeof(string) };
    if (!type.IsPublic && !type.IsNestedPublic || !type.IsSealed || type.BaseType != typeof(object) || type.GetInterfaces().Length != 0 ||
        constructors.Length != 1 || constructors[0].GetParameters().Length != 0 ||
        type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length != 0 ||
        method is null || method.IsStatic || method.IsGenericMethod || method.ReturnType != typeof(void) ||
        !method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(expected) ||
        method.IsDefined(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute)))
        throw new InvalidOperationException("Unsupported test fixture, constructor, disposal or method shape.");
    var frameworkAttributes = type.Assembly.GetCustomAttributesData().Concat(type.GetCustomAttributesData())
        .Where(IsFrameworkAttribute).ToArray();
    if (frameworkAttributes.Length != 0) throw new InvalidOperationException("Unsupported class/assembly framework lifecycle or ordering hook.");
    var attributes = method.GetCustomAttributesData().Where(IsFrameworkAttribute).ToArray();
    if (attributes.Length != 2 || attributes.Count(attribute => attribute.AttributeType.FullName == "Xunit.TheoryAttribute") != 1 ||
        attributes.Count(attribute => attribute.AttributeType.FullName == "Xunit.MemberDataAttribute") != 1 ||
        attributes.Any(attribute => attribute.NamedArguments.Count != 0) ||
        !attributes.Any(attribute => attribute.AttributeType.FullName == "Xunit.MemberDataAttribute" &&
                                    (string?)attribute.ConstructorArguments[0].Value == providerName &&
                                    attribute.ConstructorArguments.Count == 2 &&
                                    attribute.ConstructorArguments[1].Value is IReadOnlyCollection<CustomAttributeTypedArgument> { Count: 0 }))
        throw new InvalidOperationException("Unsupported theory, skip, custom attribute or data provider.");
    if (scope == "local" && type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Length != 1)
        throw new InvalidOperationException("The selected class acquired an unfamiliar instance method.");
}

static bool IsFrameworkAttribute(CustomAttributeData attribute) =>
    attribute.AttributeType.FullName?.StartsWith("Xunit.", StringComparison.Ordinal) == true ||
    typeof(BeforeAfterTestAttribute).IsAssignableFrom(attribute.AttributeType) ||
    typeof(Xunit.FactAttribute).IsAssignableFrom(attribute.AttributeType) ||
    typeof(DataAttribute).IsAssignableFrom(attribute.AttributeType) ||
    typeof(ITestFrameworkAttribute).IsAssignableFrom(attribute.AttributeType) ||
    typeof(ITraitAttribute).IsAssignableFrom(attribute.AttributeType);

static List<object[]> Cells(string scope)
{
    var cells = (scope == "local" ? IntrinsicReceiverGridTests.LocalBody.Cells() : IntrinsicReceiverGridTests.RefusedCells()).ToList();
    foreach (var row in cells) GuardArguments(row, scope);
    return cells;
}

static void GuardArguments(object[] arguments, string scope)
{
    var expected = scope == "local" ? new[] { typeof(string), typeof(string), typeof(string), typeof(int), typeof(string), typeof(int), typeof(string), typeof(string) }
        : new[] { typeof(string), typeof(string), typeof(string) };
    if (arguments.Length != expected.Length || !arguments.Select(value => value?.GetType()).SequenceEqual(expected) ||
        scope == "local" && ((string)arguments[6] != "local" || (string)arguments[7] != "body"))
        throw new InvalidOperationException("Unknown argument shape or a case escaped the selected complete theory.");
}

static Argument[] ToArguments(object[] values) => values.Select(value => value is int integer
    ? new Argument("Int32", null, integer) : new Argument("String", (string)value, null)).ToArray();
static object[] ToObjects(Argument[] values) => values.Select(value => value.Type switch
{
    "Int32" when value.Integer.HasValue && value.Text is null => (object)value.Integer.Value,
    "String" when value.Text is not null && value.Integer is null => value.Text,
    _ => throw new InvalidOperationException("Malformed typed argument.")
}).ToArray();
static string TypedJson(object[] values) => JsonSerializer.Serialize(ToArguments(values));
static string Hash(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream));
}
static void WriteNew<T>(string path, T value)
{
    using var stream = new FileStream(path, FileMode.CreateNew);
    JsonSerializer.Serialize(stream, value, new JsonSerializerOptions { WriteIndented = true });
}
static Dictionary<string, string> LoadedImages(string original)
{
    var required = new[] { "Trulic.Compiler.Tests.E2E", "Trulic.Compiler", "Trulic.Runtime", "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp", "xunit.assert", "xunit.core", "xunit.abstractions", "xunit.execution.dotnet" };
    var images = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var name in required)
    {
        var assembly = Assembly.Load(name);
        if (Hash(assembly.Location) != Hash(Path.Combine(original, name + ".dll")))
            throw new InvalidOperationException("The host loaded a different original dependency: " + name);
        images[name] = Hash(assembly.Location);
    }
    return images;
}
static List<ITestCase> Discover(Type type, string method)
{
    using var sink = new DiscoverySink();
    using var source = new NoSourceInformation();
    using var discoverer = new XunitTestFrameworkDiscoverer(Reflector.Wrap(type.Assembly), source, new NullMessageSink());
    var options = new DiscoveryOptions();
    options.SetValue("xunit.discovery.PreEnumerateTheories", true);
    discoverer.Find(type.FullName!, false, sink, options);
    if (!sink.Finished.Wait(TimeSpan.FromMinutes(2))) throw new TimeoutException("Typed xUnit discovery did not finish.");
    return sink.Cases.Where(testCase => testCase.TestMethod.Method.Name == method).ToList();
}

sealed class DiscoverySink : IMessageSink, IDisposable
{
    public List<ITestCase> Cases { get; } = [];
    public ManualResetEventSlim Finished { get; } = new(false);
    public bool OnMessage(IMessageSinkMessage message)
    {
        if (message is ITestCaseDiscoveryMessage found) Cases.Add(found.TestCase);
        if (message is IDiscoveryCompleteMessage) Finished.Set();
        return true;
    }
    public void Dispose() => Finished.Dispose();
}
sealed class NoSourceInformation : ISourceInformationProvider
{
    public ISourceInformation GetSourceInformation(ITestCase testCase) => new SourceInformation();
    public void Dispose() { }
}
sealed class DiscoveryOptions : ITestFrameworkDiscoveryOptions
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    public TValue GetValue<TValue>(string name) => _values.TryGetValue(name, out var value) && value is TValue typed ? typed : default!;
    public void SetValue<TValue>(string name, TValue value) => _values[name] = value;
}
record AcceptedRow(string Id, string Name, string Outcome);
record Argument(string Type, string? Text, int? Integer);
record Row(int Ordinal, string Id, string XunitId, string Name, Argument[] Arguments, string ExpectedOutcome);
record Ledger(string Scope, string TestMvid, string TestImageSha256, string AcceptedTrxSha256,
              Dictionary<string, string> Images, Row[] Rows, string Limits);
record Result(int Ordinal, string Id, string XunitId, string Name, Argument[] Arguments, string Outcome, double Milliseconds, string? Error);
record CapturedOutcome(string State, string? Error);
