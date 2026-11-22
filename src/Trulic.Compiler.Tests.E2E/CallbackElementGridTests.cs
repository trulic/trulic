using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The element a walk over a <c>String</c> or a <c>Map</c> hands its callback,
/// or gives back, has a Trulic type (#1103): a one-code-point <c>String</c>,
/// and an <c>Entry&lt;K, V&gt;</c> with <c>Key</c> and <c>Value</c>. A member
/// on that element is judged as on any value of that type, and a clean cell
/// compiles and RUNS to the value an oracle over the same elements computes.
/// <para>
/// The member axis is derived: every member <see cref="IntrinsicReceivers"/>
/// carries on the kind whose policy contract takes a callback, and every
/// carried member that gives the receiver back without one and takes only a
/// count. <see cref="Roles"/> states how each is applied and what it computes;
/// <see cref="EveryCrossedMember_HasARole"/> holds the two together. The
/// element axis is <see cref="Probes"/>, and the spelling axis a value and a
/// path from a declaration's example.
/// </para>
/// <para>
/// The declaration axis is <see cref="EntryDeclarations"/>: a module that
/// declares or imports its own <c>Entry</c> walks a map as a module that does
/// not. It is crossed with the map kinds, every member and every probe, on
/// the value spelling. A <c>String</c> element has no entry to capture, and
/// the path spelling reaches the same callback parameter, so those cells are
/// not crossed.
/// </para>
/// </summary>
public sealed class CallbackElementGridTests
{
    private const string StringInput = "b\U0001D11Ea";

    /// <summary>The input's elements: one per code point, as §3.1.2 counts a
    /// string.</summary>
    private static readonly object[] StringElements = ["b", "\U0001D11E", "a"];

    /// <summary>The input's entries in key order, the order a map walks in
    /// (§3.9). The values run against the keys, so an order by value is not
    /// the order by key.</summary>
    private static readonly object[] MapElements =
    [
        new KeyValuePair<string, long>("a", 3),
        new KeyValuePair<string, long>("b", 1),
        new KeyValuePair<string, long>("cc", 2),
    ];

    /// <summary>The entries of a map of strings, in key order. The value
    /// lengths run against the keys.</summary>
    private static readonly object[] TextMapElements =
    [
        new KeyValuePair<string, string>("a", "zzz"),
        new KeyValuePair<string, string>("b", "x"),
        new KeyValuePair<string, string>("cc", "yy"),
    ];

    private static KeyValuePair<string, string> Text(object e) => (KeyValuePair<string, string>)e;

    /// <summary>The entries of a map of union values, in key order. A variant
    /// stands as its name.</summary>
    private static readonly object[] StatusMapElements =
    [
        new KeyValuePair<string, string>("a", "Online"),
        new KeyValuePair<string, string>("b", "Online"),
        new KeyValuePair<string, string>("cc", "Offline"),
    ];

    /// <summary>
    /// The receivers crossed: the kind the receiver table carries members on,
    /// the declared type, its literal and its elements. A map of union values
    /// is the receiver that can hold a variant match on an entry's field.
    /// </summary>
    private static readonly Dictionary<string, (string Receiver, string Declared, string Literal, object[] Elements)> Kinds =
        new(StringComparer.Ordinal)
        {
            ["String"] = ("String", "String", "\"" + StringInput + "\"", StringElements),
            ["Map"] = ("Map", "Map<String, Integer>",
                "Map<String, Integer> { \"b\": 1, \"cc\": 2, \"a\": 3 }", MapElements),
            ["TextMap"] = ("Map", "Map<String, String>",
                "Map<String, String> { \"b\": \"x\", \"cc\": \"yy\", \"a\": \"zzz\" }", TextMapElements),
            ["StatusMap"] = ("Map", "Map<String, Status>",
                "Map<String, Status> { \"b\": Status.Online, \"cc\": Status.Offline, \"a\": Status.Online }",
                StatusMapElements),
        };

    /// <summary>
    /// One member on the element: the expression over <c>e</c>, whether it
    /// is a <c>Boolean</c>, the codes analysis gives it (empty for a legal
    /// member), and the value it has on an element.
    /// </summary>
    private sealed record Probe(
        string Expression, bool IsBoolean, string[] Codes, Func<object, long>? Value);

    private static string Key(object e) => ((KeyValuePair<string, long>)e).Key;

