#!/usr/bin/env python3
"""Packs an IANA time zone database release into `tzdb.bin`.

Trulic.Runtime reads no operating-system zone data (ADR-0029). This script
runs at vendor time, not at build time and not at run time.

Usage:
    python3 pack-tzdb.py <tzdata.zi> <output.bin>

The input is the release's own `tzdata.zi` — the compact source form IANA
distributes, which carries every Zone AND every Link, `backward` included.
This script compiles it with `zic`, the IANA reference compiler, into a
throwaway directory and packs that.

It does NOT walk a live `/usr/share/zoneinfo`. A live tree carries `localtime`
and `posixrules`, which are machine state rather than release data, and a
distribution may split the `backward` links into a separate package — so a blob
vendored from one names a zone set that no release defines. `Zone.Of` is a
COMPILE-TIME check, so the identifier set decides which programs compile.

The version is READ from the release's `# version` line, never passed in. A
version a caller types is a label that can disagree with the bytes, and
ADR-0029's whole mechanism is that a discharged proof names the data behind it.

Format of `tzdb.bin`, all integers little-endian:

    "TRULICTZ"          8 bytes
    formatVersion       int32, currently 1
    tzdbVersion         int32 length, then UTF-8 bytes
    zoneCount           int32
    zoneCount entries:  int32 length + UTF-8 id, int32 blockIndex
    blockCount          int32
    blockCount entries: int32 offset, int32 length into the payload
    rawLength           int32
    deflateLength       int32
    deflate bytes       raw DEFLATE of the payload

One payload block holds one zone's rules:

    transitionCount     int32
    transitionCount x   int64 UTC seconds
    transitionCount x   int32 offset seconds, then byte isDst
    hasPosixRule        byte
    posix rule          stdOffset int32, dstOffset int32,
                        then the start rule and the end rule

One POSIX rule is a kind byte, an int16, two bytes and an int32 local time.
Kind 0 is `Mm.w.d`: the int16 holds the month, the bytes hold the week and the
weekday. Kind 1 is `Jn` and kind 2 is `n`: the int16 holds the day number and
the bytes are zero.

Two zones with identical rules share one block, which is most of the
compression before DEFLATE ever runs. A Link therefore costs an identifier and
nothing else.
"""

import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib

TZIF_MAGIC = b"TZif"
DEFAULT_DST_TIME = 2 * 3600


def read_tzif(data):
    """The 64-bit transition table and the POSIX footer of one TZif file."""
    if data[:4] != TZIF_MAGIC:
        raise ValueError("not a TZif file")
    version = data[4:5]
    offset, block = _read_block(data, 0, 4)
    if version == b"\x00":
        return block, None
    # A version 2 or later file repeats the whole thing with 64-bit times.
    offset, block = _read_block(data, offset, 8)
    footer = data[offset:]
    if not footer.startswith(b"\n"):
        raise ValueError("missing POSIX footer")
    end = footer.index(b"\n", 1)
    return block, footer[1:end].decode("ascii")


def _read_block(data, offset, time_size):
    if data[offset:offset + 4] != TZIF_MAGIC:
        raise ValueError("not a TZif block")
    counts = struct.unpack_from(">6I", data, offset + 20)
    isutcnt, isstdcnt, leapcnt, timecnt, typecnt, charcnt = counts
    at = offset + 44
    fmt = ">%dq" % timecnt if time_size == 8 else ">%di" % timecnt
    times = list(struct.unpack_from(fmt, data, at))
    at += timecnt * time_size
    indexes = list(struct.unpack_from(">%dB" % timecnt, data, at))
    at += timecnt
    types = []
    for _ in range(typecnt):
        utoff, isdst, _desig = struct.unpack_from(">ibB", data, at)
        types.append((utoff, isdst))
        at += 6
    at += charcnt
    at += leapcnt * (time_size + 4)
    at += isstdcnt + isutcnt
    return at, (times, indexes, types)


def normalize(block):
    """(utcSeconds, offsetSeconds, isDst) rows, with redundant rows dropped."""
    times, indexes, types = block
    if not types:
        raise ValueError("no local time types")
    # Before the first transition the first non-DST type applies, which is what
    # zic writes and what every reader agrees on.
    first = next((t for t in types if t[1] == 0), types[0])
    rows = [(-(1 << 62), first[0], first[1])]
    for time, index in zip(times, indexes):
        utoff, isdst = types[index]
        if rows[-1][1] == utoff and rows[-1][2] == isdst:
            continue
        rows.append((time, utoff, isdst))
    return rows


POSIX_RE = re.compile(
    r"^(?P<stdname><[^>]*>|[A-Za-z]+)(?P<stdoff>[+-]?[\d:]+)"
    r"(?:(?P<dstname><[^>]*>|[A-Za-z]+)(?P<dstoff>[+-]?[\d:]+)?"
    r",(?P<start>[^,]+),(?P<end>[^,]+))?$"
)


def parse_posix_offset(text):
    """POSIX writes an offset as time WEST of Greenwich, so the sign flips."""
    sign = -1
    if text.startswith("-"):
        sign, text = 1, text[1:]
    elif text.startswith("+"):
        text = text[1:]
    parts = [int(p) for p in text.split(":")]
    while len(parts) < 3:
        parts.append(0)
    return sign * (parts[0] * 3600 + parts[1] * 60 + parts[2])


