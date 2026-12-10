using System.Security.Cryptography;

// ReSharper disable UnusedType.Global
// ReSharper disable UnusedMember.Global

namespace EasilyNET.Security;

/// <summary>
///     <para xml:lang="en">
///     RSA key conversion extension class, used to convert between XML format and Base64. For example, the encoding of C# and Java
///     is different
///     </para>
///     <para xml:lang="zh">RSAKey转化扩展类,用于将XML格式和Base64这种互转.如C#和Java的编码就不一样</para>
/// </summary>
public static class RsaKeyConverter
{
    /// <summary>
    ///     <para xml:lang="en">XML private key 👉 Base64 private key</para>
    ///     <para xml:lang="zh">XML私钥 👉 Base64私钥</para>
    /// </summary>
    /// <param name="xmlPrivate">
    ///     <para xml:lang="en">XML private key</para>
    ///     <para xml:lang="zh">XML私钥</para>
    /// </param>
    public static string ToBase64PrivateKey(string xmlPrivate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xmlPrivate);
        using var rsa = RSA.Create();
        rsa.FromXmlString(xmlPrivate);
        var pkcs8 = rsa.ExportPkcs8PrivateKey();
        try
        {
            return Convert.ToBase64String(pkcs8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">XML public key 👉 Base64 public key</para>
    ///     <para xml:lang="zh">XML公钥 👉 Base64公钥</para>
    /// </summary>
    /// <param name="xmlPublic">
    ///     <para xml:lang="en">XML public key</para>
    ///     <para xml:lang="zh">XML公钥</para>
    /// </param>
    public static string ToBase64PublicKey(string xmlPublic)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xmlPublic);
        using var rsa = RSA.Create();
        rsa.FromXmlString(xmlPublic);
        return Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
    }

    /// <summary>
    ///     <para xml:lang="en">Base64 private key 👉 XML private key</para>
    ///     <para xml:lang="zh">Base64私钥 👉 XML私钥</para>
    /// </summary>
    /// <param name="base64Private">
    ///     <para xml:lang="en">Base64 private key</para>
    ///     <para xml:lang="zh">Base64私钥</para>
    /// </param>
    public static string ToXmlPrivateKey(string base64Private)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base64Private);
        // 使用 BCL 导入 PKCS#8: 手工拼装 RSAParameters 时,若 DP/DQ/InverseQ 等分量存在前导 0 字节会被截短,
        // 导致约 1% 的合法密钥导入失败
        var pkcs8 = Convert.FromBase64String(base64Private);
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(pkcs8, out _);
            return rsa.ToXmlString(true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Base64 public key 👉 XML public key</para>
    ///     <para xml:lang="zh">Base64公钥 👉 XML公钥</para>
    /// </summary>
    /// <param name="base64Public">
    ///     <para xml:lang="en">Base64 public key</para>
    ///     <para xml:lang="zh">Base64公钥</para>
    /// </param>
    public static string ToXmlPublicKey(string base64Public)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base64Public);
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(base64Public), out _);
        return rsa.ToXmlString(false);
    }
}