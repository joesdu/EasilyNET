# EASILYNET.SECURITY - CRYPTO ALGORITHMS

## OVERVIEW

Cryptographic algorithms: AES (GCM/CBC), SM2/SM3/SM4 (GCM/CBC/ECB), RSA, RIPEMD. This package depends on
`BouncyCastle.Cryptography` 2.7.0-beta.98 for RSA, SM2, SM3, and RIPEMD related implementations.

## STRUCTURE

```
EasilyNET.Security/
├── AES/           # AesGcmCrypt (AES-GCM, recommended), AesCrypt (CBC + PKCS7, AES128/192/256)
├── SM2/           # Chinese SM2 elliptic curve (C1C3C2 default)
├── SM3/           # Chinese SM3 hash
├── SM4/           # Sm4GcmCrypt (SM4-GCM via BouncyCastle, recommended), Sm4Crypt (ECB/CBC)
├── RSA/           # RSA encryption/signing (OaepSHA256, XML/Base64/PEM interop)
├── RIPEMD/        # RIPEMD128/160/256/320
```

## WHERE TO LOOK

| Task             | Location                                                                     |
|------------------|------------------------------------------------------------------------------|
| AES encryption   | `AES/AesGcmCrypt.cs` (recommended), `AES/AesCrypt.cs` (CBC, legacy data)    |
| SM2 sign/encrypt | `SM2/Sm2Crypt.cs`                                                            |
| SM3 hash         | `SM3/Sm3Signature.cs`                                                        |
| SM4 encryption   | `SM4/Sm4Crypt.cs` (600 lines — many overloads, not complex)                  |
| RSA operations   | `RSA/RsaCrypt.cs` (key gen, encrypt/decrypt, sign/verify, format conversion) |
| RIPEMD hashing   | `RIPEMD/RipeMD128.cs` through `RipeMD320.cs`                                 |

## CONVENTIONS

- All APIs are synchronous (crypto operations are CPU-bound)
- Use `Span<byte>` for buffers to minimize allocations
- Key generation uses secure random (`RandomNumberGenerator`)
- AES derives keys from passwords with PBKDF2-SHA256 — ciphertext formats are library-specific
- New code should use `AesGcmCrypt` / `Sm4GcmCrypt` (authenticated); `AesCrypt` and `Sm4Crypt` CBC/ECB are kept for existing data
- String APIs default to UTF-8 encoding

## ANTI-PATTERNS

- Hardcoding keys/secrets in source
- Not using authenticated encryption (GCM for AES)
- Expecting AES ciphertext to be interoperable with other libraries (custom header + PBKDF2)
