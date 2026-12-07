using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace Trulic.Verification;

public static class TrulicVersion
{
    public static string Current { get; } = Resolve();

    public static string ProofCacheKey => s_proofCacheKey.Value;

    private static readonly Lazy<string> s_proofCacheKey = new(() =>
        BaseVersion(Current) + "+" + ToolchainFingerprint(ToolchainAssemblies().Select(AssemblyFingerprint)));

    internal static IReadOnlyList<Assembly> ToolchainAssemblies()
    {
        var byName = new SortedDictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Stack<Assembly>();
        var root = typeof(TrulicVersion).Assembly;
        foreach (var producer in new[] { root, typeof(decimal).Assembly, typeof(BigInteger).Assembly })
        {
            if (byName.TryAdd(producer.GetName().Name!, producer)) pending.Push(producer);
        }
        while (pending.Count > 0)
        {
            foreach (var reference in pending.Pop().GetReferencedAssemblies())
            {
                if (!IsToolchainAssembly(reference.Name) || byName.ContainsKey(reference.Name!)) continue;
                var loaded = Assembly.Load(reference);
                byName.TryAdd(reference.Name!, loaded);
                pending.Push(loaded);
            }
        }
        return byName.Values.ToList();
    }

    private static bool IsToolchainAssembly(string? name) =>
        name is not null
        && (name.StartsWith("Trulic.", StringComparison.Ordinal) || name == "Microsoft.Z3");

    internal static string BaseVersion(string version)
    {
        var dash = version.IndexOf('-', StringComparison.Ordinal);
        return dash >= 0 ? version[..dash] : version;
    }

    internal static string ToolchainFingerprint(IEnumerable<ulong> assemblyFingerprints)
    {
        var hash = new XxHash64();
        Span<byte> buf = stackalloc byte[8];
        foreach (var fp in assemblyFingerprints.OrderBy(v => v))
        {
            BinaryPrimitives.WriteUInt64LittleEndian(buf, fp);
            hash.Append(buf);
        }
        return hash.GetCurrentHashAsUInt64().ToString("x16", CultureInfo.InvariantCulture);
    }

    internal static ulong AssemblyFingerprint(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        var location = assembly.Location;
        if (name is not null
            && name.StartsWith("Trulic.", StringComparison.Ordinal)
            && !string.IsNullOrEmpty(location)
            && File.Exists(location))
        {
            using var stream = File.OpenRead(location);
            return AssemblyContentHash(stream);
        }

        return XxHash64.HashToUInt64(assembly.ManifestModule.ModuleVersionId.ToByteArray());
    }

