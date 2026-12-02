using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class ReviewSemanticIdentityE2ETests
{
    private static readonly IReadOnlyDictionary<string, string> RuntimeMappedSourceNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Bytes"] = "global::Trulic.Runtime.TrulicBytes",
            ["CalendarDuration"] = "global::Trulic.Runtime.CalendarDuration",
            ["CalendarShiftFault"] = "global::Trulic.Runtime.CalendarShiftFault",
            ["Collation"] = "global::Trulic.Runtime.Collation",
            ["DaylightSavingFault"] = "global::Trulic.Runtime.DaylightSavingFault",
            ["DayOfWeek"] = "global::Trulic.Runtime.DayOfWeek",
            ["Locale"] = "global::Trulic.Runtime.Locale",
            ["Rational"] = "global::Trulic.Runtime.Rational",
            ["Zone"] = "global::Trulic.Runtime.Zone",
        };
    private static readonly string[] GenericHosts = ["shape", "entity", "union"];
    private static readonly string[] GenericPositions = ["Locale", "List<Locale>"];
    private static readonly IReadOnlyDictionary<string, string> OmittedGenericNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Collation"] = "TRULIC2004 reserves the capability name in domain-data positions",
        };

    public static IEnumerable<object[]> GenericHostCells() =>
        from runtimeName in RuntimeMappedSourceNames.Keys.Except(OmittedGenericNames.Keys, StringComparer.Ordinal)
        from host in GenericHosts
        from position in GenericPositions.Select(template => template.Replace("Locale", runtimeName))
        select new object[] { runtimeName, host, position };

    [Fact]
    public void GenericRuntimeNamePopulation_IsComplete()
    {
        CommonEmitter.SetBuiltInNamesOwnedInCSharp(null);
        var actual = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Where(name => CommonEmitter.MapType(name)
                .StartsWith("global::Trulic.Runtime.", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(RuntimeMappedSourceNames.Keys.OrderBy(name => name, StringComparer.Ordinal), actual);
        Assert.All(RuntimeMappedSourceNames,
            pair => Assert.Equal(pair.Value, CommonEmitter.MapType(pair.Key)));
        Assert.Equal(["Collation"], OmittedGenericNames.Keys.OrderBy(name => name, StringComparer.Ordinal));
        Assert.All(OmittedGenericNames.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Theory]
    [MemberData(nameof(GenericHostCells))]
    public void RuntimeNamedTypeParameter_KeepsItsBoundIdentity(
        string runtimeName, string host, string fieldType)
    {
        var declaration = host switch
        {
            "shape" => $"shape Box<{runtimeName}> {{ Value: {fieldType} }}",
            "entity" => $"entity Box<{runtimeName}> {{ Id: Uuid\nValue: {fieldType} }}",
            "union" => $"union Box<{runtimeName}> {{\nWrapped(Value: {fieldType})\nEmpty\n}}",
            _ => throw new ArgumentOutOfRangeException(nameof(host)),
        };
        var module = TrulicParser.Parse($$"""
            module Probe.Generic{{host}}{{runtimeName}}
            {{declaration}}
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var generated = CodeGenPipeline.EmitProject(
            [module], [$"{host}.trulic"], config: null).ToList();
        var emitted = Assert.Single(generated, file => file.HintName == "Box.g.cs").SourceText;

        var expectedField = fieldType == runtimeName
            ? $"{runtimeName} Value"
            : $"global::Trulic.Runtime.TrulicList<{runtimeName}> Value";
        Assert.Contains(expectedField, emitted, StringComparison.Ordinal);
        Assert.DoesNotContain(RuntimeMappedSourceNames[runtimeName], emitted, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> RejectionChannelCells() => new()
    {
        { "bare", "CalendarShiftFault" }, { "qualified", "CalendarShiftFault" },
        { "bare", "DaylightSavingFault" }, { "qualified", "DaylightSavingFault" },
        { "bare", "LocalFault" }, { "qualified", "LocalFault" },
    };

    [Theory]
    [MemberData(nameof(RejectionChannelCells))]
    public void RejectingCall_PropagatesTheSourceChannelIdentity(string route, string channel)
    {
        var variant = channel switch
        {
            "CalendarShiftFault" => "CalendarShiftFault.NoSuchDayInMonth",
            "DaylightSavingFault" => "DaylightSavingFault.SkippedByDaylightSaving",
            "LocalFault" => "LocalFault.Bad",
            _ => throw new ArgumentOutOfRangeException(nameof(channel)),
        };
        var declaration = channel == "LocalFault" ? "error LocalFault { Bad }\n" : string.Empty;
        var clause = channel == "DaylightSavingFault" ? variant : channel;
        IReadOnlyList<(string Name, string Source)> sources = route == "bare"
            ? [("Probe.trulic", $$"""
                module Probe.Bare{{channel}}
                {{declaration}}
                pure Risky(n: Integer): Integer rejects {{clause}}
                  verify "risk" {
                    (1) == 1
                    (-1) rejects {{variant}}
                  }
                {
                  if (n < 0) { reject {{variant}}; }
                  return n;
                }
                pure Again(n: Integer): Integer rejects {{clause}}
                  verify "again" {
                    (1) == 1
                    (-1) rejects {{variant}}
                  }
                {
                  return Risky(n);
                }
                """)]
            : [("Lib.trulic", $$"""
                module Probe.Lib
                {{declaration}}
                pure Risky(n: Integer): Integer rejects {{clause}}
                  verify "risk" {
                    (1) == 1
                    (-1) rejects {{variant}}
                  }
                {
                  if (n < 0) { reject {{variant}}; }
                  return n;
                }
                """),
               ("App.trulic", $$"""
                module Probe.App
                import Probe.Lib
                pure Again(n: Integer): Integer rejects {{clause}}
                  verify "again" {
                    (1) == 1
                    (-1) rejects {{variant}}
                  }
                {
                  return Lib.Risky(n);
                }
                """)];

        var outcome = InvariantClassifier.ClassifySources(sources);
        Assert.True(outcome.Status == "clean", $"{outcome.Render()}\n{outcome.Detail}");
    }

    [Fact]
    public void DeclaredErrorNamedLikeTheRuntimeChannel_RemainsTheAuthorsUnion()
    {
        // The author's error takes the runtime channel's simple name (#744).
        // The channel is spelled `global::`-qualified, so the emitted
        // `TransitionRejection<Status, TransitionRejection>` keeps the two apart.
        const string Source = """
            module Probe.DeclaredChannelName

            union Status {
              Draft
              Active
            }
            error TransitionRejection {
              Refused
            }

            shape Item {
              Status: Status
              transitions on Status {
                Activate(allow: Boolean) {
                  Draft => Active
                    check allow rejects TransitionRejection.Refused
                }
                verify "declared channel" {
                  Activate(Item { Status: Status.Draft }, true) is { Status: Status.Active }
                  Activate(Item { Status: Status.Draft }, false) rejects TransitionRejection.Refused
                  Activate(Item { Status: Status.Active }, true) rejects NotAllowed
                }
              }
            }
            """;

        var outcome = InvariantClassifier.ClassifySources([("Probe.trulic", Source)]);
        Assert.True(outcome.Status == "clean", $"{outcome.Render()}\n{outcome.Detail}");
    }
}
