param(
 # The packaged Faemyr.exe: it answers with its own trusted keys and updater code.
 [Parameter(Mandatory=$true)][string]$Application,
 [Parameter(Mandatory=$true)][string]$Sums,
 # The signature to check; it is deleted unless it is accepted.
 [Parameter(Mandatory=$true)][string]$Signature,
 [Parameter(Mandatory=$true)][string]$Tag,
 # Where an accepted signature is published, normally SHA256SUMS.txt.sig.
 [Parameter(Mandatory=$true)][string]$Destination,
 [string]$DataDirectory,
 [int]$TimeoutSeconds=60,
 # Tests only: turn cleanup methods off to check that the others still end the
 # verifier and everything it started. TaskKill then runs a command that fails.
 [ValidateSet('JobObject','ProcessSnapshot','Cim','TaskKill')][string[]]$DisableCleanup=@()
)
# Asks the packaged application whether installed copies of it would accept the
# signed checksum list, and publishes the signature only on a yes. Works in
# Windows PowerShell 5.1 and PowerShell 7.
$ErrorActionPreference='Stop'

# A Windows job holds the verifier and every process it starts, so a timeout can
# end them all at once, without listing them through WMI (which may be denied).
# The process snapshot lists parent and child ids directly from Windows, for
# anything that is not in the job.
$nativeSource=@'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class FaemyrVerifierProcesses
{
    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr attributes, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    public static IntPtr NewJob() { return CreateJobObject(IntPtr.Zero, IntPtr.Zero); }
    public static bool Assign(IntPtr job, IntPtr process) { return job != IntPtr.Zero && AssignProcessToJobObject(job, process); }
    public static bool Terminate(IntPtr job) { return job != IntPtr.Zero && TerminateJobObject(job, 1); }
    public static void Close(IntPtr job) { if (job != IntPtr.Zero) CloseHandle(job); }

    // Pairs of (process id, parent id) for every process; null if Windows refuses.
    public static List<KeyValuePair<int, int>> Parents()
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) return null;
        try
        {
            var result = new List<KeyValuePair<int, int>>();
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                result.Add(new KeyValuePair<int, int>((int)entry.ProcessId, (int)entry.ParentProcessId));
            return result;
        }
        finally { CloseHandle(snapshot); }
    }
}
'@
$native=$false
try{
 if(-not ('FaemyrVerifierProcesses' -as [type])){Add-Type -TypeDefinition $nativeSource}
 $native=$true
}catch{}

