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
    /// <c>ExactOptions</c> and <c>OptionsFor</c> derive the options once for
    /// options the host can no longer change, and give the same instance on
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
        Assert.Empty(Converted(exact(fromThreads[0])));
        Assert.Same(fromThreads[0], optionsFor(fromThreads[0], typeof(DateTimeOffset)));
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

    private static Assembly Compile(string source, string[]? symbols = null)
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
