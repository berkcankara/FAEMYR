param(
 [Parameter(Mandatory=$true)][string]$CompilerPath,
 [string]$AppDirectory=(Join-Path (Split-Path $PSScriptRoot) 'App'),
 [string]$OutputDirectory=(Join-Path (Split-Path $PSScriptRoot) '.artifacts'),
 [switch]$TestBuild,
 [switch]$IncludeTestPortable,
 # Optional code signing: the SHA-1 thumbprint of a code-signing certificate in
 # the current user's store, and signtool.exe from the Windows SDK. Without a
 # thumbprint the packages are built unsigned, as before.
 [string]$SignCertificateThumbprint,
 [string]$SignToolPath,
 [string]$TimestampUrl='http://timestamp.digicert.com'
)
$ErrorActionPreference='Stop'
# Works in Windows PowerShell 5.1 and PowerShell 7: .NET Framework has no
# Path.GetRelativePath, and the ZIP types must be loaded explicitly there.
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
function Get-RelativePath([string]$Root,[string]$Path){$base=$Root.TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar;if(-not $Path.StartsWith($base,[StringComparison]::OrdinalIgnoreCase)){throw ('Path is outside '+$Root+': '+$Path)};$Path.Substring($base.Length)}
$repoRoot=Split-Path $PSScriptRoot
$project=[xml](Get-Content -LiteralPath (Join-Path $repoRoot 'Source/Faemyr.csproj') -Raw)
$version=[string]$project.Project.PropertyGroup.Version
$appRoot=(Resolve-Path -LiteralPath $AppDirectory).Path
$binaryVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $appRoot 'Faemyr.dll')).FileVersion
if($binaryVersion-ne ($version+'.0')){throw 'The application version does not match the source version.'}
$outputRoot=[IO.Path]::GetFullPath($OutputDirectory)
[void](New-Item -ItemType Directory -Path $outputRoot -Force)
$payload=Join-Path $outputRoot ('payload-'+$version)
if(Test-Path -LiteralPath $payload){throw 'Payload directory already exists; choose a new output directory.'}
[void](New-Item -ItemType Directory -Path $payload)
foreach($file in (Get-ChildItem -LiteralPath $appRoot -Recurse -File)){
 $relative=Get-RelativePath $appRoot $file.FullName
 if($relative-match '(?i)(^|[\\/])\.faemyr-|^faemyr-files\.json$'){continue}
 if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'A payload input is a reparse point.'}
 if($relative-match '(?i)^Lyra\.(exe|dll|deps\.json|runtimeconfig\.json|pdb)$'){continue}
 if($relative-match '(?i)(^|[\\/])(data|cache|artist-photos|waveforms|lyrics)([\\/]|$)|\.(pdb|log|tmp|db|db-wal|db-shm)$'){continue}
 $target=Join-Path $payload $relative
 [void](New-Item -ItemType Directory -Path (Split-Path $target) -Force)
 Copy-Item -LiteralPath $file.FullName -Destination $target
}
foreach($required in @('Faemyr.exe','Faemyr.dll','Faemyr-brand-v2.ico','coreclr.dll','PresentationFramework.dll','tools/ffmpeg.exe','tools/ffprobe.exe','tools/wvunpack.exe')){
 if(-not(Test-Path -LiteralPath (Join-Path $payload $required))){throw ('Missing required payload file: '+$required)}
}
# Licence, notices and licence texts always come from this source revision.
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE.md') -Destination (Join-Path $payload 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $payload 'THIRD-PARTY-NOTICES.md') -Force
foreach($file in (Get-ChildItem -LiteralPath (Join-Path $repoRoot 'licenses') -Recurse -File)){
 $target=Join-Path (Join-Path $payload 'licenses') (Get-RelativePath (Join-Path $repoRoot 'licenses') $file.FullName)
 [void](New-Item -ItemType Directory -Path (Split-Path $target) -Force)
 Copy-Item -LiteralPath $file.FullName -Destination $target -Force
}
$buildScripts=Join-Path $payload 'licenses/sources/ffmpeg-build'
[void](New-Item -ItemType Directory -Path $buildScripts -Force)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'build-ffmpeg.ps1'),(Join-Path $PSScriptRoot 'ffmpeg/build-ffmpeg.sh') -Destination $buildScripts -Force
# The shipped FFmpeg must be the LGPL build whose exact source is included.
$ffmpegVersion=(& (Join-Path $payload 'tools/ffmpeg.exe') -hide_banner -version | Select-Object -First 2) -join "`n"
if($ffmpegVersion -notmatch 'ffmpeg version (\d+(\.\d+)+)-faemyr'){throw 'tools/ffmpeg.exe is not the Faemyr FFmpeg build (Installer/build-ffmpeg.ps1).'}
$ffmpegRelease=$Matches[1]
if($ffmpegVersion -match '--enable-(gpl|version3|nonfree)'){throw 'tools/ffmpeg.exe is not an LGPL-2.1 build.'}
foreach($required in @("licenses/sources/ffmpeg-$ffmpegRelease.tar.xz",'licenses/sources/taglib-sharp-2.3.0.0-source.tar.gz','licenses/FFmpeg-build.txt','licenses/FFmpeg-LGPL-2.1.txt','licenses/TagLibSharp-LGPL-2.1.txt','LICENSE.txt','THIRD-PARTY-NOTICES.md')){
 if(-not(Test-Path -LiteralPath (Join-Path $payload $required))){throw ('Missing licence or source file: '+$required)}
}
if((Get-Content -LiteralPath (Join-Path $payload 'licenses/FFmpeg-build.txt') -Raw) -notmatch [regex]::Escape("ffmpeg version $ffmpegRelease-faemyr")){throw 'licenses/FFmpeg-build.txt does not describe the shipped FFmpeg.'}
$signing=-not [string]::IsNullOrWhiteSpace($SignCertificateThumbprint)
$signingNote=if($signing){'Uygulama ve kurulum paketi Authenticode ile imzalanmıştır. / Authenticode-signed application and installer.'}
 else{'Uygulama ve kurulum paketi dijital olarak imzalanmamıştır. / The application and installer are unsigned.'}
