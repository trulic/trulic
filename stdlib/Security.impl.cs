// Host implementation for the `Standard.Security` extern module (ADR-0005).
//
// Bound to Security.trulic via its `impl "Security.impl.cs"` clause. Each body
// is a pure, deterministic BCL primitive: no ambient input, no side effects.
// The verify pipeline compiles this file into its in-memory compilation and
// purity-checks it (TRULIC3011) — any impure construct here fails verification.
//
// Randomness (salts, nonces) is intentionally NOT generated here; callers
// supply it, keeping these primitives pure. RandomNumberGenerator and the rest
// of the impure crypto surface stay on the purity denylist even though the
// pure hashers below share its namespace.

using System;
using System.Security.Cryptography;
using Standard.Digests;
using Trulic.Runtime;

namespace Standard.Security;

public static partial class SecurityFunctions
{
    private static partial Sha256Digest Sha256__Impl(TrulicBytes data) =>
        (Sha256Digest)TrulicBytes.From(SHA256.HashData(data.AsSpan()));

    private static partial Sha512Digest Sha512__Impl(TrulicBytes data) =>
        (Sha512Digest)TrulicBytes.From(SHA512.HashData(data.AsSpan()));

    private static partial HmacSha256Tag HmacSha256__Impl(TrulicBytes key, TrulicBytes data) =>
        (HmacSha256Tag)TrulicBytes.From(HMACSHA256.HashData(key.AsSpan(), data.AsSpan()));

    private static partial HmacSha512Tag HmacSha512__Impl(TrulicBytes key, TrulicBytes data) =>
        (HmacSha512Tag)TrulicBytes.From(HMACSHA512.HashData(key.AsSpan(), data.AsSpan()));

    // The parameter floors (salt length, iteration minimum) are enforced by
    // the generated wrapper's check guards before these bodies run; the
    // Result form exists so those guards have SecurityError to reject into.
    // One residue is not covered by the floors: an iteration count above
    // int.MaxValue overflows the checked narrowing in DeriveKey and faults
    // into the wrapper's SecurityError.Unexpected channel.
    private static partial Result<string, SecurityError> Pbkdf2__Impl(string password, TrulicBytes salt, long iterations, HashAlgorithm hashAlgorithm) =>
        Result.Ok<string, SecurityError>(Convert.ToBase64String(DeriveKey(password, salt, iterations, hashAlgorithm)));

    private static partial Result<TrulicBytes, SecurityError> Pbkdf2Bytes__Impl(string password, TrulicBytes salt, long iterations, HashAlgorithm hashAlgorithm) =>
        Result.Ok<TrulicBytes, SecurityError>(TrulicBytes.From(DeriveKey(password, salt, iterations, hashAlgorithm)));

    // `iterations` is Trulic Integer (64-bit); the BCL PBKDF2 takes int. The
    // checked narrowing turns an absurd (> int.MaxValue) count into an
    // OverflowException, surfaced by the generated wrapper as
    // SecurityError.Unexpected rather than a silently-wrapped iteration count.
    private static byte[] DeriveKey(string password, TrulicBytes salt, long iterations, HashAlgorithm hashAlgorithm) =>
        Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt.AsSpan(), checked((int)iterations), HashName(hashAlgorithm), KeyLength(hashAlgorithm));

    private static partial bool VerifyPbkdf2Bytes__Impl(TrulicBytes storedHash, string password, TrulicBytes salt, long iterations, HashAlgorithm hashAlgorithm)
    {
        // Derive the canonical key length, never `storedHash.Length`: an empty
        // or truncated stored hash would otherwise make FixedTimeEquals compare
        // only that many bytes (an empty stored hash matches any password).
        var expected = DeriveKey(password, salt, iterations, hashAlgorithm);
        return CryptographicOperations.FixedTimeEquals(storedHash.AsSpan(), expected);
    }

    private static partial long Crc32__Impl(TrulicBytes data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (var b in data.AsSpan())
            crc = (crc >> 8) ^ Crc32Table[(crc ^ b) & 0xFF];
        // Trulic Integer return: the canonical unsigned CRC-32 value widened
        // to long, not reinterpreted as a negative int (#475).
        return crc ^ 0xFFFFFFFFu;
    }

    private static partial Md5Digest Md5__Impl(TrulicBytes data) =>
        (Md5Digest)TrulicBytes.From(MD5.HashData(data.AsSpan()));

    private static partial Sha1Digest Sha1__Impl(TrulicBytes data) =>
        (Sha1Digest)TrulicBytes.From(SHA1.HashData(data.AsSpan()));

    private static HashAlgorithmName HashName(HashAlgorithm algorithm) => algorithm switch
    {
        HashAlgorithm.Variants.SHA512 => HashAlgorithmName.SHA512,
        _ => HashAlgorithmName.SHA256,
    };

    private static int KeyLength(HashAlgorithm algorithm) => algorithm switch
    {
        HashAlgorithm.Variants.SHA512 => 64,
        _ => 32,
    };

    // CRC32 (IEEE 802.3) lookup table. `static readonly` over an array that is
    // initialised once and never mutated — a deterministic constant table, the
    // canonical shape the purity gate's static-field rule deliberately permits.
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
