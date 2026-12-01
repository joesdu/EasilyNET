using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

// ReSharper disable UnusedMember.Global

// ReSharper disable UnusedType.Global
// ReSharper disable MemberCanBePrivate.Global

namespace EasilyNET.Security;

/// <summary>
///     <para xml:lang="en">AES encryption/decryption with PBKDF2 key derivation and salt support</para>
///     <para xml:lang="zh">支持 PBKDF2 密钥派生和盐值的 AES 加密/解密</para>
/// </summary>
public static class AesCrypt
{
    // PBKDF2 参数
    private const int SaltLength = 16; // 128-bit salt
    private const int IvLength = 16;   // 128-bit IV

    // 密钥长度映射
    private static int GetKeyLength(AesKeyModel model) =>
        model switch
        {
            AesKeyModel.AES128 => 16,
            AesKeyModel.AES192 => 24,
            _                  => 32
        };

    // AES block size = 16 bytes, PKCS7 padding ensures output is block-aligned
    // Using bit-shift: ((n / 16) + 1) * 16 = ((n >> 4) + 1) << 4
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCipherTextLength(int dataLength) => ((dataLength >> 4) + 1) << 4;

    #region 验证方法

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ValidateInput(ReadOnlySpan<byte> data, string password)
    {
        if (data.IsEmpty)
        {
            throw new ArgumentException("Data cannot be empty.", nameof(data));
        }
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentNullException(nameof(password), "Password cannot be null or empty.");
        }
    }

    #endregion

    #region 基础字节加密

    /// <summary>
    ///     <para xml:lang="en">Encrypts data using AES with PBKDF2 key derivation (includes salt and IV)</para>
    ///     <para xml:lang="zh">使用 AES 加密数据，使用 PBKDF2 密钥派生（包含盐值和 IV）</para>
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> data, string password, AesKeyModel model = AesKeyModel.AES256)
    {
        ValidateInput(data, password);
        var keyLength = GetKeyLength(model);
        var salt = CryptographicUtilities.GenerateSalt();
        var iv = CryptographicUtilities.GenerateIV();
        var key = CryptographicUtilities.DeriveKey(password, salt, keyLength);
        var cipherTextLength = GetCipherTextLength(data.Length);
        var poolBuffer = ArrayPool<byte>.Shared.Rent(SaltLength + IvLength + cipherTextLength);
        try
        {
            // 将 salt 和 IV 写入池化缓冲区的开头
            salt.CopyTo(poolBuffer, 0);
            iv.CopyTo(poolBuffer, SaltLength);

            // 使用 MemoryStream 直接包装池化缓冲区切片（从 IV 之后开始），避免 ms.ToArray() 额外分配
            using var ms = new MemoryStream(poolBuffer, SaltLength + IvLength, cipherTextLength);
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write);
            cs.Write(data);
            cs.FlushFinalBlock();
            // ms.Length 现在是加密数据长度（不含 salt+IV 前缀）

            // 组合输出：[salt][iv][encryptedData]
            var result = new byte[SaltLength + IvLength + ms.Length];
            Buffer.BlockCopy(poolBuffer, 0, result, 0, SaltLength + IvLength + (int)ms.Length);
            return result;
        }
        finally
        {
            CryptographicUtilities.SecureClear(key);
            ArrayPool<byte>.Shared.Return(poolBuffer, true);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts data using AES with PBKDF2 key derivation</para>
    ///     <para xml:lang="zh">使用 AES 解密数据，使用 PBKDF2 密钥派生</para>
    /// </summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> encryptedData,
        string password,
        AesKeyModel model = AesKeyModel.AES256)
    {
        ValidateInput(encryptedData, password);
        if (encryptedData.Length < SaltLength + IvLength + 16) // 最小长度检查
        {
            throw new CryptographicException("Invalid encrypted data format: data is too short.");
        }
        var keyLength = GetKeyLength(model);
        var salt = encryptedData[..SaltLength].ToArray();
        var iv = encryptedData[SaltLength..(SaltLength + IvLength)].ToArray();
        var cipherData = encryptedData[(SaltLength + IvLength)..];
        var key = CryptographicUtilities.DeriveKey(password, salt, keyLength);
        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            var decryptor = aes.CreateDecryptor();
            using var ms = new MemoryStream();
            using (var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Write))
            {
                cs.Write(cipherData);
                cs.FlushFinalBlock();
            }
            return ms.ToArray();
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Decryption failed. Check password and data integrity.", ex);
        }
        finally
        {
            CryptographicUtilities.SecureClear(key);
        }
    }

    #endregion

    #region 外部密钥 (Raw Key) API

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ValidateKey(ReadOnlySpan<byte> key)
    {
        if (key.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException("AES key must be 16, 24, or 32 bytes (AES-128/192/256).", nameof(key));
        }
    }

    /// <summary>
    ///     <para xml:lang="en">
    ///     Encrypts data with a caller-supplied raw AES key (16/24/32 bytes), for deterministic/interop scenarios
    ///     where the key is managed externally rather than derived from a password. A fresh random IV is generated
    ///     per call and prefixed to the output: the format is <c>[iv(16)][ciphertext]</c> (no salt). Decrypt with
    ///     <see cref="DecryptWithKey" /> — this format is NOT interchangeable with the password-based
    ///     <see cref="Encrypt" />/<see cref="Decrypt" /> (which use <c>[salt][iv][ciphertext]</c>).
    ///     </para>
    ///     <para xml:lang="zh">
    ///     使用调用方提供的原始 AES 密钥(16/24/32 字节)加密,适用于密钥由外部管理(非口令派生)的确定性/互操作场景。
    ///     每次调用生成随机 IV 并前置,格式为 <c>[iv(16)][密文]</c>(不含盐)。请用 <see cref="DecryptWithKey" /> 解密;
    ///     该格式与基于口令的 <see cref="Encrypt" />/<see cref="Decrypt" />(<c>[盐][iv][密文]</c>)不通用。
    ///     </para>
    /// </summary>
    public static byte[] EncryptWithKey(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        if (data.IsEmpty)
        {
            throw new ArgumentException("Data cannot be empty.", nameof(data));
        }
        ValidateKey(key);
        var iv = CryptographicUtilities.GenerateIV();
        var keyArr = key.ToArray();
        try
        {
            using var aes = Aes.Create();
            aes.Key = keyArr;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var ms = new MemoryStream();
            ms.Write(iv);
            using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
            {
                cs.Write(data);
                cs.FlushFinalBlock();
            }
            return ms.ToArray();
        }
        finally
        {
            CryptographicUtilities.SecureClear(keyArr);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">
    ///     Decrypts data produced by <see cref="EncryptWithKey" /> using the caller-supplied raw AES key. Expects the
    ///     <c>[iv(16)][ciphertext]</c> format.
    ///     </para>
    ///     <para xml:lang="zh">
    ///     使用调用方提供的原始 AES 密钥解密 <see cref="EncryptWithKey" /> 生成的数据,期望 <c>[iv(16)][密文]</c> 格式。
    ///     </para>
    /// </summary>
    public static byte[] DecryptWithKey(ReadOnlySpan<byte> encryptedData, ReadOnlySpan<byte> key)
    {
        ValidateKey(key);
        if (encryptedData.Length < IvLength + 16)
        {
            throw new CryptographicException("Invalid encrypted data format: data is too short.");
        }
        var iv = encryptedData[..IvLength].ToArray();
        var cipherData = encryptedData[IvLength..];
        var keyArr = key.ToArray();
        try
        {
            using var aes = Aes.Create();
            aes.Key = keyArr;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var ms = new MemoryStream();
            using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
            {
                cs.Write(cipherData);
                cs.FlushFinalBlock();
            }
            return ms.ToArray();
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Decryption failed. Check key and data integrity.", ex);
        }
        finally
        {
            CryptographicUtilities.SecureClear(keyArr);
        }
    }

    #endregion

    #region 字符串加密 (Base64/Hex)

    /// <summary>
    ///     <para xml:lang="en">Encrypts string to Base64 using AES-256</para>
    ///     <para xml:lang="zh">将字符串加密为 Base64，使用 AES-256</para>
    /// </summary>
    public static string EncryptToBase64(string content, string password)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }
        var data = Encoding.UTF8.GetBytes(content);
        var encrypted = Encrypt(data, password);
        return Convert.ToBase64String(encrypted);
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts Base64 string using AES-256</para>
    ///     <para xml:lang="zh">从 Base64 解密字符串，使用 AES-256</para>
    /// </summary>
    public static string DecryptFromBase64(string base64Content, string password)
    {
        if (string.IsNullOrEmpty(base64Content))
        {
            return string.Empty;
        }
        var encryptedData = Convert.FromBase64String(base64Content);
        var decrypted = Decrypt(encryptedData, password);
        return Encoding.UTF8.GetString(decrypted);
    }

    /// <summary>
    ///     <para xml:lang="en">Encrypts string to Hex using AES-256</para>
    ///     <para xml:lang="zh">将字符串加密为十六进制，使用 AES-256</para>
    /// </summary>
    public static string EncryptToHex(string content, string password)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }
        var data = Encoding.UTF8.GetBytes(content);
        var encrypted = Encrypt(data, password);
        return CryptographicUtilities.ToHexStringOptimized(encrypted);
    }

    /// <summary>
    ///     <para xml:lang="en">Decrypts Hex string using AES-256</para>
    ///     <para xml:lang="zh">从十六进制解密字符串，使用 AES-256</para>
    /// </summary>
    public static string DecryptFromHex(string hexContent, string password)
    {
        if (string.IsNullOrEmpty(hexContent))
        {
            return string.Empty;
        }
        var encryptedData = CryptographicUtilities.FromHexStringOptimized(hexContent);
        var decrypted = Decrypt(encryptedData, password);
        return Encoding.UTF8.GetString(decrypted);
    }

    #endregion

    #region 异步 API

    /// <summary>
    ///     <para xml:lang="en">Asynchronously encrypts stream data</para>
    ///     <para xml:lang="zh">异步加密流数据</para>
    /// </summary>
    public static async Task EncryptAsync(
        Stream input,
        Stream output,
        string password,
        AesKeyModel model = AesKeyModel.AES256,
        CancellationToken cancellationToken = default)
    {
        if (input == null || output == null)
        {
            throw new ArgumentNullException(input == null ? nameof(input) : nameof(output), "Input and output streams cannot be null.");
        }
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentNullException(nameof(password), "Password cannot be null or empty.");
        }
        var keyLength = GetKeyLength(model);
        var salt = CryptographicUtilities.GenerateSalt();
        var iv = CryptographicUtilities.GenerateIV();
        var key = CryptographicUtilities.DeriveKey(password, salt, keyLength);
        try
        {
            // 写入 salt 和 IV
            await output.WriteAsync(salt, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(iv, cancellationToken).ConfigureAwait(false);
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var encryptor = aes.CreateEncryptor();
            // leaveOpen: 调用方传入的流由调用方负责释放
            var cs = new CryptoStream(output, encryptor, CryptoStreamMode.Write, true);
            await using (cs.ConfigureAwait(false))
            {
                await input.CopyToAsync(cs, cancellationToken).ConfigureAwait(false);
                await cs.FlushFinalBlockAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            CryptographicUtilities.SecureClear(key);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Asynchronously decrypts stream data</para>
    ///     <para xml:lang="zh">异步解密流数据</para>
    /// </summary>
    public static async Task DecryptAsync(
        Stream input,
        Stream output,
        string password,
        AesKeyModel model = AesKeyModel.AES256,
        CancellationToken cancellationToken = default)
    {
        if (input == null || output == null)
        {
            throw new ArgumentNullException(input == null ? nameof(input) : nameof(output), "Input and output streams cannot be null.");
        }
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentNullException(nameof(password), "Password cannot be null or empty.");
        }
        var keyLength = GetKeyLength(model);

        // 读取 salt 和 IV
        var salt = new byte[SaltLength];
        var iv = new byte[IvLength];
        // ReadAsync 允许返回少于请求的字节数(网络流/管道等),必须循环读满
        if (await input.ReadAtLeastAsync(salt, SaltLength, false, cancellationToken).ConfigureAwait(false) != SaltLength)
        {
            throw new CryptographicException("Failed to read salt from input stream: stream is too short.");
        }
        if (await input.ReadAtLeastAsync(iv, IvLength, false, cancellationToken).ConfigureAwait(false) != IvLength)
        {
            throw new CryptographicException("Failed to read IV from input stream: stream is too short.");
        }
        var key = CryptographicUtilities.DeriveKey(password, salt, keyLength);
        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var decryptor = aes.CreateDecryptor();
            // leaveOpen: 调用方传入的流由调用方负责释放
            var cs = new CryptoStream(input, decryptor, CryptoStreamMode.Read, true);
            await using (cs.ConfigureAwait(false))
            {
                await cs.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Decryption failed. Check password and data integrity.", ex);
        }
        finally
        {
            CryptographicUtilities.SecureClear(key);
        }
    }

    #endregion
}