#Requires -Version 7.2
[CmdletBinding()]
param(
 [Parameter(Mandatory)][string]$BaselinePortable,
 [Parameter(Mandatory)][string]$BaselineSetup,
 [Parameter(Mandatory)][string]$CandidatePackage,
 [string]$OutputDirectory = (Join-Path $PSScriptRoot '../.artifacts/update-integration'),
 [string]$TestFilter = '*'
)
class FixtureUnavailableException : System.Exception {
 FixtureUnavailableException([string]$Message) : base($Message) {}
}
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'These tests require Windows.' }
$BaselinePortable = (Resolve-Path -LiteralPath $BaselinePortable).Path
$BaselineSetup = (Resolve-Path -LiteralPath $BaselineSetup).Path
$CandidatePackage = (Resolve-Path -LiteralPath $CandidatePackage).Path
$root = (New-Item -ItemType Directory -Path (Join-Path $OutputDirectory ("run-" + [guid]::NewGuid().ToString('N').Substring(0, 8))) -Force).FullName
$results = [Collections.Generic.List[object]]::new()
$processes = [Collections.Generic.List[Diagnostics.Process]]::new()
$exe = 'Faemyr.exe'
$dll = 'Faemyr.dll'
$pending = '.faemyr-transaction'
$none = '2147483647'
Set-Content -LiteralPath (Join-Path $root 'fixture-root.marker') -Value 'Isolated FAEMYR update test'
$candidateInfo = Get-Content -LiteralPath (Join-Path $CandidatePackage 'package-checks.json') -Raw | ConvertFrom-Json
if (-not $candidateInfo.TestBuild -or $candidateInfo.Version -ne '1.0.3') { throw 'Use the 1.0.3 integration fixture package.' }
$candidate = Join-Path $root 'host'
Copy-Item -LiteralPath (Join-Path $CandidatePackage 'payload-1.0.3') -Destination $candidate -Recurse
$candidateExe = Join-Path $candidate $exe
$archive = Join-Path $root 'Faemyr-1.0.3-Windows-x64-Portable.zip'
# Test packages carry a -TEST suffix; the suite stores them under release names
# the way the updater would after downloading.
Copy-Item -LiteralPath (Join-Path $CandidatePackage 'Faemyr-1.0.3-Windows-x64-Portable-TEST.zip') -Destination $archive
$base = Join-Path $root 'baseline'
[IO.Compression.ZipFile]::ExtractToDirectory($BaselinePortable, $base)
$oldSource = Join-Path $base 'Faemyr'

