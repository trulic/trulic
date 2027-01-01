using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.SourceGenerator;

namespace Trulic.Compiler.Tests.E2E;

public partial class CodegenPathParityTests
{
    private const string IncrementalModule = "module Demo.Incremental\n\npure F(x: Integer): Integer\n{\n  return x\n\n  verify \"row\" {\n    (1) == 1\n  }\n}\n";
    private const string StableModule = "module Demo.Stable\n\nunion Choice {\n  On\n  Off\n}\n";

    [Theory]
    [InlineData(false, "valid")]
    [InlineData(false, "error")]
    [InlineData(false, "null")]
    [InlineData(false, "empty")]
    [InlineData(true, "valid")]
    [InlineData(true, "error")]
    [InlineData(true, "null")]
    [InlineData(true, "empty")]
    public void Generator_IdenticalReplacement_CachesParsingAndOutput(bool config, string state)
    {
        var target = IncrementalInput(config, state);
        var inputs = IncrementalInputs(target, config);
        var before = RunTracked(inputs);
        if (state == "error")
            Assert.Contains(IncrementalResult(before).Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        else if (state == "valid" || state == "null")
            Assert.DoesNotContain(IncrementalResult(before).Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var replacement = new NullableAdditionalText(target.Path, target.GetText()?.ToString(), Encoding.Unicode);
        Assert.NotSame(target, replacement);
        var after = before.ReplaceAdditionalText(target, replacement).RunGenerators(IncrementalCompilation());

        AssertIncrementalOutputEqual(before, after);
        AssertIncrementalOutputEqual(RunTracked(IncrementalInputs(replacement, config)), after);
        AssertStepReasons(after, "TrulicParse", IncrementalStepRunReason.Cached, 2);
        AssertStepReasons(after, "TrulicConfigParse", IncrementalStepRunReason.Cached, 1);
        AssertStepReasons(after, "TrulicProject", IncrementalStepRunReason.Cached, 1);
        // The code of the project, and the examples of its references.
        Assert.Equal(new[] { IncrementalStepRunReason.Cached, IncrementalStepRunReason.Cached }, OutputReasons(after));
    }

    [Theory]
    [InlineData(false, "content")]
    [InlineData(false, "error")]
    [InlineData(false, "recovery")]
    [InlineData(false, "newlines")]
    [InlineData(false, "path")]
    [InlineData(false, "path-case")]
    [InlineData(false, "null-to-text")]
    [InlineData(false, "text-to-null")]
    [InlineData(false, "null-to-empty")]
    [InlineData(true, "content")]
    [InlineData(true, "error")]
    [InlineData(true, "recovery")]
    [InlineData(true, "newlines")]
    [InlineData(true, "path")]
    [InlineData(true, "path-case")]
    [InlineData(true, "null-to-text")]
    [InlineData(true, "text-to-null")]
    [InlineData(true, "null-to-empty")]
    public void Generator_ChangedReplacement_InvalidatesAndMatchesFreshOutput(bool config, string change)
    {
        var state = change switch
        {
            "newlines" or "path" or "path-case" or "recovery" => "error",
            "null-to-text" or "null-to-empty" => "null",
            _ => "valid",
        };
        var target = IncrementalInput(config, state);
        var content = target.GetText()?.ToString();
        var path = target.Path;
        switch (change)
        {
            case "content":
                content = config ? "{\"namespace_prefix\":\"After\"}" : IncrementalModule.Replace("return x", "return 1", StringComparison.Ordinal);
                Assert.Equal(target.GetText()!.Length, content.Length);
                break;
            case "error": content = IncrementalInput(config, "error").GetText()!.ToString(); break;
            case "recovery": content = IncrementalInput(config, "valid").GetText()!.ToString(); break;
            case "newlines": content = content!.Replace("\n", "\r\n", StringComparison.Ordinal); break;
            case "path": path = config ? "/other/trulic.json" : "/other/Incremental.trulic"; break;
            case "path-case": path = config ? "/project/TRULIC.json" : "/project/INCREMENTAL.trulic"; break;
            case "null-to-text": content = IncrementalInput(config, "valid").GetText()!.ToString(); break;
            case "text-to-null": content = null; break;
            case "null-to-empty": content = ""; break;
            default: throw new InvalidOperationException(change);
        }
        var replacement = new NullableAdditionalText(path, content);
        var before = RunTracked(IncrementalInputs(target, config));
        var after = before.ReplaceAdditionalText(target, replacement).RunGenerators(IncrementalCompilation());
        if (change == "recovery")
        {
            Assert.Contains(IncrementalResult(before).Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            Assert.Empty(IncrementalResult(after).Diagnostics);
        }

        AssertIncrementalOutputEqual(RunTracked(IncrementalInputs(replacement, config)), after);
        AssertStepReasons(after, config ? "TrulicConfigParse" : "TrulicParse",
            config ? new[] { IncrementalStepRunReason.Modified } : new[] { IncrementalStepRunReason.Modified, IncrementalStepRunReason.Cached });
        AssertStepReasons(after, config ? "TrulicParse" : "TrulicConfigParse", IncrementalStepRunReason.Cached, config ? 2 : 1);
        AssertStepReasons(after, "TrulicProject", IncrementalStepRunReason.Modified, 1);
        if (change != "null-to-empty" || config)
        {
            var previous = IncrementalOutput(before);
            var current = IncrementalOutput(after);
            Assert.False(previous.Sources.SequenceEqual(current.Sources) && previous.Diagnostics.SequenceEqual(current.Diagnostics));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generator_ReplacementRead_ReceivesCancellationAndDoesNotPoisonWarmDriver(bool config)
    {
        var target = IncrementalInput(config, "valid");
        var before = RunTracked(IncrementalInputs(target, config));
        using var cancellation = new CancellationTokenSource();
        var cancelledInput = new NullableAdditionalText(target.Path, target.GetText()!.ToString(), cancelOnRead: cancellation);
        Assert.Throws<OperationCanceledException>(() => before.ReplaceAdditionalText(target, cancelledInput)
            .RunGenerators(IncrementalCompilation(), cancellation.Token));
        Assert.True(cancelledInput.LastCancellationToken.CanBeCanceled);
        Assert.Equal(cancellation.Token, cancelledInput.LastCancellationToken);

        var replacement = new NullableAdditionalText(target.Path, target.GetText()!.ToString());
        var retry = before.ReplaceAdditionalText(target, replacement).RunGenerators(IncrementalCompilation());
        AssertIncrementalOutputEqual(before, retry);
        AssertStepReasons(retry, "TrulicParse", IncrementalStepRunReason.Cached, 2);
        AssertStepReasons(retry, "TrulicConfigParse", IncrementalStepRunReason.Cached, 1);
    }

    private static NullableAdditionalText IncrementalInput(bool config, string state) => new(
        config ? "/project/trulic.json" : "/project/Incremental.trulic",
        state switch
        {
            "valid" => config ? "{\"namespace_prefix\":\"Prior\"}" : IncrementalModule,
            "error" => config ? "{\n  \"namespace_prefix\":\n}" : "module Demo.Incremental\n\nshape Broken {\n  Value: Integer\n",
            "null" => null,
            "empty" => "",
            _ => throw new InvalidOperationException(state),
        });

    [Fact]
    public void Generator_ConfigPathMove_ReanchorsRelativeModuleRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-incremental-root");
        var module = new NullableAdditionalText(Path.Combine(root, "domain", "Child.trulic"),
            IncrementalModule.Replace("Demo.Incremental", "Child", StringComparison.Ordinal));
        const string settings = "{\"module_names\":{\"mode\":\"folders\",\"root\":\".\",\"prefix\":\"Acme\"}}";
        var target = new NullableAdditionalText(Path.Combine(root, "trulic.json"), settings);
        var replacement = new NullableAdditionalText(Path.Combine(root, "domain", "trulic.json"), settings);
        var before = RunTracked([module, target]);
        var after = before.ReplaceAdditionalText(target, replacement).RunGenerators(IncrementalCompilation());

        Assert.Empty(IncrementalResult(before).Diagnostics);
        Assert.Empty(IncrementalResult(after).Diagnostics);
        AssertIncrementalOutputEqual(RunTracked([module, replacement]), after);
        Assert.Equal(new[] { "Acme.domain.Child", "Acme.domain.Child.Verification" }, IncrementalNamespaces(before));
        Assert.Equal(new[] { "Acme.Child", "Acme.Child.Verification" }, IncrementalNamespaces(after));
        AssertStepReasons(after, "TrulicParse", IncrementalStepRunReason.Cached, 1);
        AssertStepReasons(after, "TrulicConfigParse", IncrementalStepRunReason.Modified, 1);
        AssertStepReasons(after, "TrulicProject", IncrementalStepRunReason.Modified, 1);
    }

    [Fact]
    public void UnchangedParserIsReusedAfterTheSupportNamespaceMoves()
    {
        var first = TrulicParser.Parse("module Demo.A\nshape Line { Number: Integer }");
        var stable = TrulicParser.Parse("module Demo.B\nshape Day { Start: Time }");
        var last = TrulicParser.Parse("module Demo.C\nshape Note { Value: String }");
        var edited = TrulicParser.Parse("module Demo.C\nshape Note { Value: Integer }");

        static string DaySource(params ParsedModule[] modules)
        {
            var plan = IncrementalProjectPipeline.Analyze(modules, [.. modules.Select(m => m.Name + ".trulic")],
                config: null, configDirectory: null, EmitMode.Production);
            return IncrementalProjectPipeline.Emit(plan).Single(file => file.HintName == "Day.g.cs").SourceText;
        }

        var before = DaySource(first, stable, last);
        var moved = DaySource(stable, last);
        Assert.NotEqual(before, moved);
        Assert.Same(moved, DaySource(stable, edited));
    }

    [Fact]
    public void Generator_ChangesTheSupportNamespaceAndDropsTheLastParser()
    {
        var first = new NullableAdditionalText("/project/A.trulic", "module Demo.A\nprivate shape Item { Value: Integer }");
        var second = new NullableAdditionalText("/project/B.trulic", "module Demo.B\nshape Day { Start: Time }");
        var before = RunTracked([first, second]);
        var moved = before.RemoveAdditionalTexts([first]).RunGenerators(IncrementalCompilation());
        AssertIncrementalOutputEqual(RunTracked([second]), moved);
        Assert.Equal(new[] { "Day.g.cs", "__TrulicParseSupport.g.cs" },
            IncrementalResult(moved).GeneratedSources.Select(s => s.HintName).Order(StringComparer.Ordinal));

        var replacement = new NullableAdditionalText(second.Path, "module Demo.B\nprivate shape Day { Start: Time }");
        var after = moved.ReplaceAdditionalText(second, replacement).RunGenerators(IncrementalCompilation());
        AssertIncrementalOutputEqual(RunTracked([replacement]), after);
        Assert.Equal("Day.g.cs", Assert.Single(IncrementalResult(after).GeneratedSources).HintName);
    }

    [Fact]
    public void Generator_DependencyEdit_ClearsSemanticDiagnosticsAndRegeneratesDependent()
    {
        var target = new NullableAdditionalText("/project/Shared.trulic", "module Demo.Shared\n\nunion Other {\n  On\n  Off\n}\n");
        var dependent = new NullableAdditionalText("/project/Dependent.trulic",
            "module Demo.Dependent\n\nimport Demo.Shared { Choice }\n\nshape Holder {\n  Value: Choice\n}\n");
        var replacement = new NullableAdditionalText(target.Path,
            "module Demo.Shared\n\nunion Choice {\n  On\n  Off\n}\n");
        var before = RunTracked([target, dependent]);
        var after = before.ReplaceAdditionalText(target, replacement).RunGenerators(IncrementalCompilation());

        Assert.Contains(IncrementalResult(before).Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Empty(IncrementalResult(before).GeneratedSources);
        // No trulic.json reaches this project, so the one diagnostic left is that warning.
        Assert.Equal(
            [Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratorNoProjectConfig],
            IncrementalResult(after).Diagnostics.Select(diagnostic => diagnostic.Id));
        AssertIncrementalOutputEqual(RunTracked([replacement, dependent]), after);
        Assert.Equal(new[] { "Choice.g.cs", "Holder.g.cs", "__TrulicParseSupport.g.cs" },
            IncrementalResult(after).GeneratedSources.Select(source => source.HintName).Order(StringComparer.Ordinal));
        AssertStepReasons(after, "TrulicParse", [IncrementalStepRunReason.Modified, IncrementalStepRunReason.Cached]);
        AssertStepReasons(after, "TrulicProject", IncrementalStepRunReason.Modified, 1);
    }

    /// <summary>A comment moves lines, and the code of a decorating block states the lines of the union's module.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Signal")]
    public void Generator_CommentEditAroundADecoratedUnion_MatchesFreshOutput(string edited)
    {
        var modules = new Dictionary<string, string>
        {
            ["Light"] = """
                module Demo.Light

                union Light {
                  Red
                  Green
                  transitions {
                    init Red
                    Go: Red => Green
                    verify "go" { Go(Red) == Green }
                  }
                }
                """,
            ["Beacon"] = """
                module Demo.Beacon
                import Demo.Light { Light }

                shape Beacon {
                  State: Light
                  transitions on State { }
                }
                """,
            ["Signal"] = """
                module Demo.Signal

                import Demo.Light { Light }

                error Late { TooLate }

                shape Signal {
                  State: Light
                  Limit: Integer
                  transitions on State {
                    Go(hour: Integer)
                      check hour <= Limit rejects Late.TooLate
                  }
                }
                """,
        };
        AdditionalText[] inputs = [.. modules.Select(module => new NullableAdditionalText($"/project/{module.Key}.trulic", module.Value))];
        var target = Assert.Single(inputs, input => input.Path.EndsWith($"/{edited}.trulic", StringComparison.Ordinal));
        var changed = new NullableAdditionalText(target.Path, "// a note\n" + modules[edited]);

        var after = RunTracked(inputs).ReplaceAdditionalText(target, changed).RunGenerators(IncrementalCompilation());

        Assert.NotEmpty(IncrementalResult(after).GeneratedSources);
        AssertIncrementalOutputEqual(RunTracked([.. inputs.Select(input => input == target ? changed : input)]), after);
    }

    private static string[] IncrementalNamespaces(GeneratorDriver driver) => IncrementalResult(driver).GeneratedSources
        .SelectMany(source => CSharpSyntaxTree.ParseText(source.SourceText).GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax>())
        .Select(declaration => declaration.Name.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static AdditionalText[] IncrementalInputs(AdditionalText target, bool config) =>
        config ? [new NullableAdditionalText("/project/Incremental.trulic", IncrementalModule), new NullableAdditionalText("/project/Stable.trulic", StableModule), target]
            : [target, new NullableAdditionalText("/project/Stable.trulic", StableModule), IncrementalInput(true, "valid")];

    private static CSharpCompilation IncrementalCompilation() => CSharpCompilation.Create("Trulic.IncrementalHost",
        options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static GeneratorDriver RunTracked(AdditionalText[] inputs) => CSharpGeneratorDriver.Create(
        generators: [new TrulicGenerator().AsSourceGenerator()], additionalTexts: inputs,
        driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true))
        .RunGenerators(IncrementalCompilation());

    private static GeneratorRunResult IncrementalResult(GeneratorDriver driver)
    {
        var result = Assert.Single(driver.GetRunResult().Results);
        Assert.Null(result.Exception);
        return result;
    }

    private static (string[] Sources, string[] Diagnostics) IncrementalOutput(GeneratorDriver driver)
    {
        var result = IncrementalResult(driver);
        return (result.GeneratedSources.OrderBy(source => source.HintName, StringComparer.Ordinal)
                .Select(source => JsonSerializer.Serialize(new { source.HintName, Text = source.SourceText.ToString() })).ToArray(),
            result.Diagnostics.Select(diagnostic => JsonSerializer.Serialize(new
            {
                diagnostic.Id, diagnostic.Severity, Message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
                Descriptor = new
                {
                    Title = diagnostic.Descriptor.Title.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    MessageFormat = diagnostic.Descriptor.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Description = diagnostic.Descriptor.Description.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    diagnostic.Descriptor.Category, diagnostic.Descriptor.DefaultSeverity,
                    diagnostic.Descriptor.IsEnabledByDefault, diagnostic.Descriptor.HelpLinkUri, diagnostic.Descriptor.CustomTags,
                },
                diagnostic.WarningLevel, diagnostic.IsSuppressed, LocationKind = diagnostic.Location.Kind,
                diagnostic.Location.SourceSpan, LineSpan = diagnostic.Location.GetLineSpan(),
                AdditionalLocations = diagnostic.AdditionalLocations.Select(location => new { location.Kind, location.SourceSpan, LineSpan = location.GetLineSpan() }),
                diagnostic.Properties,
            })).Order(StringComparer.Ordinal).ToArray());
    }

    private static void AssertIncrementalOutputEqual(GeneratorDriver expected, GeneratorDriver actual)
    {
        var left = IncrementalOutput(expected);
        var right = IncrementalOutput(actual);
        Assert.Equal(left.Sources, right.Sources);
        Assert.Equal(left.Diagnostics, right.Diagnostics);
    }

    private static void AssertStepReasons(GeneratorDriver driver, string step, IncrementalStepRunReason reason, int count) =>
        AssertStepReasons(driver, step, Enumerable.Repeat(reason, count).ToArray());

    private static void AssertStepReasons(GeneratorDriver driver, string step, IncrementalStepRunReason[] expected) =>
        Assert.Equal(expected.Order(), IncrementalResult(driver).TrackedSteps[step].SelectMany(run => run.Outputs).Select(output => output.Reason).Order());

    private static IncrementalStepRunReason[] OutputReasons(GeneratorDriver driver) => IncrementalResult(driver)
        .TrackedOutputSteps.Values.SelectMany(runs => runs).SelectMany(run => run.Outputs).Select(output => output.Reason).ToArray();

    private sealed class NullableAdditionalText(string path, string? content, Encoding? encoding = null,
        CancellationTokenSource? cancelOnRead = null) : AdditionalText
    {
        private readonly SourceText? _text = content is null ? null : SourceText.From(content, encoding ?? Encoding.UTF8);
        public override string Path { get; } = path;
        public CancellationToken LastCancellationToken { get; private set; }

        public override SourceText? GetText(CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            if (cancelOnRead is not null)
            {
                cancelOnRead.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return _text;
        }
    }
}
