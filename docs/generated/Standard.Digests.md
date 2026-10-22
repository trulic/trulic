# Module: Standard.Digests

## Rationale

> A digest and an authentication tag are byte strings of a FIXED length,
> and the length is what a caller checks by hand today. Each alias states
> it once, so a hash function's return type carries the guarantee and the
> check runs at the boundary rather than in every rule downstream.
> 
> RETURN types only. A parameter stays Bytes: an input is whatever the
> caller has, and Standard.Security already rejects a weak salt through
> SecurityError rather than through a type. The module is not extern,
> because an extern module may hold only extern declarations, error types
> and unions (ADR-0001); Standard.Security imports these.

## Types

### `Sha256Digest`

A SHA-256 hash: 32 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.length == 32` rejects `InvalidSha256Digest("A SHA-256 digest is 32 bytes")`

### `Sha512Digest`

A SHA-512 hash: 64 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.length == 64` rejects `InvalidSha512Digest("A SHA-512 digest is 64 bytes")`

### `HmacSha256Tag`

An HMAC-SHA256 authentication tag: 32 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.length == 32` rejects `InvalidHmacSha256Tag("An HMAC-SHA256 tag is 32 bytes")`

### `HmacSha512Tag`

An HMAC-SHA512 authentication tag: 64 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.length == 64` rejects `InvalidHmacSha512Tag("An HMAC-SHA512 tag is 64 bytes")`

### `Md5Digest`

An MD5 hash: 16 bytes. MD5 is broken; the alias exists for legacy
interoperability, exactly as Standard.Security.Md5 does.

**Base type:** `Bytes`

**Constraints:**

- `value.length == 16` rejects `InvalidMd5Digest("An MD5 digest is 16 bytes")`

### `Sha1Digest`

A SHA-1 hash: 20 bytes. SHA-1 is broken; the alias exists for legacy
interoperability, exactly as Standard.Security.Sha1 does.

**Base type:** `Bytes`

**Constraints:**

- `value.length == 20` rejects `InvalidSha1Digest("A SHA-1 digest is 20 bytes")`

## Trust

No trust entries.

