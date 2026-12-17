using NetMonitor.Core.Naming;
using NetMonitor.Core.Sniffing;

namespace NetMonitor.Core.Tests;

/// <summary>
/// Passive name learning: hostnames extracted from naming-protocol payloads
/// observed on the wire (what Npcap sniffing contributes beyond byte counts).
/// </summary>
public class SnifferNamingTests
{
    private static byte[] UdpFrame(string src, string dst, int sport, int dport, byte[] payload)
    {
        var frame = new byte[14 + 20 + 8 + payload.Length];
        frame[12] = 0x08;
        frame[13] = 0x00;
        frame[14] = 0x45;
        WriteIp(frame, 14 + 12, src);
        WriteIp(frame, 14 + 16, dst);
        frame[14 + 9] = 17; // UDP
        var udp = 14 + 20;
        frame[udp] = (byte)(sport >> 8);
        frame[udp + 1] = (byte)sport;
        frame[udp + 2] = (byte)(dport >> 8);
        frame[udp + 3] = (byte)dport;
        var len = 8 + payload.Length;
        frame[udp + 4] = (byte)(len >> 8);
        frame[udp + 5] = (byte)len;
        Array.Copy(payload, 0, frame, udp + 8, payload.Length);
        return frame;
    }

    private static void WriteIp(byte[] frame, int offset, string ip)
    {
        var parts = ip.Split('.');
        for (var i = 0; i < 4; i++) frame[offset + i] = byte.Parse(parts[i]);
    }

    private static byte[] DnsHeader(ushort qd, ushort an, ushort ar = 0)
        => [0x12, 0x34, 0x84, 0x00, 0x00, (byte)qd, 0x00, (byte)an, 0x00, 0x00, 0x00, (byte)ar];

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            Array.Copy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }

        return result;
    }

    [Fact]
    public void Extracts_name_from_an_mdns_reverse_ptr_answer()
    {
        var rdata = DnsPacket.EncodeName("Android_XYZ.local");
        var payload = Concat(
            DnsHeader(qd: 1, an: 1),
            DnsPacket.EncodeName("19.101.168.192.in-addr.arpa"),
            [0, 12, 0, 1],
            [0xC0, 0x0C], // owner pointer -> question name
            [0, 12, 0, 1],
            [0, 0, 0, 120],
            [(byte)(rdata.Length >> 8), (byte)rdata.Length],
            rdata);

        var frame = UdpFrame("192.168.101.19", "224.0.0.251", 5353, 5353, payload);
        var names = PacketSniffer.TryExtractNames(frame);

        Assert.Equal("Android_XYZ", names["192.168.101.19"]);
    }

    [Fact]
    public void Extracts_name_from_an_a_record_in_an_llmnr_answer()
    {
        var payload = Concat(
            DnsHeader(qd: 0, an: 1),
            DnsPacket.EncodeName("LivingRoom.local"),
            [0, 1, 0, 1],
            [0, 0, 0, 60],
            [0, 4],
            [192, 168, 101, 14]);

        var frame = UdpFrame("192.168.101.14", "192.168.101.15", 5355, 5355, payload);
        var names = PacketSniffer.TryExtractNames(frame);

        Assert.Equal("LivingRoom", names["192.168.101.14"]);
    }

    [Fact]
    public void Extracts_names_from_the_additional_section_too()
    {
        // mDNS routinely parks A records in the additional section.
        var payload = Concat(
            DnsHeader(qd: 0, an: 0, ar: 1),
            DnsPacket.EncodeName("KitchenTV.local"),
            [0, 1, 0, 1],
            [0, 0, 0, 60],
            [0, 4],
            [192, 168, 101, 30]);

        var frame = UdpFrame("224.0.0.251", "192.168.101.15", 5353, 5353, payload);
        // (multicast-sourced announcements still teach us names)

        var names = PacketSniffer.TryExtractNames(frame);
        Assert.Equal("KitchenTV", names["192.168.101.30"]);
    }

    [Fact]
    public void Extracts_machine_name_from_an_nbstat_response()
    {
        var encodedQuestion = new byte[33];
        encodedQuestion[0] = 0x20; // 32-byte encoded name
        Array.Fill(encodedQuestion, (byte)'A', 1, 32);

        var entry = new byte[18];
        var machine = "TESTPC".PadRight(15, ' ');
        Array.Copy(System.Text.Encoding.ASCII.GetBytes(machine), 0, entry, 0, 15);
        entry[15] = 0x00; // suffix: workstation name
        // flags 0x0000: not a group name

        var rdata = Concat([1], entry);
        var payload = Concat(
            [0x00, 0x00, 0x85, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00],
            encodedQuestion,
            [0x00, 0x21, 0x00, 0x01],
            [0xC0, 0x0C],
            [0x00, 0x21, 0x00, 0x01],
            [0, 0, 0, 0],
            [(byte)(rdata.Length >> 8), (byte)rdata.Length],
            rdata);

        var frame = UdpFrame("192.168.101.30", "192.168.101.15", 137, 137, payload);
        var names = PacketSniffer.TryExtractNames(frame);

        Assert.Equal("TESTPC", names["192.168.101.30"]);
    }

    [Fact]
    public void Ignores_non_naming_and_malformed_payloads()
    {
        var payload = Concat(DnsHeader(qd: 0, an: 0), [1, 2, 3]);

        var web = UdpFrame("192.168.101.20", "192.168.101.15", 80, 12345, payload);
        Assert.Empty(PacketSniffer.TryExtractNames(web));

        var garbage = UdpFrame("192.168.101.20", "192.168.101.15", 5353, 5353, [0xFF, 0xFE]);
        Assert.Empty(PacketSniffer.TryExtractNames(garbage));
    }

    [Fact]
    public void CountRemote_still_attributes_by_endpoint()
    {
        var frame = UdpFrame("192.168.101.15", "192.168.101.19", 50000, 5353, [1, 2, 3, 4]);
        var remote = PacketSniffer.CountRemote(frame, ["192.168.101.15"], "192.168.101.0/24", out var len);
        Assert.Equal("192.168.101.19", remote);
        Assert.Equal(frame.Length, len);
    }
}