def parse_posix_date(text):
    """One POSIX date rule as (kind, x, y, z, localSeconds)."""
    spec, _, time = text.partition("/")
    if spec.startswith("M"):
        month, week, day = (int(p) for p in spec[1:].split("."))
        kind, x, y, z = 0, month, week, day
    elif spec.startswith("J"):
        kind, x, y, z = 1, int(spec[1:]), 0, 0
    else:
        kind, x, y, z = 2, int(spec), 0, 0
    seconds = DEFAULT_DST_TIME
    if time:
        sign = 1
        if time.startswith("-"):
            sign, time = -1, time[1:]
        elif time.startswith("+"):
            time = time[1:]
        parts = [int(p) for p in time.split(":")]
        while len(parts) < 3:
            parts.append(0)
        seconds = sign * (parts[0] * 3600 + parts[1] * 60 + parts[2])
    return kind, x, y, z, seconds


def parse_posix(footer):
    if not footer:
        return None
    match = POSIX_RE.match(footer)
    if match is None:
        raise ValueError("unsupported POSIX TZ string %r" % footer)
    std = parse_posix_offset(match.group("stdoff"))
    if match.group("start") is None:
        # A zone with no daylight saving keeps one offset for ever.
        return (std, std, (0, 0, 0, 0, 0), (0, 0, 0, 0, 0))
    dst = (
        parse_posix_offset(match.group("dstoff"))
        if match.group("dstoff")
        else std + 3600
    )
    return (std, dst, parse_posix_date(match.group("start")),
            parse_posix_date(match.group("end")))


def encode(rows, posix):
    out = bytearray()
    out += struct.pack("<i", len(rows))
    for time, _utoff, _isdst in rows:
        out += struct.pack("<q", time)
    for _time, utoff, isdst in rows:
        out += struct.pack("<iB", utoff, 1 if isdst else 0)
    if posix is None:
        out += b"\x00"
        return bytes(out)
    std, dst, start, end = posix
    out += b"\x01"
    out += struct.pack("<ii", std, dst)
    for rule in (start, end):
        out += struct.pack("<BhBBi", rule[0], rule[1], rule[2], rule[3], rule[4])
    return bytes(out)


# `zic` writes only TZif files plus, when asked, `posixrules`. Nothing else
# should appear; anything that does is not release data and is refused rather
# than skipped, so a surprise cannot ride along unnoticed.
SKIP_NAMES = {"posixrules"}

VERSION_RE = re.compile(r"^#\s*version\s+(?P<version>\S+)\s*$", re.MULTILINE)


def read_version(source):
    """The release the `.zi` file states. Refuses rather than guessing."""
    with open(source, "r", encoding="utf-8") as handle:
        head = handle.read(4096)
    match = VERSION_RE.search(head)
    if match is None:
        raise ValueError("%s states no `# version` line" % source)
    return match.group("version")


def compile_release(source, into):
    """Compile the release with `zic`, the IANA reference compiler."""
    subprocess.run(["zic", "-d", into, source], check=True)


def collect(root):
    for directory, _dirs, files in os.walk(root):
        for name in sorted(files):
            path = os.path.join(directory, name)
            zone = os.path.relpath(path, root).replace(os.sep, "/")
            if name in SKIP_NAMES:
                continue
            if os.path.islink(path):
                raise ValueError("unexpected symbolic link %r" % zone)
            with open(path, "rb") as handle:
                data = handle.read()
            if not data.startswith(TZIF_MAGIC):
                raise ValueError("%r is not a TZif file" % zone)
            yield zone, data


def main(argv):
    if len(argv) != 3:
        sys.stderr.write(__doc__)
        return 2
    source, output = argv[1], argv[2]

    version = read_version(source)
    root = tempfile.mkdtemp(prefix="trulic-tzdb-")
    try:
        compile_release(source, root)
        return pack(root, version, output)
    finally:
        shutil.rmtree(root, ignore_errors=True)


def pack(root, version, output):
    blocks = []
    by_content = {}
    zones = []
    for zone, data in collect(root):
        rows, footer = read_tzif(data)
        encoded = encode(normalize(rows), parse_posix(footer))
        index = by_content.get(encoded)
        if index is None:
            index = len(blocks)
            by_content[encoded] = index
            blocks.append(encoded)
        zones.append((zone, index))
    zones.sort(key=lambda pair: pair[0].encode("utf-8"))

    payload = bytearray()
    spans = []
    for block in blocks:
        spans.append((len(payload), len(block)))
        payload += block

    header = bytearray()
    header += b"TRULICTZ"
    header += struct.pack("<i", 1)
    encoded_version = version.encode("utf-8")
    header += struct.pack("<i", len(encoded_version)) + encoded_version
    header += struct.pack("<i", len(zones))
    for zone, index in zones:
        name = zone.encode("utf-8")
        header += struct.pack("<i", len(name)) + name + struct.pack("<i", index)
    header += struct.pack("<i", len(spans))
    for offset, length in spans:
        header += struct.pack("<ii", offset, length)

    compressor = zlib.compressobj(9, zlib.DEFLATED, -zlib.MAX_WBITS)
    compressed = compressor.compress(bytes(payload)) + compressor.flush()
    header += struct.pack("<ii", len(payload), len(compressed))
    header += compressed

    with open(output, "wb") as handle:
        handle.write(bytes(header))
    sys.stderr.write(
        "packed %d zones, %d blocks, %d bytes\n"
        % (len(zones), len(blocks), len(header)))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