    /// <summary>
    /// The element axis. It holds the members the binder judges (a scalar
    /// member, a field, a comparison, an undeclared member, an intrinsic the
    /// type does not carry), a user function called on the element (UFCS), a
    /// <c>match</c> on the element and on an entry's field, and arithmetic on
    /// an entry.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, Probe>> Probes =
        new(StringComparer.Ordinal)
        {
            ["String"] = new(StringComparer.Ordinal)
            {
                ["length"] = new("e.Length", false, [], e => TrulicString.Length((string)e)),
                ["comparison"] = new("e == \"a\"", true, [], e => (string)e == "a" ? 1 : 0),
                ["concatenation"] = new("(e + e).Length", false, [], e => 2 * TrulicString.Length((string)e)),
                ["ufcs"] = new("e.IsA()", true, [], e => (string)e == "a" ? 1 : 0),
                ["match-literal"] = new("match e {\n      \"a\" => 2\n      _ => 1\n    }", false, [],
                    e => (string)e == "a" ? 2 : 1),
                // `Online` is a case another union declares, over an element
                // with none (#1241, D16).
                ["match-variant"] = new("match e {\n      Online => 2\n      _ => 1\n    }", false,
                    [DiagnosticCodes.ForeignUnionVariantPattern], null),
                ["keys"] = new("e.Keys.Length > 0", true, [DiagnosticCodes.IntrinsicMemberReceiver], null),
                ["Key"] = new("e.Key == \"a\"", true, [DiagnosticCodes.UndeclaredMember], null),
            },
            ["Map"] = new(StringComparer.Ordinal)
            {
                ["Key"] = new("e.Key.Length", false, [], e => TrulicString.Length(Key(e))),
                ["Value"] = new("e.Value", false, [], e => ((KeyValuePair<string, long>)e).Value),
                ["comparison"] = new("e.Key == \"b\"", true, [], e => Key(e) == "b" ? 1 : 0),
                ["ufcs-Key"] = new("e.Key.IsA()", true, [], e => Key(e) == "a" ? 1 : 0),
                ["plus"] = new("(e + e) == e", true, [DiagnosticCodes.UndefinedScalarArithmetic], null),
                ["minus"] = new("(e - e) == e", true, [DiagnosticCodes.UndefinedScalarArithmetic], null),
                ["times"] = new("(e * e) == e", true, [DiagnosticCodes.UndefinedScalarArithmetic], null),
                // An entry is known to be no number, so the divisor guard does
                // not ask for a proof that it is not zero.
                ["divide"] = new("(e / e) == e", true, [DiagnosticCodes.UndefinedScalarArithmetic], null),
                ["keys"] = new("e.Keys.Length > 0", true, [DiagnosticCodes.IntrinsicMemberReceiver], null),
                // An entry carries only `Key` and `Value` (#1143).
                ["Nope"] = new("e.Nope > 0", true, [DiagnosticCodes.IntrinsicMemberReceiver], null),
                // An intrinsic the entry's field does not carry (#1133).
                ["Value-length"] = new("e.Value.Length > 0", true, [DiagnosticCodes.IntrinsicMemberReceiver], null),
                ["Key-keys"] = new("e.Key.Keys.Length > 0", true, [DiagnosticCodes.IntrinsicMemberReceiver], null),
            },
            // A map of strings, where an intrinsic on either field is legal
            // (#1133).
            ["TextMap"] = new(StringComparer.Ordinal)
            {
                ["Value-length"] = new("e.Value.Length", false, [], e => TrulicString.Length(Text(e).Value)),
                ["Key-length"] = new("e.Key.Length", false, [], e => TrulicString.Length(Text(e).Key)),
                ["Value-keys"] = new("e.Value.Keys.Length > 0", true, [DiagnosticCodes.IntrinsicMemberReceiver], null),
            },
            ["StatusMap"] = new(StringComparer.Ordinal)
            {
                ["match-Value"] = new("match e.Value {\n      Online => 2\n      Offline => 1\n    }", false, [],
                    e => ((KeyValuePair<string, string>)e).Value == "Online" ? 2 : 1),
                ["ufcs-Key"] = new("e.Key.IsA()", true, [],
                    e => ((KeyValuePair<string, string>)e).Key == "a" ? 1 : 0),
                ["match-entry"] = new("match e {\n      Online => 2\n      _ => 1\n    }", false,
                    [DiagnosticCodes.ForeignUnionVariantPattern], null),
            },
        };

