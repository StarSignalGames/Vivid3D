param(
    [Parameter(Mandatory = $true)]
    [string]$InstallerExe,

    [Parameter(Mandatory = $true)]
    [string]$PayloadZip
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $InstallerExe)) {
    throw "Installer executable not found: $InstallerExe"
}
if (-not (Test-Path $PayloadZip)) {
    throw "Payload zip not found: $PayloadZip"
}

$exeBytes = [System.IO.File]::ReadAllBytes($InstallerExe)
$zipBytes = [System.IO.File]::ReadAllBytes($PayloadZip)

$offset = [uint64]$exeBytes.Length
$length = [uint64]$zipBytes.Length
$magic = [uint32]0x50334456 # "V3DP"

$footer = New-Object byte[] 20
[BitConverter]::GetBytes($magic).CopyTo($footer, 0)
[BitConverter]::GetBytes($offset).CopyTo($footer, 4)
[BitConverter]::GetBytes($length).CopyTo($footer, 12)

$combined = New-Object byte[] ($exeBytes.Length + $zipBytes.Length + $footer.Length)
[Array]::Copy($exeBytes, 0, $combined, 0, $exeBytes.Length)
[Array]::Copy($zipBytes, 0, $combined, $exeBytes.Length, $zipBytes.Length)
[Array]::Copy($footer, 0, $combined, $exeBytes.Length + $zipBytes.Length, $footer.Length)

[System.IO.File]::WriteAllBytes($InstallerExe, $combined)

$finalGb = [math]::Round($combined.Length / 1GB, 2)
Write-Host "Appended payload to $InstallerExe ($finalGb GB total, payload offset=$offset, length=$length)."
