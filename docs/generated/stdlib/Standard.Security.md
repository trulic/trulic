# Extern module: Standard.Security

## Rationale

> Security operations require deterministic, pure implementations for 
> data integrity, password handling, and legacy system interoperability.
> All randomness (salts, nonces) must be provided by the caller to 
> maintain purity and testability.

## Unions

### `HashAlgorithm`

Hash algorithm for password derivation functions.

- **`SHA256`**
- **`SHA512`**

## Functions

### `extern Sha256(data: Bytes): Bytes`

Computes SHA-256 hash of the input data.
Used for data integrity, checksums, and PII masking.

### `extern Sha512(data: Bytes): Bytes`

Computes SHA-512 hash of the input data.
Used for enhanced security requirements.

### `extern HmacSha256(key: Bytes, data: Bytes): Bytes`

Computes HMAC-SHA256 using the provided key and data.
Used for message authentication and API key generation.

### `extern HmacSha512(key: Bytes, data: Bytes): Bytes`

Computes HMAC-SHA512 using the provided key and data.
Used for enhanced message authentication.

### `extern Argon2id(password: String, salt: Bytes, iterations: Integer, memory: Integer, parallelism: Integer): String`

Derives a password hash using Argon2id (modern default).
Returns PHC string format for storage.
Salt must be at least 8 bytes (16 bytes recommended).
Work factors are automatically clamped during test execution.

### `extern BCrypt(password: String, salt: Bytes, workFactor: Integer): String`

Derives a password hash using BCrypt (legacy support).
Returns PHC string format for storage.
Salt must be exactly 16 bytes.
Work factor is automatically clamped during test execution.

### `extern Pbkdf2(password: String, salt: Bytes, iterations: Integer, hashAlgorithm: HashAlgorithm): String`

Derives a password hash using PBKDF2 (FIPS-compliant).
Returns PHC string format for storage.
Salt must be at least 8 bytes (16 bytes recommended).
Iterations are automatically clamped during test execution.

### `extern Verify(hash: String, password: String): Boolean`

Verifies a password against a stored hash.
Supports all PHC formats (Argon2id, BCrypt, PBKDF2).

### `extern Argon2idBytes(password: String, salt: Bytes, iterations: Integer, memory: Integer, parallelism: Integer): Bytes`

Derives a password hash using Argon2id returning raw bytes.
For applications that need the raw hash bytes for custom encoding or storage formats.
Salt must be at least 8 bytes (16 bytes recommended).

### `extern BCryptBytes(password: String, salt: Bytes, workFactor: Integer): Bytes`

Derives a password hash using BCrypt returning raw bytes.
For applications that need the raw hash bytes for custom encoding or storage formats.
Salt must be exactly 16 bytes.

### `extern Pbkdf2Bytes(password: String, salt: Bytes, iterations: Integer, hashAlgorithm: HashAlgorithm): Bytes`

Derives a password hash using PBKDF2 returning raw bytes.
For applications that need the raw hash bytes for custom encoding or storage formats.
Salt must be at least 8 bytes (16 bytes recommended).

### `extern VerifyArgon2idBytes(storedHash: Bytes, password: String, salt: Bytes, iterations: Integer, memory: Integer, parallelism: Integer): Boolean`

Verifies an Argon2id password hash against stored bytes.

### `extern VerifyBCryptBytes(storedHash: Bytes, password: String, salt: Bytes, workFactor: Integer): Boolean`

Verifies a BCrypt password hash against stored bytes.

### `extern VerifyPbkdf2Bytes(storedHash: Bytes, password: String, salt: Bytes, iterations: Integer, hashAlgorithm: HashAlgorithm): Boolean`

Verifies a PBKDF2 password hash against stored bytes.

### `extern MurmurHash3(data: Bytes): Integer`

Computes MurmurHash3 (32-bit) for fast bucketing and sharding.
Not cryptographically secure - use for performance-critical scenarios.

### `extern Crc32(data: Bytes): Integer`

Computes CRC32 checksum for data integrity checks.
Not cryptographically secure - use for error detection only.

### `extern Md5(data: Bytes): Bytes`

Computes MD5 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

### `extern Sha1(data: Bytes): Bytes`

Computes SHA-1 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