    /// <summary>The probe as an <c>Integer</c>: itself, or 2 where a
    /// <c>Boolean</c> holds and 1 where it does not.</summary>
    private static string IntegerForm(Probe probe) =>
        probe.IsBoolean ? $"(if ({probe.Expression}) {{ 2 }} else {{ 1 }})" : $"({probe.Expression})";

    /// <summary>The probe as a <c>Boolean</c>: itself, or whether the
    /// <c>Integer</c> is above 1.</summary>
    private static string BooleanForm(Probe probe) =>
        probe.IsBoolean ? $"({probe.Expression})" : $"({probe.Expression} > 1)";

    private static long IntegerOf(Probe probe, object element) =>
        probe.IsBoolean ? probe.Value!(element) == 1 ? 2 : 1 : probe.Value!(element);

    private static bool BooleanOf(Probe probe, object element) =>
        probe.IsBoolean ? probe.Value!(element) == 1 : probe.Value!(element) > 1;

    /// <summary>The digits of a sequence of integers, so a fold keeps the order
    /// it read them in.</summary>
    private static long Digits(IEnumerable<long> values) =>
        values.Aggregate(0L, (acc, x) => acc * 10 + x);

    /// <summary>
    /// How each member is applied to the receiver <c>R</c> and what it
    /// computes. <c>P</c> is the probe as an <c>Integer</c> and <c>Q</c> as a
    /// <c>Boolean</c>. Every body returns an <c>Integer</c>, and a result that
    /// is a sequence is folded into its digits, so the oracle sees its order.
    /// </summary>
    private static readonly Dictionary<string, (string Body, Func<object[], Probe, long> Oracle)> Roles =
        new(StringComparer.Ordinal)
        {
            ["any"] = ("return if (R.any(e => Q)) { 1 } else { 0 };", (xs, p) => xs.Any(x => BooleanOf(p, x)) ? 1 : 0),
            ["exists"] = ("return if (R.exists(e => Q)) { 1 } else { 0 };", (xs, p) => xs.Any(x => BooleanOf(p, x)) ? 1 : 0),
            ["some"] = ("return if (R.some(e => Q)) { 1 } else { 0 };", (xs, p) => xs.Any(x => BooleanOf(p, x)) ? 1 : 0),
            ["all"] = ("return if (R.all(e => Q)) { 1 } else { 0 };", (xs, p) => xs.All(x => BooleanOf(p, x)) ? 1 : 0),
            ["forall"] = ("return if (R.forall(e => Q)) { 1 } else { 0 };", (xs, p) => xs.All(x => BooleanOf(p, x)) ? 1 : 0),
            ["every"] = ("return if (R.every(e => Q)) { 1 } else { 0 };", (xs, p) => xs.All(x => BooleanOf(p, x)) ? 1 : 0),
            ["count"] = ("return R.count(e => Q);", (xs, p) => xs.Count(x => BooleanOf(p, x))),
            ["sum"] = ("return R.sum(e => P);", (xs, p) => xs.Sum(x => IntegerOf(p, x))),
            ["fold"] = ("return R.fold(0, acc => e => acc * 10 + P);", (xs, p) => Digits(xs.Select(x => IntegerOf(p, x)))),
            ["reduce"] = ("let e = R.reduce(acc => e => e);\n  return P;", (xs, p) => IntegerOf(p, xs[^1])),
            ["map"] = ("return R.map(e => P).fold(0, acc => x => acc * 10 + x);", (xs, p) => Digits(xs.Select(x => IntegerOf(p, x)))),
            ["filter"] = ("return R.filter(e => Q).fold(0, acc => e => acc * 10 + P);",
                (xs, p) => Digits(xs.Where(x => BooleanOf(p, x)).Select(x => IntegerOf(p, x)))),
            ["sort"] = ("return R.sort(e => 0 - P).fold(0, acc => e => acc * 10 + P);",
                (xs, p) => Digits(xs.OrderBy(x => -IntegerOf(p, x)).Select(x => IntegerOf(p, x)))),
            ["min"] = ("return match R.min(e => 0 - P) {\n    Some(e) => P\n    None => 0\n  };",
                (xs, p) => IntegerOf(p, xs.MinBy(x => -IntegerOf(p, x))!)),
            ["max"] = ("return match R.max(e => 0 - P) {\n    Some(e) => P\n    None => 0\n  };",
                (xs, p) => IntegerOf(p, xs.MaxBy(x => -IntegerOf(p, x))!)),
            ["take"] = ("return R.take(2).fold(0, acc => e => acc * 10 + P);", (xs, p) => Digits(xs.Take(2).Select(x => IntegerOf(p, x)))),
            ["drop"] = ("return R.drop(2).fold(0, acc => e => acc * 10 + P);", (xs, p) => Digits(xs.Skip(2).Select(x => IntegerOf(p, x)))),
            ["Reverse"] = ("return R.Reverse.fold(0, acc => e => acc * 10 + P);", (xs, p) => Digits(xs.Reverse().Select(x => IntegerOf(p, x)))),
        };

