using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.CoreIr.Evaluation;
using DiagnosticCodes = Trulic.Compiler.Diagnostics.DiagnosticCodes;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Boundary-hardening coverage for the emitted <c>__TrulicParseSupport</c>
/// coercion helpers: untyped temporal inputs (a <see cref="System.DateTime"/> where an
/// <c>Instant</c>/<c>Date</c>/<c>Time</c> field is declared), out-of-range and
/// non-finite floating-point inputs on a <c>Decimal</c> field (which must yield
/// <c>InvalidFormat</c> rather than throw <see cref="OverflowException"/>), and
/// value-type / non-generic dictionaries that satisfy neither generic dictionary
/// interface but should still bind as a shape's input map.
/// </summary>
public sealed class BoundaryParserCoercionTests
{
    [Theory]
    [InlineData(0L, "0:0,1:1", "OutOfRange")]
    [InlineData(1L, "0:1,0:3,1:1", "")]
    [InlineData(5L, "0:1,0:3,1:0", "Custom:Second")]
    [InlineData(10L, "0:1,0:2,1:1", "OutOfRange")]
    public void AliasParser_RecordsEveryIndependentCheck(long input, string expectedPath, string expectedCodes)
    {
        var (assembly, tables, _) = CompileCheckParsers();
        var owner = "check:Review.Parser.Alias";
        var sites = tables[owner];
        Assert.Equal(new[] { 4, 2 }, sites.Select(site => site.Outcomes.Count));
        Assert.All(sites, site => Assert.Equal(BranchSiteKind.Check, site.Kind));
        Assert.Equal(new[] { (3, 9), (4, 9) }, sites.Select(site => (site.Location.Line, site.Location.Column)));
        var context = new CheckContext();
        Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(context);
        object result;
        try { result = assembly.GetType(owner[6..])!.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!.Invoke(null, [input])!; }
        finally { Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(null); }
        Assert.Equal(expectedCodes.Length == 0 ? Array.Empty<ParseError>() : [new ParseError("", expectedCodes, input == 5 ? "five" : "range")],
            ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<ParseError>());
        if (expectedCodes.Length == 0)
        {
            var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
            Assert.Equal(input, value.GetType().GetProperty("Value")!.GetValue(value));
        }
        Assert.Equal(expectedCodes.Length == 0, result.GetType().GetProperty("IsSuccess")!.GetValue(result));
        Assert.Equal(expectedPath.Split(',').Select(step => owner + "/" + step), context.Path.Select(step => step.Owner + "/" + Array.FindIndex(sites.ToArray(), site => site.BranchId == step.Branch) + ":" + step.Outcome));
        Assert.Equal(new[] { owner, owner }, context.Entered);
        Assert.Equal(2, context.Exited);
        Assert.Empty(context.Stack);
    }

    public static IEnumerable<object[]> RecordParserCheckCases =>
        from kind in new[] { "Shape", "Entity" }
        from scenario in new[] { "failed", "missing-later", "missing-earlier", "draft-failed", "success", "draft-success", "draft-missing" }
        from independent in new[] { false, true }
        select new object[] { kind, scenario, independent };

