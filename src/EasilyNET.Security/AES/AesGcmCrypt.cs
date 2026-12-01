using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.Security;

/// <summary>
///     <para xml:lang="en">
///     Authenticated AES-GCM encryption (recommended). Unlike <see cref="AesCrypt" /> (CBC without MAC), any tampering with the ciphertext is detected
///     and decryption fails, which also removes padding-oracle attacks.
///     </para>
///     <para xml:lang="zh">
///     AES-GCM 认证加密(推荐)。与 <see cref="AesCrypt" />(CBC,无消息认证)不同,密文任何篡改都会被检测出来并导致解密失败,
///     同时消除了填充预言(padding oracle)攻击面。
///     </para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">
///     Password format: <c>[version=0x01][PBKDF2 iterations, int32 BE][salt 16][nonce 12][ciphertext][tag 16]</c>. The header is authenticated
///     (used as associated data) and records the iteration count, so the default can be raised later without breaking existing ciphertexts.
///     Raw-key format: <c>[version=0x81][nonce 12][ciphertext][tag 16]</c>. Not compatible with <see cref="AesCrypt" /> ciphertexts.
///     </para>
///     <para xml:lang="zh">
///     口令格式: <c>[版本=0x01][PBKDF2 迭代次数,int32 大端][盐 16][随机数 12][密文][认证标签 16]</c>。头部参与认证(作为关联数据),
///     且记录了迭代次数,因此以后提高默认迭代次数不会影响已有密文。
///     原始密钥格式: <c>[版本=0x81][随机数 12][密文][认证标签 16]</c>。与 <see cref="AesCrypt" /> 的密文不兼容。
///     </para>
/// </remarks>
public static class AesGcmCrypt
{
    /// <summary>
    ///     <para xml:lang="en">Default PBKDF2-SHA256 iteration count (OWASP 2023 recommendation)</para>
    ///     <para xml:lang="zh">默认 PBKDF2-SHA256 迭代次数(OWASP 2023 建议值)</para>
    /// </summary>
    public const int DefaultIterations = 600_000;

    private const byte PasswordFormatVersion = 0x01;
    private const byte KeyFormatVersion = 0x81;
    private const int MinIterations = 10_000;

    // 解密时对头部中的迭代次数设上限,防止伪造的密文以超大迭代次数消耗 CPU
    private const int MaxIterations = 10_000_000;
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32;
    private const int PasswordHeaderLength = 1 + 4 + SaltLength + NonceLength;
    private const int KeyHeaderLength = 1 + NonceLength;