    /// <summary>
    /// The members crossed on a kind: a carried member whose contract takes a
    /// callback, and a carried member that gives the receiver back with no
    /// callback and no argument but a count.
    /// </summary>
    internal static IEnumerable<string> CrossedMembers(string kind) =>
        IntrinsicMemberCalls.All
            .Where(member => IntrinsicReceivers.Carries(kind, member))
            .Where(member => IntrinsicCallSignatures.CollectionOperation(member) is { } contract
                && (contract.CallbackKind != CollectionCallbackKind.None
                    || contract.ResultKind is CollectionResultKind.Receiver or CollectionResultKind.Walk
                       && (IntrinsicCallSignatures.ArgumentsOf(kind, member) is { } arguments
                           ? arguments.All(a => a is { Kind: IntrinsicArgumentKind.Exact, Type: "Integer" })
                           : contract.Arity == 0)))
            .OrderBy(member => member, StringComparer.Ordinal);

    [Fact]
    public void EveryCrossedMember_HasARole() =>
        Assert.Equal([], Kinds.Values.SelectMany(kind => CrossedMembers(kind.Receiver)).Distinct()
            .Where(m => !Roles.ContainsKey(m)).ToList());

    /// <summary>The member axis, pinned: a carriage or contract change that
    /// drops a member from the grid fails here.</summary>
    [Fact]
    public void TheMemberAxis_IsEveryCarriedWalk() =>
        Assert.Equal(
            "Map: all any count drop every exists filter fold forall map max min reduce some sort sum take\n"
            + "String: Reverse all any count drop every exists fold forall reduce some sum take",
            string.Join("\n", Kinds.Values.Select(kind => kind.Receiver).Distinct().Order(StringComparer.Ordinal)
                .Select(kind => kind + ": " + string.Join(" ", CrossedMembers(kind)))));

    /// <summary>
    /// A module's own <c>Entry</c>: none, one with the entry's field names and
    /// other types, one with other field names, and one that another module
    /// declares and this module imports. The second element is the
    /// declaration in the probe module, and the third the imported module.
    /// </summary>
    private static readonly Dictionary<string, (string Local, string? Imported)> EntryDeclarations =
        new(StringComparer.Ordinal)
        {
            ["none"] = ("", null),
            ["same-names"] = ("shape Entry {\n  Key: Integer\n  Value: String\n}\n", null),
            ["other-names"] = ("shape Entry {\n  Name: String\n}\n", null),
            ["imported"] = ("", "module Probe.EntryLib\n\nshape Entry {\n  Key: Integer\n  Value: String\n}\n"),
        };