    [Theory]
    [MemberData(nameof(RecordParserCheckCases))]
    public void RecordParser_ChecksKeepAvailabilityAccumulationAndDraft(string kind, string scenario, bool independent)
    {
        var (assembly, tables, module) = CompileCheckParsers(independent);
        var owner = "check:Review.Parser." + kind;
        var sites = tables[owner];
        Assert.Equal(new[] { 2, 2, 2 }, sites.Select(site => site.Outcomes.Count));
        Assert.All(sites, site => Assert.Equal(BranchSiteKind.Check, site.Kind));
        Assert.Equal((kind == "Shape" ? new[] { 8, 9, 10 } : new[] { 16, 17, 18 }).Select(line => (line, 9)),
            sites.Select(site => (site.Location.Line, site.Location.Column)));
        var allIds = tables.SelectMany(pair => pair.Value).Select(site => site.BranchId).ToArray();
        Assert.Equal(8, allIds.Length);
        Assert.Equal(8, allIds.Distinct().Count());
        Assert.Equal(Enumerable.Range(0, 8), allIds.Order());
        var input = new Dictionary<string, object?> { ["Id"] = 1L, ["N"] = scenario.Contains("success", StringComparison.Ordinal) || scenario == "draft-missing" ? 1L : 0L, ["Z"] = 2L };
        if (scenario is "failed" or "draft-failed") input["Z"] = 0L;
        if (scenario is "missing-later" or "draft-missing") input.Remove("Z");
        if (scenario == "missing-earlier") input.Remove("N");
        var draft = scenario.StartsWith("draft", StringComparison.Ordinal);
        var context = new CheckContext();
        Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(context);
        object result;
        try { result = assembly.GetType(owner[6..])!.GetMethod(draft ? "ParseInput" : "Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!.Invoke(null, [input])!; }
        finally { Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(null); }
        var errors = ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<ParseError>();
        var expectedErrors = scenario switch {
            "failed" => new[] { new ParseError("N", "OutOfRange", "positive"), new ParseError("", "Custom:Cross", "ordered") },
            "missing-later" => new[] { new ParseError("N", "OutOfRange", "positive"), new ParseError("Z", "MissingRequired") },
            "missing-earlier" => new[] { new ParseError("N", "MissingRequired") },
            "draft-failed" => new[] { new ParseError("N", "OutOfRange", "positive") },
            _ => Array.Empty<ParseError>(),
        };
        Assert.Equal(expectedErrors, errors);
        Assert.Equal(expectedErrors.Length == 0, result.GetType().GetProperty(draft ? "IsValid" : "IsSuccess")!.GetValue(result));
        if (draft)
        {
            var rawInput = result.GetType().GetProperty(nameof(Input<object>.Raw))!.GetValue(result);
            Assert.Same(input, rawInput);
        }
        else if (expectedErrors.Length == 0)
        {
            var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
            Assert.Equal(input["N"], value.GetType().GetProperty("N")!.GetValue(value));
            Assert.Equal(input["Z"], value.GetType().GetProperty("Z")!.GetValue(value));
            if (kind == "Entity") Assert.Equal(1L, value.GetType().GetProperty("Id")!.GetValue(value));
        }
        var expected = scenario switch {
            "failed" => "0:0,1:1,2:0",
            "missing-later" => independent ? "0:0" : "0:0,1:1",
            "draft-failed" => "0:0,1:1",
            "missing-earlier" => independent ? "1:1" : "",
            "success" => "0:1,1:1,2:1",
            "draft-missing" when independent => "0:1",
            _ => "0:1,1:1",
        };
        Assert.Equal(expected.Length == 0 ? Array.Empty<string>() : expected.Split(',').Select(step => owner + "/" + step),
            context.Path.Select(step => step.Owner + "/" + Array.FindIndex(sites.ToArray(), site => site.BranchId == step.Branch) + ":" + step.Outcome));
        Assert.Equal(Enumerable.Repeat(owner, expected.Length == 0 ? 0 : expected.Split(',').Length), context.Entered);
        Assert.Equal(context.Entered.Count, context.Exited);
        Assert.Empty(context.Stack);
        var row = Trulic.Verification.VerificationExecutor.RunSingle(new Trulic.Runtime.Internal.Verification.VerifyEntry(
            "parser", "Parser.trulic", 1, 1, "parser", 0, ctx => {
                Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(ctx);
                try { assembly.GetType(owner[6..])!.GetMethod(draft ? "ParseInput" : "Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!.Invoke(null, [input]); ctx.Pass(); }
                finally { Trulic.Runtime.Internal.Verification.VerificationContext.SetCurrent(null); }
            }, owner));
        Assert.Equal(Trulic.Verification.VerificationState.Verified, row.State);
        var clauses = expected.Length == 0 ? [] : expected.Split(',').Select(step => int.Parse(step.Split(':')[0], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(clauses.Select((clause, index) => (owner, Clause: (int?)clause, Checks: 1, Body: false, Line: 0,
                Exit: (Trulic.Runtime.Internal.Verification.CallExit?)Trulic.Runtime.Internal.Verification.CallExit.Returned, Parent: -1, From: index, To: index + 1)),
            (row.Calls ?? []).Select(call => (call.Function, call.CheckClause, call.ChecksReached, call.BodyEntered, call.LastLine, call.Exit, call.Parent, call.PathFrom, call.PathTo)));
        Assert.All(row.Calls ?? [], call => { Assert.Empty(call.Arguments); Assert.Empty(call.Capabilities); });
        var executed = expected.Length == 0 ? [] : expected.Split(',').Select(step => int.Parse(step.Split(':')[0], System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToArray();
        var mapped = 0;
        foreach (var state in Enum.GetValues<Trulic.Verification.VerificationState>())
        {
            var recorded = row with { State = state, Subject = new Trulic.Verification.CallSpan(0, row.Calls?.Count ?? 0) };
            var coverage = Trulic.Verification.Coverage.TrulicCoverage.Compute([module], ["Parser.trulic"], [recorded], tables).Single(f => f.Target == owner);
            Assert.Equal(0, coverage.RowsThatRanBody);
            var examples = state is Trulic.Verification.VerificationState.Verified or Trulic.Verification.VerificationState.Failed;
            Assert.Equal(sites.Select((site, index) => (site.Location.Line, Hits: examples && executed.Contains(index) ? 1 : 0,
                Unverified: state == Trulic.Verification.VerificationState.Unverified && executed.Contains(index) ? 1 : 0, Outcomes: examples && executed.Contains(index) ? 1 : 0, Total: 2)),
                sites.Select(site => coverage.Lines.Single(line => line.Line == site.Location.Line)).Select(line => (line.Line, line.Hits, line.UnverifiedHits, line.ExampleOutcomes, line.TotalOutcomes)));
            mapped++;
        }
        Assert.Equal(4, mapped);
    }

    private static (Assembly Assembly, IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> Tables, Trulic.Compiler.Syntax.ParsedModule Module) CompileCheckParsers(bool independent = false)
    {
        var source = """
            module Review.Parser
            type Alias: Integer
              check value > 0 && value < 10 rejects First("range")
              check value != 5 rejects Second("five")
            shape Shape {
              N: Integer
              Z: Integer
              check N > 0 rejects First because "positive"
              check N >= 0 rejects Second because "non-negative"
              check Z > N rejects Cross because "ordered"
            }
            entity Entity {
              Id: Integer
              N: Integer
              Z: Integer
              check N > 0 rejects First because "positive"
              check N >= 0 rejects Second because "non-negative"
              check Z > N rejects Cross because "ordered"
            }
            """;
        var module = TrulicParser.Parse(independent ? source.Replace("check N >= 0", "check Z >= 0", StringComparison.Ordinal) : source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject([module], ["Parser.trulic"], null, out var tables);
        var compilation = CSharpCompilation.Create("ParserChecks_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)), RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return (Assembly.Load(pe.ToArray()), tables, module);
    }

    private sealed class CheckContext : Trulic.Runtime.Internal.Verification.IVerificationRunContext
    {
        public List<string> Entered { get; } = [];
        public List<string> Stack { get; } = [];
        public List<(string Owner, int Branch, int Outcome)> Path { get; } = [];
        public int Exited { get; private set; }
        public DateTimeOffset Now => DateTimeOffset.UnixEpoch;
        public Guid CauseId => Guid.Empty;
        public Collation Collation => Collation.Ordinal;
        public ulong Seed => 0;
        public CancellationToken CancellationToken => default;
        public bool CapturesBindings => false;
        public void Pass() { }
        public void Fail(string actual, string expected, string? message = null) => Assert.Fail("parser reported a verification verdict");
        public void Unverified(string reason) => Assert.Fail(reason);
        public void Refused(string reason) => Assert.Fail(reason);
        public void RecordBranch(int branchId, int outcomeId) => Path.Add((Stack[^1], branchId, outcomeId));
        public void RecordBinding(int bindingId, string name, string renderedValue, string[] tags) { }
        public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities)
        { Entered.Add(function); Stack.Add(function); return Entered.Count - 1; }
        public void ExitCall(int call, int stage, int line, Trulic.Runtime.Internal.Verification.CallExit exit, object? value)
        { Assert.Equal(Trulic.Runtime.Internal.Verification.CallExit.Returned, exit); Assert.IsType<bool>(value); Exited++; Stack.RemoveAt(Stack.Count - 1); }
    }

    private const string Fixture = """
        module Test.Coercion

        shape Event {
          When: Instant
          Day: Date
          At: Time
          Price: Decimal
        }

        shape Wrapper {
          Inner: Event
        }

        shape Bag {
          Amounts: List<Decimal>
          Labels: Map<String, String>
        }

        shape OptBag {
          Amounts: List<Option<Decimal>>
          Labels: Map<String, Option<Decimal>>
        }

        shape Misc {
          N: Integer
          Big: Integer
          Flag: Boolean
          Label: String
        }

        type Amount: Decimal
          check value > 0 rejects InvalidAmount("amount must be positive")

        type NonEmptyAmounts: List<Amount>
          check value.Length > 0 rejects EmptyList("at least one amount required")

        union Note {
          Plain
          Tagged(Text: String, Label: Option<String>)
        }

        shape Ratio {
          Total: Decimal
          Count: Integer
          check Count != 0 && (Total / Count rounded HalfUp to 2) >= 0.0 rejects BadRatio because "ratio must be non-negative"
        }

        shape Page<T> {
          Items: List<T>
          Total: Integer
        }

        type AmountPage: Page<Amount>
        """;

    private static readonly Assembly Compiled = CompileFixture();

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors) Parse(
        string typeName, IReadOnlyDictionary<string, object?> input)
    {
        var type = Compiled.GetType($"Test.Coercion.{typeName}")
            ?? throw new InvalidOperationException($"{typeName} not emitted");
        var method = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])
            ?? throw new InvalidOperationException($"{typeName}.Parse not found");
        var result = method.Invoke(null, new object?[] { input })!;
        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        var errorsObj = result.GetType().GetProperty("Errors")!.GetValue(result)!;
        var errors = ((IEnumerable)errorsObj).Cast<ParseError>().ToList();
        return (isSuccess, errors);
    }

    private static Dictionary<string, object?> ValidEvent() => new()
    {
        ["When"] = new System.DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Utc),
        ["Day"] = new System.DateTime(2026, 6, 11),
        ["At"] = new System.DateTime(2026, 6, 11, 9, 30, 0),
        ["Price"] = 12.5m,
    };

    // -------------------------------------------------------------------------
    // Temporal coercion: a raw System.DateTime / DateTimeOffset satisfies the temporal
    // fields (JSON and DB layers routinely hand back System.DateTime).
    // -------------------------------------------------------------------------

    [Fact]
    public void TemporalFields_AcceptRawDateTime()
    {
        var (ok, errors) = Parse("Event", ValidEvent());
        Assert.True(ok, string.Join("; ", errors));
        Assert.Empty(errors);
    }

    [Fact]
    public void TemporalFields_AcceptRawDateTimeOffset()
    {
        var input = ValidEvent();
        input["When"] = new DateTimeOffset(2026, 6, 11, 9, 30, 0, TimeSpan.Zero);
        input["Day"] = new DateTimeOffset(2026, 6, 11, 0, 0, 0, TimeSpan.Zero);
        input["At"] = new DateTimeOffset(2026, 6, 11, 9, 30, 0, TimeSpan.Zero);
        var (ok, errors) = Parse("Event", input);
        Assert.True(ok, string.Join("; ", errors));
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // Decimal coercion: out-of-range / non-finite doubles must NOT throw
    // OverflowException — they degrade to InvalidFormat.
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(double.MaxValue)]
    [InlineData(double.MinValue)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void DecimalField_NonCoercibleDouble_IsInvalidFormat(double value)
    {
        var input = ValidEvent();
        input["Price"] = value;
        var (ok, errors) = Parse("Event", input);
        Assert.False(ok);
        var priceErr = Assert.Single(errors, e => e.Path == "Price");
        Assert.Equal("InvalidFormat", priceErr.Code);
    }

    [Fact]
    public void DecimalField_InRangeDouble_IsRejected()
    {
        var input = ValidEvent();
        input["Price"] = 19.99d;
        var (ok, errors) = Parse("Event", input);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Price" && e.Code == "InvalidFormat");
    }

    [Fact]
    public void DecimalField_ExactlyTwoTo96Double_IsInvalidFormat()
    {
        // (double)decimal.MaxValue rounds up to 2^96, which is > decimal.MaxValue.
        // A `<=` bound would admit exactly 2^96 and the cast would still throw —
        // the strict bound must reject it as InvalidFormat instead of crashing.
        var input = ValidEvent();
        input["Price"] = Math.Pow(2, 96);
        var (ok, errors) = Parse("Event", input);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Price" && e.Code == "InvalidFormat");
    }

    // -------------------------------------------------------------------------
    // Integer coercion from double: a double represents integers exactly only up
    // to 2^53. A larger integral double cannot faithfully carry the source
    // integer (e.g. 9223372036854775000 arrives as 9223372036854774784.0), so
    // coercing it to an Integer would silently yield a different value. Such inputs
    // must degrade to InvalidFormat, never truncate to a wrong long. Genuine
    // large integers arrive as long/decimal and are handled exactly.
    // -------------------------------------------------------------------------

    private static Dictionary<string, object?> ValidMisc() => new()
    {
        ["N"] = 7,
        ["Big"] = 100L,
        ["Flag"] = true,
        ["Label"] = "ok",
    };

    [Theory]
    [InlineData(9.2e18)]                    // ~2^63, well past the safe range
    [InlineData(9007199254740994.0)]        // 2^53 + 2: first even integer past the exact range
    [InlineData(9007199254740992.0)]        // 2^53 itself: unsafe — 2^53 + 1 also rounds to this double
    public void IntegerField_LossyIntegralDouble_IsInvalidFormat(double value)
    {
        var input = ValidMisc();
        input["Big"] = value;
        var (ok, errors) = Parse("Misc", input);
        Assert.False(ok);
        var bigErr = Assert.Single(errors, e => e.Path == "Big");
        Assert.Equal("InvalidFormat", bigErr.Code);
    }

    [Theory]
    [InlineData(1000.0)]                    // small, exact
    [InlineData(9007199254740991.0)]        // 2^53 - 1, the largest safe (bijective) integer
    public void IntegerField_IntegralDouble_IsRejected(double value)
    {
        var input = ValidMisc();
        input["Big"] = value;
        var (ok, errors) = Parse("Misc", input);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Big" && e.Code == "InvalidFormat");
    }

    [Fact]
    public void IntegerField_GenuineLargeLong_CoercesExactly()
    {
        // A real long beyond 2^53 arrives as `long`, not `double`, and binds
        // exactly — the precision guard only affects the double path.
        var input = ValidMisc();
        input["Big"] = 9223372036854775000L;
        var (ok, errors) = Parse("Misc", input);
        Assert.True(ok, string.Join("; ", errors));
    }

    // -------------------------------------------------------------------------
    // List coercion: a dictionary is IEnumerable but is not a list.
    // -------------------------------------------------------------------------

    [Fact]
    public void ListField_RejectsDictionary()
    {
        var input = new Dictionary<string, object?>
        {
            ["Amounts"] = new Dictionary<string, object?> { ["a"] = 1m },
            ["Labels"] = new Dictionary<string, object?>(),
        };
        var (ok, errors) = Parse("Bag", input);
        Assert.False(ok);
        var err = Assert.Single(errors, e => e.Path == "Amounts");
        Assert.Equal("InvalidFormat", err.Code);
    }

    // -------------------------------------------------------------------------
    // Map-key path escaping: a key with quotes/backslashes stays well-formed.
    // -------------------------------------------------------------------------

    [Fact]
    public void MapKey_WithQuote_IsEscapedInPath()
    {
        var input = new Dictionary<string, object?>
        {
            ["Amounts"] = new List<object?>(),
            ["Labels"] = new Dictionary<string, object?> { ["a\"b"] = 5 }, // non-string value fails
        };
        var (ok, errors) = Parse("Bag", input);
        Assert.False(ok);
        // The quote in the key is backslash-escaped so the path is unambiguous.
        var err = Assert.Single(errors, e => e.Code == "InvalidFormat" && e.Path.StartsWith("Labels["));
        Assert.Equal("Labels[\"a\\\"b\"]", err.Path);
    }

    // -------------------------------------------------------------------------
    // Map coercion: a non-generic / value-type dictionary still binds as a
    // shape's input map (IReadOnlyDictionary<,> is covariant only over refs).
    // -------------------------------------------------------------------------

    [Fact]
    public void NestedShape_AcceptsNonGenericDictionary()
    {
        var inner = new Hashtable
        {
            ["When"] = new System.DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Utc),
            ["Day"] = new System.DateTime(2026, 6, 11),
            ["At"] = new System.DateTime(2026, 6, 11, 9, 30, 0),
            ["Price"] = 12.5m,
        };
        var (ok, errors) = Parse("Wrapper", new Dictionary<string, object?> { ["Inner"] = inner });
        Assert.True(ok, string.Join("; ", errors));
        Assert.Empty(errors);
    }

    // -------------------------------------------------------------------------
    // Option inside a collection: a null element/value parses as None, not a
    // missing element/entry.
    // -------------------------------------------------------------------------

    [Fact]
    public void ListOfOption_NullElement_IsNoneNotMissing()
    {
        var input = new Dictionary<string, object?>
        {
            ["Amounts"] = new List<object?> { 1m, null, 3m },
            ["Labels"] = new Dictionary<string, object?>(),
        };
        var (ok, errors) = Parse("OptBag", input);
        Assert.True(ok, string.Join("; ", errors));
        Assert.DoesNotContain(errors, e => e.Code == "MissingRequired");
    }

    [Fact]
    public void MapOfOption_NullValue_IsNoneNotMissing()
    {
        var input = new Dictionary<string, object?>
        {
            ["Amounts"] = new List<object?>(),
            ["Labels"] = new Dictionary<string, object?> { ["a"] = 1m, ["b"] = null },
        };
        var (ok, errors) = Parse("OptBag", input);
        Assert.True(ok, string.Join("; ", errors));
        Assert.DoesNotContain(errors, e => e.Code == "MissingRequired");
    }

    // -------------------------------------------------------------------------
    // Container aliases: `type X: List<Y>` accepts untyped boundary input and
    // runs its own length check, instead of demanding a pre-built TrulicList.
    // -------------------------------------------------------------------------

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors) ParseScalar(string typeName, object? input)
    {
        var type = Compiled.GetType($"Test.Coercion.{typeName}")
            ?? throw new InvalidOperationException($"{typeName} not emitted");
        var method = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])
            ?? throw new InvalidOperationException($"{typeName}.Parse not found");
        var result = method.Invoke(null, new[] { input })!;
        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        var errorsObj = result.GetType().GetProperty("Errors")!.GetValue(result)!;
        return (isSuccess, ((IEnumerable)errorsObj).Cast<ParseError>().ToList());
    }

    [Fact]
    public void ContainerAlias_AcceptsListBoundaryInput()
    {
        var (ok, errors) = ParseScalar("NonEmptyAmounts", new List<object?> { 1m, 2m });
        Assert.True(ok, string.Join("; ", errors));
    }

    [Fact]
    public void ContainerAlias_EmptyList_FailsOwnCheck()
    {
        var (ok, errors) = ParseScalar("NonEmptyAmounts", new List<object?>());
        Assert.False(ok);
        var err = Assert.Single(errors);
        Assert.Equal("EmptyList", err.Code);
    }

    [Fact]
    public void ContainerAlias_ElementFailure_IsIndexAnchored()
    {
        var (ok, errors) = ParseScalar("NonEmptyAmounts", new List<object?> { 1m, -5m });
        Assert.False(ok);
        var err = Assert.Single(errors, e => e.Path == "[1]");
        Assert.Equal("InvalidAmount", err.Code);
    }

    // -------------------------------------------------------------------------
    // Integer coercion: accept integral numeric boxings (double/decimal/long),
    // reject non-integral and out-of-range without throwing.
    // -------------------------------------------------------------------------

    private static Dictionary<string, object?> Misc(object? n) =>
        new() { ["N"] = n, ["Big"] = 1L, ["Flag"] = true, ["Label"] = "x" };

    [Theory]
    [InlineData(5)]            // int
    [InlineData(5L)]           // long
    [InlineData(5.0)]          // integral double (common JSON/Newtonsoft boxing)
    public void IntField_AcceptsIntegralNumericBoxings(object n)
    {
        var (ok, errors) = Parse("Misc", Misc(n));
        Assert.Equal(n is not double, ok);
        Assert.Equal(n is double ? 1 : 0, errors.Count);
    }

    [Fact]
    public void IntField_AcceptsIntegralDecimal()
    {
        var (ok, errors) = Parse("Misc", Misc(5m));
        Assert.True(ok, string.Join("; ", errors));
    }

    [Fact]
    public void IntField_RejectsNonIntegralDouble()
    {
        var (ok, errors) = Parse("Misc", Misc(5.5));
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "N" && e.Code == "InvalidFormat");
    }

    [Fact]
    public void IntField_OverflowingDecimal_IsInvalidFormatNotThrow()
    {
        // One past the 64-bit range an `Integer` holds (#1246).
        var (ok, errors) = Parse("Misc", Misc(9223372036854775808m));
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "N" && e.Code == "InvalidFormat");
    }

