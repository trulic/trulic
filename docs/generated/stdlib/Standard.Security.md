# Extern module: Standard.Security

_Implemented by: `Security.impl.cs`_

## Rationale

> Security operations require deterministic, pure implementations for
> data integrity, password handling, and legacy system interoperability.
> All randomness (salts, nonces) must be provided by the caller to
> maintain purity and testability. Each extern is bound to a pure-BCL
> implementation in Security.impl.cs and purity-checked at verify time
> (ADR-0005). Every public extern carries known-answer `verify` vectors
> (NIST/FIPS/RFC) that execute against the bundled implementation.

## Unions

### `HashAlgorithm`

Hash algorithm for password derivation functions.

- **`SHA256`**
- **`SHA512`**

## Functions

### `public extern Sha256(data: Bytes): Bytes`

Computes SHA-256 hash of the input data.
Used for data integrity, checksums, and PII masking.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **NIST known-answer vectors** _[verified]_
  - `Bytes.Empty` == Bytes.FromHex("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
  - `Bytes.FromString("abc")` == Bytes.FromHex("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")

### `public extern Sha512(data: Bytes): Bytes`

Computes SHA-512 hash of the input data.
Used for enhanced security requirements.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **NIST known-answer vectors** _[verified]_
  - `Bytes.Empty` == Bytes.FromHex("cf83e1357eefb8bdf1542850d66d8007d620e4050b5715dc83f4a921d36ce9ce47d0d13c5d85f2b0ff8318d2877eec2f63b931bd47417a81a538327af927da3e")
  - `Bytes.FromString("abc")` == Bytes.FromHex("ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")

### `public extern HmacSha256(key: Bytes, data: Bytes): Bytes`

Computes HMAC-SHA256 using the provided key and data.
Used for message authentication and API key generation.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4231 test case 1** _[verified]_
  - `(Bytes.FromHex("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), Bytes.FromString("Hi There"))` == Bytes.FromHex("b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7")

### `public extern HmacSha512(key: Bytes, data: Bytes): Bytes`

Computes HMAC-SHA512 using the provided key and data.
Used for enhanced message authentication.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4231 test case 1** _[verified]_
  - `(Bytes.FromHex("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), Bytes.FromString("Hi There"))` == Bytes.FromHex("87aa7cdea5ef619d4ff0b4241a1d6cb02379f4e2ce4ec2787ad0b30545e17cdedaa833b7d6b8a702038b274eaea3f4e4be9d914eeb61f1702e696c203a126854")

### `public extern Pbkdf2(password: String, salt: Bytes, iterations: Int32, hashAlgorithm: HashAlgorithm): String`

Derives a password hash using PBKDF2 (FIPS-compliant).
Returns the derived key as a Base64 string.
Salt must be at least 8 bytes (16 bytes recommended).
Iterations are provided by the caller for determinism.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **PBKDF2-HMAC-SHA256, 1 iteration** _[verified]_
  - `("password", Bytes.FromString("saltsalt"), 1, HashAlgorithm.SHA256)` == "O+xIxXdlOv3CQzuTp9jujq55iV7ZO/Yn6XZ0x/Rfikw="

### `public extern Pbkdf2Bytes(password: String, salt: Bytes, iterations: Int32, hashAlgorithm: HashAlgorithm): Bytes`

Derives a password hash using PBKDF2 returning raw bytes.
For applications that need the raw hash bytes for custom encoding.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **PBKDF2-HMAC-SHA256, 1 iteration** _[verified]_
  - `("password", Bytes.FromString("saltsalt"), 1, HashAlgorithm.SHA256)` == Bytes.FromHex("3bec48c577653afdc2433b93a7d8ee8eae79895ed93bf627e97674c7f45f8a4c")

### `public extern VerifyPbkdf2Bytes(storedHash: Bytes, password: String, salt: Bytes, iterations: Int32, hashAlgorithm: HashAlgorithm): Boolean`

Verifies a PBKDF2-derived key against stored bytes in constant time.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **matching hash accepts, mismatching hash rejects** _[verified]_
  - `(Bytes.FromHex("3bec48c577653afdc2433b93a7d8ee8eae79895ed93bf627e97674c7f45f8a4c"), "password", Bytes.FromString("saltsalt"), 1, HashAlgorithm.SHA256)` == true
  - `(Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000"), "password", Bytes.FromString("saltsalt"), 1, HashAlgorithm.SHA256)` == false

### `public extern Crc32(data: Bytes): Int32`

Computes CRC32 checksum for data integrity checks.
Not cryptographically secure - use for error detection only.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **canonical check value (0xCBF43926)** _[verified]_
  - `Bytes.FromString("123456789")` == -873187034

### `public extern Md5(data: Bytes): Bytes`

Computes MD5 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 1321 known-answer vectors** _[verified]_
  - `Bytes.Empty` == Bytes.FromHex("d41d8cd98f00b204e9800998ecf8427e")
  - `Bytes.FromString("abc")` == Bytes.FromHex("900150983cd24fb0d6963f7d28e17f72")

### `public extern Sha1(data: Bytes): Bytes`

Computes SHA-1 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

**Rejects:** `ExternFault`

**Verified behaviors:**

- **known-answer vectors** _[verified]_
  - `Bytes.Empty` == Bytes.FromHex("da39a3ee5e6b4b0d3255bfef95601890afd80709")
  - `Bytes.FromString("abc")` == Bytes.FromHex("a9993e364706816aba3e25717850c26c9cd0d89d")

