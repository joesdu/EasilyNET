##### EasilyNET.Security

常用加密/哈希算法封装，降低使用复杂度，面向 .NET 高性能与易用性。

- 算法：AES（GCM / CBC）、RSA、SM2、SM3、SM4（GCM / CBC / ECB）、RIPEMD(128/160/256/320)
- RSA 支持 XML/Base64/PEM 互转，提供签名验签与文件 SHA256
- 国密算法与 RIPEMD 基于 BouncyCastle 实现；SM4 的 ECB/CBC 为库内实现

> 说明：本库对 .NET/BouncyCastle 做轻量封装，不提供 DES、TripleDES、RC4 等已淘汰算法。

#### 可能的编码问题

若你使用了非 UTF-8 的旧编码（如 GBK），可能需要注册 CodePages 编码提供器：

```csharp
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
```

#### 快速开始（推荐：认证加密）

```csharp
// AES-256-GCM + PBKDF2-SHA256（600,000 次迭代），密文被篡改会解密失败
var cipher = AesGcmCrypt.EncryptToBase64("hello", "pwd");
var plain = AesGcmCrypt.DecryptFromBase64(cipher, "pwd");

// 使用托管的原始密钥（批量加密时避免每次做 PBKDF2）
var key = RandomNumberGenerator.GetBytes(32);
var secret = AesGcmCrypt.EncryptWithKey("hello"u8, key);
var bytes = AesGcmCrypt.DecryptWithKey(secret, key);

// SM4-GCM
var sm4Key = Sm4GcmCrypt.GenerateKey();
var sm4Cipher = Sm4GcmCrypt.EncryptToBase64(sm4Key, "hello");
var sm4Plain = Sm4GcmCrypt.DecryptFromBase64(sm4Key, sm4Cipher);
```

#### AES

- `AesGcmCrypt`（推荐）：AES-GCM 认证加密，支持口令（PBKDF2）与原始密钥两种方式、可选关联数据（AAD）。
  密文头记录格式版本与 PBKDF2 迭代次数，后续调整迭代次数不影响已有密文。
- `AesCrypt`：CBC + PKCS7，PBKDF2-SHA256（100,000 次迭代）派生密钥，随机盐与 IV，格式 `[salt 16][iv 16][密文]`。
  **没有消息认证**：密文可被篡改而不被发现；若解密来自不可信方的数据，并且对外暴露"解密成功/失败"，存在填充预言（padding oracle）风险。
  仅建议用于兼容已有数据，新数据请使用 `AesGcmCrypt`。
- `AesCrypt` 支持 AES128/192/256（通过 `AesKeyModel`）；字符串便捷方法（`EncryptToBase64` / `EncryptToHex` 等）固定使用 AES-256。

```csharp
var cipher = AesCrypt.EncryptToBase64("hello", "pwd");
var plain = AesCrypt.DecryptFromBase64(cipher, "pwd");
var cipher128 = AesCrypt.Encrypt("hello"u8, "pwd", AesKeyModel.AES128);
```

#### RSA

- 生成密钥：`RsaCrypt.GenerateKey(ERsaKeyLength)`
- 加解密：默认 `OaepSHA256`（推荐）
- 大数据分段加解密：`Encrypt/Decrypt` 带 `out` 重载。注意各分段相互独立、没有整体完整性保护，且每段都是一次 RSA 运算，
  大数据请改用"随机 AES 密钥 + RSA 加密该密钥"的混合加密
- 签名验签：默认 `SHA256 + Pkcs1`
- 支持 XML/Base64/PEM 格式互转

```csharp
var key = RsaCrypt.GenerateKey(ERsaKeyLength.Bit2048);
RsaCrypt.Encrypt(key.PublicKey, "hello"u8.ToArray(), out var secret);
RsaCrypt.Decrypt(key.PrivateKey, secret, out var plainBytes);

var sign = RsaCrypt.Signature(key.PrivateKey, "hello"u8.ToArray());
var ok = RsaCrypt.Verification(key.PublicKey, "hello"u8.ToArray(), sign);

var pemPri = RsaCrypt.ExportPrivateKeyToPem(key.PrivateKey);
var pemPub = RsaCrypt.ExportPublicKeyToPem(key.PublicKey);
```

#### SM2

- 支持密钥生成、加解密、签名/验签
- 默认模式：C1C3C2（可选 C1C2C3）

```csharp
Sm2Crypt.GenerateKey(out var pub, out var pri);
var cipher = Sm2Crypt.Encrypt(pub, "hello"u8.ToArray());
var plain = Sm2Crypt.Decrypt(pri, cipher);
var sig = Sm2Crypt.Signature(pri, "hello"u8.ToArray());
var ok = Sm2Crypt.Verify(pub, "hello"u8.ToArray(), sig);
```

#### SM3

```csharp
var hex = Sm3Signature.HashToHex("hello", upperCase: true);
var base64 = Sm3Signature.HashToBase64("hello");
```

#### SM4

- 128-bit key / block
- 传参 `hexString=true` 表示 key/iv 为 16 进制字符串
- 推荐使用 `Sm4GcmCrypt`（认证加密）；ECB 会暴露明文模式，CBC 没有消息认证，仅用于兼容已有系统
- `Sm4Crypt.Encrypt/Decrypt` 为 CBC + 每次随机 IV（IV 附在密文前），优于下例中固定 IV 的 `EncryptCBC`

```csharp
var cipherHex = Sm4Crypt.EncryptECBToHex("701d1cc0cfbe7ee11824df718855c0c6", true, "hello");
var plain = Sm4Crypt.DecryptECBFromHex("701d1cc0cfbe7ee11824df718855c0c6", true, cipherHex);

var cipherBase64 = Sm4Crypt.EncryptCBCToBase64("701d1cc0cfbe7ee11824df718855c0c6", true, "701d1cc0cfbe7ee11824df718855c0c5", "hello");
var plain2 = Sm4Crypt.DecryptCBCFromBase64("701d1cc0cfbe7ee11824df718855c0c6", true, "701d1cc0cfbe7ee11824df718855c0c5", cipherBase64);
```

#### RIPEMD

支持 128/160/256/320 变体：`RipeMD128/160/256/320`，提供 `Hash/HashToHex/HashToBase64`。

#### 注意事项

- 新数据请优先使用 `AesGcmCrypt` / `Sm4GcmCrypt`；`AesCrypt` 与 `Sm4Crypt` 的 CBC/ECB 模式没有消息认证。
- `AesCrypt` / `AesGcmCrypt` 使用 PBKDF2 从口令派生密钥，密文格式为本库自定义，**仅能用本库解密**。
- RSA PKCS#1 v1.5 加密填充（`ERsaEncryptionPadding.Pkcs1`）仅用于兼容旧系统。
- 所有字符串 API 默认使用 UTF-8。
