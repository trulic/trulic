using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml;
using System.Xml.Linq;
using Trulic.Compiler.Config;

namespace Trulic.Cli.Packages;

/// <summary>A file that <c>trulic release</c> cannot use, and what to do about it.</summary>
internal sealed class UnusableReleaseException(string message) : Exception(message);

/// <summary>One library of a package that a production build stamped.</summary>
internal sealed record PackagedLibrary(string Path, string Sha256, ReleaseFile? Documentation, BuildStamp Stamp);

/// <summary>A NuGet package, read without a load of its code.</summary>
/// <param name="ContentSha256">The digest of each file in the package except the signature. A feed can sign a package after
/// its author packed it, and that changes <paramref name="Sha256"/>.</param>
internal sealed record PackageFile(string Id, string Version, string Sha256, string ContentSha256,
    IReadOnlyList<ReleaseDependency> Dependencies, IReadOnlyList<PackagedLibrary> Libraries)
{
    private const string Signature = ".signature.p7s";

    public static PackageFile Read(string file)
    {
        try
        {
            var bytes = File.ReadAllBytes(file);
            using var package = new ZipArchive(new MemoryStream(bytes));
            var contents = package.Entries.Where(entry => entry.FullName != Signature && !entry.FullName.EndsWith('/'))
                .GroupBy(entry => entry.FullName, StringComparer.Ordinal)
                .ToDictionary(entries => entries.Key, entries => BytesOf(entries.First()), StringComparer.Ordinal);
            var specification = contents.FirstOrDefault(entry => !entry.Key.Contains('/') && entry.Key.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).Value
                ?? throw new UnusableReleaseException("The file is not a NuGet package.");
            using var text = XmlReader.Create(new MemoryStream(specification));
            var metadata = XDocument.Load(text).Descendants().First(element => element.Name.LocalName == "metadata");
            string Stated(string name) => metadata.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value ?? "";
            return new PackageFile(Stated("id"), Stated("version"), Digest.Of(bytes),
                Digest.OfParts(contents.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"{entry.Key}\n{Digest.Of(entry.Value)}")),
                [.. metadata.Descendants().Where(element => element.Name.LocalName == "dependency").Select(element => new ReleaseDependency(
                    element.Attribute("id")?.Value ?? "", element.Attribute("version")?.Value ?? "", element.Parent?.Attribute("targetFramework")?.Value))],
                [.. contents.Where(entry => entry.Key.StartsWith("lib/", StringComparison.Ordinal) && entry.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                    .Select(entry => (entry.Key, entry.Value, Stamp: StampOf(entry.Value)))
                    .Where(library => library.Stamp is not null)
                    .Select(library => new PackagedLibrary(library.Key, Digest.Of(library.Value),
                        Path.ChangeExtension(library.Key, ".xml") is var documentation && contents.TryGetValue(documentation, out var xml)
                            ? new ReleaseFile(documentation, Digest.Of(xml)) : null,
                        library.Stamp!))]);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new UnusableReleaseException("There is no such file.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UnusableReleaseException(e.Message);
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or InvalidOperationException)
        {
            throw new UnusableReleaseException("The file is not a NuGet package.");
        }
    }

    private static byte[] BytesOf(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    internal static BuildStamp? StampOf(byte[] library)
    {
        try
        {
            using var file = new PEReader(new MemoryStream(library));
            if (!file.HasMetadata)
                return null;
            var reader = file.GetMetadataReader();
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference
                    || reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is not { Kind: HandleKind.TypeReference } type
                    || !reader.StringComparer.Equals(reader.GetTypeReference((TypeReferenceHandle)type).Name, nameof(System.Reflection.AssemblyMetadataAttribute)))
                    continue;
                var arguments = reader.GetBlobReader(attribute.Value);
                arguments.ReadUInt16();
                if (arguments.ReadSerializedString() is { } key && arguments.ReadSerializedString() is { } value)
                    metadata[key] = value;
            }
            return BuildStamp.Read(metadata);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }
}