    // Hashes the assembly's IL, metadata tables, constants, static FieldRva data,
    // user strings, and embedded resources while ignoring MVID, debug/SourceLink
    // directories, and VCS/version-stamp attributes so unrelated commits keep
    // cached proofs and mutations warm without risking stale hits on code edits.
    internal static ulong AssemblyContentHash(Stream peStream)
    {
        using var peReader = new PEReader(peStream, PEStreamOptions.LeaveOpen);
        var reader = peReader.GetMetadataReader();
        var hash = new XxHash64();

        var asm = reader.GetAssemblyDefinition();
        AppendTag(hash, 1);
        AppendString(hash, reader, asm.Name);
        AppendString(hash, reader, asm.Culture);
        AppendVersion(hash, asm.Version);
        AppendInt(hash, (int)asm.Flags);
        AppendInt(hash, (int)asm.HashAlgorithm);
        AppendBlob(hash, reader, asm.PublicKey);

        AppendTag(hash, 2);
        foreach (var handle in reader.AssemblyReferences)
        {
            var r = reader.GetAssemblyReference(handle);
            AppendString(hash, reader, r.Name);
            AppendString(hash, reader, r.Culture);
            AppendVersion(hash, r.Version);
            AppendInt(hash, (int)r.Flags);
            AppendBlob(hash, reader, r.PublicKeyOrToken);
        }

        AppendTag(hash, 3);
        foreach (var handle in reader.TypeReferences)
        {
            var r = reader.GetTypeReference(handle);
            AppendHandle(hash, r.ResolutionScope);
            AppendString(hash, reader, r.Namespace);
            AppendString(hash, reader, r.Name);
        }

        AppendTag(hash, 4);
        foreach (var handle in reader.TypeDefinitions)
        {
            var td = reader.GetTypeDefinition(handle);
            AppendInt(hash, (int)td.Attributes);
            AppendString(hash, reader, td.Namespace);
            AppendString(hash, reader, td.Name);
            AppendHandle(hash, td.BaseType);
            var layout = td.GetLayout();
            AppendInt(hash, layout.PackingSize);
            AppendInt(hash, layout.Size);
            foreach (var iface in td.GetInterfaceImplementations())
                AppendHandle(hash, reader.GetInterfaceImplementation(iface).Interface);
            AppendGenericParameters(hash, reader, td.GetGenericParameters());
        }

        AppendTag(hash, 5);
        foreach (var handle in reader.FieldDefinitions)
        {
            var fd = reader.GetFieldDefinition(handle);
            AppendInt(hash, (int)fd.Attributes);
            AppendString(hash, reader, fd.Name);
            AppendBlob(hash, reader, fd.Signature);
            AppendInt(hash, fd.GetOffset());
            AppendConstant(hash, reader, fd.GetDefaultValue());
            var rva = fd.GetRelativeVirtualAddress();
            AppendInt(hash, rva == 0 ? 0 : 1);
            if (rva != 0)
            {
                var size = ResolveFieldRvaSize(reader, fd.Signature);
                var section = peReader.GetSectionData(rva);
                var count = size > 0 ? Math.Min(size, section.Length) : section.Length;
                if (count > 0)
                    hash.Append(section.GetContent(0, count).AsSpan());
            }
        }

        AppendTag(hash, 6);
        foreach (var handle in reader.MethodDefinitions)
        {
            var md = reader.GetMethodDefinition(handle);
            AppendInt(hash, (int)md.Attributes);
            AppendInt(hash, (int)md.ImplAttributes);
            AppendString(hash, reader, md.Name);
            AppendBlob(hash, reader, md.Signature);
            foreach (var pHandle in md.GetParameters())
            {
                var p = reader.GetParameter(pHandle);
                AppendInt(hash, p.SequenceNumber);
                AppendInt(hash, (int)p.Attributes);
                AppendString(hash, reader, p.Name);
                AppendConstant(hash, reader, p.GetDefaultValue());
            }
            AppendGenericParameters(hash, reader, md.GetGenericParameters());
            var rva = md.RelativeVirtualAddress;
            AppendInt(hash, rva == 0 ? 0 : 1);
            if (rva != 0)
            {
                var body = peReader.GetMethodBody(rva);
                AppendInt(hash, body.MaxStack);
                AppendInt(hash, body.LocalVariablesInitialized ? 1 : 0);
                if (!body.LocalSignature.IsNil)
                    AppendBlob(hash, reader, reader.GetStandaloneSignature(body.LocalSignature).Signature);
                var il = body.GetILBytes();
                AppendInt(hash, il?.Length ?? 0);
                if (il is not null) hash.Append(il);
                foreach (var ex in body.ExceptionRegions)
                {
                    AppendInt(hash, (int)ex.Kind);
                    AppendInt(hash, ex.TryOffset);
                    AppendInt(hash, ex.TryLength);
                    AppendInt(hash, ex.HandlerOffset);
                    AppendInt(hash, ex.HandlerLength);
                    AppendInt(hash, ex.FilterOffset);
                    AppendHandle(hash, ex.CatchType);
                }
            }
        }

        AppendTag(hash, 7);
        foreach (var handle in reader.PropertyDefinitions)
        {
            var pd = reader.GetPropertyDefinition(handle);
            AppendInt(hash, (int)pd.Attributes);
            AppendString(hash, reader, pd.Name);
            AppendBlob(hash, reader, pd.Signature);
            var acc = pd.GetAccessors();
            AppendHandle(hash, acc.Getter);
            AppendHandle(hash, acc.Setter);
            AppendConstant(hash, reader, pd.GetDefaultValue());
        }

        AppendTag(hash, 8);
        foreach (var handle in reader.EventDefinitions)
        {
            var ed = reader.GetEventDefinition(handle);
            AppendInt(hash, (int)ed.Attributes);
            AppendString(hash, reader, ed.Name);
            AppendHandle(hash, ed.Type);
            var acc = ed.GetAccessors();
            AppendHandle(hash, acc.Adder);
            AppendHandle(hash, acc.Remover);
            AppendHandle(hash, acc.Raiser);
        }

        AppendTag(hash, 9);
        foreach (var handle in reader.MemberReferences)
        {
            var mr = reader.GetMemberReference(handle);
            AppendHandle(hash, mr.Parent);
            AppendString(hash, reader, mr.Name);
            AppendBlob(hash, reader, mr.Signature);
        }

        AppendTag(hash, 10);
        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.TypeSpec); row++)
        {
            var ts = reader.GetTypeSpecification(MetadataTokens.TypeSpecificationHandle(row));
            AppendBlob(hash, reader, ts.Signature);
        }

        AppendTag(hash, 11);
        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
        {
            var ms = reader.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row));
            AppendHandle(hash, ms.Method);
            AppendBlob(hash, reader, ms.Signature);
        }

        AppendTag(hash, 12);
        foreach (var handle in reader.ExportedTypes)
        {
            var et = reader.GetExportedType(handle);
            AppendInt(hash, (int)et.Attributes);
            AppendString(hash, reader, et.Namespace);
            AppendString(hash, reader, et.Name);
            AppendHandle(hash, et.Implementation);
        }

        AppendTag(hash, 13);
        var usHandle = MetadataTokens.UserStringHandle(0);
        while (true)
        {
            usHandle = reader.GetNextHandle(usHandle);
            if (usHandle.IsNil) break;
            AppendText(hash, reader.GetUserString(usHandle));
        }

        AppendTag(hash, 14);
        var resourcesDir = peReader.PEHeaders.CorHeader?.ResourcesDirectory ?? default;
        var resourcesSection = resourcesDir.Size > 0
            ? peReader.GetSectionData(resourcesDir.RelativeVirtualAddress)
            : default;
        foreach (var handle in reader.ManifestResources)
        {
            var res = reader.GetManifestResource(handle);
            AppendString(hash, reader, res.Name);
            AppendInt(hash, (int)res.Attributes);
            if (res.Implementation.IsNil && resourcesDir.Size > 0 && res.Offset >= 0 && res.Offset + 4 <= resourcesSection.Length)
            {
                var header = resourcesSection.GetContent((int)res.Offset, 4);
                var len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan());
                AppendInt(hash, len);
                if (len > 0 && res.Offset + 4 + len <= resourcesSection.Length)
                    hash.Append(resourcesSection.GetContent((int)res.Offset + 4, len).AsSpan());
            }
        }

        AppendTag(hash, 15);
        foreach (var handle in reader.CustomAttributes)
        {
            var ca = reader.GetCustomAttribute(handle);
            var attrTypeName = ResolveCustomAttributeTypeName(reader, ca.Constructor);
            if (IsBuildStampAttribute(attrTypeName)) continue;
            AppendHandle(hash, ca.Parent);
            AppendText(hash, attrTypeName);
            AppendHandle(hash, ca.Constructor);
            AppendBlob(hash, reader, ca.Value);
        }

        return hash.GetCurrentHashAsUInt64();
    }

    private static bool IsBuildStampAttribute(string fullName) =>
        fullName is "System.Reflection.AssemblyInformationalVersionAttribute"
            or "System.Reflection.AssemblyFileVersionAttribute"
            or "System.Reflection.AssemblyMetadataAttribute";

    private static string ResolveCustomAttributeTypeName(MetadataReader reader, EntityHandle constructor)
    {
        EntityHandle typeHandle = constructor.Kind switch
        {
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
            _ => default,
        };
        return typeHandle.Kind switch
        {
            HandleKind.TypeReference => FormatTypeName(
                reader.GetString(reader.GetTypeReference((TypeReferenceHandle)typeHandle).Namespace),
                reader.GetString(reader.GetTypeReference((TypeReferenceHandle)typeHandle).Name)),
            HandleKind.TypeDefinition => FormatTypeName(
                reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)typeHandle).Namespace),
                reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)typeHandle).Name)),
            _ => string.Empty,
        };
    }

    private static string FormatTypeName(string ns, string name) =>
        string.IsNullOrEmpty(ns) ? name : ns + "." + name;

    private static int ResolveFieldRvaSize(MetadataReader reader, BlobHandle signature)
    {
        const byte ElementTypeValueType = 0x11;
        var blob = reader.GetBlobReader(signature);
        if (blob.Length < 2 || blob.ReadByte() != 0x06) return 0; // FIELD calling convention
        var rawKind = blob.ReadByte();
        if (rawKind == ElementTypeValueType)
            return ResolveValueTypeSize(reader, blob.ReadTypeHandle());
        return (SignatureTypeCode)rawKind switch
        {
            SignatureTypeCode.Boolean or SignatureTypeCode.SByte or SignatureTypeCode.Byte => 1,
            SignatureTypeCode.Char or SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 => 2,
            SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 or SignatureTypeCode.Single => 4,
            SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 or SignatureTypeCode.Double => 8,
            _ => 0,
        };
    }

    private static int ResolveValueTypeSize(MetadataReader reader, EntityHandle typeHandle) =>
        typeHandle.Kind == HandleKind.TypeDefinition
            ? reader.GetTypeDefinition((TypeDefinitionHandle)typeHandle).GetLayout().Size
            : 0;

    private static void AppendGenericParameters(XxHash64 hash, MetadataReader reader, GenericParameterHandleCollection parameters)
    {
        AppendInt(hash, parameters.Count);
        foreach (var gpHandle in parameters)
        {
            var gp = reader.GetGenericParameter(gpHandle);
            AppendInt(hash, gp.Index);
            AppendInt(hash, (int)gp.Attributes);
            AppendString(hash, reader, gp.Name);
            foreach (var cHandle in gp.GetConstraints())
                AppendHandle(hash, reader.GetGenericParameterConstraint(cHandle).Type);
        }
    }

    private static void AppendConstant(XxHash64 hash, MetadataReader reader, ConstantHandle handle)
    {
        if (handle.IsNil)
        {
            AppendInt(hash, 0);
            return;
        }
        var c = reader.GetConstant(handle);
        AppendInt(hash, (int)c.TypeCode);
        AppendBlob(hash, reader, c.Value);
    }

    private static void AppendTag(XxHash64 hash, byte tag)
    {
        ReadOnlySpan<byte> span = [tag];
        hash.Append(span);
    }

    private static void AppendInt(XxHash64 hash, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        hash.Append(buf);
    }

    private static void AppendVersion(XxHash64 hash, Version version)
    {
        AppendInt(hash, version.Major);
        AppendInt(hash, version.Minor);
        AppendInt(hash, version.Build);
        AppendInt(hash, version.Revision);
    }

    private static void AppendHandle(XxHash64 hash, EntityHandle handle)
    {
        AppendInt(hash, (int)handle.Kind);
        AppendInt(hash, handle.IsNil ? 0 : MetadataTokens.GetRowNumber(handle));
    }

    private static void AppendString(XxHash64 hash, MetadataReader reader, StringHandle handle) =>
        AppendText(hash, handle.IsNil ? string.Empty : reader.GetString(handle));

    private static void AppendText(XxHash64 hash, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        AppendInt(hash, bytes.Length);
        hash.Append(bytes);
    }

    private static void AppendBlob(XxHash64 hash, MetadataReader reader, BlobHandle handle)
    {
        if (handle.IsNil)
        {
            AppendInt(hash, -1);
            return;
        }
        var bytes = reader.GetBlobBytes(handle);
        AppendInt(hash, bytes.Length);
        hash.Append(bytes);
    }

    private static string Resolve()
    {
        var info = typeof(TrulicVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrEmpty(info))
            return "0.0.0";

        var plus = info!.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? info[..plus] : info;
    }
}
