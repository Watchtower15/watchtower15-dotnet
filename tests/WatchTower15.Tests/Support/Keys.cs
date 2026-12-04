using System.Text;

namespace WatchTower15.Tests.Support;

/// <summary>Valid credentials, built independently of the SDK's own check (PHP's tests/Support/Keys.php): a bitwise CRC-32, no table.</summary>
internal static class Keys
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    internal static string ApiKey(char hexSeed = 'a')
    {
        var body = new string(hexSeed, 64);
        var n = Crc32(Encoding.ASCII.GetBytes(body));
        var checksum = string.Empty;
        while (n > 0)
        {
            checksum = Alphabet[(int)(n % 62)] + checksum;
            n /= 62;
        }

        return "wt15ak_" + body + checksum.PadLeft(6, '0');
    }

    internal static string Metrics(char hex = 'b') => "wt15ms_" + new string(hex, 64);

    internal static string Logs(char hex = 'c') => "wt15ls_" + new string(hex, 64);

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
