using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The host's <c>JsonSerializer</c> reads a time value by the text rule of
/// <c>Parse</c>, at every position a generated type holds one. Before, a
/// record's field, an alias and a type argument of a generic declaration were
/// read by the host's own converter: an <c>Instant</c> without an offset took
/// the machine's offset, and a <c>Duration</c> in ISO 8601 (<c>PT2M</c>) was
/// refused.
/// <para>
/// The grid crosses the TYPE (each time scalar), the POSITION and the TEXT.
/// The positions are a shape's field, an entity's field, an <c>Option</c>, a
/// <c>List</c>, an <c>Option</c> of a <c>List</c>, a <c>Map</c> value and a
/// <c>Map</c> key, an alias as a field, an alias read alone and as a type
/// argument, a shape that holds a shape, the type argument of a generic
/// shape, a type case and an inline case of a union read through the union,
/// and the record of an inline case, an error case, a case of a union with
/// type cases and a transition's command read alone. Its expected side is
/// <c>Parse</c> on the same text at a plain shape field, so a cell holds when
/// the host read gives the value <c>Parse</c> gives, or refuses where
/// <c>Parse</c> refuses. A few cells are pinned to constants as well
/// (<see cref="Pinned"/>), so the two sides cannot agree on a wrong value.
/// The machine zone is the CI <c>timezone</c> job's axis: it runs this suite
/// under three zones, and every expected value here is zone-free.
/// </para>
/// </summary>
public class TimeTextJsonBoundaryGridTests
{
    /// <summary>Each time scalar with the host type it emits as.</summary>
    internal static readonly (string Name, Type Host)[] Types =
    [
        ("Instant", typeof(DateTimeOffset)),
        ("LocalDateTime", typeof(System.DateTime)),
        ("Duration", typeof(TimeSpan)),
        ("Date", typeof(DateOnly)),
        ("Time", typeof(TimeOnly)),
    ];

    internal static readonly string[] Positions =
    [
        "shape", "entity", "option", "list", "nested", "map", "mapKey", "alias", "aliasAlone", "aliasArgument",
        "record", "generic", "typeCase", "inlineCase", "caseRecord", "errorRecord", "mixedCaseRecord", "command",
    ];

    /// <summary>A text with an offset, without one, a fraction finer than a
    /// tick, an ISO and a .NET duration, a bare date, a bare time, a culture
    /// date, and no date.</summary>
    internal static readonly string[] Texts =
    [
        "2026-01-01T10:00:00Z",
        "2026-01-01T10:00:00+02:00",
        "2026-01-01T10:00:00",
        "2026-01-01T10:00:00.123456789Z",
        "PT2M",
        "00:02:00",
        "2026-01-20",
        "09:30:00",
        "01/20/2026",
        "not a time",
    ];

    public static IEnumerable<object[]> Cells() =>
        from type in Types
        from position in Positions
        from text in Texts
        select new object[] { type.Name, position, text };

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(Types.Length * Positions.Length * Texts.Length, Cells().Count());

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_ReadsAsParseReads(string type, string position, string text)
    {
        var assembly = Assembly.Value;
        var expected = ParseOutcome(assembly, type, text);
        var actual = JsonOutcome(assembly, type, position, text);
        Assert.Equal(expected, actual);
    }

    /// <summary>The cells the grid's two sides could otherwise agree on
    /// wrongly: an offset-less <c>Instant</c> is refused, an offset is read
    /// from the text, an ISO <c>Duration</c> is read, and a
    /// <c>LocalDateTime</c> with an offset is refused.</summary>
    public static TheoryData<string, string, string?> Pinned() => new()
    {
        { "Instant", "2026-01-01T10:00:00", null },
        { "Instant", "2026-01-01T10:00:00+02:00", "2026-01-01T08:00:00.0000000+00:00" },
        { "Duration", "PT2M", "00:02:00" },
        { "Duration", "00:02:00", "00:02:00" },
        { "LocalDateTime", "2026-01-01T10:00:00", "2026-01-01T10:00:00.0000000" },
        { "LocalDateTime", "2026-01-01T10:00:00Z", null },
    };

    [Theory]
    [MemberData(nameof(Pinned))]
    public void APinnedCell_HasItsValueAtEveryPosition(string type, string text, string? value)
    {
        var assembly = Assembly.Value;
        Assert.Equal(value, ParseOutcome(assembly, type, text));
        foreach (var position in Positions)
            Assert.Equal(value, JsonOutcome(assembly, type, position, text));
    }

    /// <summary>A value <c>JsonSerializer</c> writes reads back, through
    /// <c>Parse</c> and <c>JsonSerializer</c>, as the same value.</summary>
    [Theory]
    [InlineData("Instant", "2026-01-01T10:00:00+02:00")]
    [InlineData("LocalDateTime", "2026-01-01T10:00:00")]
    [InlineData("Duration", "PT2M")]
    [InlineData("Date", "2026-01-20")]
    [InlineData("Time", "09:30:00")]
    public void AWrittenValue_ReadsBackThroughBothPaths(string type, string text)
    {
        var assembly = Assembly.Value;
        foreach (var position in Positions)
        {
            var (host, json) = Input(assembly, type, position, text);
            var value = JsonSerializer.Deserialize(json, host)!;
            var written = JsonSerializer.Serialize(value, host);
            Assert.Equal(value, JsonSerializer.Deserialize(written, host));
            if (position == "shape")
                Assert.Equal(ParseOutcome(assembly, type, text), ParseOutcome(assembly, type, written, wrapped: true));
        }
    }