$readme=@"
FAEMYR $version - Windows x64

KURULUM / INSTALLATION
Setup.exe dosyasını aç, kurulum klasörünü seç ve kısayol seçeneklerini belirle.
Başlat menüsü ve masaüstü kısayolları başlangıçta seçilidir. Ayrı .NET kurulumu gerekmez.
Open Setup.exe, choose the installation folder and shortcut options. No separate .NET installation is required.

PORTABLE ZIP
ZIP'in tümünü ayıkla ve Faemyr klasöründeki Faemyr.exe dosyasını aç.
Extract the whole ZIP and open Faemyr/Faemyr.exe. Keep the other files and folders beside it.

MÜZİK / MUSIC
Ayarlar > Müzik arşivi > Klasör ekle.
Settings > Music library > Add folder.

VERİLER / DATA
Arşiv, favoriler ve ayarlar Faemyr.exe yanındaki data klasöründe saklanır.
Güncellemeden önce uygulamayı kapat ve data klasörünü yedekle.
Kurulum güncellemeleri ve kaldırma işlemi data klasörünü silmez.
Portable sürümden geçerken Faemyr kapalıyken eski data klasörünü yeni Faemyr klasörüne kopyalayabilirsin.
Library, favorites and preferences are stored in the data folder beside Faemyr.exe.
Close Faemyr and back up data before updating. Updates and uninstall preserve this folder.
When switching from portable, copy your old data folder into the new installation with Faemyr closed.