    /// <summary>
    ///     <para xml:lang="en">Encrypts data with a password (PBKDF2-SHA256 + AES-256-GCM)</para>
    ///     <para xml:lang="zh">使用口令加密数据(PBKDF2-SHA256 + AES-256-GCM)</para>
    /// </summary>
    /// <param name="plaintext">
    ///     <para xml:lang="en">Data to encrypt</para>
    ///     <para xml:lang="zh">要加密的数据</para>
    /// </param>
    /// <param name="password">
    ///     <para xml:lang="en">Password</para>
    ///     <para xml:lang="zh">口令</para>
    /// </param>
    /// <param name="associatedData">
    ///     <para xml:lang="en">Optional associated data that is authenticated but not encrypted; the same value must be supplied to decrypt</para>
    ///     <para xml:lang="zh">可选的关联数据(参与认证但不加密),解密时必须提供相同的值</para>
    /// </param>
    /// <param name="iterations">
    ///     <para xml:lang="en">PBKDF2 iteration count, stored in the header</para>
    ///     <para xml:lang="zh">PBKDF2 迭代次数,会写入密文头</para>
    /// </param>
    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, string password, ReadOnlySpan<byte> associatedData = default, int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, MinIterations);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(iterations, MaxIterations);
        var result = new byte[PasswordHeaderLength + plaintext.Length + TagLength];
        var header = result.AsSpan(0, PasswordHeaderLength);
        header[0] = PasswordFormatVersion;
        BinaryPrimitives.WriteInt32BigEndian(header[1..5], iterations);
        var salt = header.Slice(5, SaltLength);
        var nonce = header.Slice(5 + SaltLength, NonceLength);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
        try
        {
            Seal(key, nonce, plaintext, header, associatedData, result.AsSpan(PasswordHeaderLength, plaintext.Length), result.AsSpan(PasswordHeaderLength + plaintext.Length, TagLength));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
        return result;
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts data produced by <see cref="Encrypt(ReadOnlySpan{byte}, string, ReadOnlySpan{byte}, int)" /></para>
    ///     <para xml:lang="zh">解密由 <see cref="Encrypt(ReadOnlySpan{byte}, string, ReadOnlySpan{byte}, int)" /> 生成的数据</para>
    /// </summary>
    /// <param name="data">
    ///     <para xml:lang="en">Encrypted data</para>
    ///     <para xml:lang="zh">加密数据</para>
    /// </param>
    /// <param name="password">
    ///     <para xml:lang="en">Password</para>
    ///     <para xml:lang="zh">口令</para>
    /// </param>
    /// <param name="associatedData">
    ///     <para xml:lang="en">Associated data used at encryption time</para>
    ///     <para xml:lang="zh">加密时使用的关联数据</para>
    /// </param>
    /// <exception cref="CryptographicException">
    ///     <para xml:lang="en">Wrong password, wrong associated data, or the data was tampered with / is malformed</para>
    ///     <para xml:lang="zh">口令错误、关联数据不一致,或数据被篡改 / 格式错误</para>
    /// </exception>
    public static byte[] Decrypt(ReadOnlySpan<byte> data, string password, ReadOnlySpan<byte> associatedData = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (data.Length < PasswordHeaderLength + TagLength || data[0] != PasswordFormatVersion)
        {
            throw new CryptographicException("Invalid AES-GCM payload: unknown format or truncated data.");
        }
        var header = data[..PasswordHeaderLength];
        var iterations = BinaryPrimitives.ReadInt32BigEndian(header[1..5]);
        if (iterations is < MinIterations or > MaxIterations)
        {
            throw new CryptographicException("Invalid AES-GCM payload: iteration count out of range.");
        }
        var key = Rfc2898DeriveBytes.Pbkdf2(password, header.Slice(5, SaltLength), iterations, HashAlgorithmName.SHA256, KeyLength);
        try
        {
            var cipherLength = data.Length - PasswordHeaderLength - TagLength;
            return Open(key, header.Slice(5 + SaltLength, NonceLength), data.Slice(PasswordHeaderLength, cipherLength), data[^TagLength..], header, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Encrypts data with a raw 128/192/256-bit key (no key derivation; use for bulk encryption with a managed key)</para>
    ///     <para xml:lang="zh">使用 128/192/256 位原始密钥加密(不做密钥派生,适合使用托管密钥的批量加密)</para>
    /// </summary>
    /// <param name="plaintext">
    ///     <para xml:lang="en">Data to encrypt</para>
    ///     <para xml:lang="zh">要加密的数据</para>
    /// </param>
    /// <param name="key">
    ///     <para xml:lang="en">16, 24 or 32 byte key</para>
    ///     <para xml:lang="zh">16、24 或 32 字节的密钥</para>
    /// </param>
    /// <param name="associatedData">
    ///     <para xml:lang="en">Optional associated data</para>
    ///     <para xml:lang="zh">可选的关联数据</para>
    /// </param>
    public static byte[] EncryptWithKey(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, ReadOnlySpan<byte> associatedData = default)
    {
        ValidateKey(key);
        var result = new byte[KeyHeaderLength + plaintext.Length + TagLength];
        var header = result.AsSpan(0, KeyHeaderLength);
        header[0] = KeyFormatVersion;
        var nonce = header[1..];
        RandomNumberGenerator.Fill(nonce);
        Seal(key, nonce, plaintext, header, associatedData, result.AsSpan(KeyHeaderLength, plaintext.Length), result.AsSpan(KeyHeaderLength + plaintext.Length, TagLength));
        return result;
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts data produced by <see cref="EncryptWithKey" /></para>
    ///     <para xml:lang="zh">解密由 <see cref="EncryptWithKey" /> 生成的数据</para>
    /// </summary>
    /// <param name="data">
    ///     <para xml:lang="en">Encrypted data</para>
    ///     <para xml:lang="zh">加密数据</para>
    /// </param>
    /// <param name="key">
    ///     <para xml:lang="en">16, 24 or 32 byte key</para>
    ///     <para xml:lang="zh">16、24 或 32 字节的密钥</para>
    /// </param>
    /// <param name="associatedData">
    ///     <para xml:lang="en">Associated data used at encryption time</para>
    ///     <para xml:lang="zh">加密时使用的关联数据</para>
    /// </param>
    /// <exception cref="CryptographicException">
    ///     <para xml:lang="en">Wrong key, wrong associated data, or the data was tampered with / is malformed</para>
    ///     <para xml:lang="zh">密钥错误、关联数据不一致,或数据被篡改 / 格式错误</para>
    /// </exception>
    public static byte[] DecryptWithKey(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key, ReadOnlySpan<byte> associatedData = default)
    {
        ValidateKey(key);
        if (data.Length < KeyHeaderLength + TagLength || data[0] != KeyFormatVersion)
        {
            throw new CryptographicException("Invalid AES-GCM payload: unknown format or truncated data.");
        }
        var header = data[..KeyHeaderLength];
        var cipherLength = data.Length - KeyHeaderLength - TagLength;
        return Open(key, header[1..], data.Slice(KeyHeaderLength, cipherLength), data[^TagLength..], header, associatedData);
    }

    /// <summary>
    ///     <para xml:lang="en">Encrypts a UTF-8 string with a password and returns Base64</para>
    ///     <para xml:lang="zh">使用口令加密 UTF-8 字符串并返回 Base64</para>
    /// </summary>
    /// <param name="content">
    ///     <para xml:lang="en">Plain text</para>
    ///     <para xml:lang="zh">明文</para>
    /// </param>
    /// <param name="password">
    ///     <para xml:lang="en">Password</para>
    ///     <para xml:lang="zh">口令</para>
    /// </param>
    public static string EncryptToBase64(string content, string password)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Convert.ToBase64String(Encrypt(Encoding.UTF8.GetBytes(content), password));
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts Base64 produced by <see cref="EncryptToBase64" /></para>
    ///     <para xml:lang="zh">解密由 <see cref="EncryptToBase64" /> 生成的 Base64</para>
    /// </summary>
    /// <param name="base64Content">
    ///     <para xml:lang="en">Base64 encrypted data</para>
    ///     <para xml:lang="zh">Base64 加密数据</para>
    /// </param>
    /// <param name="password">
    ///     <para xml:lang="en">Password</para>
    ///     <para xml:lang="zh">口令</para>
    /// </param>
    public static string DecryptFromBase64(string base64Content, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(base64Content);
        return Encoding.UTF8.GetString(Decrypt(Convert.FromBase64String(base64Content), password));
    }

    private static void ValidateKey(ReadOnlySpan<byte> key)
    {
        if (key.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException("AES key must be 16, 24 or 32 bytes.", nameof(key));
        }
    }

    // 关联数据 = 密文头 || 调用方关联数据: 头部(版本、迭代次数、盐、随机数)被篡改同样会导致认证失败
    private static byte[] BuildAad(ReadOnlySpan<byte> header, ReadOnlySpan<byte> associatedData)
    {
        var aad = new byte[header.Length + associatedData.Length];
        header.CopyTo(aad);
        associatedData.CopyTo(aad.AsSpan(header.Length));
        return aad;
    }

    private static void Seal(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> header, ReadOnlySpan<byte> associatedData, Span<byte> ciphertext, Span<byte> tag)
    {
        using var aes = new AesGcm(key, TagLength);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, BuildAad(header, associatedData));
    }

    private static byte[] Open(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> header, ReadOnlySpan<byte> associatedData)
    {
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, BuildAad(header, associatedData));
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            // 统一错误信息,不区分"口令错误"与"数据被篡改"
            throw new CryptographicException("Decryption failed: wrong key/password or the data has been tampered with.", ex);
        }
    }
}
