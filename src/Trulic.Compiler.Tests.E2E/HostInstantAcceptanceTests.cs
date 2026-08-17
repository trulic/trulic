using System.Collections;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The host-instant acceptance rule: <em>the offset comes from the
/// value, never from the machine</em> (#724). A boundary parser accepts a host
/// value only when that value carries its own zone, and refuses the rest with
/// the structural code <c>MissingTimeZone</c>.
/// <para>
/// Every assertion here is zone-independent by construction: each expected
/// answer is a function of the input value alone. The suite therefore fails on
/// the unfixed emitter even under <c>TZ=UTC</c>, which is what makes it a pin
/// rather than a restatement of the CI time-zone axis.
/// </para>
/// </summary>
public sealed class HostInstantAcceptanceTests
{
    private const string Fixture = """
        module Test.Instant

        shape Event {
          When: Instant
          Day: Date
          At: Time
        }

        type Stamp: Instant

        shape Batch<T> {
          Items: List<T>
        }

        type Stamps: Batch<Instant>

        shape Civil {
          Label: DateTime
        }
        """;

    private static readonly Assembly Compiled = CompileFixture();

    /// <summary>The instant the whole suite denotes: 2026-06-11T09:30:00Z.</summary>
    private static readonly DateTimeOffset Instant = new(2026, 6, 11, 9, 30, 0, TimeSpan.Zero);

    // -------------------------------------------------------------------------
    // A host System.DateTime into a `DateTime` field. The Kind axis is read off
    // the enum, so a future DateTimeKind member crosses this rule for free.
    // -------------------------------------------------------------------------

    public static TheoryData<DateTimeKind> Kinds()
    {
        var data = new TheoryData<DateTimeKind>();
        foreach (var kind in Enum.GetValues<DateTimeKind>()) data.Add(kind);
        return data;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void InstantField_AcceptsHostDateTime_ExactlyWhenItCarriesUtc(DateTimeKind kind)
    {
        var (ok, errors, value) = Parse("Event", EventInput(new DateTime(2026, 6, 11, 9, 30, 0, kind)));

        if (kind == DateTimeKind.Utc)
        {
            Assert.True(ok, Describe(errors));
            Assert.Equal(Instant, Member<DateTimeOffset>(value!, "When"));
            return;
        }

        Assert.False(ok);
        Assert.Equal("MissingTimeZone", Assert.Single(errors, e => e.Path == "When").Code);
    }

    [Fact]
    public void InstantField_DefaultDateTime_IsRefusedAndNeverThrows()
    {
        // default(DateTime) is 0001-01-01 with Kind.Unspecified. Applying a
        // positive local offset underflowed DateTime.MinValue and threw out of
        // ParseResult; the rule refuses the value before any offset is applied.
        var (ok, errors, _) = Parse("Event", EventInput(default(DateTime)));

        Assert.False(ok);
        Assert.Equal("MissingTimeZone", Assert.Single(errors, e => e.Path == "When").Code);
    }

    // -------------------------------------------------------------------------
    // MissingTimeZone narrows to `Instant` (ADR-0029). A zoneless `DateTime`
    // field ACCEPTS the exact host value an instant field refuses, because
    // Kind.Unspecified is what that type denotes. Both directions run over one
    // Kind axis, so a rule that widened again fails here.
    // -------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Kinds))]
    public void ZonelessDateTimeField_AcceptsEveryHostKind(DateTimeKind kind)
    {
        var (ok, errors, value) = Parse("Civil", new Dictionary<string, object?>
        {
            ["Label"] = new DateTime(2026, 6, 11, 9, 30, 0, kind),
        });

        Assert.True(ok, Describe(errors));
        var label = Member<DateTime>(value!, "Label");
        Assert.Equal(new DateTime(2026, 6, 11, 9, 30, 0), label);
        // The stored value states no zone, whatever the host stated. A Kind
        // that survived would make the field an instant wearing another name.
        Assert.Equal(DateTimeKind.Unspecified, label.Kind);
    }

    /// <summary>
    /// The narrowing, asserted as one biconditional over one value: the SAME
    /// host <c>Kind.Unspecified</c> value is refused by an <c>Instant</c> field
    /// and accepted by a <c>DateTime</c> field. Two separate theories could
    /// both pass while the two fields shared one rule.
    /// </summary>
    [Fact]
    public void OneUnspecifiedValue_IsRefusedByInstant_AndAcceptedByDateTime()
    {
        var value = new DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Unspecified);

        var instant = Parse("Event", EventInput(value));
        Assert.False(instant.IsSuccess);
        Assert.Equal("MissingTimeZone", Assert.Single(instant.Errors, e => e.Path == "When").Code);

        var civil = Parse("Civil", new Dictionary<string, object?> { ["Label"] = value });
        Assert.True(civil.IsSuccess, Describe(civil.Errors));
        Assert.Equal(value, Member<DateTime>(civil.Value!, "Label"));
    }

