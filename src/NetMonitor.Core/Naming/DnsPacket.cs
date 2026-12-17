using System.Text;

namespace NetMonitor.Core.Naming;

/// <summary>A single resource record extracted from a DNS response.</summary>
public readonly record struct DnsAnswer(int Type, int OwnerOffset, int RdataOffset, int RdataLength);

/// <summary>
/// Minimal DNS wire-format helpers shared by the LLMNR, mDNS and NBSTAT clients.
///
/// Only what the discovery pass needs: building a query, reading a (possibly
/// compressed) name, and walking the answer section. Deliberately allocation-light
/// because these run inside a receive loop.
/// </summary>
public static class DnsPacket
{
    /// <summary>Builds a standard query: one question, no recursion desired.</summary>
    public static byte[] BuildQuery(ushort id, string name, ushort qtype, ushort qclass = 1)
    {
        var header = new byte[]
        {
            (byte)(id >> 8), (byte)(id & 0xFF),
            0x00, 0x00, // flags: standard query, recursion not desired
            0x00, 0x01, // qdcount
            0x00, 0x00, // ancount
            0x00, 0x00, // nscount
            0x00, 0x00, // arcount
        };

        var labels = EncodeName(name);
        var tail = new byte[]
        {
            (byte)(qtype >> 8), (byte)(qtype & 0xFF),
            (byte)(qclass >> 8), (byte)(qclass & 0xFF),
        };

        var query = new byte[header.Length + labels.Length + tail.Length];
        Buffer.BlockCopy(header, 0, query, 0, header.Length);
        Buffer.BlockCopy(labels, 0, query, header.Length, labels.Length);
        Buffer.BlockCopy(tail, 0, query, header.Length + labels.Length, tail.Length);
        return query;
    }

    /// <summary>Encodes a dotted name as length-prefixed labels with a root terminator.</summary>
    public static byte[] EncodeName(string name)
    {
        var buffer = new List<byte>(name.Length + 2);
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            buffer.Add((byte)bytes.Length);
            buffer.AddRange(bytes);
        }

        buffer.Add(0);
        return buffer.ToArray();
    }

    /// <summary>
    /// Reads a possibly-compressed DNS name and advances <paramref name="offset"/> past
    /// the name as it appeared in the stream (pointers are followed for the value only).
    /// </summary>
    public static string ReadName(byte[] packet, ref int offset)
    {
        var labels = new List<string>();
        var next = -1;
        var jumps = 0;

        while (offset < packet.Length && jumps++ < 32)
        {
            var length = packet[offset];

            if (length == 0)
            {
                offset++;
                // Only the first terminator (no pointer followed yet) defines
                // where this name ends in the stream. After a jump, `next`
                // already points just past the compression pointer - overwriting
                // it here would corrupt every field that follows the name.
                if (next < 0)
                {
                    next = offset;
                }

                break;
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (offset + 1 >= packet.Length)
                {
                    break;
                }

                var pointer = ((length & 0x3F) << 8) | packet[offset + 1];
                if (next < 0)
                {
                    next = offset + 2;
                }

                offset = pointer;
                continue;
            }

            if (offset + 1 + length > packet.Length)
            {
                break;
            }

            labels.Add(Encoding.ASCII.GetString(packet, offset + 1, length));
            offset += 1 + length;
        }

        offset = next >= 0 ? next : packet.Length;
        return string.Join(".", labels);
    }

    /// <summary>
    /// Walks the header and question section, returning the transaction id and the
    /// answer records. Returns false for a malformed or truncated packet.
    /// </summary>
    public static bool TryParseAnswers(byte[] packet, out ushort id, out List<DnsAnswer> answers)
        => TryParseRecords(packet, includeAdditionalNs: false, out id, out answers);

    /// <summary>
    /// Like <see cref="TryParseAnswers"/> but also returns authority/additional
    /// records. mDNS responses routinely park the A record in the additional
    /// section, which is exactly what passive name learning needs to see.
    /// </summary>
    public static bool TryParseAllRecords(byte[] packet, out ushort id, out List<DnsAnswer> records)
        => TryParseRecords(packet, includeAdditionalNs: true, out id, out records);

    private static bool TryParseRecords(
        byte[] packet, bool includeAdditionalNs, out ushort id, out List<DnsAnswer> answers)
    {
        id = 0;
        answers = new List<DnsAnswer>();

        if (packet.Length < 12)
        {
            return false;
        }

        id = (ushort)((packet[0] << 8) | packet[1]);
        var questionCount = (packet[4] << 8) | packet[5];
        var answerCount = (packet[6] << 8) | packet[7];
        if (includeAdditionalNs)
        {
            answerCount += ((packet[8] << 8) | packet[9]) + ((packet[10] << 8) | packet[11]);
        }

        var offset = 12;
        for (var i = 0; i < questionCount && offset < packet.Length; i++)
        {
            ReadName(packet, ref offset);
            offset += 4;
        }

        for (var i = 0; i < answerCount && offset + 10 <= packet.Length; i++)
        {
            var ownerOffset = offset;
            ReadName(packet, ref offset);
            if (offset + 10 > packet.Length)
            {
                break;
            }

            var type = (packet[offset] << 8) | packet[offset + 1];
            var rdLength = (packet[offset + 8] << 8) | packet[offset + 9];
            offset += 10;

            if (offset + rdLength > packet.Length)
            {
                break;
            }

            answers.Add(new DnsAnswer(type, ownerOffset, offset, rdLength));
            offset += rdLength;
        }

        return true;
    }

    /// <summary>Turns "19.101.168.192.in-addr.arpa" back into "192.168.101.19".</summary>
    public static string IpFromReverseName(string name)
    {
        const string suffix = ".in-addr.arpa";
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var octets = name[..^suffix.Length].Split('.');
        if (octets.Length != 4)
        {
            return string.Empty;
        }

        Array.Reverse(octets);
        return string.Join('.', octets);
    }

    /// <summary>"192.168.101.19" -&gt; "19.101.168.192.in-addr.arpa".</summary>
    public static string ReverseName(string ip)
        => string.Join('.', ip.Split('.').Reverse()) + ".in-addr.arpa";

    /// <summary>
    /// Normalises a discovered name: strips the trailing dot and the mDNS ".local"
    /// suffix, and rejects the query name itself (a resolver echoing the question
    /// back is not an answer).
    /// </summary>
    public static string CleanName(string name)
    {
        name = name.Trim().TrimEnd('.');

        if (name.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^".local".Length];
        }

        if (name.Length == 0 || name.EndsWith("in-addr.arpa", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return name;
    }
}
