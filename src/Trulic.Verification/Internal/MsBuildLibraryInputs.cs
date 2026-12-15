using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Boundary;
using Trulic.Compiler.Config;

namespace Trulic.Verification.Internal;

/// <summary>Evaluates a <c>.csproj</c> statically through <c>dotnet msbuild -getItem / -getProperty</c> (without
/// restoring or compiling) so <c>trulic compile</c> sees the same <c>&lt;Compile&gt;</c> items, SDK-generated files,
/// <c>&lt;Analyzer&gt;</c> items, <c>&lt;InternalsVisibleTo&gt;</c>, and <c>DefineConstants</c> as <c>dotnet build</c>
/// (ADR-0055).</summary>
internal static class MsBuildLibraryInputs
{
    internal sealed record ProjectEvaluation(
        string CsprojPath,
        string Configuration,
        IReadOnlyList<string> CompileFiles,
        IReadOnlyList<string> SdkFiles,
        string? IntermediateOutputDir,
        IReadOnlyList<string> Analyzers,
        string? NetCoreRoot,
        IReadOnlyList<string> DisallowedAssemblyAttributes,
        IReadOnlyList<string> DefineConstants);

    public static bool TryEvaluateDirectory(string projectDirectory, out List<ProjectEvaluation> evaluations)
    {
        evaluations = [];
        string[] csprojs;
        try
        {
            csprojs = Directory.GetFiles(projectDirectory, "*.csproj", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (csprojs.Length == 0)
            return false;

        Array.Sort(csprojs, StringComparer.Ordinal);
        foreach (var csproj in csprojs)
        {
            foreach (var configuration in new[] { "Debug", "Release" })
            {
                if (!TryEvaluateProject(csproj, configuration, out var eval))
                    return false;
                evaluations.Add(eval!);
            }
        }

        return true;
    }

    private static bool TryEvaluateProject(string csprojPath, string configuration, out ProjectEvaluation? evaluation)
    {
        evaluation = null;
        var projectDir = Path.GetDirectoryName(csprojPath) ?? ".";

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments =
                $"msbuild \"{csprojPath}\" -nologo -p:Configuration={configuration} " +
                "-getItem:Compile -getItem:Analyzer -getItem:ProjectReference " +
                "-getItem:InternalsVisibleTo -getItem:AssemblyAttribute " +
                "-getProperty:DefineConstants -getProperty:IntermediateOutputPath " +
                "-getProperty:GeneratedAssemblyInfoFile -getProperty:GenerateAssemblyInfo " +
                "-getProperty:TargetFrameworkMonikerAssemblyAttributesPath -getProperty:GenerateTargetFrameworkMonikerAttribute " +
                "-getProperty:GeneratedGlobalUsingsFile -getProperty:NetCoreRoot",
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        string stdout;
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return false;
            stdout = proc.StandardOutput.ReadToEnd();
            _ = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(30_000) || proc.ExitCode != 0)
                return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            var props = root.TryGetProperty("Properties", out var p) ? p : default;
            var items = root.TryGetProperty("Items", out var it) ? it : default;

            string? Prop(string name) =>
                props.ValueKind == JsonValueKind.Object
                && props.TryGetProperty(name, out var val)
                && val.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(val.GetString())
                    ? val.GetString()!.Trim()
                    : null;

            string? Normalize(string? rel)
            {
                if (string.IsNullOrWhiteSpace(rel))
                    return null;
                var fixedSep = rel!.Replace('\\', Path.DirectorySeparatorChar);
                return Path.IsPathRooted(fixedSep)
                    ? Path.GetFullPath(fixedSep)
                    : Path.GetFullPath(Path.Combine(projectDir, fixedSep));
            }

            var intermediateDir = Normalize(Prop("IntermediateOutputPath"));
            var netCoreRoot = Prop("NetCoreRoot");

            var sdkFiles = new List<string>();
            if (intermediateDir is not null)
                sdkFiles.Add(Path.Combine(intermediateDir, LibraryBoundary.SentinelFileName));

            if (!string.Equals(Prop("GenerateAssemblyInfo"), "false", StringComparison.OrdinalIgnoreCase)
                && Normalize(Prop("GeneratedAssemblyInfoFile")) is { } asmInfo)
            {
                sdkFiles.Add(asmInfo);
            }
            if (!string.Equals(Prop("GenerateTargetFrameworkMonikerAttribute"), "false", StringComparison.OrdinalIgnoreCase)
                && Normalize(Prop("TargetFrameworkMonikerAssemblyAttributesPath")) is { } tfmAttr)
            {
                sdkFiles.Add(tfmAttr);
            }
            if (Normalize(Prop("GeneratedGlobalUsingsFile")) is { } globalUsings)
                sdkFiles.Add(globalUsings);

            var compileFiles = new List<string>();
            if (items.ValueKind == JsonValueKind.Object
                && items.TryGetProperty("Compile", out var compileArr)
                && compileArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in compileArr.EnumerateArray())
                {
                    if (entry.TryGetProperty("FullPath", out var fp) && fp.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(fp.GetString()))
                    {
                        compileFiles.Add(fp.GetString()!);
                    }
                    else if (entry.TryGetProperty("Identity", out var id) && id.ValueKind == JsonValueKind.String
                        && Normalize(id.GetString()) is { } norm)
                    {
                        compileFiles.Add(norm);
                    }
                }
            }

            var analyzers = new List<string>();
            if (items.ValueKind == JsonValueKind.Object
                && items.TryGetProperty("Analyzer", out var analyzerArr)
                && analyzerArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in analyzerArr.EnumerateArray())
                {
                    if (entry.TryGetProperty("FullPath", out var fp) && fp.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(fp.GetString()))
                    {
                        analyzers.Add(fp.GetString()!);
                    }
                }
            }
            if (items.ValueKind == JsonValueKind.Object
                && items.TryGetProperty("ProjectReference", out var projRefArr)
                && projRefArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in projRefArr.EnumerateArray())
                {
                    if (entry.TryGetProperty("OutputItemType", out var oit)
                        && oit.ValueKind == JsonValueKind.String
                        && string.Equals(oit.GetString(), "Analyzer", StringComparison.OrdinalIgnoreCase))
                    {
                        var path = entry.TryGetProperty("FullPath", out var fp) && fp.ValueKind == JsonValueKind.String
                            ? fp.GetString()
                            : entry.TryGetProperty("Identity", out var id) && id.ValueKind == JsonValueKind.String
                                ? id.GetString()
                                : null;
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            var fileName = Path.GetFileNameWithoutExtension(path!);
                            if (!string.Equals(fileName, "Trulic.SourceGenerator", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(fileName, "Trulic.Compiler", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(fileName, "Trulic.Runtime", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(fileName, "Trulic.Analyzers", StringComparison.OrdinalIgnoreCase))
                            {
                                analyzers.Add(path!);
                            }
                        }
                    }
                }
            }

            var disallowedAttrs = new List<string>();
            if (items.ValueKind == JsonValueKind.Object
                && items.TryGetProperty("InternalsVisibleTo", out var ivtArr)
                && ivtArr.ValueKind == JsonValueKind.Array
                && ivtArr.GetArrayLength() > 0)
            {
                disallowedAttrs.Add("System.Runtime.CompilerServices.InternalsVisibleToAttribute");
            }
            if (items.ValueKind == JsonValueKind.Object
                && items.TryGetProperty("AssemblyAttribute", out var attrArr)
                && attrArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in attrArr.EnumerateArray())
                {
                    if (entry.TryGetProperty("Identity", out var id)
                        && id.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(id.GetString()))
                    {
                        var name = id.GetString()!.Trim();
                        if (!LibraryBoundary.IsPermittedSdkAssemblyAttributeName(name))
                            disallowedAttrs.Add(name);
                    }
                }
            }

            var defineConstants = (Prop("DefineConstants") ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            evaluation = new ProjectEvaluation(
                csprojPath,
                configuration,
                compileFiles,
                sdkFiles,
                intermediateDir,
                analyzers,
                netCoreRoot,
                disallowedAttrs,
                defineConstants);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
