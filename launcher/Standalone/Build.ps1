param([Parameter(Mandatory=$true)][version]$Version,[Parameter(Mandatory=$true)][string]$OutputDirectory,[Parameter(Mandatory=$true)][string]$ZstdPath,[switch]$Sign)
$ErrorActionPreference='Stop'
$fw="$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319"
$out=[IO.Directory]::CreateDirectory($OutputDirectory).FullName
$exe=Join-Path $out 'MinecraftConnect.exe'
$manifest=Join-Path $out 'release.manifest'
if(Test-Path $manifest){throw 'Do not overwrite a signed version'}
$source=Join-Path $out 'Version.cs'
Set-Content $source ('[assembly: System.Reflection.AssemblyVersion("'+$Version+'")]') -Encoding ASCII
$ZstdPath=(Resolve-Path $ZstdPath).Path
if((Get-FileHash $ZstdPath -Algorithm SHA256).Hash -cne 'B6B5DDE0F586616B7962EA53E47473E90F22EC800C991B23357593E9410059E0'){throw 'Wrong codec'}
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
 & "$fw/csc.exe" /nologo /utf8output /optimize+ /target:winexe /platform:x64 /define:STANDALONE "/out:$exe" /win32icon:MinecraftConnect.ico /resource:meadow.png,meadow.png /resource:UpdatePublic.xml,UpdatePublic.xml /resource:Standalone\AddonPublic.xml,AddonPublic.xml Standalone\Addons.cs /reference:System.Security.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.Xaml.dll "/reference:$fw/WPF/WindowsBase.dll" "/reference:$fw/WPF/PresentationCore.dll" "/reference:$fw/WPF/PresentationFramework.dll" /resource:clientmods.manifest,clientmods.manifest /resource:Standalone\LauncherHistory.txt,LauncherHistory.txt Standalone\OriginalLauncher.cs "/resource:$ZstdPath,FriendsMC.Zstd.x64" /resource:Zstd-LICENSE.txt,FriendsMC.Zstd.License /resource:Standalone\Shell.xaml,Shell.xaml /resource:Standalone\windmill-day.jpg,windmill-day.jpg /resource:Standalone\windmill-night.jpg,windmill-night.jpg Standalone\Appearance.cs /resource:Standalone\windows.lock.gz,windows.lock.gz /resource:Standalone\friendsmc-layers.jar,friendsmc-layers.jar /resource:Standalone\chat-policy.jar,chat-policy.jar ModCatalog.cs ModSync.cs ServerList.cs PclBridge.cs PclPaths.cs Standalone\Existing.cs MinecraftConnect.cs RouteSession.cs DownloadCodec.cs RouteHistory.cs DirectTransport.cs MeTest.cs TailTest.cs AutoUpdate.cs Standalone\Install.cs Standalone\Runtime.cs Standalone\Transfers.cs Standalone\Desktop.cs $source
 if($LASTEXITCODE -ne 0){throw 'Compilation failed'}
 $line='FriendsMC.MinecraftConnect|'+$Version+'|'+(Get-FileHash $exe -Algorithm SHA256).Hash
 if($Sign){
   $cp=New-Object Security.Cryptography.CspParameters(24)
   $cp.KeyContainerName='FriendsMC.MinecraftConnect.Update.1'
   $cp.Flags=[Security.Cryptography.CspProviderFlags]::UseExistingKey
   $rsa=New-Object Security.Cryptography.RSACryptoServiceProvider($cp)
   try{
    if($rsa.ToXmlString($false) -cne (Get-Content UpdatePublic.xml -Raw).Trim()){throw 'Unexpected signing key'}
    $sig=$rsa.SignData([Text.Encoding]::ASCII.GetBytes($line),'SHA256')
    Set-Content $manifest ($line+'|'+[Convert]::ToBase64String($sig)) -Encoding ASCII
     $entry=$Version.ToString()+'|'+(Get-FileHash $exe -Algorithm SHA256).Hash
     if((Get-Content -LiteralPath Standalone/LauncherHistory.txt) -cnotcontains $entry){
       Add-Content -LiteralPath Standalone/LauncherHistory.txt -Encoding ASCII -Value $entry
     }
   }finally{$rsa.Dispose()}
 }
 Write-Output $line
}finally{Pop-Location}