function Assert-That([bool]$Condition, [string]$Message) {
 if (-not $Condition) { throw $Message }
}
function New-Case([string]$Name) {
 $folder = (New-Item -ItemType Directory -Path (Join-Path $root $Name)).FullName
 [pscustomobject]@{ Root = $folder; Target = (Join-Path $folder 'Müzik çalar'); Report = (Join-Path $folder 'report'); Data = (Join-Path $folder 'arşiv verisi') }
}
function Start-Fixture($Case, [string]$Program, [string[]]$Arguments, [hashtable]$Overrides = @{}) {
 $info = [Diagnostics.ProcessStartInfo]::new($Program)
 $info.WorkingDirectory = $Case.Root
 $info.UseShellExecute = $false
 $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
 foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
 foreach ($key in @('FAEMYR_DATA_DIRECTORY','LYRA_DATA_DIRECTORY','AHENK_DATA_DIRECTORY','FAEMYR_UPDATE_KEEP_DATA_VARIABLE','FAEMYR_UPDATE_WORKING_DIRECTORY')) {
  [void]$info.Environment.Remove($key)
 }
 foreach ($key in @('UPDATE','BACKUP','LYRICS','ARTIST_PHOTOS','ARTIST_BIOGRAPHY','SCROBBLING')) { $info.Environment["FAEMYR_${key}_OFFLINE"] = '1' }
 $info.Environment['FAEMYR_DATA_DIRECTORY'] = $Case.Data
 $info.Environment['FAEMYR_UPDATE_WORKING_DIRECTORY'] = $Case.Root
 $info.Environment['FAEMYR_UPDATE_TEST_ROOT'] = $root
 $info.Environment['FAEMYR_UPDATE_TEST_REPORT'] = $Case.Report
 foreach ($key in $Overrides.Keys) {
  if ($null -eq $Overrides[$key]) { [void]$info.Environment.Remove($key) }
  else { $info.Environment[$key] = [string]$Overrides[$key] }
 }
 $process = [Diagnostics.Process]::Start($info)
 if (-not $process) { throw "Could not launch $Program" }
 $processes.Add($process)
 return $process
}
function Exit-Code([Diagnostics.Process]$Process, [int]$Timeout = 90000) {
 if (-not $Process.WaitForExit($Timeout)) { throw "Process $($Process.Id) timed out." }
 return $Process.ExitCode
}
function Stop-Fixture([Diagnostics.Process]$Process) {
 if (-not $Process.HasExited) { $Process.Kill(); [void]$Process.WaitForExit(10000) }
}
function Wait-ForFile([string]$Path, [int]$Timeout = 45000) {
 $watch = [Diagnostics.Stopwatch]::StartNew()
 while (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
  if ($watch.ElapsedMilliseconds -ge $Timeout) { throw "Timed out waiting for $Path" }
  Start-Sleep -Milliseconds 75
 }
}
function Copy-Baseline($Case) {
 Copy-Item -LiteralPath $oldSource -Destination $Case.Target -Recurse
}
function Binary-Hash($Case) {
 return (Get-FileHash -LiteralPath (Join-Path $Case.Target $dll)).Hash
}
function Version-Of($Case) {
 return [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Case.Target $dll)).ProductVersion.Split('+')[0]
}
function Apply-Portable($Case, [hashtable]$Environment = @{}, [string]$Parent = $none, [switch]$Relaunch, [string]$Helper = $candidateExe) {
 $arguments = @('--apply-update',$Case.Target,$Parent)
 if (-not $Relaunch) { $arguments += '--no-relaunch' }
 return Start-Fixture $Case $Helper $arguments $Environment
}
function Recover($Case, [hashtable]$Environment = @{}) {
 return Exit-Code (Start-Fixture $Case $candidateExe @('--recover-update',$Case.Target,'--no-relaunch') $Environment)
}
function Assert-Baseline($Case, [string]$Hash) {
 Assert-That ((Binary-Hash $Case) -eq $Hash) 'The original Faemyr.dll changed.'
 Assert-That ((Version-Of $Case) -eq '1.0.2') 'The original Faemyr version changed.'
}
function Get-Startup($Case) {
 $watch = [Diagnostics.Stopwatch]::StartNew()
 do {
  $entry = Get-ChildItem -LiteralPath $Case.Report -Filter 'startup-*.json' -File -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($entry) { return Get-Content -LiteralPath $entry.FullName -Raw | ConvertFrom-Json }
  Start-Sleep -Milliseconds 75
 } while ($watch.ElapsedMilliseconds -lt 10000)
 throw 'The updated application did not report a healthy startup.'
}
function Stop-Started($Case, $Startup) {
 $process = Get-Process -Id $Startup.pid -ErrorAction Stop
 Assert-That ($process.Path -eq (Join-Path $Case.Target $exe)) 'The startup report refers to a different executable.'
 try { Stop-Fixture $process } finally { $process.Dispose() }
}
function Check-Data($Case, [hashtable]$Before, [string]$DataFolder) {
 foreach ($name in $Before.Keys) {
  Assert-That ((Get-FileHash -LiteralPath (Join-Path $DataFolder $name)).Hash -eq $Before[$name]) "User data changed: $name"
 }
}
function Seed-Data($Case, [hashtable]$Environment, [string]$DataFolder) {
 Assert-That ((Exit-Code (Start-Fixture $Case $candidateExe @('--update-fixture') $Environment)) -eq 0) 'Could not seed fixture library.'
 $hashes = @{}
 foreach ($name in @('library.db','favorites.json','playlists.json','player-settings.json','fixture-track.flac')) {
  $hashes[$name] = (Get-FileHash -LiteralPath (Join-Path $DataFolder $name)).Hash
 }
 return $hashes
}
function Test-Case([string]$Name, [scriptblock]$Test) {
 if ($Name -notlike $TestFilter) { return }
 $watch = [Diagnostics.Stopwatch]::StartNew()
 try {
  & $Test
  $results.Add([pscustomobject]@{ Name = $Name; Passed = $true; Status = 'Passed'; Seconds = [math]::Round($watch.Elapsed.TotalSeconds,2) })
  Write-Host "PASS $Name"
 } catch [FixtureUnavailableException] {
  $results.Add([pscustomobject]@{ Name = $Name; Passed = $null; Status = 'Blocked'; Seconds = [math]::Round($watch.Elapsed.TotalSeconds,2); Error = $_.ToString() })
  Write-Host "BLOCKED $Name -- $_"
 } catch {
  $results.Add([pscustomobject]@{ Name = $Name; Passed = $false; Status = 'Failed'; Seconds = [math]::Round($watch.Elapsed.TotalSeconds,2); Error = $_.ToString() })
  Write-Host "FAIL $Name -- $_"
 }
 ConvertTo-Json -InputObject $results.ToArray() | Set-Content -LiteralPath (Join-Path $root 'results.json')
}