    /// <summary>
    /// A zoneless field refuses a host <c>System.DateTimeOffset</c>. That value
    /// STATES an offset, and storing it here would drop one the host supplied.
    /// The 0.4 parse-result contract says so, and this is the only gate on that
    /// sentence — the type test in <c>TryDateTime</c> would otherwise pass it
    /// by accident.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-5)]
    public void ZonelessDateTimeField_RefusesADateTimeOffset(int offsetHours)
    {
        var (ok, errors, _) = Parse("Civil", new Dictionary<string, object?>
        {
            ["Label"] = new DateTimeOffset(2026, 6, 11, 9, 30, 0, TimeSpan.FromHours(offsetHours)),
        });

        Assert.False(ok);
        Assert.Equal("InvalidFormat", Assert.Single(errors, e => e.Path == "Label").Code);
    }

    /// <summary>
    /// The mirror of the row above, as one biconditional: an <c>Instant</c>
    /// field ACCEPTS the same value. So the two fields disagree by design
    /// rather than by an accident of which type test runs first.
    /// </summary>
    [Fact]
    public void OneDateTimeOffset_IsAcceptedByInstant_AndRefusedByDateTime()
    {
        var value = new DateTimeOffset(2026, 6, 11, 11, 30, 0, TimeSpan.FromHours(2));

        var instant = Parse("Event", EventInput(value));
        Assert.True(instant.IsSuccess, Describe(instant.Errors));
        Assert.Equal(Instant, Member<DateTimeOffset>(instant.Value!, "When"));

        var civil = Parse("Civil", new Dictionary<string, object?> { ["Label"] = value });
        Assert.False(civil.IsSuccess);
        Assert.Equal("InvalidFormat", Assert.Single(civil.Errors, e => e.Path == "Label").Code);
    }

    /// <summary>
    /// A zoneless field refuses the text that states a zone, so no offset is
    /// dropped in silence. This is TRULIC2109's run-time half.
    /// </summary>
    [Theory]
    [InlineData("2026-06-11T09:30:00Z", false)]
    [InlineData("2026-06-11T09:30:00+02:00", false)]
    [InlineData("2026-06-11T09:30", true)]
    [InlineData("2026-06-11 09:30", true)]
    [InlineData("not a date", false)]
    public void ZonelessDateTimeField_AcceptsAText_ExactlyWhenItStatesNoZone(string text, bool accepted)
    {
        var (ok, errors, value) = Parse("Civil", new Dictionary<string, object?> { ["Label"] = text });

        Assert.Equal(accepted, ok);
        if (!accepted)
        {
            Assert.Equal("InvalidFormat", Assert.Single(errors, e => e.Path == "Label").Code);
            return;
        }
        Assert.Equal(new DateTime(2026, 6, 11, 9, 30, 0), Member<DateTime>(value!, "Label"));
        Assert.Equal(DateTimeKind.Unspecified, Member<DateTime>(value!, "Label").Kind);
    }

    [Fact]
    public void InstantField_DateTimeOffset_NormalizesToUtc()
    {
        var input = EventInput(new DateTimeOffset(2026, 6, 11, 11, 30, 0, TimeSpan.FromHours(2)));
        var (ok, errors, value) = Parse("Event", input);

        Assert.True(ok, Describe(errors));
        var when = Member<DateTimeOffset>(value!, "When");
        Assert.Equal(Instant, when);
        Assert.Equal(TimeSpan.Zero, when.Offset);
    }