    [Fact]
    public void IntegerField_IntegralDouble_IsInvalidFormat()
    {
        var input = Misc(1);
        input["Big"] = 5.0; // integral double within the Integer range
        var (ok, errors) = Parse("Misc", input);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Big" && e.Code == "InvalidFormat");
    }

    [Fact]
    public void IntegerField_DoubleAtTwoPow63_IsInvalidFormatNotOverflow()
    {
        // long.MaxValue is not representable as double; the nearest double is
        // 2^63 (one past the range). It must be InvalidFormat, never cast to
        // long (which would silently wrap to long.MinValue).
        var input = Misc(1);
        input["Big"] = 9223372036854775808.0; // 2^63 as a double
        var (ok, errors) = Parse("Misc", input);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Big" && e.Code == "InvalidFormat");
    }

    // -------------------------------------------------------------------------
    // Strict coercions: numbers aren't stringified, non-bool isn't booleanized,
    // present-but-null is treated as a missing required field.
    // -------------------------------------------------------------------------

    [Fact]
    public void StringField_DoesNotStringifyNumbers()
    {
        var input = Misc(1);
        input["Label"] = 42; // a number is not a String
        var (ok, errors) = Parse("Misc", input);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Label" && e.Code == "InvalidFormat");
    }

    [Fact]
    public void BoolField_AcceptsBoolAndStringButNotInteger()
    {
        Assert.True(Parse("Misc", Misc(1)).IsSuccess);
        var asString = Misc(1); asString["Flag"] = "true";
        Assert.True(Parse("Misc", asString).IsSuccess);
        var asInt = Misc(1); asInt["Flag"] = 1; // 1 is not a Boolean
        var (ok, errors) = Parse("Misc", asInt);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Flag" && e.Code == "InvalidFormat");
    }

