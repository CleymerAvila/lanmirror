# Builds the LANMirror MSIX packages for the Microsoft Store.
#
#   tools\make-package.ps1                 # x64 + ARM64 bundle (default)
#   tools\make-package.ps1 -Arch x64       # single architecture
#   tools\make-package.ps1 -CreateTestCert # (re)create the local test certificate
#   tools\make-package.ps1 -CertificateThumbprint <thumb> -SignPfxPath <pfx> -SignPfxPassword <pw>
#                                          # sign with the Partner Center identity cert
#
# Output: build\msix\*.msix (per arch) and
#         build\bundle\NetMonitor.App_<version>_x64_arm64.msixbundle (signed).
#
# Signing uses a local self-signed test certificate (CN=LANMirror Test).
# For Store submission Partner Center re-signs with the Store certificate, so
# the Publisher identity in Package.appxmanifest must match the Partner Center
# Publisher ID at upload time - update it there, not here.
#
# Local install test (requires the test cert trusted machine-wide, one-time):
#   certutil -addstore Root <cer>   (elevated)
#   Add-AppxPackage -Path build\msix\NetMonitor.App_<ver>_<arch>.msix `
#                   -DependencyPath src\NetMonitor.App\AppPackages\*\Dependencies\<arch>\Microsoft.WindowsAppRuntime.2.msix

[CmdletBinding()]
param(
    [ValidateSet("x64", "arm64", "all")]
    [string]$Arch = "all",

    [string]$CertificateThumbprint = "95A66F55941900A6FFB0E8609F478EE54340D637",

    # Signing key for the bundle; defaults to the local test certificate.
    # Store submission: pass the .pfx whose subject matches the Publisher
    # identity in Package.appxmanifest (Partner Center re-signs afterwards).
    # NOTE: named SignPfx* on purpose - PowerShell parameters are
    # case-insensitive and would collide with the $pfxPath script variables.
    [string]$SignPfxPath = "",
    [string]$SignPfxPassword = "",

    [switch]$CreateTestCert
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repoRoot "src\NetMonitor.App\NetMonitor.App.csproj"
$buildDir = Join-Path $repoRoot "build"
$pfxPath = Join-Path $buildDir "lanmirror-test.pfx"
$pfxPassword = "lanmirror-test"          # test-only key, never used for Store
$subject = "CN=LANMirror Test"
if ($SignPfxPath) { $pfxPath = (Resolve-Path -Path $SignPfxPath).Path }
if ($SignPfxPassword) { $pfxPassword = $SignPfxPassword }

# --- tools (makeappx/signtool ship in the Windows SDK BuildTools NuGet package)
$sdkPkg = Get-ChildItem (Join-Path $env:USERPROFILE ".nuget\packages\microsoft.windows.sdk.buildtools") -Directory |
    Sort-Object Name -Descending | Select-Object -First 1
$makeappx = Get-ChildItem $sdkPkg.FullName -Recurse -Filter makeappx.exe |
    Where-Object { $_.FullName -like "*\x64\*" } | Select-Object -First 1 -ExpandProperty FullName
$signtool = Get-ChildItem $sdkPkg.FullName -Recurse -Filter signtool.exe |
    Where-Object { $_.FullName -like "*\x64\*" } | Select-Object -First 1 -ExpandProperty FullName
if (-not $makeappx -or -not $signtool) { throw "makeappx.exe / signtool.exe not found in SDK BuildTools package." }

# --- test certificate
function Ensure-TestCert {
    $existing = Get-Item "Cert:\CurrentUser\My\$CertificateThumbprint" -ErrorAction SilentlyContinue
    if ($existing -and (Test-Path $pfxPath)) { return }

    if (-not $CreateTestCert) {
        throw "Test certificate $CertificateThumbprint not found. Run with -CreateTestCert."
    }

    Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Subject -eq $subject } |
        Remove-Item -ErrorAction SilentlyContinue

    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject `
        -FriendlyName "LANMirror MSIX Test" -CertStoreLocation Cert:\CurrentUser\My `
        -NotAfter (Get-Date).AddYears(2)

    New-Item -ItemType Directory -Force -Path $buildDir | Out-Null
    $pwd = ConvertTo-SecureString -String $pfxPassword -Force -AsPlainText
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $pwd | Out-Null

    # Trust it for signature verification in this user session. Installing the
    # package additionally requires machine-wide trust (elevated):
    #   certutil -addstore Root <cer>
    $cer = Join-Path $env:TEMP "lanmirror-test.cer"
    Export-Certificate -Cert $cert -FilePath $cer -Type CERT | Out-Null
    certutil -user -addstore Root $cer | Out-Null

    $script:CertificateThumbprint = $cert.Thumbprint
    Write-Host "Created test certificate $($cert.Thumbprint) -> $pfxPath"
}