    // -------------------------------------------------------------------------
    // Text. A text denotes an instant only when it carries Z or an offset; the
    // offset in it, never the machine's, decides the value.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Thirteen spellings of ONE instant. The expected value is the same for
    /// every row, so the property reads as one sentence: the spelling varies,
    /// the instant does not. <c>+00:00</c> and <c>-00:00</c> are here on
    /// purpose — an explicit zero offset must be told apart from an absent
    /// zone, which is exactly what a mechanism reading the parsed offset cannot
    /// do.
    /// </summary>
    public static TheoryData<string> ZonedTexts() => new()
    {
        "2026-06-11T09:30:00Z",
        "2026-06-11T09:30:00z",
        "2026-06-11T09:30Z",
        "2026-06-11T09:30:00.0000000Z",
        "2026-06-11T11:30:00+02:00",
        "2026-06-11T04:30:00-05:00",
        "2026-06-11T11:30:00+0200",
        "2026-06-11T11:30:00+02",
        "2026-06-11T09:30:00+00:00",
        "2026-06-11T09:30:00-00:00",
        "2026-06-11 09:30:00Z",
        "2026-06-11 11:30:00+02:00",
        "  2026-06-11T09:30:00Z  ",
    };

    [Theory]
    [MemberData(nameof(ZonedTexts))]
    public void InstantField_ZonedText_NormalizesToUtc(string text)
    {
        var (ok, errors, value) = Parse("Event", EventInput(text));

        Assert.True(ok, Describe(errors));
        var when = Member<DateTimeOffset>(value!, "When");
        Assert.Equal(Instant, when);
        Assert.Equal(TimeSpan.Zero, when.Offset);
    }

    /// <summary>
    /// A date and time with the zone, and only the zone, missing. This is the
    /// case a host can act on, so it is the case that earns the dedicated code.
    /// <para>
    /// A BARE DATE is not here. It was, and that made the code advise a fix
    /// that does not work: <c>2026-06-11Z</c> matches no zoned format, so the
    /// host would add the zone the message asked for and meet a second
    /// refusal. It now reports <c>InvalidFormat</c> with the malformed texts,
    /// beside <c>2026-06-11+02:00</c> — the same rule, since a text with no
    /// time of day names a day rather than a moment.
    /// </para>
    /// </summary>
    public static TheoryData<string> ZonelessTexts() => new()
    {
        "2026-06-11T09:30:00",
        "2026-06-11 09:30:00",
        "2026-06-11T09:30",
        "2026-06-11T09:30:00.1234567",
    };

    /// <summary>
    /// The dedicated code's PROMISE, asserted rather than described: for every
    /// text that reports <c>MissingTimeZone</c>, doing what the code asks —
    /// supplying the zone — produces a text the parser accepts. Without this
    /// the set could drift back to holding a shape whose remedy fails, which is
    /// exactly the defect this round fixed.
    /// </summary>
    [Theory]
    [MemberData(nameof(ZonelessTexts))]
    public void AddingTheZone_ToAMissingTimeZoneText_IsAccepted(string text)
    {
        foreach (var zoned in new[] { text + "Z", text + "+02:00" })
        {
            var (ok, errors, _) = Parse("Event", EventInput(zoned));
            Assert.True(ok, $"'{zoned}' — the remedy MissingTimeZone advises: {Describe(errors)}");
        }
    }

    [Theory]
    [MemberData(nameof(ZonelessTexts))]
    public void InstantField_TextMissingOnlyItsZone_IsMissingTimeZone(string text)
    {
        var (ok, errors, _) = Parse("Event", EventInput(text));

        Assert.False(ok);
        Assert.Equal("MissingTimeZone", Assert.Single(errors, e => e.Path == "When").Code);
    }

