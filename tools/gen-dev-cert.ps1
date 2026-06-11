<#
.SYNOPSIS
    Generate a self-signed DEV cert for the Foundry.Core portal so a real Hyperstack
    build box can trust the portal's WSS / HTTPS endpoint in advance.

.DESCRIPTION
    The end-to-end probe (tools/E2EProbe) stands the portal up over HTTPS on the operator's
    public/DMZ IP. A booting box's forge-agent dials wss://<ip>:<port>/forge/agent using the
    default ClientWebSocket, which trusts the OS/system CA store ONLY — so the box must trust
    this cert before it connects. The slim cloud-init the probe builds writes portal-ca.crt
    into /usr/local/share/ca-certificates and runs update-ca-certificates.

    This script produces, under tools/dev-certs/ (gitignored, NEVER committed):
        portal.pfx       PKCS#12 for Kestrel (cert + private key), protected by -PfxPassword.
        portal-ca.crt    The same cert as PEM — the trust anchor the box installs.

    The Subject Alternative Names ALWAYS include:
        IP   <PublicIp>   (default 86.141.178.213, the operator's public/DMZ IP)
        IP   127.0.0.1
        DNS  localhost
    so the cert validates whether the agent dials the public IP or the box reaches it locally.

    openssl is preferred when present (cleanest SAN control via a generated openssl.cnf);
    otherwise the script falls back to PowerShell's New-SelfSignedCertificate with a
    -TextExtension SAN. Either way it prints the SHA256 thumbprint.

.PARAMETER PublicIp
    The portal's public/DMZ IP to embed as an iPAddress SAN. Default 86.141.178.213.

.PARAMETER PfxPassword
    Password protecting portal.pfx (handed to Kestrel by the probe). Default 'forge-dev'.

.PARAMETER OutDir
    Output directory. Default tools/dev-certs next to this script.

.PARAMETER ValidDays
    Certificate validity in days. Default 365.

.EXAMPLE
    .\tools\gen-dev-cert.ps1
    .\tools\gen-dev-cert.ps1 -PublicIp 203.0.113.9 -PfxPassword 's3cr3t'
#>
[CmdletBinding()]
param(
    [string]$PublicIp = '86.141.178.213',
    [string]$PfxPassword = 'forge-dev',
    [string]$OutDir,
    [int]$ValidDays = 365
)

$ErrorActionPreference = 'Stop'

if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'dev-certs' }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$pfxPath = Join-Path $OutDir 'portal.pfx'
$crtPath = Join-Path $OutDir 'portal-ca.crt'
$subject = "CN=foundry-portal-dev"

Write-Host "Foundry.Core DEV portal cert"
Write-Host "  public IP SAN : $PublicIp"
Write-Host "  output dir    : $OutDir"
Write-Host "  valid days    : $ValidDays"
Write-Host ""

# Ensure tools/dev-certs is gitignored at the repo root (never commit certs/keys).
$repoRoot = Split-Path -Parent $PSScriptRoot
$gitignore = Join-Path $repoRoot '.gitignore'
$ignoreLine = 'tools/dev-certs/'
if (Test-Path $gitignore) {
    $existing = Get-Content $gitignore -ErrorAction SilentlyContinue
    if ($existing -notcontains $ignoreLine) {
        Add-Content -Path $gitignore -Value "`r`n# DEV portal certs/keys (E2E probe) — NEVER committed.`r`n$ignoreLine"
        Write-Host "Added '$ignoreLine' to .gitignore."
    }
} else {
    Set-Content -Path $gitignore -Value "# DEV portal certs/keys (E2E probe) — NEVER committed.`r`n$ignoreLine" -Encoding utf8
    Write-Host "Created .gitignore with '$ignoreLine'."
}

# Resolve openssl (preferred path) without failing if it is absent.
$openssl = $null
try { $openssl = (Get-Command openssl -ErrorAction Stop).Source } catch { $openssl = $null }

