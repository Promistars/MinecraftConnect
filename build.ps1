$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $compiler /nologo /optimize+ /target:exe /out:MinecraftConnect.exe /win32icon:MinecraftConnect.ico /reference:System.Security.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll MinecraftConnect.cs DirectTransport.cs MeTest.cs TailTest.cs
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
} finally {
    Pop-Location
}
