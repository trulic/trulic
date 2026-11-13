using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests;

/// <summary>
/// Guards the compiler-only CA5390 and CA5403 suppressions: a cryptography
/// type reference requires a new review of the analyzer policy.
/// </summary>
public class CompilerCryptographyScopeTests
{
    private const string Cryptography = "System.Security.Cryptography";

    [Fact]
    public void TheCompilerAssembly_ReferencesNoCryptographyType() =>
        Assert.Empty(CryptographyTypesReferencedBy(typeof(TrulicParser).Assembly.Location));

    /// <summary>The reader sees a reference this assembly makes on purpose.</summary>
    [Fact]
    public void TheReader_FindsACryptographyReference() =>
        Assert.Contains(Cryptography + "." + nameof(SHA256),
            CryptographyTypesReferencedBy(typeof(CompilerCryptographyScopeTests).Assembly.Location),
            StringComparer.Ordinal);

    internal static byte[] HashForTheReader(byte[] data) => SHA256.HashData(data);

    private static List<string> CryptographyTypesReferencedBy(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        return metadata.TypeReferences
            .Select(handle => metadata.GetTypeReference(handle))
            .Select(type => metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name))
            .Where(name => name.StartsWith(Cryptography + ".", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