    [Fact]
    public void PresentButNullRequiredField_IsMissingRequired()
    {
        var input = Misc(1);
        input["Flag"] = null; // present key, null value
        var (ok, errors) = Parse("Misc", input);
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Flag" && e.Code == "MissingRequired");
    }

    // -------------------------------------------------------------------------
    // System.Text.Json: JsonElement values (scalars, nested object, array)
    // are unwrapped, so STJ-to-object input parses like boxed primitives.
    // -------------------------------------------------------------------------

    [Fact]
    public void JsonElementScalars_AreUnwrapped()
    {
        using var doc = JsonDocument.Parse(
            """{ "When": "2026-06-11T09:30:00Z", "Day": "2026-06-11", "At": "09:30:00", "Price": 12.5 }""");
        var input = new Dictionary<string, object?>();
        foreach (var p in doc.RootElement.EnumerateObject()) input[p.Name] = p.Value;
        var (ok, errors) = Parse("Event", input);
        Assert.True(ok, string.Join("; ", errors));
    }

    [Fact]
    public void JsonElementNestedObject_IsUnwrappedAsMap()
    {
        using var doc = JsonDocument.Parse(
            """{ "Inner": { "When": "2026-06-11T09:30:00Z", "Day": "2026-06-11", "At": "09:30:00", "Price": 1 } }""");
        var input = new Dictionary<string, object?> { ["Inner"] = doc.RootElement.GetProperty("Inner") };
        var (ok, errors) = Parse("Wrapper", input);
        Assert.True(ok, string.Join("; ", errors));
    }