try {
 Test-Case 'Forced termination during staging' {
  $case = New-Case 'stage'; Copy-Baseline $case
  $before = Binary-Hash $case
  $worker = Apply-Portable $case @{ FAEMYR_UPDATE_TEST_PAUSE = 'stage-copy' }
  Wait-ForFile (Join-Path $case.Report 'stage-copy.checkpoint')
  Stop-Fixture $worker
  Assert-Baseline $case $before
  Assert-That (-not (Test-Path -LiteralPath (Join-Path $case.Target $pending))) 'A live transaction started before staging was durable.'
  Assert-That ((Recover $case) -eq 0) 'The stale staging folder could not be recovered.'
  Assert-That (@(Get-ChildItem -LiteralPath $case.Target -Directory -Filter '.faemyr-stage-*').Count -eq 0) 'An abandoned staging folder was retained.'
 }
 foreach ($phase in @('copy','moved')) {
  Test-Case "Forced termination during $phase and independent recovery" {
   $case = New-Case $phase; Copy-Baseline $case
   $before = Binary-Hash $case
   $worker = Apply-Portable $case @{ FAEMYR_UPDATE_TEST_PAUSE = $phase }
   Wait-ForFile (Join-Path $case.Report "$phase.checkpoint")
   Stop-Fixture $worker
   $journal = Join-Path $case.Target "$pending/journal.json"
   Wait-ForFile $journal
   if ($phase -eq 'copy') {
    $partial = Get-Item -LiteralPath (Join-Path $case.Target "$pending/working.part")
    Assert-That ($partial.Length -gt 0 -and $partial.Length -le 4096) 'No interrupted write was present.'
   }
   if ($phase -eq 'moved') {
    $staged = Join-Path $case.Target "$pending/payload/$exe"
    Assert-That ((Exit-Code (Start-Fixture $case $staged @('--recover-update',$case.Target,'--no-relaunch'))) -eq 0) 'Recovery from the staged executable failed.'
    Assert-That (Test-Path -LiteralPath $staged -PathType Leaf) 'The recovery process removed its own executable.'
   }
   Assert-That ((Recover $case) -eq 0) 'Recovery process failed.'
   Assert-Baseline $case $before
   Assert-That (-not (Test-Path -LiteralPath $journal)) 'A completed rollback left a live journal.'
  }
 }
 Test-Case 'Two faults including rollback and repeated recovery' {
  $case = New-Case 'second-fault'; Copy-Baseline $case
  $before = Binary-Hash $case
  $worker = Apply-Portable $case @{ FAEMYR_UPDATE_TEST_FAULT = 'moved'; FAEMYR_UPDATE_TEST_SECOND_FAULT = 'rollback' }
  Assert-That ((Exit-Code $worker) -ne 0) 'The two faults did not fail the update.'
  $journal = Join-Path $case.Target "$pending/journal.json"
  $staged = Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json
  Assert-That ($staged.Phase -eq 3) 'The journal did not retain an unfinished rollback.'
  Assert-That (@(Get-ChildItem -LiteralPath (Join-Path $case.Target "$pending/backup") -File -Recurse).Count -gt 0) 'The rollback backup was deleted.'
  Assert-That ((Recover $case) -eq 0 -and (Recover $case) -eq 0) 'Retry or repeated recovery failed.'
  Assert-Baseline $case $before
 }
 Test-Case 'Real parent process timeout without relaunch' {
  $case = New-Case 'timeout'; Copy-Baseline $case
  $before = Binary-Hash $case
  $old = Start-Fixture $case (Join-Path $case.Target $exe) @()
  try {
   Assert-That ($old.WaitForInputIdle(15000) -and -not $old.HasExited) 'The original Faemyr did not start.'
   $worker = Apply-Portable $case @{ FAEMYR_UPDATE_TEST_WAIT = '350' } -Parent $old.Id.ToString() -Relaunch
   Assert-That ((Exit-Code $worker) -ne 0 -and -not $old.HasExited) 'The updater touched the running parent.'
   $other = @(Get-Process -Name Faemyr -ErrorAction SilentlyContinue | Where-Object Path -eq (Join-Path $case.Target $exe))
   Assert-That ($other.Count -eq 1) 'The updater launched a duplicate application.'
   Assert-Baseline $case $before
   Assert-That (-not (Test-Path -LiteralPath (Join-Path $case.Target $pending))) 'Timeout modified the target.'
  } finally { Stop-Fixture $old }
 }
 Test-Case 'Locked DLL preflight' {
  $case = New-Case 'locked-dll'; Copy-Baseline $case
  $before = Binary-Hash $case
  $binary = Join-Path $case.Target $dll
  $lock = [IO.File]::Open($binary,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
  try { Assert-That ((Exit-Code (Apply-Portable $case)) -ne 0) 'A locked DLL was accepted.' }
  finally { $lock.Dispose() }
  Assert-Baseline $case $before
  Assert-That (-not (Test-Path -LiteralPath (Join-Path $case.Target $pending))) 'A sharing violation created a live transaction.'
 }
 Test-Case 'NTFS ACL preflight' {
  $case = New-Case 'acl'; Copy-Baseline $case
  $before = Binary-Hash $case
  $binary = Join-Path $case.Target $dll
  $acl = Get-Acl -LiteralPath $binary
  try {
   $restricted = Get-Acl -LiteralPath $binary
   $sid = [Security.Principal.SecurityIdentifier]::new('S-1-1-0')
   $denied = [Security.AccessControl.FileSystemRights]'Write, Delete'
   $restricted.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,$denied,'Deny'))
   Set-Acl -LiteralPath $binary -AclObject $restricted
   $effective = (Get-Acl -LiteralPath $binary).GetAccessRules($true,$false,[Security.Principal.SecurityIdentifier])
   if (-not @($effective | Where-Object { $_.IdentityReference -eq $sid -and $_.AccessControlType -eq 'Deny' -and ($_.FileSystemRights -band $denied) -eq $denied }).Count) {
    throw [FixtureUnavailableException]::new('Windows did not persist the fixture ACL. The updater was not tested against the missing deny rule.')
   }
   Assert-That ((Exit-Code (Apply-Portable $case)) -ne 0) 'An ACL-protected DLL was accepted.'
  } finally { Set-Acl -LiteralPath $binary -AclObject $acl }
  Assert-Baseline $case $before
  Assert-That (-not (Test-Path -LiteralPath (Join-Path $case.Target $pending))) 'An ACL violation created a live transaction.'
 }
 Test-Case 'Insufficient available space preflight' {
  $case = New-Case 'low-space'; Copy-Baseline $case
  $before = Binary-Hash $case
  Assert-That ((Exit-Code (Apply-Portable $case @{ FAEMYR_UPDATE_TEST_SPACE = '0' })) -ne 0) 'Insufficient disk space was accepted.'
  Assert-Baseline $case $before
  Assert-That (-not (Test-Path -LiteralPath (Join-Path $case.Target $pending))) 'The space failure created a live transaction.'
 }
 Test-Case 'Reparse point in an application path' {
  $case = New-Case 'reparse'; Copy-Baseline $case
  $before = Binary-Hash $case
  $tools = Join-Path $case.Target 'tools'
  $redirect = Join-Path $case.Root 'redirected'
  Move-Item -LiteralPath $tools -Destination $redirect
  try { [void](New-Item -ItemType Junction -Path $tools -Target $redirect) }
  catch {
   $errorType = $_.Exception
   if ($errorType -is [UnauthorizedAccessException] -or $errorType.HResult -eq -2147024891 -or
       ($errorType -is [ComponentModel.Win32Exception] -and $errorType.NativeErrorCode -in @(5,1314))) {
    throw [FixtureUnavailableException]::new('Windows refused to create the fixture junction.')
   }
   throw
  }
  $ffmpeg = Join-Path $redirect 'ffmpeg.exe'
  $hash = (Get-FileHash -LiteralPath $ffmpeg).Hash
  Assert-That ((Exit-Code (Apply-Portable $case)) -ne 0) 'A junction was accepted.'
  Assert-That ((Get-FileHash -LiteralPath $ffmpeg).Hash -eq $hash) 'The junction destination changed.'
  Assert-Baseline $case $before
 }
 Test-Case 'Concurrent updater processes for the same target' {
  $case = New-Case 'concurrent'; Copy-Baseline $case
  $before = Binary-Hash $case
  $first = Apply-Portable $case @{ FAEMYR_UPDATE_TEST_PAUSE = 'prepared' }
  try {
   Wait-ForFile (Join-Path $case.Report 'prepared.checkpoint')
   Assert-That ((Exit-Code (Apply-Portable $case) 10000) -ne 0) 'A second updater acquired the installation.'
  } finally { Stop-Fixture $first }
  Assert-That ((Recover $case) -eq 0) 'Recovery failed after mutex abandonment.'
  Assert-Baseline $case $before
 }
 Test-Case 'Real portable ZIP upgrade, startup and old/custom data variables' {
  $case = New-Case 'portable'; Copy-Baseline $case
  Assert-That ((Exit-Code (Start-Fixture $case $candidateExe @('--update-unpack-fixture',$archive))) -eq 0) 'Real portable archive extraction failed.'
  $unpacked = Get-Content -LiteralPath (Join-Path $case.Report 'unpacked.txt') -Raw
  $environment = @{ FAEMYR_DATA_DIRECTORY = $null; LYRA_DATA_DIRECTORY = 'arşiv verisi'; AHENK_DATA_DIRECTORY = 'eski arşiv' }
  $data = Seed-Data $case $environment $case.Data
  Set-Content -LiteralPath (Join-Path $case.Target 'kişisel dosya.txt') -Value 'keep'
  $old = Start-Fixture $case (Join-Path $case.Target $exe) @() $environment
  Assert-That ($old.WaitForInputIdle(15000) -and -not $old.HasExited) 'The original portable app did not start.'
  $worker = Apply-Portable $case $environment -Parent $old.Id.ToString() -Relaunch -Helper (Join-Path $unpacked $exe)
  if (-not $old.CloseMainWindow()) { Stop-Fixture $old }
  Assert-That ((Exit-Code $worker) -eq 0) 'Portable upgrade or healthy restart failed.'
  $startup = Get-Startup $case
  Assert-That ($startup.version -eq '1.0.3' -and $startup.data -eq $case.Data -and $startup.workingDirectory -eq $case.Root) 'The portable startup used the wrong version, data path or working directory.'
  Assert-That ($null -eq $startup.faemyr -and $startup.lyra -eq 'arşiv verisi' -and $startup.ahenk -eq 'eski arşiv') 'Data directory environment variables changed.'
  Assert-That ((Version-Of $case) -eq '1.0.3') 'The portable executable did not upgrade.'
  Assert-That ((Get-Content -LiteralPath (Join-Path $case.Target 'kişisel dosya.txt')) -eq 'keep') 'A user-added file was altered.'
  Assert-That (-not (Test-Path -LiteralPath (Join-Path $case.Target $pending))) 'A healthy portable update retained the transaction.'
  Stop-Started $case $startup
  Check-Data $case $data $case.Data
 }
 Test-Case 'New version crashes before confirming startup' {
  $case = New-Case 'startup-crash'; Copy-Baseline $case
  $before = Binary-Hash $case
  $worker = Apply-Portable $case @{ FAEMYR_UPDATE_TEST_CRASH_STARTUP = '1' } -Relaunch
  Assert-That ((Exit-Code $worker) -ne 0) 'A crashed startup was considered healthy.'
  Assert-Baseline $case $before
  Assert-That (-not (Test-Path -LiteralPath (Join-Path $case.Target $pending))) 'The crash did not finish rollback.'
 }
 Test-Case 'Legacy 1.0.2 portable handoff preserves the effective data path' {
  $case = New-Case 'legacy-handoff'; Copy-Baseline $case
  $environment = @{
   FAEMYR_DATA_DIRECTORY = $case.Data
   FAEMYR_UPDATE_KEEP_DATA_VARIABLE = '0'
   FAEMYR_UPDATE_WORKING_DIRECTORY = $null
   LYRA_DATA_DIRECTORY = 'arşiv verisi'
  }
  $data = Seed-Data $case $environment $case.Data
  $worker = Apply-Portable $case $environment -Relaunch
  Assert-That ((Exit-Code $worker) -eq 0) 'The previous launcher protocol could not finish upgrading.'
  $startup = Get-Startup $case
  Assert-That ($startup.data -eq $case.Data -and $startup.lyra -eq 'arşiv verisi') 'The previous launcher protocol changed the effective data directory.'
  Stop-Started $case $startup
  Check-Data $case $data $case.Data
 }
 Test-Case 'Real Inno setup upgrade, cancellation and healthy restart in a custom directory' {
  $case = New-Case 'installer'
  $initial = Start-Fixture $case $BaselineSetup @('/VERYSILENT','/NORESTART','/NOCLOSEAPPLICATIONS','/SP-','/TASKS=',"/DIR=$($case.Target)","/LOG=$($case.Root)/baseline.log")
  Assert-That ((Exit-Code $initial) -eq 0 -and (Version-Of $case) -eq '1.0.2') 'The baseline Inno installer failed.'
  $before = Binary-Hash $case
  $data = Seed-Data $case @{} $case.Data
  $workspace = (New-Item -ItemType Directory -Path (Join-Path $root ("downloads/update-" + [guid]::NewGuid().ToString('N'))) -Force).FullName
  $setup = Join-Path $workspace 'Faemyr-1.0.3-Windows-x64-Setup.exe'
  Copy-Item -LiteralPath (Join-Path $CandidatePackage 'Faemyr-1.0.3-Windows-x64-Setup-TEST.exe') -Destination $setup
  $arguments = @('--apply-setup-update',$case.Target,$none,$setup,'1.0.3')
  $abort = Start-Fixture $case $candidateExe ($arguments + '--no-relaunch') @{ FAEMYR_UPDATE_TEST_CANCEL_SETUP = '1' }
  Assert-That ((Exit-Code $abort) -ne 0) 'An aborted installer was treated as successful.'
  Assert-Baseline $case $before
  $worker = Start-Fixture $case $candidateExe $arguments
  Assert-That ((Exit-Code $worker) -eq 0) 'Inno update or verified relaunch failed.'
  Wait-ForFile (Join-Path $workspace 'setup-ready.json')
  $startup = Get-Startup $case
  Assert-That ($startup.version -eq '1.0.3' -and $startup.data -eq $case.Data -and $startup.faemyr -eq $case.Data) 'The setup relaunched the wrong installation or data path.'
  Assert-That ((Version-Of $case) -eq '1.0.3') 'The custom installation was not upgraded.'
  Stop-Started $case $startup
  Check-Data $case $data $case.Data
 }
 Test-Case 'Download over loopback TCP with disconnect, cancel, idle timeout and concurrent downloads' {
  $case = New-Case 'download'
  $worker = Start-Fixture $case $candidateExe @('--update-network-fixture')
  Assert-That ((Exit-Code $worker) -eq 0) "Download integration failed. Inspect $($case.Report)."
 }
} finally {
 foreach ($process in $processes) { Stop-Fixture $process; $process.Dispose() }
 # Some tested updater modes intentionally launch the installed child. Stop
 # only children in this run's private root, never the user's installations.
 Get-Process -Name Faemyr -ErrorAction SilentlyContinue |
  Where-Object { $_.Path -and $_.Path.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase) } |
  ForEach-Object { Stop-Fixture $_; $_.Dispose() }
 Write-Host "Results: $(Join-Path $root 'results.json')"
}
if ($results.Count -eq 0 -or @($results | Where-Object { -not $_.Passed }).Count) { exit 1 }