    /// <summary>
    /// A field that carries an instant declares its own property, and the
    /// property carries the field's attributes: its JSON converter and its
    /// tags. On the positional parameter the compiler dropped both, so the
    /// host read the field by its own rule and a host reflecting over the
    /// property found no tag.
    /// </summary>
    [Fact]
    public void AnInstantFieldsProperty_CarriesItsTagAndItsConverter()
    {
        var assembly = Compile("""
            module Test.Tagged

            tag PII

            shape Signed {
              @PII
              At: Instant
              @PII
              By: String
            }

            entity Visit {
              Id: Uuid
              @PII
              At: Instant
            }
            """);
        foreach (var (name, json) in new[]
                 {
                     ("Signed", """{"At":"2026-01-01T10:00:00+02:00","By":"x"}"""),
                     ("Visit", """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","At":"2026-01-01T10:00:00+02:00"}"""),
                 })
        {
            var type = assembly.GetType($"Test.Tagged.{name}", throwOnError: true)!;
            var value = JsonSerializer.Deserialize(json, type)!;
            Assert.True(Trulic.Runtime.TrulicTags.Has(value, "At", "PII"), $"{name}.At carries no PII tag");
            Assert.NotNull(type.GetProperty("At")!.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>());
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json.Replace("+02:00", "", StringComparison.Ordinal), type));
        }
        Assert.True(Trulic.Runtime.TrulicTags.Has(
            JsonSerializer.Deserialize("""{"At":"2026-01-01T10:00:00Z","By":"x"}""", assembly.GetType("Test.Tagged.Signed")!)!, "By", "PII"));
    }

    /// <summary>A host type given as a type argument keeps the host's rule
    /// for the times it holds: a UTC <c>System.DateTime</c> reads with its zone and
    /// is written with its <c>Z</c>, and an offset is kept, as the host's own
    /// <c>JsonSerializer</c> reads and writes the type.</summary>
    public sealed record HostDto(System.DateTime CreatedUtc, DateTimeOffset At, TimeSpan Span, DateOnly Day);

    [Fact]
    public void AHostTypeAsATypeArgument_ReadsAndWritesByTheHostsRule()
    {
        var pair = Assembly.Value.GetType("Test.TimeText.Pair`1", throwOnError: true)!.MakeGenericType(typeof(HostDto));
        const string body = """{"CreatedUtc":"2026-01-01T10:00:00Z","At":"2026-01-01T10:00:00+02:00","Span":"00:02:00","Day":"2026-01-20"}""";

        var read = JsonSerializer.Deserialize($$"""{"V":{{body}}}""", pair)!;
        var held = Assert.IsType<HostDto>(pair.GetProperty("V")!.GetValue(read));
        Assert.Equal(JsonSerializer.Deserialize<HostDto>(body), held);
        Assert.Equal(DateTimeKind.Utc, held.CreatedUtc.Kind);
        Assert.Equal(TimeSpan.FromHours(2), held.At.Offset);

        var written = JsonSerializer.Serialize(read, pair);
        Assert.Equal($$"""{"V":{{JsonSerializer.Serialize(held)}}}""", written);
        Assert.Contains("\"CreatedUtc\":\"2026-01-01T10:00:00Z\"", written, StringComparison.Ordinal);
        Assert.Contains("\"At\":\"2026-01-01T10:00:00+02:00\"", written, StringComparison.Ordinal);
    }

    /// <summary>
    /// A module that names no <c>Date</c> or <c>Time</c> still reads a
    /// <c>DateOnly</c> or a <c>TimeOnly</c> type argument by the parser's
    /// rule, on a target that has them (<c>NET6_0_OR_GREATER</c>). Without
    /// the symbol, the netstandard2.0 build of such a module, the host's rule
    /// holds, since the module cannot name the type.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGenericOnlyModule_ReadsADateArgument_ByTheTargetsRule(bool net6)
    {
        var assembly = Compile("module Test.Generic\n\nshape Box<T> {\n  V: T\n}\n", net6 ? ["NET6_0_OR_GREATER"] : []);
        var open = assembly.GetType("Test.Generic.Box`1", throwOnError: true)!;
        var days = open.MakeGenericType(typeof(DateOnly));
        var clocks = open.MakeGenericType(typeof(TimeOnly));
        Assert.True(DateOnly.TryParse("01/20/2026", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day));
        Assert.True(TimeOnly.TryParse("9:30 AM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock));

        if (net6)
        {
            Assert.Equal(day, days.GetProperty("V")!.GetValue(JsonSerializer.Deserialize("""{"V":"01/20/2026"}""", days)));
            Assert.Equal(clock, clocks.GetProperty("V")!.GetValue(JsonSerializer.Deserialize("""{"V":"9:30 AM"}""", clocks)));
        }
        else
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":"01/20/2026"}""", days));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":"9:30 AM"}""", clocks));
        }
        Assert.Equal(new DateOnly(2026, 1, 20), days.GetProperty("V")!.GetValue(JsonSerializer.Deserialize("""{"V":"2026-01-20"}""", days)));
    }

    /// <summary>A module whose only <c>Date</c> is a command's parameter or
    /// an error case's field emits the readers its converters call, on a
    /// target without <c>NET6_0_OR_GREATER</c> too.</summary>
    [Fact]
    public void ACommandOrErrorDate_IsReadByItsParser_WhereNoFieldNamesDate()
    {
        var assembly = Compile("""
            module Test.OnlyCommands

            error Late {
              Due(Day: Date)
            }

            shape Door {
              Q: Integer

              transitions {
                init { Q: 0 }

                Set(day: Date) {
                  _ => with { Q: 1 }
                }
              }
            }
            """);
        foreach (var name in new[] { "Test.OnlyCommands.Late+Variants+Due", "Test.OnlyCommands.Door+Command+Set" })
        {
            var record = assembly.GetType(name, throwOnError: true)!;
            Assert.Equal(new DateOnly(2026, 1, 20),
                record.GetProperty("Day")!.GetValue(JsonSerializer.Deserialize("""{"Day":"01/20/2026"}""", record)));
        }
    }

    /// <summary>
    /// A field of a case's record, an error case's or a command's gets a
    /// converter only where it holds a time value and its parser can be built.
    /// A generic field whose element parser cannot be built
    /// (<c>Pair&lt;List&lt;…&gt;&gt;</c>) keeps the host's form, as it did, and
    /// so does a field with no time value: a map is still the host's array of
    /// entries and a decimal the host's number.
    /// </summary>
    [Fact]
    public void ARecordFieldWithoutATimeValueOrAParser_KeepsTheHostsForm()
    {
        var assembly = Compile("""
            module Test.Kept

            shape Pair<T> {
              V: T
            }

            error Bad {
              Failed(P: Pair<List<Instant>>)
              Priced(Prices: Map<String, Integer>, Cost: Decimal)
              Late(Q: Pair<List<Decimal>>)
            }

            union Ev {
              Priced(Prices: Map<String, Integer>)
            }

            shape Door {
              Q: Integer

              transitions {
                init { Q: 0 }

                Set(p: Pair<List<Instant>>) {
                  _ => with { Q: 1 }
                }

                Price(prices: Map<String, Integer>) {
                  _ => with { Q: 2 }
                }
              }
            }
            """);
        Type Named(string name) => assembly.GetType($"Test.Kept.{name}", throwOnError: true)!;
        foreach (var record in new[] { "Bad+Variants+Failed", "Bad+Variants+Priced", "Bad+Variants+Late", "Ev+Variants+Priced", "Door+Command+Set", "Door+Command+Price" })
            Assert.All(Named(record).GetProperties(), property =>
                Assert.Null(property.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>()));

        var prices = Trulic.Runtime.TrulicMap.Of(("a", 1L));
        Assert.Equal("""{"Prices":[{"Key":"a","Value":1}],"Cost":1.5}""",
            JsonSerializer.Serialize(Activator.CreateInstance(Named("Bad+Variants+Priced"), prices, 1.5m), Named("Bad+Variants+Priced")));
        Assert.Equal("""{"Prices":[{"Key":"a","Value":1}]}""",
            JsonSerializer.Serialize(Activator.CreateInstance(Named("Ev+Variants+Priced"), prices), Named("Ev+Variants+Priced")));
        Assert.Equal("""{"Prices":[{"Key":"a","Value":1}]}""",
            JsonSerializer.Serialize(Activator.CreateInstance(Named("Door+Command+Price"), prices), Named("Door+Command+Price")));
    }

    /// <summary>A command whose transition is named after its keyword
    /// parameter (<c>Lock(lock: Instant)</c>) names the field <c>@lock</c>;
    /// its converter is named without the escape and reads by the parser's
    /// rule.</summary>
    [Theory]
    [InlineData("Lock", "lock", "Instant", "\"2026-01-01T10:00:00Z\"", "\"2026-01-01T10:00:00\"")]
    [InlineData("Event", "event", "Instant", "\"2026-01-01T10:00:00Z\"", "\"2026-01-01T10:00:00\"")]
    [InlineData("Object", "object", "Duration", "\"PT2M\"", "\"5\"")]
    [InlineData("Class", "class", "LocalDateTime", "\"2026-01-01T10:00:00\"", "\"2026-01-01T10:00:00Z\"")]
    public void ACommandFieldNamedAfterAKeyword_GetsItsConverter(string entry, string parameter, string type, string accepted, string refused)
    {
        var assembly = Compile($$"""
            module Test.Keywords

            shape Door {
              Q: Integer

              transitions {
                init { Q: 0 }

                {{entry}}({{parameter}}: {{type}}) {
                  _ => with { Q: 1 }
                }
              }
            }
            """);
        var record = assembly.GetType($"Test.Keywords.Door+Command+{entry}", throwOnError: true)!;
        Assert.NotNull(JsonSerializer.Deserialize($$"""{"{{parameter}}":{{accepted}}}""", record));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize($$"""{"{{parameter}}":{{refused}}}""", record));
    }

    /// <summary>An alias named after a member of the JSON converter it gets
    /// (<c>type Read: Instant</c>) is spelled from <c>global::</c> inside the
    /// converter, where the member would hide it.</summary>
    [Theory]
    [InlineData("Read")]
    [InlineData("Write")]
    [InlineData("Type")]
    [InlineData("HandleNull")]
    [InlineData("CanConvert")]
    [InlineData("ReadAsPropertyName")]
    [InlineData("WriteAsPropertyName")]
    public void AnAliasNamedAfterAConverterMember_GetsItsConverter(string name)
    {
        var assembly = Compile($"module Test.Members\n\ntype {name}: Instant\n");
        var alias = assembly.GetType($"Test.Members.{name}", throwOnError: true)!;
        var value = JsonSerializer.Deserialize("\"2026-01-01T10:00:00+02:00\"", alias)!;
        Assert.Equal("\"2026-01-01T08:00:00Z\"", JsonSerializer.Serialize(value, alias));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("\"2026-01-01T10:00:00\"", alias));
    }

    /// <summary>
    /// An alias over an <c>Option</c> is a value its parser takes only as a
    /// host value, so no converter is attached to it or to anything that
    /// holds it: alone, under another alias, in a <c>List</c>, as a field of a
    /// shape, an inline case, an error case and a command, as a type argument
    /// (<c>Pair&lt;MaybeAt&gt;</c>, a generic case at <c>MaybeAt</c>) and under a
    /// generic alias (<c>Box&lt;MaybeAt&gt;</c>). Each keeps the host's form and
    /// behaves as it did before #1374: the host writes <c>Some</c> as the
    /// option's properties, reads them back as a default (<c>None</c>), and
    /// cannot write <c>None</c>, whose <c>Value</c> throws. A converter a field
    /// had before #1374, for a map or an exact number, stays on it even where
    /// the field reaches such an alias (<c>Order.D: MaybeAmount</c>,
    /// <c>Tags.M: Map&lt;String, MaybeAt&gt;</c>, <c>Pair&lt;MaybeAmount&gt;</c>),
    /// so those positions behave as before too. The last row pins a limit
    /// (plan item CA): a field holding a generic record at a time type, where
    /// the record holds such an alias (<c>Wrapped.W: WithMaybe&lt;Instant&gt;</c>),
    /// gets a converter that writes the alias and cannot read it back.
    /// </summary>
    [Fact]
    public void AnOptionAliasAndWhatHoldsIt_KeepTheHostsForm()
    {
        var assembly = OptionAliases.Value;
        Type Named(string name) => assembly.GetType($"Test.Maybe.{name}", throwOnError: true)!;
        foreach (var name in new[] { "MaybeAt", "OuterMaybe", "ListOfMaybe", "BoxedMaybe" })
            Assert.Null(Named(name).GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>());
        foreach (var name in new[] { "Holder", "Ev+Variants+Seen", "Fault+Variants+Bad", "Door+Command+Set" })
            Assert.Null(Named(name).GetProperty("V")!.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>());

        var maybe = Named("MaybeAt");
        object Maybe(bool some) => Activator.CreateInstance(maybe, some
            ? Trulic.Runtime.Option.Some(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero))
            : Trulic.Runtime.Option.None<DateTimeOffset>())!;
        var amount = Named("MaybeAmount");
        object Amount(bool some) => Activator.CreateInstance(amount, some
            ? Trulic.Runtime.Option.Some(1.5m)
            : Trulic.Runtime.Option.None<decimal>())!;
        var tags = typeof(Trulic.Runtime.TrulicMap).GetMethods()
            .Single(m => m.Name == "Of" && m.GetParameters() is [{ ParameterType.IsArray: true }]).MakeGenericMethod(typeof(string), maybe);
        object Tags(bool some)
        {
            var entries = Array.CreateInstance(typeof(ValueTuple<,>).MakeGenericType(typeof(string), maybe), some ? 1 : 0);
            if (some)
                entries.SetValue(Activator.CreateInstance(typeof(ValueTuple<,>).MakeGenericType(typeof(string), maybe), "k", Maybe(true)), 0);
            return Activator.CreateInstance(Named("Tags"), tags.Invoke(null, [entries]))!;
        }
        var list = typeof(Trulic.Runtime.TrulicList).GetMethods()
            .Single(m => m.Name == "Of" && m.GetParameters() is [{ ParameterType.IsArray: true }]).MakeGenericMethod(maybe);
        var positions = new (string Name, Type Type, Func<bool, object> Build)[]
        {
            ("MaybeAt", maybe, Maybe),
            ("OuterMaybe", Named("OuterMaybe"), some => Activator.CreateInstance(Named("OuterMaybe"), Maybe(some))!),
            ("ListOfMaybe", Named("ListOfMaybe"), some => Activator.CreateInstance(Named("ListOfMaybe"), list.Invoke(null, [CastArray([Maybe(some)], maybe)]))!),
            ("Holder", Named("Holder"), some => Activator.CreateInstance(Named("Holder"), Maybe(some))!),
            ("Ev+Variants+Seen", Named("Ev+Variants+Seen"), some => Activator.CreateInstance(Named("Ev+Variants+Seen"), Maybe(some))!),
            ("Fault+Variants+Bad", Named("Fault+Variants+Bad"), some => Activator.CreateInstance(Named("Fault+Variants+Bad"), Maybe(some))!),
            ("Door+Command+Set", Named("Door+Command+Set"), some => Activator.CreateInstance(Named("Door+Command+Set"), Maybe(some))!),
            ("Pair<MaybeAt>", Named("Pair`1").MakeGenericType(maybe), some => Activator.CreateInstance(Named("Pair`1").MakeGenericType(maybe), Maybe(some))!),
            ("GenEv<MaybeAt>", Named("GenEv`1+Variants+Seen").MakeGenericType(maybe), some => Activator.CreateInstance(Named("GenEv`1+Variants+Seen").MakeGenericType(maybe), Maybe(some))!),
            ("BoxedMaybe", Named("BoxedMaybe"), some => Activator.CreateInstance(Named("BoxedMaybe"),
                Activator.CreateInstance(Named("Box`1").MakeGenericType(maybe), Maybe(some)))!),
            ("Order", Named("Order"), some => Activator.CreateInstance(Named("Order"), Amount(some))!),
            ("Tags", Named("Tags"), Tags),
            ("Pair<MaybeAmount>", Named("Pair`1").MakeGenericType(amount), some => Activator.CreateInstance(Named("Pair`1").MakeGenericType(amount), Amount(some))!),
            ("Wrapped", Named("Wrapped"), some => Activator.CreateInstance(Named("Wrapped"),
                Activator.CreateInstance(Named("WithMaybe`1").MakeGenericType(typeof(DateTimeOffset)),
                    new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero), Maybe(some)))!),
        };
        var outcomes = positions.Select(p => $"{p.Name}: {HostOutcome(p.Type, p.Build(true))} | {HostOutcome(p.Type, p.Build(false))}").ToList();
        Assert.Equal(OptionAliasOutcomes, outcomes);
    }

    private static Array CastArray(object[] items, Type element)
    {
        var array = Array.CreateInstance(element, items.Length);
        Array.Copy(items, array, items.Length);
        return array;
    }

    /// <summary>What the host's <c>JsonSerializer</c> does with a value: the
    /// text it writes and whether that text reads back as the same value, or
    /// the exception that stops it.</summary>
    private static string HostOutcome(Type type, object value)
    {
        string written;
        try
        {
            written = JsonSerializer.Serialize(value, type);
        }
        catch (Exception e)
        {
            return $"write throws {(e.InnerException ?? e).GetType().Name}";
        }
        try
        {
            return $"{written} reads {(Equals(JsonSerializer.Deserialize(written, type), value) ? "back" : "as another value")}";
        }
        catch (Exception e)
        {
            return $"{written} read throws {e.GetType().Name}";
        }
    }

    /// <summary>The host's behaviour at each position: its own converter-free
    /// form, except the last row, which pins the limit as it is.</summary>
    private static readonly string[] OptionAliasOutcomes =
    [
        """MaybeAt: {"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}} reads as another value | write throws InvalidOperationException""",
        """OuterMaybe: {"Value":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}} reads as another value | write throws InvalidOperationException""",
        """ListOfMaybe: {"Value":[{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}]} read throws NotSupportedException | write throws InvalidOperationException""",
        """Holder: {"V":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}} reads as another value | write throws InvalidOperationException""",
        """Ev+Variants+Seen: {"V":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}} reads as another value | write throws InvalidOperationException""",
        """Fault+Variants+Bad: {"V":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}} reads as another value | write throws InvalidOperationException""",
        """Door+Command+Set: {"V":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}} reads as another value | write throws InvalidOperationException""",
        """Pair<MaybeAt>: {"V":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}} reads as another value | write throws InvalidOperationException""",
        """GenEv<MaybeAt>: {"At":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}} reads as another value | write throws InvalidOperationException""",
        """BoxedMaybe: {"Value":{"V":{"Value":{"IsSome":true,"IsNone":false,"Value":"2026-01-01T08:00:00+00:00"}}}} reads as another value | write throws InvalidOperationException""",
        """Order: {"D":1.5} read throws JsonException | {"D":null} read throws JsonException""",
        """Tags: {"M":{"k":"2026-01-01T08:00:00Z"}} read throws JsonException | {"M":{}} reads back""",
        """Pair<MaybeAmount>: {"V":{"Value":{"IsSome":true,"IsNone":false,"Value":1.5}}} reads as another value | write throws InvalidOperationException""",
        """Wrapped: {"W":{"V":"2026-01-01T08:00:00Z","M":"2026-01-01T08:00:00Z"}} read throws JsonException | {"W":{"V":"2026-01-01T08:00:00Z","M":null}} read throws JsonException""",
    ];

    /// <summary>
    /// <c>Parse</c> reads an alias over an <c>Option</c> as it did before
    /// #1374: null is <c>MissingRequired</c>, an absent field of it is
    /// <c>MissingRequired</c> and is deferred in a draft, and a <c>@PII</c>
    /// field of it keeps its errors redacted.
    /// </summary>
    [Fact]
    public void AnOptionAliasesParse_IsAsBefore()
    {
        var assembly = OptionAliases.Value;
        Type Named(string name) => assembly.GetType($"Test.Maybe.{name}", throwOnError: true)!;
        static (bool Ok, string[] Errors) Run(Type type, string method, object? input)
        {
            var result = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
            var errors = ((System.Collections.IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!)
                .Cast<Trulic.Runtime.ParseError>().Select(e => $"{e.Path}:{e.Code}:{e.Message ?? "-"}:{(e.Meta is null ? "-" : "meta")}").ToArray();
            return ((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!, errors);
        }
        var empty = new Dictionary<string, object?>();

        static string Shown((bool Ok, string[] Errors) run) => $"{run.Ok} {string.Join(" ", run.Errors)}";
        Assert.Equal("False :MissingRequired:-:-", Shown(Run(Named("MaybeAt"), "Parse", null)));
        Assert.Equal("False V:MissingRequired:-:-", Shown(Run(Named("Holder"), "Parse", empty)));
        Assert.Equal("True ", Shown(Run(Named("Holder"), "ParseDraft", empty)));
        Assert.Equal("False V:MissingRequired:-:-", Shown(Run(Named("Secret"), "Parse", empty)));
        var refused = Run(Named("Secret"), "Parse", new Dictionary<string, object?> { ["V"] = "not a time" });
        Assert.False(refused.Ok);
        Assert.All(refused.Errors, error => Assert.EndsWith(":-:-", error, StringComparison.Ordinal));
    }

    private static readonly Lazy<Assembly> OptionAliases = new(() => Compile("""
        module Test.Maybe

        tag PII

        shape Pair<T> {
          V: T
        }

        shape Box<T> {
          V: T
        }

        type MaybeAt: Option<Instant>

        type OuterMaybe: MaybeAt

        type ListOfMaybe: List<MaybeAt>

        type BoxedMaybe: Box<MaybeAt>

        type Due: Option<Instant>
          check value != None rejects NoDue("secret reason")

        type MaybeAmount: Option<Decimal>

        shape Order {
          D: MaybeAmount
        }

        shape Tags {
          M: Map<String, MaybeAt>
        }

        shape WithMaybe<T> {
          V: T
          M: MaybeAt
        }

        shape Wrapped {
          W: WithMaybe<Instant>
        }

        shape Holder {
          V: MaybeAt
        }

        shape Secret {
          @PII
          V: Due
        }

        union Ev {
          Seen(V: MaybeAt)
          Other
        }

        union GenEv<T> {
          Seen(At: T)
          Other
        }

        error Fault {
          Bad(V: MaybeAt)
        }

        shape Door {
          Q: Integer

          transitions {
            init { Q: 0 }

            Set(v: MaybeAt) {
              _ => with { Q: 1 }
            }
          }
        }
        """));

    /// <summary>
    /// Two converters never share a class name, though a Trulic name may hold
    /// <c>_</c>: a case's record beside a shape named after it
    /// (<c>Ev</c>'s <c>Seen</c> and <c>Ev_Seen</c>), two cases whose case and
    /// field names split one text two ways, and two shapes' map fields that do
    /// the same. Each module compiles, and each converter reads its own field.
    /// </summary>
    [Theory]
    [InlineData("union Ev {\n  Seen(At: Instant)\n  Other\n}\n\nshape Ev_Seen {\n  At: Instant\n}\n", "Ev+Variants+Seen", "Ev_Seen")]
    [InlineData("error Ev {\n  A(B_C: Instant)\n  A_B(C: Instant)\n}\n", "Ev+Variants+A", "Ev+Variants+A_B")]
    [InlineData("shape M {\n  A_B: Map<String, Instant>\n}\n\nshape M_A {\n  B: Map<String, Instant>\n}\n", "M", "M_A")]
    public void ConverterNames_NeverCollide(string declarations, string first, string second)
    {
        var assembly = Compile("module Test.Names\n\n" + declarations);
        foreach (var name in new[] { first, second })
        {
            var type = assembly.GetType($"Test.Names.{name}", throwOnError: true)!;
            var field = type.GetProperties().Single(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>() is not null);
            var value = field.PropertyType == typeof(DateTimeOffset) ? "\"2026-01-01T10:00:00\"" : """{"k":"2026-01-01T10:00:00"}""";
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize($$"""{"{{field.Name}}":{{value}}}""", type));
        }
    }

    /// <summary>A host type that holds a <c>double</c>.</summary>
    public sealed record Geo(double Lat);

    /// <summary>
    /// A generic case's field of type <c>T</c> at a non-time argument is read
    /// and written with the host's own options, so <c>Ev&lt;double&gt;</c> and
    /// <c>Ev&lt;Geo&gt;</c> write exactly what the host writes for the
    /// argument and read it back. (The exact-number options refuse a
    /// <c>double</c>.)
    /// </summary>
    [Fact]
    public void AGenericCasesTypeParameterField_KeepsTheHostsOptionsForANonTimeArgument()
    {
        var open = Compile("module Test.Hosted\n\nunion Ev<T> {\n  Seen(At: T)\n  Other\n}\n")
            .GetType("Test.Hosted.Ev`1+Variants+Seen", throwOnError: true)!;
        foreach (var (argument, value) in new (Type, object)[] { (typeof(double), 1.5), (typeof(Geo), new Geo(1.5)) })
        {
            var seen = open.MakeGenericType(argument);
            var record = Activator.CreateInstance(seen, value)!;
            var written = JsonSerializer.Serialize(record, seen);
            Assert.Equal($$"""{"At":{{JsonSerializer.Serialize(value, argument)}}}""", written);
            Assert.Equal(record, JsonSerializer.Deserialize(written, seen));
        }
    }

    /// <summary>
    /// A type that uses one generic declaration twice (<c>Box&lt;Box&lt;Instant&gt;&gt;</c>,
    /// <c>Box&lt;String&gt;</c> beside <c>Box&lt;Instant&gt;</c>) holds a time:
    /// such an alias reads its base value and refuses an instant without an
    /// offset, and such a field of an inline case, an error case and a command
    /// gets its converter, as a map field's reads its map form.
    /// </summary>
    public static TheoryData<string, string> RepeatedGenericPositions() => new()
    {
        { "Deep", """{{"V":{{"V":{0}}}}}""" },
        { "SiblingMap", """{{"{{\"V\":\"k\"}}":{{"V":{0}}}}}""" },
        { "SiblingTwo", """{{"L":{{"V":"k"}},"R":{{"V":{0}}}}}""" },
        { "Ev+Variants+Deep", """{{"V":{{"V":{{"V":{0}}}}}}}""" },
        { "Fault+Variants+Keyed", """{{"V":{{"{{\"V\":\"k\"}}":{{"V":{0}}}}}}}""" },
        { "Fault+Variants+Paired", """{{"V":{{"L":{{"V":"k"}},"R":{{"V":{0}}}}}}}""" },
        { "Door+Command+Set", """{{"V":{{"V":{{"V":{0}}}}}}}""" },
    };

    [Theory]
    [MemberData(nameof(RepeatedGenericPositions))]
    public void ARepeatedGenericDeclaration_StillHoldsItsTime(string name, string form)
    {
        var assembly = RepeatedGenerics.Value;
        var type = assembly.GetType($"Test.Twice.{name}", throwOnError: true)!;
        string Json(string value) => string.Format(CultureInfo.InvariantCulture, form, value);
        var converted = name.Contains('+', StringComparison.Ordinal)
            ? type.GetProperty("V")!.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>()
            : type.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>();
        Assert.NotNull(converted);
        var read = JsonSerializer.Deserialize(Json("\"2026-01-01T10:00:00+02:00\""), type)!;
        Assert.Equal(read, JsonSerializer.Deserialize(JsonSerializer.Serialize(read, type), type));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(Json("\"2026-01-01T10:00:00\""), type));
    }

    private static readonly Lazy<Assembly> RepeatedGenerics = new(() => Compile("""
        module Test.Twice

        shape Box<T> {
          V: T
        }

        shape Two<T, U> {
          L: T
          R: U
        }

        type Deep: Box<Box<Instant>>

        type SiblingMap: Map<Box<String>, Box<Instant>>

        type SiblingTwo: Two<Box<String>, Box<Instant>>

        union Ev {
          Deep(V: Box<Box<Instant>>)
          Other
        }

        error Fault {
          Keyed(V: Map<Box<String>, Box<Instant>>)
          Paired(V: Two<Box<String>, Box<Instant>>)
        }

        shape Door {
          Q: Integer

          transitions {
            init { Q: 0 }

            Set(v: Box<Box<Instant>>) {
              _ => with { Q: 1 }
            }
          }
        }
        """));

    /// <summary>
    /// A field of a generic union's case whose type is the union's type
    /// parameter reads a time argument by the parser's rule and writes it as
    /// <c>Parse</c> reads it, and reads and writes a host argument as the
    /// host's own <c>JsonSerializer</c> does.
    /// </summary>
    [Theory]
    [InlineData("Ev`1+Variants+Seen", "At")]
    [InlineData("GenMixed`1+Variants+At", "V")]
    public void AGenericCasesTypeParameterField_ReadsATimeArgumentByTheParsersRule(string name, string field)
    {
        var assembly = Compile("""
            module Test.GenericCases

            union Ev<T> {
              Seen(At: T)
              Other
            }

            union GenMixed<T>(List<T>) {
              At(V: T)
            }
            """);
        var open = assembly.GetType($"Test.GenericCases.{name}", throwOnError: true)!;

        var times = open.MakeGenericType(typeof(DateTimeOffset));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize($$"""{"{{field}}":"2026-01-01T10:00:00"}""", times));
        var time = JsonSerializer.Deserialize($$"""{"{{field}}":"2026-01-01T10:00:00+02:00"}""", times)!;
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero), times.GetProperty(field)!.GetValue(time));
        Assert.Equal($$"""{"{{field}}":"2026-01-01T08:00:00Z"}""", JsonSerializer.Serialize(time, times));

        var hosts = open.MakeGenericType(typeof(HostDto));
        const string body = """{"CreatedUtc":"2026-01-01T10:00:00Z","At":"2026-01-01T10:00:00+02:00","Span":"00:02:00","Day":"2026-01-20"}""";
        var host = JsonSerializer.Deserialize($$"""{"{{field}}":{{body}}}""", hosts)!;
        var held = Assert.IsType<HostDto>(hosts.GetProperty(field)!.GetValue(host));
        Assert.Equal(JsonSerializer.Deserialize<HostDto>(body), held);
        Assert.Equal($$"""{"{{field}}":{{JsonSerializer.Serialize(held)}}}""", JsonSerializer.Serialize(host, hosts));
    }

    /// <summary>An alias over a <c>List</c> of instants reads and writes the
    /// list, the base value its parser reads.</summary>
    [Fact]
    public void AListAlias_ReadsAndWritesItsBaseValue()
    {
        var stamps = Compile("module Test.Bases\n\ntype Stamps: List<Instant>\n").GetType("Test.Bases.Stamps", throwOnError: true)!;
        Assert.NotNull(stamps.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>());
        var read = JsonSerializer.Deserialize("""["2026-01-01T10:00:00+02:00"]""", stamps)!;
        Assert.Equal("""["2026-01-01T08:00:00Z"]""", JsonSerializer.Serialize(read, stamps));
        Assert.Equal(read, JsonSerializer.Deserialize(JsonSerializer.Serialize(read, stamps), stamps));
    }

    /// <summary>
    /// The derived options are frozen on a target whose serializer can freeze
    /// them (<c>NET8_0_OR_GREATER</c>), and left as the copy constructor makes
    /// them elsewhere, where the support class names no newer API.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDerivedOptions_AreFrozen_WhereTheApiExists(bool net8)
    {
        var assembly = Compile("module Test.Frozen\n\nshape Box<T> {\n  V: T\n}\n", net8 ? ["NET8_0_OR_GREATER"] : []);
        var support = assembly.GetType("Test.Frozen.__TrulicParseSupport", throwOnError: true)!;
        var exact = support.GetMethod("ExactOptions", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<JsonSerializerOptions, JsonSerializerOptions>>();
        var host = new JsonSerializerOptions { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
        host.MakeReadOnly();
        Assert.Equal(net8, exact(host).IsReadOnly);
    }

    /// <summary>The support class compiles against System.Text.Json 7:
    /// outside its <c>NET8_0_OR_GREATER</c> block it names none of the
    /// members System.Text.Json 8 added to the options.</summary>
    [Fact]
    public void TheSupportClass_NamesNoSystemTextJson8Member_OutsideItsGuard()
    {
        foreach (var dateAndTime in new[] { true, false })
        {
            var text = ParserEmitter.EmitSupportClass(dateAndTime);
            var unguarded = System.Text.RegularExpressions.Regex.Replace(
                text, @"#if NET8_0_OR_GREATER.*?#endif", "", System.Text.RegularExpressions.RegexOptions.Singleline);
            Assert.Contains("MakeReadOnly", text, StringComparison.Ordinal);
            foreach (var member in new[] { "IsReadOnly", "MakeReadOnly", "TypeInfoResolver", "TypeInfoResolverChain" })
                Assert.DoesNotContain(member, unguarded, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <c>ExactOptions</c> and <c>OptionsFor</c> derive the options once for
    /// each options instance the serializer hands them, and give the same instance on
    /// each call and from each thread. The time converters are there only for
    /// a time type or a runtime container of one, and options derived for a
    /// host type drop them.
    /// </summary>
    [Fact]
    public void TheDerivedOptions_AreKeptOnce_AndTimeConvertersOnlyForATimeType()
    {
        var support = Assembly.Value.GetType("Test.TimeText.__TrulicParseSupport", throwOnError: true)!;
        var exact = support.GetMethod("ExactOptions", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<JsonSerializerOptions, JsonSerializerOptions>>();
        var optionsFor = support.GetMethod("OptionsFor", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<JsonSerializerOptions, Type, JsonSerializerOptions>>();
        var host = new JsonSerializerOptions { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
        host.MakeReadOnly();

        var first = exact(host);
        Assert.Same(first, exact(host));
        var fromThreads = new JsonSerializerOptions[16];
        Parallel.For(0, fromThreads.Length, i => fromThreads[i] = optionsFor(host, typeof(DateTimeOffset)));
        Assert.All(fromThreads, options => Assert.Same(fromThreads[0], options));

        static Type[] Converted(JsonSerializerOptions options) =>
            [.. options.Converters.Skip(4).Select(converter => converter.Type!)];
        Type[] times = [typeof(DateTimeOffset), typeof(System.DateTime), typeof(TimeSpan), typeof(DateOnly), typeof(TimeOnly)];
        Assert.Empty(Converted(first));
        Assert.Equal(times, Converted(fromThreads[0]));
        Assert.Equal(times, Converted(optionsFor(host, typeof(Trulic.Runtime.Option<Trulic.Runtime.TrulicList<TimeSpan>>))));
        Assert.Equal(times, Converted(optionsFor(host, typeof(DateOnly?))));
        Assert.Empty(Converted(optionsFor(host, typeof(HostDto))));
        Assert.Empty(Converted(optionsFor(host, typeof(Trulic.Runtime.TrulicList<HostDto>))));
        Assert.Empty(Converted(optionsFor(host, typeof(Trulic.Runtime.TrulicMap<double, DateTimeOffset>))));
        Assert.Empty(Converted(optionsFor(host, typeof(Trulic.Runtime.Option<float>))));
        Assert.Empty(Converted(exact(fromThreads[0])));
        Assert.Same(fromThreads[0], optionsFor(fromThreads[0], typeof(DateTimeOffset)));
        Assert.Same(optionsFor(host, typeof(DateTimeOffset)), optionsFor(host, typeof(DateTimeOffset)));
        Assert.NotSame(exact(host), optionsFor(host, typeof(DateTimeOffset)));
    }

    private static readonly Lazy<Assembly> Assembly = new(() => Compile(Module()));

    private static string Module()
    {
        var sb = new System.Text.StringBuilder("""
            module Test.TimeText

            shape Pair<T> {
              V: T
            }

            """);
        foreach (var (name, _) in Types)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $$"""

                shape On{{name}} {
                  V: {{name}}
                }

                entity Held{{name}} {
                  Id: Uuid
                  V: {{name}}
                }

                shape Maybe{{name}} {
                  V: Option<{{name}}>
                }

                shape Many{{name}} {
                  V: List<{{name}}>
                }

                shape MaybeMany{{name}} {
                  V: Option<List<{{name}}>>
                }

                shape Keyed{{name}} {
                  V: Map<String, {{name}}>
                }

                shape KeyedBy{{name}} {
                  V: Map<{{name}}, String>
                }

                type Stamp{{name}}: {{name}}

                shape Aliased{{name}} {
                  V: Stamp{{name}}
                }

                shape Outer{{name}} {
                  In: On{{name}}
                }

                union Case{{name}}({{name}}, Boolean) {
                  At(V: {{name}})
                }

                union Inline{{name}} {
                  At(V: {{name}})
                  Other
                }

                error Fault{{name}} {
                  Bad(V: {{name}})
                }

                shape Door{{name}} {
                  Q: Integer

                  transitions {
                    init { Q: 0 }

                    Set(v: {{name}}) {
                      _ => with { Q: 1 }
                    }
                  }
                }
                """);
        }
        return sb.ToString();
    }

    /// <summary><c>Parse</c> of <paramref name="text"/> at a plain shape
    /// field: the value's round-trip text, or null when it is refused.</summary>
    private static string? ParseOutcome(Assembly assembly, string type, string text, bool wrapped = false)
    {
        var shape = assembly.GetType($"Test.TimeText.On{type}", throwOnError: true)!;
        var json = wrapped ? text : $$"""{"V":{{JsonSerializer.Serialize(text)}}}""";
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
        var result = shape.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        if (!(bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!)
            return null;
        return Render(shape.GetProperty("V")!.GetValue(result.GetType().GetProperty("Value")!.GetValue(result)));
    }

    /// <summary><c>JsonSerializer</c>'s read of <paramref name="text"/> at
    /// <paramref name="position"/>: the value's round-trip text, or null
    /// when it is refused.</summary>
    private static string? JsonOutcome(Assembly assembly, string type, string position, string text)
    {
        var (host, json) = Input(assembly, type, position, text);
        object? value;
        try
        {
            value = JsonSerializer.Deserialize(json, host);
        }
        catch (JsonException)
        {
            return null;
        }
        return Render(Field(value!, position));
    }

    private static (Type Host, string Json) Input(Assembly assembly, string type, string position, string text)
    {
        var quoted = JsonSerializer.Serialize(text);
        var hostType = Types.Single(t => t.Name == type).Host;
        Type Named(string name) => assembly.GetType($"Test.TimeText.{name}", throwOnError: true)!;
        Type Pair(Type argument) => assembly.GetType("Test.TimeText.Pair`1", throwOnError: true)!.MakeGenericType(argument);
        return position switch
        {
            "shape" => (Named("On" + type), $$"""{"V":{{quoted}}}"""),
            "entity" => (Named("Held" + type), $$"""{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","V":{{quoted}}}"""),
            "option" => (Named("Maybe" + type), $$"""{"V":{{quoted}}}"""),
            "list" => (Named("Many" + type), $$"""{"V":[{{quoted}}]}"""),
            "nested" => (Named("MaybeMany" + type), $$"""{"V":[{{quoted}}]}"""),
            "map" => (Named("Keyed" + type), $$$"""{"V":{"k":{{{quoted}}}}}"""),
            "mapKey" => (Named("KeyedBy" + type), $$$"""{"V":{{{{quoted}}}:"k"}}"""),
            "alias" => (Named("Aliased" + type), $$"""{"V":{{quoted}}}"""),
            "aliasAlone" => (Named("Stamp" + type), quoted),
            "aliasArgument" => (Pair(Named("Stamp" + type)), $$"""{"V":{{quoted}}}"""),
            "record" => (Named("Outer" + type), $$$"""{"In":{"V":{{{quoted}}}}}"""),
            "generic" => (Pair(hostType), $$"""{"V":{{quoted}}}"""),
            "typeCase" => (Named("Case" + type), $$"""{"case":"{{type}}","value":{{quoted}}}"""),
            "inlineCase" => (Named("Case" + type), $$$"""{"case":"At","value":{"V":{{{quoted}}}}}"""),
            "caseRecord" => (Named($"Inline{type}+Variants+At"), $$"""{"V":{{quoted}}}"""),
            "errorRecord" => (Named($"Fault{type}+Variants+Bad"), $$"""{"V":{{quoted}}}"""),
            "mixedCaseRecord" => (Named($"Case{type}+Variants+At"), $$"""{"V":{{quoted}}}"""),
            "command" => (Named($"Door{type}+Command+Set"), $$"""{"V":{{quoted}}}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
    }

    /// <summary>The time value a read of <paramref name="position"/> holds.</summary>
    private static object? Field(object value, string position)
    {
        object? Get(object holder, string name) => holder.GetType().GetProperty(name)!.GetValue(holder);
        object Single(object? items) => ((System.Collections.IEnumerable)items!).Cast<object>().Single();
        return position switch
        {
            "option" => Get(Get(value, "V")!, "Value"),
            "list" => Single(Get(value, "V")),
            "nested" => Single(Get(Get(value, "V")!, "Value")),
            "map" => Get(Single(Get(value, "V")), "Value"),
            "mapKey" => Get(Single(Get(value, "V")), "Key"),
            "alias" => Get(Get(value, "V")!, "Value"),
            "aliasAlone" => Get(value, "Value"),
            "aliasArgument" => Get(Get(value, "V")!, "Value"),
            "record" => Get(Get(value, "In")!, "V"),
            "typeCase" => Get(value, "Value"),
            "inlineCase" => Get(Get(value, "Value")!, "V"),
            _ => Get(value, "V"),
        };
    }

    /// <summary>A value's round-trip text, its offset or kind included.</summary>
    private static string? Render(object? value) => value switch
    {
        DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
        System.DateTime local => local.Kind == DateTimeKind.Unspecified
            ? local.ToString("O", CultureInfo.InvariantCulture)
            : $"{local.ToString("O", CultureInfo.InvariantCulture)} ({local.Kind})",
        TimeSpan span => span.ToString("c", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        null => "<null>",
        _ => $"<{value.GetType().Name}>",
    };

    internal static Assembly Compile(string source, string[]? symbols = null)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the fixture:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var parseOptions = CSharpParseOptions.Default.WithPreprocessorSymbols(symbols ?? []);
        var compilation = CSharpCompilation.Create(
            "TimeText_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, parseOptions, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The fixture did not compile");
        return System.Reflection.Assembly.Load(peStream.ToArray());
    }
}
