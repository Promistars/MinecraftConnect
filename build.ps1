param(
    [version]$Version = '1.7.0.0',
    [string]$OutputDirectory = $PSScriptRoot,
    [string]$PublicKey,
    [string]$Catalog
)
$ErrorActionPreference = 'Stop'
if ($Version.Revision -lt 0) { throw 'Use a four-part version.' }
if ($Catalog -and !$PublicKey) { throw 'A signed client catalog requires -PublicKey.' }
$out = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).FullName
$exe = Join-Path $out 'MinecraftConnect.exe'
if (Test-Path -LiteralPath $exe) { throw 'Choose a new output directory.' }
$resources = @()
if ($PublicKey) {
    $xml = (Get-Content -LiteralPath $PublicKey -Raw).Trim()
    # Only accept the canonical public XML. Never embed a private key.
    $rsa = [Security.Cryptography.RSACryptoServiceProvider]::new([Security.Cryptography.CspParameters]::new(24))
    try {
        $rsa.PersistKeyInCsp = $false
        $rsa.FromXmlString($xml)
        if (!$rsa.PublicOnly -or $rsa.KeySize -lt 2048 -or $rsa.ToXmlString($false) -cne $xml) {
            throw 'Expected public-only RSA XML from New-UpdateKey.ps1.'
        }
        $resources += '/resource:' + (Resolve-Path -LiteralPath $PublicKey).Path + ',UpdatePublic.xml'
        if ($Catalog) {
            $parts = (Get-Content -LiteralPath $Catalog -Raw).Trim().Split('|')
            if ($parts.Length -ne 5 -or $parts[0] -cne 'FriendsMC.ClientMods.1' -or
                !$rsa.VerifyData([Text.Encoding]::ASCII.GetBytes(($parts[0..3] -join '|')), 'SHA256', [Convert]::FromBase64String($parts[4]))) {
                throw 'Invalid client catalog signature.'
            }
            $resources += '/resource:' + (Resolve-Path -LiteralPath $Catalog).Path + ',clientmods.manifest'
        }
    } finally {
        $rsa.Dispose()
    }
}
$source = Join-Path $out ('Version-' + [guid]::NewGuid().ToString('N') + '.cs')
Set-Content -LiteralPath $source -Value ('[assembly: System.Reflection.AssemblyVersion("' + $Version + '")]') -Encoding ASCII
Push-Location $PSScriptRoot
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $compiler /nologo /optimize+ /target:exe /codepage:65001 "/out:$exe" /win32icon:MinecraftConnect.ico @resources `
        /reference:System.Security.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll `
        MinecraftConnect.cs DirectTransport.cs MeTest.cs TailTest.cs AutoUpdate.cs ServerList.cs PclBridge.cs ModCatalog.cs ModSync.cs $source
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
} finally {
    Pop-Location
    Remove-Item -LiteralPath $source
}
Write-Output $exe
