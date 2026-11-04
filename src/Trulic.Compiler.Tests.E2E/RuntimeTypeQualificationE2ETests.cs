using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.E2E.InvariantSweep;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

public class RuntimeTypeQualificationE2ETests
{
    private static readonly IReadOnlyDictionary<string, string> RuntimeSpellings =
        typeof(EmittedTypeNames).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && !f.IsInitOnly)
            .Select(f => f.GetRawConstantValue() as string)
            .Where(v => v is not null
                        && v.StartsWith("global::Trulic.Runtime.", StringComparison.Ordinal))
            .ToDictionary(v => v!.Split('.')[^1], v => v!, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> NotEmittedRuntimeTypes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["IVerificationCheckRecorder"] = "the verification host records independent checks; generated code calls VerificationContext",
            ["IVerificationSubjectRecorder"] = "the verification host records subject spans; generated code calls VerificationContext",
            ["CallExit"] = "the verification host reads how a call left; generated code reports it through VerificationContext",
            ["CanonicalCapabilityDefaults"] = "the verification host supplies defaults; generated domain code does not name this type",
            ["TrulicAggregate"] = "the runtime extension is reached through method syntax",
            ["TrulicMapProjections"] = "the runtime extension is reached through method syntax",
            ["TrulicSort"] = "the runtime extension is reached through method syntax",
            ["TrulicTags"] = "the runtime consumes tag metadata; generated code emits attributes",
            ["TrulicTruncate"] = "the runtime extension is reached through method syntax",
            ["ValidationResult"] = "generated aliases name ValidationError directly",
            ["ZoneDatabase"] = "Zone owns the generated-code entry points",
            ["ZoneRules"] = "Zone owns the generated-code entry points",
        };

    [Fact]
    public void RuntimePopulation_IsFullyClassified()
    {
        var classified = RuntimeSpellings.Keys
            .Concat(NotEmittedRuntimeTypes.Keys)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            SweepAxes.RuntimeTypeNames.OrderBy(n => n, StringComparer.Ordinal),
            classified.OrderBy(n => n, StringComparer.Ordinal));
        Assert.Empty(RuntimeSpellings.Keys.Intersect(NotEmittedRuntimeTypes.Keys, StringComparer.Ordinal));
        Assert.All(NotEmittedRuntimeTypes.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact]
    public void EveryPermittedEmittedRuntimeName_IsExercisedByItsCollisionCell()
    {
        var missing = new List<string>();
        foreach (var cell in SweepCells.RuntimeCollisionCells()
                     .Where(c => !SweepAxes.RuntimeReservedTypeNames.Contains(c.Id.Split('/')[1])))
        {
            var name = cell.Id.Split('/')[1];
            if (!RuntimeSpellings.TryGetValue(name, out var spelling))
                continue;

            var module = TrulicParser.Parse(cell.Source);
            var analysis = SemanticAnalyzer.Analyze([module]);
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            var emitted = string.Join("\n", CodeGenPipeline.EmitProject(
                [module], [name + ".trulic"], config: null).Select(e => e.SourceText));
            if (!emitted.Contains(spelling, StringComparison.Ordinal))
                missing.Add(name);
        }
        Assert.True(missing.Count == 0,
            "Collision cells do not exercise their runtime spelling:\n  "
            + string.Join("\n  ", missing));
    }

    [Fact]
    public void RuntimeNamedDeclaration_CompilesAndVerifies()
    {
        const string Source = """
            module Probe.Collide

            shape TrulicList {
              Count: Integer
            }

            pure Count(xs: List<Integer>): Integer
              verify "v" {
                ([1, 2]) == 2
              }
            {
              return xs.Length;
            }
            """;

        var root = Path.Combine(
            Path.GetTempPath(), "trulic-runtime-name-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "Collide.trulic");
            File.WriteAllText(path, Source);

            var run = VerifyRunner.RunFiles([path], cacheRoot: null);
            var errors = run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            Assert.True(errors.Count == 0, "Unexpected errors:\n" + string.Join("\n", errors));

            var result = Assert.Single(run.Results);
            Assert.Equal(VerificationState.Verified, result.State);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
