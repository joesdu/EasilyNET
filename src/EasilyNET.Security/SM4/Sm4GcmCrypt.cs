using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

// ReSharper disable UnusedMember.Global
// ReSharper disable UnusedType.Global

namespace EasilyNET.Security;

/// <summary>
///     <para xml:lang="en">
///     Authenticated SM4-GCM encryption (recommended). Unlike the ECB/CBC methods of <see cref="Sm4Crypt" />, any tampering with the ciphertext is
///     detected and decryption fails.
///     </para>
///     <para xml:lang="zh">SM4-GCM 认证加密(推荐)。与 <see cref="Sm4Crypt" /> 的 ECB/CBC 方法不同,密文任何篡改都会被检测出来并导致解密失败。</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">Format: <c>[nonce 12][ciphertext][tag 16]</c>; a random nonce is generated per call. Key: 16 raw bytes.</para>
///     <para xml:lang="zh">格式: <c>[随机数 12][密文][认证标签 16]</c>,每次调用生成随机数。密钥: 16 字节原始密钥。</para>
/// </remarks>
public static class Sm4GcmCrypt
{
    private const int KeyLength = 16;
    private const int NonceLength = 12;
    private const int TagBits = 128;
    private const int TagLength = TagBits / 8;

    /// <summary>
    ///     <para xml:lang="en">Generates a random 16-byte SM4 key</para>
    ///     <para xml:lang="zh">生成随机的 16 字节 SM4 密钥</para>
    /// </summary>
    public static byte[] GenerateKey() => RandomNumberGenerator.GetBytes(KeyLength);

    /// <summary>
    ///     <para xml:lang="en">Encrypts data with SM4-GCM</para>
    ///     <para xml:lang="zh">使用 SM4-GCM 加密数据</para>
    /// </summary>
    /// <param name="key">
    ///     <para xml:lang="en">16 byte key</para>
    ///     <para xml:lang="zh">16 字节密钥</para>
    /// </param>
    /// <param name="plaintext">
    ///     <para xml:lang="en">Data to encrypt</para>
    ///     <para xml:lang="zh">要加密的数据</para>
    /// </param>
    /// <param name="associatedData">
    ///     <para xml:lang="en">Optional associated data (authenticated, not encrypted)</para>
    ///     <para xml:lang="zh">可选的关联数据(参与认证但不加密)</para>
    /// </param>
    public static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData = default)
    {
        ValidateKey(key);
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var cipher = CreateCipher(true, key, nonce, associatedData);
        var result = new byte[NonceLength + cipher.GetOutputSize(plaintext.Length)];
        nonce.CopyTo(result, 0);
        var written = cipher.ProcessBytes(plaintext, result.AsSpan(NonceLength));
        written += cipher.DoFinal(result.AsSpan(NonceLength + written));
        return written + NonceLength == result.Length ? result : result[..(NonceLength + written)];
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts data produced by <see cref="Encrypt" /></para>
    ///     <para xml:lang="zh">解密由 <see cref="Encrypt" /> 生成的数据</para>
    /// </summary>
    /// <param name="key">
    ///     <para xml:lang="en">16 byte key</para>
    ///     <para xml:lang="zh">16 字节密钥</para>
    /// </param>
    /// <param name="data">
    ///     <para xml:lang="en">Encrypted data</para>
    ///     <para xml:lang="zh">加密数据</para>
    /// </param>
    /// <param name="associatedData">
    ///     <para xml:lang="en">Associated data used at encryption time</para>
    ///     <para xml:lang="zh">加密时使用的关联数据</para>
    /// </param>
    /// <exception cref="CryptographicException">
    ///     <para xml:lang="en">Wrong key, wrong associated data, or the data was tampered with / is malformed</para>
    ///     <para xml:lang="zh">密钥错误、关联数据不一致,或数据被篡改 / 格式错误</para>
    /// </exception>
    public static byte[] Decrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, ReadOnlySpan<byte> associatedData = default)
    {
        ValidateKey(key);
        if (data.Length < NonceLength + TagLength)
        {
            throw new CryptographicException("Invalid SM4-GCM payload: truncated data.");
        }
        var cipher = CreateCipher(false, key, data[..NonceLength].ToArray(), associatedData);
        var input = data[NonceLength..];
        var output = new byte[cipher.GetOutputSize(input.Length)];
        try
        {
            var written = cipher.ProcessBytes(input, output);
            written += cipher.DoFinal(output.AsSpan(written));
            return written == output.Length ? output : output[..written];
        }
        catch (InvalidCipherTextException ex)
        {
            CryptographicOperations.ZeroMemory(output);
            throw new CryptographicException("Decryption failed: wrong key or the data has been tampered with.", ex);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Encrypts a UTF-8 string and returns Base64</para>
    ///     <para xml:lang="zh">加密 UTF-8 字符串并返回 Base64</para>
    /// </summary>
    /// <param name="key">
    ///     <para xml:lang="en">16 byte key</para>
    ///     <para xml:lang="zh">16 字节密钥</para>
    /// </param>
    /// <param name="plainText">
    ///     <para xml:lang="en">Plain text</para>
    ///     <para xml:lang="zh">明文</para>
    /// </param>
    public static string EncryptToBase64(ReadOnlySpan<byte> key, string plainText)
    {
        ArgumentNullException.ThrowIfNull(plainText);
        return Convert.ToBase64String(Encrypt(key, Encoding.UTF8.GetBytes(plainText)));
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts Base64 produced by <see cref="EncryptToBase64" /></para>
    ///     <para xml:lang="zh">解密由 <see cref="EncryptToBase64" /> 生成的 Base64</para>
    /// </summary>
    /// <param name="key">
    ///     <para xml:lang="en">16 byte key</para>
    ///     <para xml:lang="zh">16 字节密钥</para>
    /// </param>
    /// <param name="cipherBase64">
    ///     <para xml:lang="en">Base64 encrypted data</para>
    ///     <para xml:lang="zh">Base64 加密数据</para>
    /// </param>
    public static string DecryptFromBase64(ReadOnlySpan<byte> key, string cipherBase64)
    {
        ArgumentException.ThrowIfNullOrEmpty(cipherBase64);
        return Encoding.UTF8.GetString(Decrypt(key, Convert.FromBase64String(cipherBase64)));
    }

    private static void ValidateKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeyLength)
        {
            throw new ArgumentException("SM4 key must be 16 bytes.", nameof(key));
        }
    }

    private static GcmBlockCipher CreateCipher(bool forEncryption, ReadOnlySpan<byte> key, byte[] nonce, ReadOnlySpan<byte> associatedData)
    {
        var cipher = new GcmBlockCipher(new SM4Engine());
        cipher.Init(forEncryption, new AeadParameters(new KeyParameter(key), TagBits, nonce, associatedData.IsEmpty ? null : associatedData.ToArray()));
        return cipher;
    }
}