# Ends a verifier that ran out of time and every process it started. Returns the
# ids of any that are still running. Nothing in here may throw: the caller's
# timeout message is the error to report.
function Stop-VerifierTree([Diagnostics.Process]$Root,[datetime]$Started,[IntPtr]$Job){
 # 1. List the tree while the parent ids still lead to the children: from the
 #    process snapshot, or through WMI if that is unavailable.
 $pairs=$null
 if($native -and $DisableCleanup -notcontains 'ProcessSnapshot'){try{$pairs=[FaemyrVerifierProcesses]::Parents()}catch{}}
 if($null -eq $pairs -and $DisableCleanup -notcontains 'Cim'){
  try{$pairs=@(Get-CimInstance Win32_Process -Property ProcessId,ParentProcessId -ErrorAction Stop | ForEach-Object {New-Object 'Collections.Generic.KeyValuePair[int,int]' ([int]$_.ProcessId),([int]$_.ParentProcessId)})}catch{}
 }
 $tree=New-Object Collections.Generic.List[int]
 $tree.Add($Root.Id)
 if($pairs){
  for($i=0;$i -lt $tree.Count;$i++){
   foreach($pair in $pairs){
    if($pair.Value -ne $tree[$i] -or $tree.Contains($pair.Key)){continue}
    # Only processes started after the verifier, so a reused id is never touched.
    try{if([Diagnostics.Process]::GetProcessById($pair.Key).StartTime -ge $Started){$tree.Add($pair.Key)}}catch{}
   }
  }
 }
 # 2. The job: the verifier and everything it started, at once.
 if($Job -ne [IntPtr]::Zero){try{[void][FaemyrVerifierProcesses]::Terminate($Job)}catch{}}
 # 3. taskkill. In Windows PowerShell 5.1 its error text would become a
 #    terminating error under 'Stop', so it runs with 'Continue' and is ignored.
 try{
  & {
   $ErrorActionPreference='Continue'
   if($DisableCleanup -contains 'TaskKill'){& cmd.exe /d /c 'echo ERROR: taskkill is not available here. 1>&2 & exit /b 1' 2>&1 | Out-Null}
   else{& (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $Root.Id /T /F 2>&1 | Out-Null}
  }
 }catch{}
 # 4. Whatever is still running, directly, children first.
 $left=@()
 for($i=$tree.Count-1;$i -ge 0;$i--){
  $running=$null
  try{$running=[Diagnostics.Process]::GetProcessById($tree[$i])}catch{continue}
  try{
   if($running.StartTime -ge $Started -and -not $running.HasExited){$running.Kill();[void]$running.WaitForExit(5000)}
   if(-not $running.HasExited){$left+=$tree[$i]}
  }catch{try{if(-not $running.HasExited){$left+=$tree[$i]}}catch{}}
 }
 $left
}

if(Test-Path -LiteralPath $Destination){throw ('The signature already exists: '+$Destination)}
$job=[IntPtr]::Zero
try{
 if($native -and $DisableCleanup -notcontains 'JobObject'){try{$job=[FaemyrVerifierProcesses]::NewJob()}catch{}}
 $start=New-Object Diagnostics.ProcessStartInfo $Application
 $start.Arguments=('--verify-update-signature "{0}" "{1}" {2}' -f $Sums,$Signature,$Tag)
 $start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.RedirectStandardError=$true
 if($DataDirectory){$start.EnvironmentVariables['FAEMYR_DATA_DIRECTORY']=$DataDirectory}
 # A little before the start, so the verifier and its children all count as newer.
 $started=(Get-Date).AddSeconds(-1)
 $process=[Diagnostics.Process]::Start($start)
 # Into the job at once; whatever it starts from now on is in the job too.
 if($job -ne [IntPtr]::Zero){try{if(-not [FaemyrVerifierProcesses]::Assign($job,$process.Handle)){[FaemyrVerifierProcesses]::Close($job);$job=[IntPtr]::Zero}}catch{$job=[IntPtr]::Zero}}
 # Read the error stream in the background, so the time limit counts from the
 # start and a check that hangs with the stream open still runs into it.
 $errorText=$process.StandardError.ReadToEndAsync()
 if(-not $process.WaitForExit($TimeoutSeconds*1000)){
  # The whole process tree, so no child keeps running or holds the stream open.
  $left=@(Stop-VerifierTree $process $started $job)
  $timeout='The packaged application did not answer the signature check within '+$TimeoutSeconds+' seconds.'
  if($left.Count){$timeout+=' These processes could not be stopped: '+($left -join ', ')+'.'}
  throw $timeout
 }
 $process.WaitForExit()
 $message=if($errorText.Wait(5000)){$errorText.Result.Trim()}else{''}
 if($process.ExitCode -ne 0){throw ('The packaged application does not accept this signature, so installed copies would refuse the release (exit '+$process.ExitCode+'): '+$message)}
 Move-Item -LiteralPath $Signature -Destination $Destination
}finally{
 # Nothing the verifier started outlives the check, whatever its answer.
 if($job -ne [IntPtr]::Zero){try{[void][FaemyrVerifierProcesses]::Terminate($job);[FaemyrVerifierProcesses]::Close($job)}catch{}}
 if(Test-Path -LiteralPath $Signature){Remove-Item -LiteralPath $Signature -Force}
}