if ($openssl) {
    Write-Host "Using openssl: $openssl"

    $cnfPath = Join-Path $OutDir 'openssl.cnf'
    $keyPath = Join-Path $OutDir 'portal.key'

    $cnf = @"
[req]
distinguished_name = req_distinguished_name
x509_extensions    = v3_ext
prompt             = no

[req_distinguished_name]
CN = foundry-portal-dev

[v3_ext]
basicConstraints       = critical, CA:TRUE
keyUsage               = critical, digitalSignature, keyEncipherment, keyCertSign
extendedKeyUsage       = serverAuth
subjectAltName         = @alt_names

[alt_names]
IP.1  = $PublicIp
IP.2  = 127.0.0.1
DNS.1 = localhost
"@
    Set-Content -Path $cnfPath -Value $cnf -Encoding ascii

    # Self-signed cert + key -> PEM cert (portal-ca.crt) + key, then bundle into a PFX.
    & $openssl req -x509 -nodes -newkey rsa:2048 `
        -keyout $keyPath -out $crtPath `
        -days $ValidDays -config $cnfPath
    if ($LASTEXITCODE -ne 0) { Write-Error "openssl req failed ($LASTEXITCODE)." }

    & $openssl pkcs12 -export -out $pfxPath `
        -inkey $keyPath -in $crtPath `
        -passout "pass:$PfxPassword"
    if ($LASTEXITCODE -ne 0) { Write-Error "openssl pkcs12 export failed ($LASTEXITCODE)." }

    # The standalone key + cnf are intermediate; the key also lives inside the PFX. Drop the loose key.
    Remove-Item -Force $keyPath -ErrorAction SilentlyContinue

    $thumb = (& $openssl x509 -in $crtPath -noout -fingerprint -sha256)
    Write-Host ""
    Write-Host "portal.pfx     : $pfxPath"
    Write-Host "portal-ca.crt  : $crtPath"
    Write-Host "SHA256         : $thumb"
}
else {
    Write-Host "openssl not found; falling back to New-SelfSignedCertificate."

    # SAN as a raw text extension: include the IP, 127.0.0.1, and localhost.
    $sanExt = "2.5.29.17={text}IPAddress=$PublicIp&IPAddress=127.0.0.1&DNS=localhost"

    $cert = New-SelfSignedCertificate `
        -Subject $subject `
        -KeyAlgorithm RSA -KeyLength 2048 `
        -KeyExportPolicy Exportable `
        -NotAfter (Get-Date).AddDays($ValidDays) `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @(
            $sanExt,
            '2.5.29.37={text}1.3.6.1.5.5.7.3.1',          # EKU: serverAuth
            '2.5.29.19={text}CA=true'                       # basicConstraints CA:TRUE (so the box can trust it as an anchor)
        )

    $securePwd = ConvertTo-SecureString -String $PfxPassword -Force -AsPlainText
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $securePwd | Out-Null

    # Export the public cert as PEM (portal-ca.crt). Encode Base64 with header/footer.
    $b64 = [System.Convert]::ToBase64String($cert.RawData, 'InsertLineBreaks')
    $pem = "-----BEGIN CERTIFICATE-----`r`n$b64`r`n-----END CERTIFICATE-----`r`n"
    Set-Content -Path $crtPath -Value $pem -Encoding ascii

    # Remove the cert from the user store; the PFX + PEM on disk are the artifacts we want.
    Remove-Item -Path ("Cert:\CurrentUser\My\" + $cert.Thumbprint) -Force -ErrorAction SilentlyContinue

    Write-Host ""
    Write-Host "portal.pfx     : $pfxPath"
    Write-Host "portal-ca.crt  : $crtPath"
    Write-Host "SHA256         : $($cert.Thumbprint)  (SHA1 store thumbprint)"
    $sha256 = [System.Security.Cryptography.SHA256]::Create().ComputeHash($cert.RawData)
    Write-Host "SHA256 (cert)  : $((($sha256 | ForEach-Object { $_.ToString('x2') }) -join ''))"
}

Write-Host ""
Write-Host "Done. The probe loads portal.pfx for Kestrel and embeds portal-ca.crt into the box's cloud-init."