    public static TheoryData<string, string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var kind in Kinds.Keys.Order(StringComparer.Ordinal))
            foreach (var member in CrossedMembers(Kinds[kind].Receiver))
                foreach (var probe in Probes[kind].Keys.Order(StringComparer.Ordinal))
                {
                    foreach (var spelling in new[] { "value", "path" })
                        data.Add(kind, member, probe, spelling, "none");
                    if (Kinds[kind].Receiver != "Map") continue;
                    foreach (var entry in EntryDeclarations.Keys.Where(e => e != "none").Order(StringComparer.Ordinal))
                        data.Add(kind, member, probe, "value", entry);
                }
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(
            Kinds.Keys.Sum(kind => CrossedMembers(Kinds[kind].Receiver).Count() * Probes[kind].Count
                * (2 + (Kinds[kind].Receiver == "Map" ? EntryDeclarations.Count - 1 : 0))),
            Cells().Count);

    /// <summary>
    /// A member on the element is judged as on any value of its type: a legal
    /// member is clean and runs to the oracle's value, and an illegal one is
    /// the code that type gives it, on the value and on the path.
    /// </summary>
    internal static void AMemberOnTheElement_IsJudgedAndRuns(
        string kind, string member, string probeName, string spelling, string entry)
    {
        var (localEntry, importedEntry) = EntryDeclarations[entry];
        var (_, declared, literal, elements) = Kinds[kind];
        var probe = Probes[kind][probeName];
        var receiver = spelling == "value" ? "r" : "Holder.Sample.Value";
        var body = Roles[member].Body
            .Replace("R.", receiver + ".", StringComparison.Ordinal)
            .Replace("P", IntegerForm(probe), StringComparison.Ordinal)
            .Replace("Q", BooleanForm(probe), StringComparison.Ordinal);
        var import = importedEntry is null ? "" : "import Probe.EntryLib\n";
        var source = $$"""
            module Probe.CallbackElement
            {{import}}
            {{localEntry}}
            union Status {
              Online
              Offline
            }

            pure IsA(c: String): Boolean {
              return c == "a";
            }

            shape Holder {
              Value: {{declared}}

              example Sample {
                Value: {{literal}}
              }
            }

            pure F(r: {{declared}}): Integer {
              {{body}}
            }
            """;
        // A refused member is refused at each place the body reads the probe.
        var expected = Enumerable.Repeat(probe.Codes, Roles[member].Body.Count(c => c is 'P' or 'Q'))
            .SelectMany(codes => codes)
            .Order(StringComparer.Ordinal)
            .ToList();
        var module = TrulicParser.Parse(source);
        List<Trulic.Compiler.Ast.ModuleDecl> modules = importedEntry is null
            ? [module]
            : [TrulicParser.Parse(importedEntry), module];
        var codes = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(codes.SequenceEqual(expected),
            $"`{body}` over a `{declared}` (own Entry: {entry}): analysis gives [{string.Join(", ", codes)}], "
            + $"and the element's type gives [{string.Join(", ", expected)}].\n{source}");
        if (probe.Codes.Length > 0) return;

        var actual = CompileAndRun(modules, $"`{body}` over a `{declared}` (own Entry: {entry}) does not compile", assembly =>
        {
            var function = assembly.GetType("Probe.CallbackElement.CallbackElementFunctions")!
                .GetMethod("F", BindingFlags.Public | BindingFlags.Static)!;
            object input = kind switch
            {
                "String" => StringInput,
                "Map" => TrulicMap.Of(("b", 1L), ("cc", 2L), ("a", 3L)),
                "TextMap" => TrulicMap.Of(("b", "x"), ("cc", "yy"), ("a", "zzz")),
                _ => StatusMapInput(assembly),
            };
            return (long)function.Invoke(null, [input])!;
        });
        Assert.Equal(Roles[member].Oracle(elements, probe), actual);
    }

    /// <summary>The <c>StatusMap</c> input, built from the emitted union.</summary>
    private static object StatusMapInput(Assembly assembly)
    {
        var status = assembly.GetType("Probe.CallbackElement.Status")!;
        object Variant(string name) =>
            status.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? status.GetProperty(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var pair = typeof(ValueTuple<,>).MakeGenericType(typeof(string), status);
        var entries = Array.CreateInstance(pair, 3);
        entries.SetValue(Activator.CreateInstance(pair, "b", Variant("Online")), 0);
        entries.SetValue(Activator.CreateInstance(pair, "cc", Variant("Offline")), 1);
        entries.SetValue(Activator.CreateInstance(pair, "a", Variant("Online")), 2);
        return typeof(TrulicMap).GetMethod(nameof(TrulicMap.Of))!
            .MakeGenericMethod(typeof(string), status)
            .Invoke(null, [entries])!;
    }

    private static T CompileAndRun<T>(
        IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules, string because, Func<Assembly, T> run)
    {
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, because);
        return RoslynReferences.RunInCollectible(pe, run);
    }

    private static List<string> ErrorCodes(Trulic.Compiler.Ast.ModuleDecl module) =>
        SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .ToList();

    /// <summary>Runs <c>F</c> of a clean module named <c>Probe.Entry</c> on
    /// one argument.</summary>
    private static object Run(string body, string parameter, object argument, string result)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.Entry

            shape Row {
              Score: Integer
            }

            pure F(r: {{parameter}}): {{result}} {
              {{body}}
            }
            """);
        Assert.Empty(ErrorCodes(module));
        return CompileAndRun([module], body, assembly =>
            assembly.GetType("Probe.Entry.EntryFunctions")!
                .GetMethod("F", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, [argument])!);
    }

    private static List<string> CodesOf(string body, string parameter, string result) =>
        ErrorCodes(TrulicParser.Parse($$"""
            module Probe.Entry

            pure F(r: {{parameter}}): {{result}} {
              {{body}}
            }
            """));

    /// <summary>An entry renders as the map renders it, <c>key: value</c>,
    /// and not as the host's <c>[key, value]</c>.</summary>
    [Fact]
    public void AnEntry_RendersAsTheMapRendersIt() =>
        Assert.Equal("a: 3|b: 1",
            Run("return r.map(kv => kv.Text).fold(\"\", acc => t => if (acc == \"\") { t } else { acc + \"|\" + t });",
                "Map<String, Integer>", TrulicMap.Of(("b", 1L), ("a", 3L)), "String"));

    /// <summary>An entry is no scalar: it has no order as a key and takes no
    /// relational operator (§3.9.6).</summary>
    [Fact]
    public void AnEntry_IsNotOrderable()
    {
        Assert.Equal([DiagnosticCodes.UnorderableKey],
            CodesOf("return r.sort(kv => kv).Length;", "Map<String, Integer>", "Integer"));
        Assert.Equal([DiagnosticCodes.UnorderableKey],
            CodesOf("return match r.min(kv => kv) {\n    Some(e) => 1\n    None => 0\n  };",
                "Map<String, Integer>", "Integer"));
        Assert.Equal([DiagnosticCodes.NonScalarRelationalOperand],
            CodesOf("return r.any(kv => kv < kv);", "Map<String, Integer>", "Boolean"));
    }

    /// <summary>A string walks as code points: a surrogate pair is one element,
    /// so a count over a string equals its length.</summary>
    [Fact]
    public void AStringWalk_CountsASurrogatePairOnce() =>
        Assert.Equal(2L, Run("return r.count(c => c.Length == 1);", "String", "\U0001D11Ea", "Integer"));

    /// <summary>
    /// A <c>Some(x)</c> arm over a CALL subject types its binding from the
    /// call's result, as it does over a bare name. The binder typed the
    /// payload only for a bare name, so <c>e.Score</c> was a false
    /// <c>TRULIC2123</c>.
    /// </summary>
    [Fact]
    public void ASomeArmOverACallSubject_TypesItsBinding() =>
        Assert.Equal(1L, Run("""
            return match [Row { Score: 2 }, Row { Score: r }].min(x => x.Score) {
                Some(e) => e.Score
                None => 0
              };
            """, "Integer", 1L, "Integer"));

    [GridPart]
    public sealed class AMemberOnTheElement_IsJudgedAndRuns_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(CallbackElementGridTests.Cells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void AMemberOnTheElement_IsJudgedAndRuns(
            string kind, string member, string probeName, string spelling, string entry) =>
            CallbackElementGridTests.AMemberOnTheElement_IsJudgedAndRuns(kind, member, probeName, spelling, entry);
    }

    [GridPart]
    public sealed class AMemberOnTheElement_IsJudgedAndRuns_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(CallbackElementGridTests.Cells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void AMemberOnTheElement_IsJudgedAndRuns(
            string kind, string member, string probeName, string spelling, string entry) =>
            CallbackElementGridTests.AMemberOnTheElement_IsJudgedAndRuns(kind, member, probeName, spelling, entry);
    }

    [GridPart]
    public sealed class AMemberOnTheElement_IsJudgedAndRuns_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(CallbackElementGridTests.Cells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void AMemberOnTheElement_IsJudgedAndRuns(
            string kind, string member, string probeName, string spelling, string entry) =>
            CallbackElementGridTests.AMemberOnTheElement_IsJudgedAndRuns(kind, member, probeName, spelling, entry);
    }

    [GridPart]
    public sealed class AMemberOnTheElement_IsJudgedAndRuns_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(CallbackElementGridTests.Cells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void AMemberOnTheElement_IsJudgedAndRuns(
            string kind, string member, string probeName, string spelling, string entry) =>
            CallbackElementGridTests.AMemberOnTheElement_IsJudgedAndRuns(kind, member, probeName, spelling, entry);
    }
}
