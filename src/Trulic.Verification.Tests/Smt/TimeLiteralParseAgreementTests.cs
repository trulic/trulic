using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The count a time literal encodes to must be the RUNTIME's own reading of
/// the text (#828). A proof discharged against a different number than the
/// rule computes is a tier that lies, and the two readings live in different
/// assemblies with no compiler edge between them.
/// <para>
/// So the emitted expression is COMPILED AND RUN, and its value is what the
/// encoder's count is compared against. Only one side is derived from the
/// owner: the executed value comes from
/// <see cref="CommonEmitter.EmitStringLiteralScalar"/>, and the unit each host
/// value is counted in is stated here. A test whose two sides both read the
/// encoder would assert a tautology.
/// </para>
/// </summary>
public class TimeLiteralParseAgreementTests
{
    /// <summary>
    /// One text per scalar a string literal spells. The KEYS are held equal to
    /// the emitter's own table by <see cref="EveryScalarAStringLiteralSpells_IsCrossed"/>,
    /// so a scalar that gains a literal spelling fails here rather than going
    /// uncrossed.
    /// </summary>
    private static readonly Dictionary<string, string> Samples = new(StringComparer.Ordinal)
    {
        ["Instant"] = "2026-06-11T09:30:00+02:00",
        ["Date"] = "2026-06-11",
        ["Time"] = "09:30:00",
        ["Duration"] = "PT1H30M",
        ["LocalDateTime"] = "2026-06-11T09:30",
        ["Uuid"] = "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
    };

    [Fact]
    public void EveryScalarAStringLiteralSpells_IsCrossed() =>
        Assert.Equal(
            CommonEmitter.StringLiteralScalarNames.OrderBy(n => n, StringComparer.Ordinal),
            Samples.Keys.OrderBy(n => n, StringComparer.Ordinal));

    public static TheoryData<string, string> Rows()
    {
        var data = new TheoryData<string, string>();
        foreach (var (name, text) in Samples)
            data.Add(name, text);
        return data;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void TheEncodersCount_IsTheExecutedLiteralsOwnCount(string typeName, string text)
    {
        var lowered = CommonEmitter.EmitStringLiteralScalar(
            typeName,
            "\"" + text + "\"");
        Assert.NotNull(lowered);

        Assert.Equal(
            CountOf(Execute(lowered!)),
            SmtTimeLiteral.WholeNumberFor(typeName, text));
    }

    /// <summary>
    /// The unit each host value is counted in. A <c>LocalDateTime</c> and a
    /// <c>Uuid</c> reach no count on purpose — the names are off the Int sort
    /// (#831, ADR-0029) — so they fall through to null and the encoder must
    /// answer null too.
    /// </summary>
    private static long? CountOf(object host) => host switch
    {
        DateTimeOffset instant => instant.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks,
        DateOnly date => date.DayNumber - new DateOnly(1970, 1, 1).DayNumber,
        TimeOnly time => time.Ticks,
        TimeSpan window => window.Ticks,
        _ => null,
    };

    private static object Execute(string expression)
    {
        var source = $$"""
            using System;
            using Trulic.Runtime;

            public static class Lowered
            {
                public static object Value() => {{expression}};
            }
            """;

        var compilation = CSharpCompilation.Create(
            "LoweredLiteral" + Guid.NewGuid().ToString("N"),
            new[] { CSharpSyntaxTree.ParseText(source) },
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(
            result.Success,
            "the lowered literal did not compile:\n"
            + string.Join("\n", result.Diagnostics.Select(d => "  " + d.ToString())));

        var type = Assembly.Load(peStream.ToArray()).GetType("Lowered")!;
        return type.GetMethod("Value")!.Invoke(null, null)!;
    }

    private static readonly MetadataReference[] References = BuildReferences();

    private static MetadataReference[] BuildReferences()
    {
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return new[]
            {
                typeof(object).Assembly.Location,
                Path.Combine(runtimeDir, "System.Runtime.dll"),
                Path.Combine(runtimeDir, "netstandard.dll"),
                typeof(Trulic.Runtime.TrulicDuration).Assembly.Location,
            }
            .Where(File.Exists)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
    }
}