Windows 10 1809+ / Windows 11, x64. Windows 10 üzerinde doğrudan test yapılmadı.
$signingNote
© 2026 Berkcan Kara. Tüm hakları saklıdır / All rights reserved. See LICENSE.txt.
Third-party notices: THIRD-PARTY-NOTICES.md. Licence texts and the corresponding
source code of FFmpeg and TagLibSharp are in the licenses folder.
"@
[IO.File]::WriteAllText((Join-Path $payload 'readme.txt'),$readme,[Text.UTF8Encoding]::new($false))
if($signing){
 $SignCertificateThumbprint=$SignCertificateThumbprint.Replace(' ','')
 if($SignCertificateThumbprint -notmatch '^[a-fA-F0-9]{40}$'){throw 'A valid code-signing certificate thumbprint is required.'}
 $certificate=Get-Item -LiteralPath ('Cert:\CurrentUser\My\'+$SignCertificateThumbprint) -ErrorAction Stop
 if(-not $certificate.HasPrivateKey){throw 'The signing certificate has no private key.'}
 if([string]::IsNullOrWhiteSpace($SignToolPath)){$SignToolPath=(Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue|Where-Object FullName -match '\\x64\\'|Sort-Object FullName -Descending|Select-Object -First 1).FullName}
 if(-not $SignToolPath -or -not(Test-Path -LiteralPath $SignToolPath)){throw 'signtool.exe was not found; pass -SignToolPath.'}
 $signArgs=@('sign','/sha1',$SignCertificateThumbprint,'/fd','sha256','/tr',$TimestampUrl,'/td','sha256')
 # Faemyr's own binaries; third-party tools keep their publishers' signatures.
 foreach($own in @('Faemyr.exe','Faemyr.dll')){
  $binary=Join-Path $payload $own
  & $SignToolPath @signArgs $binary
  if($LASTEXITCODE-ne 0){throw ('Signing failed: '+$own)}
  $verification=Get-AuthenticodeSignature -LiteralPath $binary
  if($verification.Status -ne 'Valid' -or $verification.SignerCertificate.Thumbprint -ne $SignCertificateThumbprint){throw ('Signature verification failed: '+$own)}
 }
}
$files=@(Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName)
if($files | Where-Object { (Get-RelativePath $payload $_.FullName)-match '(?i)(^|[\\/])(data|Source|bin|obj)([\\/]|$)|\.(pdb|db|db-wal|db-shm)$' }){throw 'Forbidden private or development files in payload.'}
$managed=@(foreach($file in $files){
 [ordered]@{Path=(Get-RelativePath $payload $file.FullName).Replace('\','/');Length=$file.Length;Sha256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
})
$manifest=[ordered]@{Schema=1;Version=$version;Files=$managed} | ConvertTo-Json -Depth 4
$manifestPath=Join-Path $payload 'faemyr-files.json'
[IO.File]::WriteAllText($manifestPath,$manifest,[Text.UTF8Encoding]::new($false))
$files+=Get-Item -LiteralPath $manifestPath
$compileArgs=@("/DAppVersion=$version","/DPayloadDir=$payload","/DReleaseDir=$outputRoot")
if($TestBuild){$compileArgs+='/DTestBuild'}
# Inno Setup signs the setup and its uninstaller through a named sign tool.
if($signing){$compileArgs+='/DSign';$compileArgs+=('/Sfaemyrsign="'+$SignToolPath+'" '+(($signArgs|ForEach-Object{if($_ -match '\s'){'"'+$_+'"'}else{$_}}) -join ' ')+' $f')}
& $CompilerPath @compileArgs (Join-Path $PSScriptRoot 'Faemyr.iss')
if($LASTEXITCODE-ne 0){throw 'Installer compilation failed.'}
if(-not $TestBuild -or $IncludeTestPortable){
 $zip=Join-Path $outputRoot ('Faemyr-'+$version+'-Windows-x64-Portable.zip')
 if(Test-Path -LiteralPath $zip){throw 'Portable archive already exists.'}
 $archive=[IO.Compression.ZipFile]::Open($zip,[IO.Compression.ZipArchiveMode]::Create)
 try{foreach($file in $files){$relative=(Get-RelativePath $payload $file.FullName).Replace('\','/');[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,('Faemyr/'+$relative),[IO.Compression.CompressionLevel]::Optimal)}}finally{$archive.Dispose()}
 $assets=@(Get-ChildItem -LiteralPath $outputRoot -File | Where-Object {$_.Name-match '\.(exe|zip)$'})
 $hashes=$assets | ForEach-Object {(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$_.Name}
 [IO.File]::WriteAllLines((Join-Path $outputRoot 'SHA256SUMS.txt'),[string[]]$hashes,[Text.UTF8Encoding]::new($false))
}
$setupFile=Get-ChildItem -LiteralPath $outputRoot -Filter '*-Setup.exe' -File|Select-Object -First 1
$setupSignature=if($setupFile){Get-AuthenticodeSignature -LiteralPath $setupFile.FullName}else{$null}
$signature=if($setupSignature){$setupSignature.Status.ToString()}else{'NoSetup'}
if($signing-and ($signature-ne 'Valid' -or $setupSignature.SignerCertificate.Thumbprint -ne $SignCertificateThumbprint)){throw ('The setup signature is not valid: '+$signature)}
if(-not $signing){Write-Warning 'Built unsigned: Windows SmartScreen will warn on install. Pass -SignCertificateThumbprint to sign.'}
[ordered]@{Version=$version;Payload=$payload;Files=$files.Count;UserDataIncluded=$false;BinarySha256=(Get-FileHash -LiteralPath (Join-Path $payload 'Faemyr.dll')).Hash;TestBuild=[bool]$TestBuild;FFmpeg=$ffmpegRelease+' (LGPL-2.1-or-later)';Signed=$signing;SetupSignature=$signature}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $outputRoot 'package-checks.json')
