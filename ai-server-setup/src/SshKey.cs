using System.Security.Cryptography;
using System.Text;

namespace AiServerSetup;

/// <summary>
/// The SSH key Cove uses to log in to rented machines. Made once and kept in the extension's data
/// folder; only the public half is ever sent anywhere (to vast.ai, which puts it on the machine).
/// </summary>
public sealed class SshKey
{
    public required string PrivateKeyPem { get; init; }
    public required string PublicKey { get; init; }

    public static SshKey LoadOrCreate(string directory)
    {
        Directory.CreateDirectory(directory);
        var privatePath = Path.Combine(directory, "id_rsa");
        var publicPath = privatePath + ".pub";
        if (File.Exists(privatePath) && File.Exists(publicPath))
        {
            return new SshKey
            {
                PrivateKeyPem = File.ReadAllText(privatePath),
                PublicKey = File.ReadAllText(publicPath).Trim(),
            };
        }

        using var rsa = RSA.Create(3072);
        var pem = rsa.ExportRSAPrivateKeyPem();
        var publicKey = ToOpenSshPublicKey(rsa.ExportParameters(false), "cove-ai-server-setup");
        File.WriteAllText(privatePath, pem);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(privatePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(publicPath, publicKey + "\n");
        return new SshKey { PrivateKeyPem = pem, PublicKey = publicKey };
    }

    /// <summary>The <c>ssh-rsa AAAA… comment</c> line for an RSA public key (RFC 4253 §6.6).</summary>
    public static string ToOpenSshPublicKey(RSAParameters parameters, string comment)
    {
        using var buffer = new MemoryStream();
        WriteString(buffer, Encoding.ASCII.GetBytes("ssh-rsa"));
        WriteString(buffer, ToMpint(parameters.Exponent!));
        WriteString(buffer, ToMpint(parameters.Modulus!));
        return $"ssh-rsa {Convert.ToBase64String(buffer.ToArray())} {comment}";
    }

    private static byte[] ToMpint(byte[] unsignedBigEndian)
    {
        var start = 0;
        while (start < unsignedBigEndian.Length - 1 && unsignedBigEndian[start] == 0)
            start++;
        var trimmed = unsignedBigEndian[start..];
        return (trimmed[0] & 0x80) != 0 ? [0, .. trimmed] : trimmed;
    }

    private static void WriteString(Stream stream, byte[] data)
    {
        var length = data.Length;
        stream.Write([(byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length]);
        stream.Write(data);
    }
}
