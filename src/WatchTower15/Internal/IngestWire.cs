using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WatchTower15.Internal;

/// <summary>The bytes of an ingest push (D16): items encoded with non-ASCII left as it is, SHA-256 in lower-case hex, the call's nonce and gzip.</summary>
internal static class IngestWire
{
    /// <summary>PHP's <c>JSON_UNESCAPED_UNICODE</c>: a byte is counted as it is sent.</summary>
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One JSON value written by <paramref name="write"/>, as UTF-8.</summary>
    internal static byte[] Encode(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            write(writer);
        }

        return stream.ToArray();
    }

    /// <summary>SHA-256 of <paramref name="bytes"/>, lower-case hex.</summary>
    internal static string Sha256Hex(byte[] bytes)
    {
#if NET
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
#else
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(bytes));
#endif
    }

    /// <summary>SHA-256 of a text's UTF-8 bytes, lower-case hex.</summary>
    internal static string Sha256Hex(string text) => Sha256Hex(Encoding.UTF8.GetBytes(text));

    /// <summary><paramref name="count"/> random bytes from the system's cryptographic source, lower-case hex.</summary>
    internal static string RandomHex(int count)
    {
#if NET
        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(count));
#else
        var bytes = new byte[count];
        using (var random = RandomNumberGenerator.Create())
        {
            random.GetBytes(bytes);
        }

        return Hex(bytes);
#endif
    }

    /// <summary>A body gzipped (sent with no <c>Content-Encoding</c>: ingest reads the gzip magic bytes, SDK 02 D16).</summary>
    internal static byte[] Gzip(byte[] body)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(body, 0, body.Length);
        }

        return output.ToArray();
    }

#if !NET
    private static string Hex(byte[] bytes)
    {
        const string Digits = "0123456789abcdef";
        var text = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            text.Append(Digits[b >> 4]).Append(Digits[b & 0xF]);
        }

        return text.ToString();
    }
#endif
}