    [Fact]
    public void JsonElementArray_IsUnwrappedAsList()
    {
        using var doc = JsonDocument.Parse("""{ "Amounts": [1, 2.5, 3], "Labels": {} }""");
        var input = new Dictionary<string, object?>
        {
            ["Amounts"] = doc.RootElement.GetProperty("Amounts"),
            ["Labels"] = doc.RootElement.GetProperty("Labels"),
        };
        var (ok, errors) = Parse("Bag", input);
        Assert.True(ok, string.Join("; ", errors));
    }

    // -------------------------------------------------------------------------
    // Union variant with an Option field: absent => None, not MissingRequired.
    // -------------------------------------------------------------------------

    [Fact]
    public void UnionVariant_AbsentOptionalField_IsNoneNotMissing()
    {
        var (ok, errors) = Parse("Note", new Dictionary<string, object?>
        {
            ["$type"] = "Tagged",
            ["Text"] = "hi", // Label (Option<String>) absent
        });
        Assert.True(ok, string.Join("; ", errors));
        Assert.DoesNotContain(errors, e => e.Code == "MissingRequired");
    }

    // -------------------------------------------------------------------------
    // Cross-field check using a rounded-division expression: the check must be
    // gated on the fields it references, so an invalid Count defers it (and
    // avoids evaluating Total / Count with Count's default 0).
    // -------------------------------------------------------------------------

