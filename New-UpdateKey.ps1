param(
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$KeyContainer = 'FriendsMC.MinecraftConnect.Update.1'
)
$ErrorActionPreference = 'Stop'
$out = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).FullName
$public = Join-Path $out 'UpdatePublic.xml'
if (Test-Path -LiteralPath $public) { throw 'Choose a new output directory.' }
# Windows reopens the same signing identity on subsequent runs by this user.
$cp = [Security.Cryptography.CspParameters]::new(24)
$cp.KeyContainerName = $KeyContainer
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new(3072, $cp)
try {
    $rsa.PersistKeyInCsp = $true
    if ($rsa.PublicOnly -or $rsa.KeySize -lt 3072) { throw 'Check the existing Windows signing key.' }
    Set-Content -LiteralPath $public -Value $rsa.ToXmlString($false) -Encoding ASCII
    Write-Output $public
} finally {
    $rsa.Dispose()
}
