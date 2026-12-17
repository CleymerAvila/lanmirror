# Downloads the IEEE MA-L (OUI) registry and embeds it into NetMonitor.Core
# as a gzipped resource. Run manually whenever the vendor list should be
# refreshed - the build itself never needs the network.
#
# IEEE limits public-listing downloads to roughly one per day per IP and
# blocks aggressive clients, so be polite: run this occasionally, not in CI.
# If IEEE blocks the request, the GitHub mirror (szymor/oui) is a fallback.
param(
    [switch]$UseMirror
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $repoRoot "src\NetMonitor.Core\Data"
$outGz = Join-Path $outDir "oui.csv.gz"
$tmp = Join-Path $env:TEMP "netmonitor_oui.csv"

$urls = if ($UseMirror) {
    @("https://raw.githubusercontent.com/szymor/oui/master/oui.csv")
} else {
    @(
        "https://standards-oui.ieee.org/oui/oui.csv",
        "https://raw.githubusercontent.com/szymor/oui/master/oui.csv"
    )
}

$downloaded = $false
foreach ($url in $urls) {
    try {
        Write-Output "downloading $url ..."
        $req = [System.Net.HttpWebRequest]::Create($url)
        $req.UserAgent = "NetMonitor/1.0 (offline OUI database refresh; contact: local app)"
        $req.Timeout = 60000
        $resp = $req.GetResponse()
        $stream = $resp.GetResponseStream()
        $file = [System.IO.File]::Create($tmp)
        $stream.CopyTo($file)
        $file.Close(); $stream.Close(); $resp.Close()
        $downloaded = $true
        Write-Output ("  ok, " + (Get-Item $tmp).Length + " bytes")
        break
    } catch {
        Write-Warning ("  failed: " + $_.Exception.Message)
    }
}

if (-not $downloaded) {
    throw "Could not download oui.csv from any source."
}

# --- validate -------------------------------------------------------------
$reader = [System.IO.StreamReader]::new($tmp)
$header = $reader.ReadLine()
$expected = "Registry,Assignment,Organization Name,Organization Address"
if ($header -ne $expected) {
    $reader.Close()
    throw "Unexpected header: '$header' (wanted '$expected')"
}

$rows = 0
while ($null -ne ($line = $reader.ReadLine())) {
    if ($line.Length -gt 0) { $rows++ }
}
$reader.Close()

if ($rows -lt 30000) {
    throw "Only $rows rows - the file looks truncated (wanted > 30000)."
}
Write-Output "validated: $rows MA-L entries"

# --- gzip into the project ------------------------------------------------
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$in = [System.IO.File]::OpenRead($tmp)
$out = [System.IO.File]::Create($outGz)
$gzip = [System.IO.Compression.GZipStream]::new(
    $out, [System.IO.Compression.CompressionLevel]::Optimal)
$in.CopyTo($gzip)
$gzip.Close(); $out.Close(); $in.Close()
Remove-Item $tmp -Force

$raw = (Get-Item $outGz).Length
Write-Output ("wrote {0} ({1} entries, {2:N0} bytes gzipped)" -f $outGz, $rows, (Get-Item $outGz).Length)