    [Fact]
    public void RoundedDivisionCrossFieldCheck_IsGatedOnReferencedFields()
    {
        var (ok, errors) = Parse("Ratio", new Dictionary<string, object?>
        {
            ["Total"] = 10m,
            ["Count"] = "nan", // invalid -> the check must not fire on a default Count
        });
        Assert.False(ok);
        Assert.Single(errors, e => e.Path == "Count" && e.Code == "InvalidFormat");
        Assert.DoesNotContain(errors, e => e.Code == "Custom:BadRatio");
    }

    // -------------------------------------------------------------------------
    // Generic alias base: `type AmountPage: Page<Amount>` accepts boundary input
    // (threads the element parser) instead of emitting uncompilable C#.
    // -------------------------------------------------------------------------

    [Fact]
    public void GenericAliasBase_ParsesBoundaryInput()
    {
        var (ok, errors) = ParseScalar("AmountPage", new Dictionary<string, object?>
        {
            ["Items"] = new List<object?> { 1m, 2m },
            ["Total"] = 2,
        });
        Assert.True(ok, string.Join("; ", errors));
    }

    /// <summary>The codes that <c>docs/parse-codes.md</c> gives a check of one field. The parser, the constructor and the
    /// evaluator report the same code for the same broken check.</summary>
    [Theory]
    [InlineData("List<Integer>", "Held.Length > 0", 0, "EmptyList")]
    [InlineData("List<Integer>", "Held.Length >= 1", 0, "EmptyList")]
    [InlineData("List<Integer>", "1 <= Held.Length", 0, "EmptyList")]
    [InlineData("List<Integer>", "Held.Length <= 1", 2, "InvalidLength")]
    [InlineData("List<Integer>", "1 >= Held.Length", 2, "InvalidLength")]
    [InlineData("List<Integer>", "Held.Length > 1", 1, "InvalidLength")]
    [InlineData("Numbers", "Held.Length > 0", 0, "EmptyList")]
    [InlineData("Numbers", "Held.Value.Length > 0", 0, "EmptyList")]
    [InlineData("String", "Held.Length > 0", 0, "InvalidLength")]
    [InlineData("String", "Held.Length <= 1", 2, "InvalidLength")]
    [InlineData("String", "Held.Length == 1", 2, "InvalidLength")]
    [InlineData("String", "Held.Length >= 1 && Held.Length <= 3", 4, "Custom:Broken")]
    [InlineData("String", "Held.Length != 2", 2, "Custom:Broken")]
    [InlineData("Integer", "Held > 0", 0, "OutOfRange")]
    [InlineData("Integer", "Held >= 1 && Held <= 3", 4, "OutOfRange")]
    [InlineData("Integer", "Held == 1", 2, "Custom:Broken")]
    [InlineData("Integer", "Held > \"ab\".Length", 1, "Custom:Broken")]
    [InlineData("Integer", "\"ab\".Length < Held", 1, "Custom:Broken")]
    public void AFieldCheck_ReportsTheCodeOfItsForm(string type, string check, int size, string code)
    {
        var (assembly, modules) = Compile($$"""
            module Test.Codes

            type Numbers: List<Integer>

            shape Row {
              Held: {{type}}
              check {{check}} rejects Broken
            }

            pure Build(held: {{(type == "Numbers" ? "List<Integer>" : type)}}): Row {
              return Row { Held: held }
            }
            """);
        var numbers = Enumerable.Range(1, size).Select(n => (long)n).ToList();
        object value = type switch
        {
            "String" => new string('x', size),
            "Integer" => (long)size,
            _ => TrulicList.From(numbers),
        };

        var parsed = assembly.GetType("Test.Codes.Row")!.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!
            .Invoke(null, [new Dictionary<string, object?> { ["Held"] = value }])!;
        var build = assembly.GetType("Test.Codes.CodesFunctions")!.GetMethod("Build")!;
        var constructed = Assert.IsType<RecordValidationException>(
            Assert.Throws<TargetInvocationException>(() => build.Invoke(null, [value])).InnerException);
        var evaluated = Assert.Throws<RecordValidationException>(() => CoreEvaluator.Build(modules, ["codes.trulic"], config: null)
            .Call("Test.Codes", "Build", [value is string or long ? value : TrulicList.From(numbers.Cast<object?>())]));

        var error = Assert.Single(((IEnumerable)parsed.GetType().GetProperty("Errors")!.GetValue(parsed)!).Cast<ParseError>());
        Assert.Equal(("Held", code, code, code), (error.Path, error.Code, constructed.Error.Code, evaluated.Error.Code));
    }

