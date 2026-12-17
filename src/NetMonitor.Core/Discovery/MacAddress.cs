using System.Globalization;

namespace NetMonitor.Core.Discovery;

/// <summary>Classification helpers for MAC addresses.</summary>
public static class MacAddress
{
    /// <summary>
    /// True when the locally-administered bit is set (bit 1 of the first octet).
    /// Phones and laptops with "private" / randomized Wi-Fi addresses set this
    /// bit, so the prefix deliberately matches no IEEE OUI and the vendor
    /// lookup finds nothing. Accepts "aa:bb:..", "aa-bb-.." and bare hex.
    /// </summary>
    public static bool IsLocallyAdministered(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
        {
            return false;
        }

        var hex = new string(mac.Where(c => c is not (':' or '-' or '.' or ' ' or '\t')).ToArray());
        if (hex.Length < 2)
        {
            return false;
        }

        return byte.TryParse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var first)
            && (first & 0x02) != 0;
    }
}
