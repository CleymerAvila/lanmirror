using NetMonitor.Core.Demo;

namespace NetMonitor.Core.Connectivity;

/// <summary>Result of a public-IP lookup.</summary>
public sealed record PublicIpInfo(string Ip);

/// <summary>
/// Public IP discovery via api.ipify.org: the address and nothing else.
///
/// Deliberately minimal - earlier versions asked ipinfo.io too, which returned
/// the ISP name and city, i.e. sent more of the user's data to a third party
/// than the feature needs. One endpoint, one field, no geo data.
/// </summary>
public static class PublicIp
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(8),
    };

    public static async Task<PublicIpInfo?> GetAsync(CancellationToken ct = default)
    {
        if (DemoMode.Enabled)
        {
            // Demo mode: a documentation-range address, so no lookup request leaves.
            return DemoData.PublicIp;
        }

        try
        {
            using var response = await Http
                .GetAsync("https://api.ipify.org?format=json", ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var ip = doc.RootElement.TryGetProperty("ip", out var ipProp) ? ipProp.GetString() : null;
            return string.IsNullOrWhiteSpace(ip) ? null : new PublicIpInfo(ip);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
