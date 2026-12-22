param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Ip
)

$ErrorActionPreference = 'Stop'

$parsedIp = $null
if (-not [System.Net.IPAddress]::TryParse($Ip, [ref]$parsedIp) -or
    $parsedIp.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork) {
    throw "Invalid IPv4 address: $Ip"
}

Add-Type -Path (Join-Path $PSScriptRoot 'CertificateGenerator.cs')
$createdCa = [NhaKinhCertificateGenerator]::Generate($PSScriptRoot, $Ip)
if ($createdCa) {
    Write-Host 'Created a new CA and updated firmware/src/ca_cert.h. Reflash the ESP32.'
}
Write-Host "Generated TLS server certificate for ${Ip}."
