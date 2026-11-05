using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Spectre.Console.Cli;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class VendoredSpectreTests
{
    private const string OriginalTree =
        "d8231ed07928544f7e3912ce6dd743befed3adb6cdd277205d5f8d227dc63e5a";
    private const string Patch = "23880554b7eee8e022b6ab674c2487890581e323b3e1b00e89fc7160976fce9e";
    private static string Root =>
        Path.Combine(TestRepo.RepoRoot(), "third_party", "Spectre.Console.Cli");

    [Fact]
    public async Task SourcePopulation_MatchesThePinnedArchiveAndExactPatch()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(Root, "upstream.json"))
        );
        var files = document.RootElement.GetProperty("files").EnumerateArray().ToArray();
        Assert.Equal(147, files.Length);
        var expected = files
            .Select(f => f.GetProperty("path").GetString()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var actual = Directory
            .GetFiles(Path.Combine(Root, "upstream"), "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(Path.Combine(Root, "upstream"), p).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, actual);
        Assert.Equal(135, actual.Count(p => p.EndsWith(".cs", StringComparison.Ordinal)));
        Assert.Equal(11, actual.Count(p => p.EndsWith(".resx", StringComparison.Ordinal)));
        var originalTree = string.Concat(
            files
                .OrderBy(f => f.GetProperty("path").GetString(), StringComparer.Ordinal)
                .Select(f =>
                    f.GetProperty("path").GetString()
                    + "\0"
                    + f.GetProperty("upstreamSha256").GetString()
                    + "\n"
                )
        );
        Assert.Equal(OriginalTree, Hash(Encoding.UTF8.GetBytes(originalTree)));
        Assert.Equal(Patch, Hash(File.ReadAllBytes(Path.Combine(Root, "owner.patch"))));
        Assert.Equal(Patch, document.RootElement.GetProperty("patchSha256").GetString());
        foreach (var file in files)
            Assert.Equal(
                file.GetProperty("sha256").GetString(),
                Hash(
                    File.ReadAllBytes(
                        Path.Combine(Root, "upstream", file.GetProperty("path").GetString()!)
                    )
                )
            );
        var changed = files
            .Where(f =>
                f.GetProperty("upstreamSha256").GetString() != f.GetProperty("sha256").GetString()
            )
            .ToArray();
        Assert.Equal(
            new[] { "Internal/CommandExecutor.cs", "Internal/Parsing/CommandTreeParser.cs" },
            changed.Select(f => f.GetProperty("path").GetString())
        );
        Assert.Equal(
            document.RootElement.GetProperty("signingKeySha256").GetString(),
            Hash(File.ReadAllBytes(Path.Combine(Root, "spectre.snk")))
        );
        Assert.Equal(
            document.RootElement.GetProperty("licenseSha256").GetString(),
            Hash(File.ReadAllBytes(Path.Combine(Root, "LICENSE.md")))
        );

        var temporary = Path.Combine(
            Path.GetTempPath(),
            "trulic-vendor-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(temporary);
        try
        {
            foreach (var file in changed)
            {
                var relative = file.GetProperty("path").GetString()!;
                var target = Path.Combine(temporary, "src", "Spectre.Console.Cli", relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(Root, "upstream", relative), target);
            }
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = temporary,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (
                var argument in new[]
                {
                    "-c",
                    "core.autocrlf=false",
                    "apply",
                    "--reverse",
                    Path.Combine(Root, "owner.patch"),
                }
            )
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, await stdout + await stderr);
            foreach (var file in changed)
            {
                var original = File.ReadAllText(
                        Path.Combine(
                            temporary,
                            "src",
                            "Spectre.Console.Cli",
                            file.GetProperty("path").GetString()!
                        )
                    )
                    .ReplaceLineEndings("\n");
                Assert.Equal(
                    file.GetProperty("upstreamSha256").GetString(),
                    Hash(Encoding.UTF8.GetBytes(original))
                );
            }
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Fact]
    public void AssemblyAndSymbols_DistinguishThePatchedRepositoryFromUpstream()
    {
        var assembly = typeof(CommandApp).Assembly;
        Assert.Equal("Spectre.Console.Cli", assembly.GetName().Name);
        Assert.Equal(new Version(0, 0, 0, 0), assembly.GetName().Version);
        Assert.Equal(
            "170fe27f8af98a30",
            Convert.ToHexStringLower(assembly.GetName().GetPublicKeyToken()!)
        );
        using var manifest = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(Root, "upstream.json"))
        );
        var metadata = assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(a => a.Key, a => a.Value);
        Assert.Equal(
            manifest.RootElement.GetProperty("commit").GetString(),
            metadata["UpstreamCommit"]
        );
        Assert.Equal(
            manifest.RootElement.GetProperty("repository").GetString(),
            metadata["UpstreamRepository"]
        );
        Assert.Equal(
            manifest.RootElement.GetProperty("version").GetString(),
            metadata["UpstreamVersion"]
        );
        var information = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        Assert.StartsWith("0.55.0-trulic.1+", information, StringComparison.Ordinal);
        var revision = information.Split('+')[1];
        Assert.Matches("^[a-f0-9]{40}$", revision);
        Assert.NotEqual(metadata["UpstreamCommit"], revision);
        using var stream = File.OpenRead(Path.ChangeExtension(assembly.Location, ".pdb"));
        using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
        var reader = provider.GetMetadataReader();
        // The kind is defined by the runtime's Portable PDB Source Link specification.
        var sourceLink = Assert.Single(
            reader.CustomDebugInformation.Select(reader.GetCustomDebugInformation),
            d => reader.GetGuid(d.Kind) == new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A")
        );
        using var json = JsonDocument.Parse(reader.GetBlobBytes(sourceLink.Value));
        var name = Assert.Single(
            reader.Documents.Select(reader.GetDocument).Select(d => reader.GetString(d.Name)),
            n =>
                n.Replace('\\', '/')
                    .EndsWith("/upstream/Internal/CommandExecutor.cs", StringComparison.Ordinal)
        );
        var mapping = Assert.Single(
            json.RootElement.GetProperty("documents").EnumerateObject(),
            p => p.Name.EndsWith('*') && name.StartsWith(p.Name[..^1], StringComparison.Ordinal)
        );
        var url =
            mapping.Value.GetString()![..^1] + name[(mapping.Name.Length - 1)..].Replace('\\', '/');
        Assert.Equal(
            "https://raw.githubusercontent.com/trulic/trulic/"
                + revision
                + "/third_party/Spectre.Console.Cli/upstream/Internal/CommandExecutor.cs",
            url
        );
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
