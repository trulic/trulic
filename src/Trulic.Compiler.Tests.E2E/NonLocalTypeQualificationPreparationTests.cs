using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

public class NonLocalTypeQualificationPreparationTests
{
    private const string ErrorModule = """
        module Probe.Err

        /// The shared rejection channel.
        error E {
          Bad(Why: String)
        }
        """;

    private const string NoiseModule = """
        module Probe.Noise

        /// A selectively imported control.
        shape Marker {
          Tag: String
        }

        /// A channel the selective import hides.
        error E {
          Oops(Msg: String)
        }
        """;

    public static IEnumerable<object[]> SelectiveCollisionSites()
    {
        foreach (var site in new[] { "caller", "callee" })
        foreach (var noiseFirst in new[] { true, false })
            yield return new object[] { site, noiseFirst };
    }

    [Theory]
    [MemberData(nameof(SelectiveCollisionSites))]
    public void SelectiveImport_HiddenNamesakeCannotCaptureAnEmittedChannel(
        string site, bool noiseFirst)
    {
        var selectiveImports = noiseFirst
            ? "import Probe.Noise { Marker }\nimport Probe.Err { E }"
            : "import Probe.Err { E }\nimport Probe.Noise { Marker }";
        var libImports = site == "callee"
            ? selectiveImports
            : "import Probe.Err { E }";
        var appImports = site == "caller"
            ? selectiveImports + "\nimport Probe.Lib { Risky }"
            : "import Probe.Err { E }\nimport Probe.Lib { Risky }";

        var lib = $$"""
            module Probe.Lib

            {{libImports}}

            /// Refuses negatives.
            pure Risky(n: Integer): Integer
              rejects E
              verify "doubles a non-negative number" {
                (2) == 4
                (-1) rejects E.Bad
              }
            {
              if (n < 0) {
                reject E.Bad("negative");
              }
              return n * 2;
            }
            """;
        var app = $$"""
            module Probe.App

            {{appImports}}

            /// Adds one to a doubled number.
            pure Bump(n: Integer): Integer
              rejects E
              verify "bumps a non-negative number" {
                (2) == 5
                (-1) rejects E.Bad
              }
            {
              let safe = Lib.Risky(n);
              return safe + 1;
            }
            """;

        RunAndAssertVerified(
            ("Err.trulic", ErrorModule),
            ("Noise.trulic", NoiseModule),
            ("Lib.trulic", lib),
            ("App.trulic", app));
    }

    [Fact]
    public void FrameworkTypeName_CannotCaptureDateEmission()
    {
        const string source = """
            module Probe.BclName

            shape DateOnly {
              Count: Integer
            }

            pure Keep(value: Date): Date
              verify "retains the date" {
                ("2026-01-01") == "2026-01-01"
              }
            {
              return value;
            }
            """;

        RunAndAssertVerified(("Probe.trulic", source));
    }

    private static void RunAndAssertVerified(params (string Name, string Source)[] files)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "trulic-non-local-name-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var paths = files.Select(file =>
            {
                var path = Path.Combine(root, file.Name);
                File.WriteAllText(path, file.Source);
                return path;
            }).ToList();

            var run = VerifyRunner.RunFiles(paths, cacheRoot: null);
            var errors = run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            Assert.True(errors.Count == 0, "Unexpected errors:\n" + string.Join("\n", errors));
            Assert.NotEmpty(run.Results);
            Assert.All(run.Results, result => Assert.Equal(VerificationState.Verified, result.State));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
