# Extern module: Standard.Security

_Implemented by: `Security.impl.cs`_

## Rationale

> Security operations require deterministic, pure implementations for
> data integrity, password handling, and legacy system interoperability.
> All randomness (salts, nonces) must be provided by the caller to
> maintain purity and testability. Each extern is bound to a pure-BCL
> implementation in Security.impl.cs and purity-checked at verify time
> (ADR-0005).

## Unions

### `HashAlgorithm`

Hash algorithm for password derivation functions.

- **`SHA256`**
- **`SHA512`**

## Functions

### `public extern Sha256(data: Bytes): Bytes`

Computes SHA-256 hash of the input data.
Used for data integrity, checksums, and PII masking.

### `public extern Sha512(data: Bytes): Bytes`

Computes SHA-512 hash of the input data.
Used for enhanced security requirements.

### `public extern HmacSha256(key: Bytes, data: Bytes): Bytes`

Computes HMAC-SHA256 using the provided key and data.
Used for message authentication and API key generation.

### `public extern HmacSha512(key: Bytes, data: Bytes): Bytes`

Computes HMAC-SHA512 using the provided key and data.
Used for enhanced message authentication.

### `public extern Pbkdf2(password: String, salt: Bytes, iterations: Integer, hashAlgorithm: HashAlgorithm): String`

Derives a password hash using PBKDF2 (FIPS-compliant).
Returns the derived key as a Base64 string.
Salt must be at least 8 bytes (16 bytes recommended).
Iterations are provided by the caller for determinism.

### `public extern Pbkdf2Bytes(password: String, salt: Bytes, iterations: Integer, hashAlgorithm: HashAlgorithm): Bytes`

Derives a password hash using PBKDF2 returning raw bytes.
For applications that need the raw hash bytes for custom encoding.

### `public extern VerifyPbkdf2Bytes(storedHash: Bytes, password: String, salt: Bytes, iterations: Integer, hashAlgorithm: HashAlgorithm): Boolean`

Verifies a PBKDF2-derived key against stored bytes in constant time.

### `public extern Crc32(data: Bytes): Integer`

Computes CRC32 checksum for data integrity checks.
Not cryptographically secure - use for error detection only.

### `public extern Md5(data: Bytes): Bytes`

Computes MD5 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

### `public extern Sha1(data: Bytes): Bytes`

Computes SHA-1 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