    /// <summary>
    /// Text the accepted formats do not cover. A zone named in words is here,
    /// not above: the rule refuses it rather than guess which offset the name
    /// meant, and the code says the format is wrong rather than blame the zone.
    /// </summary>
    public static TheoryData<string> MalformedTexts() => new()
    {
        "2026-06-11T09:30:00 Eastern",
        "2026-06-11T09:30:00 GMT",
        "2026-06-11T09:30:00 UTC",
        "not an instant",
        "",
        // An offset with no time of day names a day, not a moment. The round-1
        // text scan called these zone-less, which was the right refusal reached
        // by the wrong question.
        "2026-06-11 +02:00",
        "2026-06-11 -05:00",
        "2026-06-11+02:00",
        // A bare date is the same rule with the zone gone too: it lacks the
        // time AND the zone, so it is further from an instant, not closer.
        // Calling it MissingTimeZone advised adding 'Z', which matches no
        // zoned format.
        "2026-06-11",
        // A bare time carries no date.
        "09:30:00",
        // DateTimeOffset holds 100ns ticks, so a sub-tick fraction cannot be
        // carried faithfully. It is refused, never truncated.
        "2026-06-11T09:30:00.123456789Z",
        // Adjusting this to UTC underflows DateTime.MinValue. It fails the same
        // way in every machine zone, which is the point.
        "0001-01-01T00:00:00+14:00",
    };

    [Theory]
    [MemberData(nameof(MalformedTexts))]
    public void InstantField_UnreadableText_IsInvalidFormat(string text)
    {
        var (ok, errors, _) = Parse("Event", EventInput(text));

        Assert.False(ok);
        Assert.Equal("InvalidFormat", Assert.Single(errors, e => e.Path == "When").Code);
    }

    // -------------------------------------------------------------------------
    // The rule reaches every emitted coercion site, not only a shape field: a
    // constrained alias and the element parser threaded into a generic type.
    // -------------------------------------------------------------------------

    [Fact]
    public void InstantAlias_RefusesAZonelessDateTime()
    {
        var (ok, errors, _) = ParseRaw("Stamp", new DateTime(2026, 6, 11, 9, 30, 0));

        Assert.False(ok);
        Assert.Equal("MissingTimeZone", Assert.Single(errors).Code);
    }

    [Fact]
    public void InstantElementParser_RefusesAZonelessDateTime()
    {
        var (ok, errors, _) = ParseRaw("Stamps", new Dictionary<string, object?>
        {
            ["Items"] = new List<object?> { new DateTime(2026, 6, 11, 9, 30, 0) },
        });

        Assert.False(ok);
        Assert.Equal("MissingTimeZone", Assert.Single(errors, e => e.Path == "Items[0]").Code);
    }

    // -------------------------------------------------------------------------
    // Silence corpus. `Date` and `Time` condemn no value: DateOnly.FromDateTime
    // applies no offset, so the answer already comes from the value alone and
    // the refusal must stay quiet under every Kind.
    // -------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Kinds))]
    public void DateAndTimeFields_AcceptAHostDateTime_UnderEveryKind(DateTimeKind kind)
    {
        var day = new DateTime(2026, 6, 11, 9, 30, 0, kind);
        var input = EventInput(new DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Utc));
        input["Day"] = day;
        input["At"] = day;

        var (ok, errors, value) = Parse("Event", input);

