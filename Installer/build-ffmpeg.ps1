param(
 # The official, signature-verified source tarball, e.g. ffmpeg-9.0.3.tar.xz
 # from https://ffmpeg.org/releases/.
 [Parameter(Mandatory=$true)][string]$SourceArchive,
 # An MSYS2 installation with: make diffutils pkgconf
 # mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-nasm mingw-w64-ucrt-x86_64-zlib
 [Parameter(Mandatory=$true)][string]$MsysRoot,
 # A new, empty directory. Receives ffmpeg.exe, ffprobe.exe, FFmpeg-build.txt
 # and configure-output.txt.
 [Parameter(Mandatory=$true)][string]$OutputDirectory
)
# Builds Faemyr's LGPL, audio-only FFmpeg tools; see ffmpeg/build-ffmpeg.sh.
$ErrorActionPreference='Stop'
$archive=(Resolve-Path -LiteralPath $SourceArchive).Path
$bash=Join-Path $MsysRoot 'usr\bin\bash.exe'
$cygpath=Join-Path $MsysRoot 'usr\bin\cygpath.exe'
if(-not(Test-Path -LiteralPath $bash)){throw 'MSYS2 bash was not found.'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
if((Test-Path -LiteralPath $out) -and (Get-ChildItem -LiteralPath $out -Force | Select-Object -First 1)){throw 'The output directory must be new or empty.'}
[void](New-Item -ItemType Directory -Path $out -Force)
$work=Join-Path $out 'work'
[void](New-Item -ItemType Directory -Path $work)
# The script must have LF line endings for bash.
$script=Join-Path $work 'build-ffmpeg.sh'
[IO.File]::WriteAllText($script,(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ffmpeg\build-ffmpeg.sh') -Raw).Replace("`r`n","`n"),[Text.UTF8Encoding]::new($false))
function ConvertTo-MsysPath([string]$Path){(& $cygpath -u $Path).Trim()}
$name=[IO.Path]::GetFileName($archive) -replace '\.tar\.(xz|bz2|gz)$',''
$env:MSYSTEM='UCRT64';$env:CHERE_INVOKING='1'
# Compiler warnings go to stderr; Windows PowerShell 5.1 would turn them into
# errors, so bash merges them into stdout and only the exit code decides.
$command="exec 2>&1; set -e; cd '$(ConvertTo-MsysPath $work)'; tar -xf '$(ConvertTo-MsysPath $archive)'; bash build-ffmpeg.sh '$name' build '$(ConvertTo-MsysPath $out)'"
& $bash -lc $command
if($LASTEXITCODE-ne 0){throw 'The FFmpeg build failed.'}
foreach($tool in 'ffmpeg.exe','ffprobe.exe'){if(-not(Test-Path -LiteralPath (Join-Path $out $tool))){throw ('Missing '+$tool)}}
Remove-Item -LiteralPath $work -Recurse -Force
Get-ChildItem -LiteralPath $out | Select-Object Name,Length
