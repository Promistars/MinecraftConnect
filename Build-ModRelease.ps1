param(
    [Parameter(Mandatory=$true)][int]$Revision,
    [Parameter(Mandatory=$true)][string]$Pack,
    [Parameter(Mandatory=$true)][string]$ModArchive,
    [Parameter(Mandatory=$true)][string]$PublicKey,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$KeyContainer = 'FriendsMC.MinecraftConnect.Update.1'
)
$ErrorActionPreference = 'Stop'
$out = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).FullName
$manifest = Join-Path $out 'clientmods.manifest'
if (Test-Path -LiteralPath $manifest) { throw 'Choose a new output directory.' }
$line = & python -X utf8 (Join-Path $PSScriptRoot 'client_pack.py') (Resolve-Path -LiteralPath $Pack).Path (Resolve-Path -LiteralPath $ModArchive).Path $Revision
if ($LASTEXITCODE -ne 0 -or !$line -or $line.Length -gt 250000) { throw 'Invalid client pack.' }
$cp = [Security.Cryptography.CspParameters]::new(24)
$cp.KeyContainerName = $KeyContainer
$cp.Flags = [Security.Cryptography.CspProviderFlags]::UseExistingKey
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new($cp)
try {
    if ($rsa.ToXmlString($false) -cne (Get-Content -LiteralPath $PublicKey -Raw).Trim()) { throw 'Signing key mismatch.' }
    $data = [Text.Encoding]::ASCII.GetBytes($line)
    $sig = $rsa.SignData($data,'SHA256')
    if (!$rsa.VerifyData($data,'SHA256',$sig)) { throw 'Signature verification failed.' }
    Set-Content -LiteralPath $manifest -Value ($line + '|' + [Convert]::ToBase64String($sig)) -Encoding ASCII
    Write-Output $manifest
} finally {
    $rsa.Dispose()
}