Ensure-TestCert

# --- build per architecture
$rids = if ($Arch -eq "all") { @("win-x64", "win-arm64") } else { @("win-$Arch") }
$stagingDir = Join-Path $buildDir "msix"
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null
# Stale packages from an older version would otherwise be bundled as well.
Get-ChildItem $stagingDir -Filter *.msix | Remove-Item -Force

foreach ($rid in $rids) {
    Write-Host "Building $rid ..." -ForegroundColor Cyan
    dotnet build $project -c Release -r $rid `
        -p:WindowsPackageType=MSIX `
        -p:GenerateAppxPackageOnBuild=true `
        -p:AppxPackageSigningEnabled=true `
        -p:PackageCertificateThumbprint=$CertificateThumbprint -v:m
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $rid" }

    # Depending on the Windows App SDK packaging targets the per-arch package
    # lands either in AppPackages\ or next to the build output in bin\, so look
    # in both and take the one just produced.
    $archName = $rid -replace "win-", ""
    $roots = @(
        (Join-Path $repoRoot "src\NetMonitor.App\AppPackages"),
        (Join-Path $repoRoot "src\NetMonitor.App\bin")
    ) | Where-Object { Test-Path $_ }
    $msix = Get-ChildItem $roots -Recurse -Filter "*_$archName.msix" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $msix) { throw "Package for $archName not found." }
    Copy-Item $msix.FullName $stagingDir -Force
    Write-Host "  -> $($msix.Name)"
}

# --- bundle signing key: trust it locally so `signtool verify` can build a
# chain (self-signed identity certificate; the Store re-signs on ingestion)
if ($SignPfxPath) {
    $signCert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($pfxPath, $pfxPassword)
    $cerFile = Join-Path $env:TEMP "lanmirror-sign.cer"
    Export-Certificate -Cert $signCert -FilePath $cerFile -Type CERT | Out-Null
    certutil -user -addstore Root $cerFile | Out-Null
}

# --- multi-arch bundle (skipped for single-arch builds: use the .msix directly)
$bundle = $null
if ($rids.Count -gt 1) {
    $bundleDir = Join-Path $buildDir "bundle"
    New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null
    $version = (Select-Xml -Path (Join-Path $repoRoot "src\NetMonitor.App\Package.appxmanifest") `
        -XPath "/*[local-name()='Package']/*[local-name()='Identity']").Node.Version
    $bundle = Join-Path $bundleDir "NetMonitor.App_${version}_x64_arm64.msixbundle"

    Write-Host "Bundling ..." -ForegroundColor Cyan
    & $makeappx bundle /d (Join-Path $buildDir "msix") /p $bundle /o
    if ($LASTEXITCODE -ne 0) { throw "makeappx bundle failed" }

    & $signtool sign /f $pfxPath /p $pfxPassword /fd SHA256 $bundle
    if ($LASTEXITCODE -ne 0) { throw "bundle signing failed" }
    & $signtool verify /pa $bundle
    if ($LASTEXITCODE -ne 0) { throw "bundle verification failed" }
}

Write-Host "`nDone." -ForegroundColor Green
Get-ChildItem (Join-Path $buildDir "msix") -Filter *.msix | ForEach-Object { Write-Host "  $($_.FullName)" }
if ($bundle) { Write-Host "  $bundle" }
