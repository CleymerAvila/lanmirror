using System.Net;
using System.Runtime.InteropServices;

namespace NetMonitor.Core.Discovery;

/// <summary>
/// Reads the OS ARP/neighbor table via <c>GetIpNetTable</c>. No privileges needed,
/// and it is the only unprivileged way to turn an IP into a MAC address.
/// </summary>
public static class ArpCache
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetIpNetTable(IntPtr pIpNetTable, out uint pdwSize, bool bOrder);

    [StructLayout(LayoutKind.Sequential)]
    private struct MibIpNetRow
    {
        public uint DwIndex;
        public uint DwPhysAddrLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] BPhysAddr;
        public uint DwAddr;
        public uint DwType;
    }

    private const int RowSize = 24; // 4 + 4 + 8 + 4 + 4

    /// <summary>All reachable neighbors: IP (dotted) -> MAC (lowercase colon form).</summary>
    public static IReadOnlyDictionary<string, string> Read()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var size = 0u;
        var err = GetIpNetTable(IntPtr.Zero, out size, false);
        if (err != 0 && err != 122) // ERROR_INSUFFICIENT_BUFFER
        {
            return result;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            err = GetIpNetTable(buffer, out size, false);
            if (err != 0)
            {
                return result;
            }

            var count = Marshal.ReadInt32(buffer);
            var rows = IntPtr.Add(buffer, 4);

            for (var i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibIpNetRow>(IntPtr.Add(rows, i * RowSize));

                // Type 2 = invalid; a zero MAC is not a device either.
                if (row.DwType == 2 || row.DwPhysAddrLen == 0 || row.DwPhysAddrLen > 8)
                {
                    continue;
                }

                var ipBytes = BitConverter.GetBytes(row.DwAddr);
                var ip = $"{ipBytes[0]}.{ipBytes[1]}.{ipBytes[2]}.{ipBytes[3]}";

                var macBytes = new byte[row.DwPhysAddrLen];
                Array.Copy(row.BPhysAddr, macBytes, macBytes.Length);
                if (macBytes.All(b => b == 0) || macBytes.All(b => b == 0xFF))
                {
                    continue;
                }

                var mac = string.Join(":", macBytes.Select(b => b.ToString("x2")));
                result[ip] = mac;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }
}
