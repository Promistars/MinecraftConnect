param(
    [Parameter(Mandatory=$true)][version]$Version,
    [Parameter(Mandatory=$true)][string]$PublicKey,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$Catalog,
    [string]$KeyContainer = 'FriendsMC.MinecraftConnect.Update.1'
)
$ErrorActionPreference = 'Stop'
$manifest = Join-Path $OutputDirectory 'release.manifest'
if (Test-Path -LiteralPath $manifest) { throw 'Choose a new output directory.' }
$cp = [Security.Cryptography.CspParameters]::new(24)
$cp.KeyContainerName = $KeyContainer
$cp.Flags = [Security.Cryptography.CspProviderFlags]::UseExistingKey
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new($cp)
try {
    if ($rsa.ToXmlString($false) -cne (Get-Content -LiteralPath $PublicKey -Raw).Trim()) { throw 'Signing key mismatch.' }
    $exe = & (Join-Path $PSScriptRoot 'build.ps1') -Version $Version -PublicKey $PublicKey -Catalog $Catalog -OutputDirectory $OutputDirectory
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $line = 'FriendsMC.MinecraftConnect|' + $Version + '|' + $hash
    $data = [Text.Encoding]::ASCII.GetBytes($line)
    $sig = $rsa.SignData($data, 'SHA256')
    if (!$rsa.VerifyData($data, 'SHA256', $sig)) { throw 'Signature verification failed.' }
    Set-Content -LiteralPath $manifest -Value ($line + '|' + [Convert]::ToBase64String($sig)) -Encoding ASCII
    Write-Output $line
} finally {
    $rsa.Dispose()
}
