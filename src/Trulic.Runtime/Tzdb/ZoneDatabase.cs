using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Trulic.Runtime.Tzdb;

/// <summary>
/// The time zone database Trulic ships with (ADR-0029).
/// <para>
/// The database is one embedded resource of this assembly. This class reads
/// no operating-system zone data, and it calls no member of
/// <c>System.TimeZoneInfo</c>. Two machines that run the same build therefore
/// give the same answer, which purity alone cannot promise: the host reads
/// zone data from the operating system, and it names zones differently on each
/// platform.
/// </para>
/// <para>
/// <c>ZoneDataProvenanceTests</c> reads the compiled assembly and fails on any
/// reference to the host zone API. <see cref="Version"/> is the release the
/// data comes from, and the verification manifest records it.
/// </para>
/// </summary>
public static class ZoneDatabase
{
    private const string ResourceName = "Trulic.Runtime.Tzdb.tzdb.bin";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("TRULICTZ");

    private static readonly Lazy<Loaded> Data = new(Load);

    /// <summary>The IANA release the bundled data comes from, such as
    /// <c>"2025b"</c>.</summary>
    public static string Version => Data.Value.Version;

    /// <summary>Every zone identifier the bundled data carries, in ordinal
    /// order.
    /// <para>
    /// One instance, read-only. The listing is process-wide state behind a
    /// <see cref="Lazy{T}"/>, so a host that could write through it would
    /// change the answer every later reader gets (`README.md`, "what crosses
    /// the host boundary, in either direction, is copied or read-only").
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> Ids => Data.Value.Ids;

    /// <summary>Whether <paramref name="id"/> names a zone of the bundled
    /// release.</summary>
    public static bool Contains(string id) =>
        id is not null && Data.Value.BlockByZone.ContainsKey(id);

    /// <summary>The rules of <paramref name="id"/>, or null when the bundled
    /// release carries no such zone.</summary>
    public static ZoneRules? Rules(string id)
    {
        if (id is null) return null;
        var data = Data.Value;
        if (!data.BlockByZone.TryGetValue(id, out var block)) return null;
        lock (data.Cache)
        {
            if (data.Cache.TryGetValue(block, out var cached)) return cached;
            var rules = ReadBlock(data.Payload, data.Spans[block]);
            data.Cache[block] = rules;
            return rules;
        }
    }

    private sealed class Loaded
    {
        internal Loaded(
            string version,
            string[] ids,
            Dictionary<string, int> blockByZone,
            (int Offset, int Length)[] spans,
            byte[] payload)
        {
            Version = version;
            Ids = Array.AsReadOnly(ids);
            BlockByZone = blockByZone;
            Spans = spans;
            Payload = payload;
            Cache = new Dictionary<int, ZoneRules>();
        }

        internal string Version { get; }
        internal ReadOnlyCollection<string> Ids { get; }
        internal Dictionary<string, int> BlockByZone { get; }
        internal (int Offset, int Length)[] Spans { get; }
        internal byte[] Payload { get; }
        internal Dictionary<int, ZoneRules> Cache { get; }
    }

    private static Loaded Load()
    {
        var assembly = typeof(ZoneDatabase).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Trulic.Runtime carries no bundled zone database ('{ResourceName}').");
        var raw = ReadAll(stream);

        var at = 0;
        for (var i = 0; i < Magic.Length; i++)
        {
            if (raw[at + i] != Magic[i])
                throw new InvalidOperationException("The bundled zone database is not readable.");
        }
        at += Magic.Length;

        var format = ReadInt32(raw, ref at);
        if (format != 1)
        {
            throw new InvalidOperationException(
                $"The bundled zone database states format {format}, and this build reads format 1.");
        }

        var version = ReadString(raw, ref at);
        var zoneCount = ReadInt32(raw, ref at);
        var ids = new string[zoneCount];
        var blockByZone = new Dictionary<string, int>(zoneCount, StringComparer.Ordinal);
        for (var i = 0; i < zoneCount; i++)
        {
            ids[i] = ReadString(raw, ref at);
            blockByZone[ids[i]] = ReadInt32(raw, ref at);
        }

        var blockCount = ReadInt32(raw, ref at);
        var spans = new (int, int)[blockCount];
        for (var i = 0; i < blockCount; i++)
        {
            var offset = ReadInt32(raw, ref at);
            spans[i] = (offset, ReadInt32(raw, ref at));
        }

        var rawLength = ReadInt32(raw, ref at);
        var deflateLength = ReadInt32(raw, ref at);
        var payload = new byte[rawLength];
        using (var compressed = new MemoryStream(raw, at, deflateLength, writable: false))
        using (var inflater = new DeflateStream(compressed, CompressionMode.Decompress))
        {
            var read = 0;
            while (read < rawLength)
            {
                var step = inflater.Read(payload, read, rawLength - read);
                if (step <= 0) break;
                read += step;
            }
            if (read != rawLength)
                throw new InvalidOperationException("The bundled zone database is truncated.");
        }

        return new Loaded(version, ids, blockByZone, spans, payload);
    }

    private static ZoneRules ReadBlock(byte[] payload, (int Offset, int Length) span)
    {
        var at = span.Offset;
        var count = ReadInt32(payload, ref at);
        var transitions = new long[count];
        for (var i = 0; i < count; i++) transitions[i] = ReadInt64(payload, ref at);
        var offsets = new int[count];
        var daylight = new bool[count];
        for (var i = 0; i < count; i++)
        {
            offsets[i] = ReadInt32(payload, ref at);
            daylight[i] = payload[at++] != 0;
        }

        PosixRule? posix = null;
        if (payload[at++] != 0)
        {
            var standard = ReadInt32(payload, ref at);
            var summer = ReadInt32(payload, ref at);
            var start = ReadPosixDate(payload, ref at);
            posix = new PosixRule(standard, summer, start, ReadPosixDate(payload, ref at));
        }
        return new ZoneRules(transitions, offsets, daylight, posix);
    }

    private static PosixDate ReadPosixDate(byte[] payload, ref int at)
    {
        var kind = payload[at++];
        var value = (short)(payload[at] | (payload[at + 1] << 8));
        at += 2;
        var week = payload[at++];
        var weekday = payload[at++];
        return new PosixDate(kind, value, week, weekday, ReadInt32(payload, ref at));
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            buffer.Write(chunk, 0, read);
        return buffer.ToArray();
    }

    private static int ReadInt32(byte[] data, ref int at)
    {
        var value = data[at] | (data[at + 1] << 8) | (data[at + 2] << 16) | (data[at + 3] << 24);
        at += 4;
        return value;
    }

    private static long ReadInt64(byte[] data, ref int at)
    {
        long low = (uint)ReadInt32(data, ref at);
        long high = ReadInt32(data, ref at);
        return low | (high << 32);
    }

    private static string ReadString(byte[] data, ref int at)
    {
        var length = ReadInt32(data, ref at);
        var value = Encoding.UTF8.GetString(data, at, length);
        at += length;
        return value;
    }
}