    /// <summary>The form of a check of several fields names no code, and <c>Invalid&lt;Name&gt;</c> names one only for a
    /// constrained alias. The parser, the constructor and the evaluator report the same code.</summary>
    [Theory]
    [InlineData("Low < High", "Reversed", "", "Custom:Reversed")]
    [InlineData("Low >= 5 && High >= 5", "Reversed", "", "Custom:Reversed")]
    [InlineData("Low < High", "InvalidRow", "", "Custom:InvalidRow")]
    [InlineData("Low < High", "OutOfRange", "", "OutOfRange")]
    [InlineData("Names.Length >= Low", "Short", "", "Custom:Short")]
    [InlineData("Low >= 5", "InvalidRow", "Low", "OutOfRange")]
    [InlineData("Low == 5", "InvalidRow", "Low", "Custom:InvalidRow")]
    public void AShapeCheck_ReportsOneCode_InEachHost(string check, string kind, string path, string code)
    {
        var (assembly, modules) = Compile($$"""
            module Test.Codes

            shape Row {
              Low: Integer
              High: Integer
              Names: List<String>
              check {{check}} rejects {{kind}}
            }

            pure Build(low: Integer, high: Integer, names: List<String>): Row {
              return Row { Low: low, High: high, Names: names }
            }
            """);

        var parsed = assembly.GetType("Test.Codes.Row")!.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!
            .Invoke(null, [new Dictionary<string, object?> { ["Low"] = 2L, ["High"] = 1L, ["Names"] = TrulicList.From<string>([]) }])!;
        var build = assembly.GetType("Test.Codes.CodesFunctions")!.GetMethod("Build")!;
        var constructed = Assert.IsType<RecordValidationException>(
            Assert.Throws<TargetInvocationException>(() => build.Invoke(null, [2L, 1L, TrulicList.From<string>([])])).InnerException);
        var evaluated = Assert.Throws<RecordValidationException>(() => CoreEvaluator.Build(modules, ["codes.trulic"], config: null)
            .Call("Test.Codes", "Build", [2L, 1L, TrulicList.From<object?>([])]));

        var error = Assert.Single(((IEnumerable)parsed.GetType().GetProperty("Errors")!.GetValue(parsed)!).Cast<ParseError>());
        Assert.Equal((path, code, code, code), (error.Path, error.Code, constructed.Error.Code, evaluated.Error.Code));
    }

    /// <summary>A field that is itself named <c>Length</c> holds a number, so its bound is a range.</summary>
    [Fact]
    public void AFieldNamedLength_ReportsARange()
    {
        var (assembly, _) = Compile("""
            module Test.Codes

            shape Size { Length: Integer }

            shape Row {
              Held: Size
              check Held.Length > 0 rejects Broken
            }
            """);
        var parsed = assembly.GetType("Test.Codes.Row")!.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!
            .Invoke(null, [new Dictionary<string, object?> { ["Held"] = new Dictionary<string, object?> { ["Length"] = 0L } }])!;
        var error = Assert.Single(((IEnumerable)parsed.GetType().GetProperty("Errors")!.GetValue(parsed)!).Cast<ParseError>());
        Assert.Equal(("Held", "OutOfRange"), (error.Path, error.Code));
    }

    private static Assembly CompileFixture() => Compile(Fixture).Assembly;

    private static (Assembly Assembly, IReadOnlyList<ParsedModule> Modules) Compile(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Fixture failed analysis:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Coercion_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        if (!result.Success)
            throw new InvalidOperationException(
                "Fixture failed to compile:\n" + string.Join("\n",
                    result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return (Assembly.Load(pe.ToArray()), analysis.Modules);
    }
}