        Assert.True(ok, Describe(errors));
        Assert.Equal(new DateOnly(2026, 6, 11), Member<DateOnly>(value!, "Day"));
        Assert.Equal(new TimeOnly(9, 30), Member<TimeOnly>(value!, "At"));
    }

    [Fact]
    public void DateAndTimeFields_FromADateTimeOffset_ReadTheUtcComponent()
    {
        // 2026-06-11T23:30:00-05:00 is 2026-06-12T04:30:00Z. The date and the
        // time of a Trulic instant are the UTC ones, so both roll over.
        var dto = new DateTimeOffset(2026, 6, 11, 23, 30, 0, TimeSpan.FromHours(-5));
        var input = EventInput(dto);
        input["Day"] = dto;
        input["At"] = dto;

        var (ok, errors, value) = Parse("Event", input);

        Assert.True(ok, Describe(errors));
        Assert.Equal(new DateOnly(2026, 6, 12), Member<DateOnly>(value!, "Day"));
        Assert.Equal(new TimeOnly(4, 30), Member<TimeOnly>(value!, "At"));
    }

    // -------------------------------------------------------------------------
    // The property behind the cases: the emitted support class never asks the
    // machine what the offset is.
    // -------------------------------------------------------------------------

    [Fact]
    public void EmittedSupportClass_CallsNothingThatReadsTheMachineZone()
    {
        var support = Compiled.GetType("Test.Instant." + EmittedTypeNames.ParseSupportClass)
            ?? throw new InvalidOperationException("support class not emitted");

        var offenders = IlProbe.DeclaredMethodsDeep(support)
            .SelectMany(IlProbe.Callees)
            .Where(ReadsTheAmbientZone)
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(offenders);

        // The styles and kinds that name the machine's zone are constants, so
        // they leave no call for the walk above to see. One word covers all of
        // them: DateTimeKind.Local, DateTimeStyles.AssumeLocal, ToLocalTime,
        // TimeZoneInfo.Local, and DateTimeOffset.LocalDateTime.
        Assert.DoesNotContain("Local", ParserEmitter.EmitSupportClass(includeDateAndTime: true), StringComparison.Ordinal);
    }

    /// <summary>
    /// A call reads the ambient zone when it names the machine's zone outright,
    /// or when it turns a zone-less value into an instant without being told the
    /// offset. The last family is the defect in #724: neither C#'s implicit
    /// <c>DateTime</c> → <c>DateTimeOffset</c> operator nor the one-argument
    /// <c>DateTimeOffset</c> constructor is visible in the emitted text.
    /// </summary>
    private static bool ReadsTheAmbientZone(MethodBase method)
    {
        var declaring = method.DeclaringType;
        if (declaring == typeof(TimeZoneInfo)) return true;

        if (declaring == typeof(DateTime))
            return method.Name is "get_Now" or "get_Today" or "ToLocalTime" or "ToUniversalTime";

        if (declaring != typeof(DateTimeOffset)) return false;
        if (method.Name is "get_Now" or "get_LocalDateTime" or "ToLocalTime") return true;

        var parameters = method.GetParameters();
        return method.Name is "op_Implicit" or ".ctor"
            && parameters.Length == 1
            && parameters[0].ParameterType == typeof(DateTime);
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static Dictionary<string, object?> EventInput(object? when) => new()
    {
        ["When"] = when,
        ["Day"] = new DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Utc),
        ["At"] = new DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Utc),
    };

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors, object? Value) Parse(
        string typeName, IReadOnlyDictionary<string, object?> input) => Invoke(typeName, input);

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors, object? Value) ParseRaw(
        string typeName, object? input) => Invoke(typeName, input);

    private static (bool IsSuccess, IReadOnlyList<ParseError> Errors, object? Value) Invoke(
        string typeName, object? input)
    {
        var type = Compiled.GetType($"Test.Instant.{typeName}")
            ?? throw new InvalidOperationException($"{typeName} not emitted");
        var method = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{typeName}.Parse not found");
        var result = method.Invoke(null, [input])!;
        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        var errorsObj = result.GetType().GetProperty("Errors")!.GetValue(result)!;
        var errors = ((IEnumerable)errorsObj).Cast<ParseError>().ToList();
        // ParseResult.Value throws on a failed result, so it is read only when
        // the parse succeeded.
        var value = isSuccess ? result.GetType().GetProperty("Value")!.GetValue(result) : null;
        return (isSuccess, errors, value);
    }

    private static T Member<T>(object parsed, string name) =>
        (T)parsed.GetType().GetProperty(name)!.GetValue(parsed)!;

    private static string Describe(IReadOnlyList<ParseError> errors) =>
        string.Join("; ", errors.Select(e => $"{e.Path}:{e.Code}"));

    private static Assembly CompileFixture()
    {
        var module = TrulicParser.Parse(Fixture);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Fixture failed analysis:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Instant_" + Guid.NewGuid().ToString("N"),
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
        return Assembly.Load(pe.ToArray());
    }
}
