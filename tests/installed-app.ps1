# Tests WinGestures as an installed app. CI ONLY: it creates an administrator account, allows Remote
# Desktop, installs to Program Files and switches desktops.
#
# CI signs in as the built-in Administrator, where everything runs elevated. So this creates an
# ordinary administrator account and signs it in over Remote Desktop to this same machine. That
# gives a real desktop with Explorer and programs at normal rights, and elevation through Windows
# (which approves without a prompt here, so the prompt itself is not tested). The script then runs
# again (-Inside) in that desktop, elevated, to control the test.
param([Parameter(Mandatory)] $Exe, [Parameter(Mandatory)] $OldExe, [Parameter(Mandatory)] $E2E, [Parameter(Mandatory)] $Latest, [switch] $Inside)
$ErrorActionPreference = 'Stop'
$work = 'C:\wgtest'

if (-not $Inside) {
    if (-not $env:GITHUB_ACTIONS) { throw 'CI only.' }
    Copy-Item $PSCommandPath "$work\test.ps1"
    Copy-Item $E2E "$work\e2e.exe"
    icacls $work /grant 'Users:(OI)(CI)M' | Out-Null
    $password = 'Wg!' + [guid]::NewGuid().ToString('N')
    "::add-mask::$password"
    New-LocalUser wgtest -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
    Add-LocalGroupMember Administrators wgtest
    # No first sign-in screens, and no question about the machine's own certificate.
    Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' EnableFirstLogonAnimation 0 -Type DWord
    New-Item 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\OOBE' -Force | Out-Null
    Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\OOBE' DisablePrivacyExperience 1 -Type DWord
    Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\ServerManager' DoNotOpenServerManagerAtLogon 1 -Type DWord
    New-Item 'HKCU:\Software\Microsoft\Terminal Server Client' -Force | Out-Null
    Set-ItemProperty 'HKCU:\Software\Microsoft\Terminal Server Client' AuthenticationLevelOverride 0 -Type DWord
    Set-ItemProperty 'HKCU:\Software\Microsoft\Terminal Server Client' RemoteDesktop_SuppressWhenMinimized 2 -Type DWord
    Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server' fDenyTSConnections 0
    Start-Service TermService
    Start-Sleep 2
    cmdkey /generic:TERMSRV/127.0.0.2 "/user:$env:COMPUTERNAME\wgtest" "/pass:$password" | Out-Null
    Start-Process mstsc '/v:127.0.0.2 /w:1000 /h:900'
    for ($i = 0; $i -lt 60 -and -not ((quser) -match 'wgtest.*Active'); $i++) { Start-Sleep 2 }
    if (-not ((quser) -match 'wgtest.*Active')) { throw 'the test account could not sign in' }
    Start-Sleep 20 # Explorer's first start
    # An open Remote Desktop window sends its own pointer position into the session, which looks like
    # a real mouse to the test. Minimized (and set above to keep the session drawing), it doesn't.
    Add-Type -Namespace Rdp -Name Window -MemberDefinition '[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);'
    Get-Process mstsc | ForEach-Object { [Rdp.Window]::ShowWindow($_.MainWindowHandle, 6) | Out-Null }
    Start-Sleep 2
    $action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-NoProfile -ExecutionPolicy Bypass -File $work\test.ps1 -Exe $Exe -OldExe $OldExe -E2E $work\e2e.exe -Latest $Latest -Inside"
    Register-ScheduledTask wgtest-control -Action $action -Principal (New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\wgtest" -LogonType Interactive -RunLevel Highest) | Out-Null
    Start-ScheduledTask wgtest-control
    for ($i = 0; $i -lt 300 -and -not (Test-Path "$work\result.txt"); $i++) { Start-Sleep 2 }
    if (Test-Path "$work\output.txt") { Get-Content "$work\output.txt" }
    if (-not (Test-Path "$work\result.txt")) { throw 'the test did not finish' }
    if ((Get-Content "$work\result.txt") -ne 'passed') { throw 'the installed app test failed' }
    return
}

if ($env:USERNAME -ne 'wgtest') { throw 'CI only.' }
Start-Transcript "$work\output.txt" | Out-Null
trap { if (-not $Inside) { break }; "ERROR $_ $($_.InvocationInfo.PositionMessage)"; Stop-Transcript | Out-Null; 'failed' | Set-Content "$work\result.txt"; exit 1 }
$script:failures = 0
function Check($ok, $what) {
    if ($ok) { "   PASS $what" } else { "   FAIL $what"; $script:failures++ }
}
function WaitUntil([scriptblock] $test, $seconds = 20) {
    for ($i = 0; $i -lt $seconds * 4; $i++) { if (& $test) { return $true }; Start-Sleep -Milliseconds 250 }
    return $false
}

Add-Type @'
using System; using System.Diagnostics; using System.Runtime.InteropServices; using System.Text;
public static class Win {
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint a, out IntPtr t);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr t, int c, IntPtr b, int n, out int r);
  [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr s, uint i);
  [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr s);
  public static string Rights(int pid) {
    IntPtr t; if (!OpenProcessToken(Process.GetProcessById(pid).Handle, 8, out t)) return "unknown";
    var b = Marshal.AllocHGlobal(256); int r; GetTokenInformation(t, 25, b, 256, out r);
    var sid = Marshal.ReadIntPtr(b); int n = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
    int level = Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(n - 1)));
    return level >= 0x3000 ? "admin" : level == 0x2000 ? "normal" : "0x" + level.ToString("X");
  }
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  public static RECT Bounds(string title) { RECT r; GetWindowRect(FindWindow(null, title), out r); return r; }
  public static bool Exists(string title) { return FindWindow(null, title) != IntPtr.Zero; }
  public static bool Click(string title, string button) {
    IntPtr found = IntPtr.Zero;
    EnumChildWindows(FindWindow(null, title), (h, l) => { var s = new StringBuilder(256); GetWindowText(h, s, 256); if (s.ToString() == button) { found = h; return false; } return true; }, IntPtr.Zero);
    return found != IntPtr.Zero && PostMessage(found, 0xF5, IntPtr.Zero, IntPtr.Zero); // BM_CLICK
  }
}
'@

Add-Type -AssemblyName System.Drawing
function Picture($title, $name) {
    Start-Sleep 1
    $r = [Win]::Bounds($title)
    if ($r.R -le $r.L) { return }
    $bitmap = [Drawing.Bitmap]::new($r.R - $r.L, $r.B - $r.T)
    $g = [Drawing.Graphics]::FromImage($bitmap)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $bitmap.Size)
    $bitmap.Save("C:\wgtest\$name.png")
}

$dir = Join-Path $env:ProgramFiles 'WinGestures'
$installed = Join-Path $dir 'WinGestures.exe'
$data = Join-Path $env:APPDATA 'WinGestures'
$ini = Join-Path $data 'settings.ini'
$log = Join-Path $data 'logs\WinGestures.log'
$link = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\WinGestures.lnk'
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinGestures'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$task = "WinGestures $sid"
function RunKey { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').WinGestures }
function TaskExists { [bool](Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) }
function Running { @(Get-Process WinGestures -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session) }
function RunningAs($rights) { $p = Running; $p.Count -eq 1 -and $p[0].Path -eq $installed -and [Win]::Rights($p[0].Id) -eq $rights }
function State { (Running | ForEach-Object { "$($_.Id) $($_.Path) $([Win]::Rights($_.Id))" }) -join '; ' }
function Settings($text) { New-Item -ItemType Directory -Force $data | Out-Null; Set-Content $ini $text -NoNewline }
function WaitForHook($since) { WaitUntil { (Test-Path $log) -and (@(Select-String $log -Pattern 'mouse hook installed').Count -gt $since) } | Out-Null; Start-Sleep 3 }
function HookCount { if (Test-Path $log) { @(Select-String $log -Pattern 'mouse hook installed').Count } else { 0 } }

# Runs a command with normal rights, in this same sign-in; returns its exit code.
function AsUser([string] $command) {
    $id = [guid]::NewGuid().ToString('N')
    $out = "$work\$id.out"; $done = "$work\$id.done"
    $full = "`$ErrorActionPreference = 'Stop'; `$global:LASTEXITCODE = 0; `$c = 0; & { try { $command; `$script:c = `$LASTEXITCODE } catch { `"refused: `$_`"; `$script:c = 99 } } *> '$out'; Set-Content '$done' `$c"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($full))
    $action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-NoProfile -WindowStyle Hidden -EncodedCommand $encoded"
    Register-ScheduledTask "wgtest-$id" -Action $action -Principal (New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$env:USERNAME" -LogonType Interactive -RunLevel Limited) | Out-Null
    Start-ScheduledTask "wgtest-$id"
    $finished = WaitUntil { (Test-Path $done) -and (Get-Content $done) } 90
    Unregister-ScheduledTask "wgtest-$id" -Confirm:$false
    if (Test-Path $out) { Get-Content $out | ForEach-Object { Write-Host "     $_" } }
    if (-not $finished) { Write-Host "   (timed out: $command)"; return -1 }
    return [int](Get-Content $done)
}
function Setup($exe, $arguments) { AsUser "`$p = Start-Process '$exe' -ArgumentList '$arguments' -PassThru; `$null = `$p.Handle; `$p.WaitForExit(); `$global:LASTEXITCODE = `$p.ExitCode" }
"== The test desktop"
$session = (Get-Process -Id $PID).SessionId
$explorer = @(Get-Process explorer | Where-Object SessionId -eq $session)
"   user $env:USERNAME, this script: $([Win]::Rights($PID)), Explorer: $(($explorer | ForEach-Object { [Win]::Rights($_.Id) }) -join ', ')"
Check ($explorer.Count -ge 1 -and -not ($explorer | Where-Object { [Win]::Rights($_.Id) -ne 'normal' })) 'Explorer runs with normal rights'

"== Install without administrator mode"
if (Test-Path "$data\logs") { Remove-Item "$data\logs" -Recurse -Force }
$common = "DirectSwitching=true`nDebugLogging=true`nCheckForUpdates=false`n"
Settings $common
Copy-Item $Exe "$work\WinGestures (1).exe"
AsUser "Start-Process '$work\WinGestures (1).exe'" | Out-Null
Check (WaitUntil { [Win]::Exists('Set up WinGestures') }) 'opening a downloaded copy offers to install it'
Picture 'Set up WinGestures' setup
[Win]::Click('Set up WinGestures', 'Run without installing') | Out-Null
Check (WaitUntil { (Get-Content $ini -Raw) -match 'RunWithoutInstalling=true' }) 'Run without installing works and is remembered'
WaitForHook 0
Settings "DirectSwitching=true`nDebugLogging=true`n" # automatic updates left at their default
AsUser "Start-Process '$work\WinGestures (1).exe'" | Out-Null
WaitUntil { [Win]::Exists('Set up WinGestures') } | Out-Null
Start-Sleep 1
Check ([Win]::Click('Set up WinGestures', 'Install updates automatically')) 'unticked Install updates automatically (on by default)'
Start-Sleep 1
Check ([Win]::Click('Set up WinGestures', 'Install')) 'clicked Install'
Check (WaitUntil { [Win]::Exists('WinGestures') } 40) 'setup says it is installed'
Picture 'WinGestures' installed
[Win]::Click('WinGestures', 'OK') | Out-Null
Check (WaitUntil { @(Get-Process 'WinGestures (1)' -ErrorAction SilentlyContinue).Count -eq 0 }) 'the downloaded copy has stopped'
Check (@(Select-String $log -Pattern 'ending the running copy').Count -eq 0) 'it exited when asked, without being killed'
Check (WaitUntil { RunningAs 'normal' }) "the installed copy runs with normal rights ($(State))"
Check ((Get-Content $ini -Raw) -match 'CheckForUpdates=true' -and (Get-Content $ini -Raw) -match 'InstallUpdatesAutomatically=false') 'automatic updates are off, but it still checks'
Check ((RunKey) -eq "`"$installed`" --startup") "starts at sign-in ($(RunKey))"
Check (Test-Path $link) 'it is in the Start menu'
$entry = Get-ItemProperty $uninstallKey -ErrorAction SilentlyContinue
Check ($entry.DisplayName -eq 'WinGestures' -and $entry.DisplayVersion) "it is in Windows' list of apps (version $($entry.DisplayVersion))"
Check (-not (TaskExists)) 'there is no scheduled task'
WaitForHook 1
"-- the problem: an administrator window in front"
& $E2E --admin-window blocked | Out-Host
Check ($LASTEXITCODE -eq 0) 'without administrator mode Windows blocks gestures there'

"== Turn on Work in administrator apps in Settings"
AsUser "Start-Process '$installed'" | Out-Null
Check (WaitUntil { [Win]::Exists('WinGestures Settings') }) 'opening WinGestures again shows its Settings'
$hooks = HookCount
Picture 'WinGestures Settings' settings
Check ([Win]::Click('WinGestures Settings', 'Work in administrator apps')) 'ticked the box'
Start-Sleep 1
Check ([Win]::Click('WinGestures Settings', 'OK')) 'clicked OK'
Check (WaitUntil { RunningAs 'admin' } 40) "it restarted with administrator rights ($(State))"
Check (TaskExists) 'the scheduled task exists'
Check ($null -eq (RunKey)) 'the normal start-up entry is gone'
$xml = [xml](Export-ScheduledTask -TaskName $task)
Check ($xml.Task.Triggers.LogonTrigger -ne $null -and $xml.Task.Triggers.LogonTrigger.Enabled -ne 'false') 'the task starts it at sign-in'
WaitForHook $hooks
"-- priority: $((Running)[0].PriorityClass)"
Check ((Running)[0].PriorityClass -eq 'Normal') 'it runs at normal priority'
& $E2E --admin-window works | Out-Host
Check ($LASTEXITCODE -eq 0) 'gestures work with an administrator window in front'
"-- all gestures, with WinGestures as administrator and Explorer with normal rights"
& $E2E | Out-Host
Check ($LASTEXITCODE -eq 0) 'the full end-to-end test passes'
AsUser "Start-Process '$installed'" | Out-Null
Check (WaitUntil { [Win]::Exists('WinGestures Settings') }) 'opening it from a normal program shows the administrator copy''s Settings'
[Win]::Click('WinGestures Settings', 'Cancel') | Out-Null
Check (RunningAs 'admin') "still one copy, as administrator ($(State))"

"== A normal program must not be able to use the administrator copy"
Check ((AsUser "Set-Content '$dir\planted.txt' x") -ne 0 -and -not (Test-Path "$dir\planted.txt")) 'it cannot write to the install folder'
Check ((AsUser "Move-Item '$installed' '$dir\x.exe'") -ne 0 -and (Test-Path $installed)) 'it cannot replace the exe'
Check ((AsUser "schtasks.exe /change /tn '$task' /disable; if (`$LASTEXITCODE) { throw 'refused' }") -ne 0) 'it cannot change the task'
Check ((AsUser "schtasks.exe /delete /f /tn '$task'; if (`$LASTEXITCODE) { throw 'refused' }") -ne 0 -and (TaskExists)) 'it cannot delete the task'
# Redirect the log folder into a protected one: the administrator copy must not follow it with its rights.
$protected = Join-Path $env:ProgramFiles 'wgprotected'
New-Item -ItemType Directory -Force $protected | Out-Null
AsUser "Rename-Item '$data\logs' logs.real; cmd /c mklink /J '$data\logs' '$protected'" | Out-Null
Check ((Get-Item "$data\logs").LinkType -eq 'Junction') 'the log folder now points into Program Files'
AsUser "Start-Process '$installed'" | Out-Null
WaitUntil { [Win]::Exists('WinGestures Settings') } | Out-Null
[Win]::Click('WinGestures Settings', 'Invert scroll direction (mouse down scrolls up)') | Out-Null
Start-Sleep 1
[Win]::Click('WinGestures Settings', 'OK') | Out-Null # logs "settings applied"
Start-Sleep 3
Check (@(Get-ChildItem $protected).Count -eq 0) 'nothing was written there with administrator rights'
Check ((Get-Content $ini -Raw) -match 'InvertScroll=true') 'settings are still saved'
Check ((Get-Acl $ini).GetOwner([Security.Principal.SecurityIdentifier]).Value -eq $sid) 'the settings file belongs to the user, not to Administrators'
cmd /c rmdir "$data\logs"
Rename-Item "$data\logs.real" logs
Remove-Item $protected -Recurse -Force

"== Turn it off again"
AsUser "Start-Process '$installed'" | Out-Null
WaitUntil { [Win]::Exists('WinGestures Settings') } | Out-Null
Start-Sleep 1
[Win]::Click('WinGestures Settings', 'Work in administrator apps') | Out-Null
Start-Sleep 1
[Win]::Click('WinGestures Settings', 'OK') | Out-Null
Check (WaitUntil { RunningAs 'normal' } 40) "it restarted with normal rights ($(State))"
Check (-not (TaskExists)) 'the task is gone'
Check ((RunKey) -eq "`"$installed`" --startup") 'it still starts at sign-in'

"== Updates: administrator mode, automatic updates turned off"
Settings (($common -replace 'CheckForUpdates=false', 'CheckForUpdates=true') + "InstallUpdatesAutomatically=false`n")
$checks = @(Select-String $log -Pattern 'newer than 0.0.1').Count
$code = Setup $OldExe '--install --start-with-windows --work-as-admin --quiet'
Check ($code -eq 0 -and (WaitUntil { RunningAs 'admin' })) "installed the 0.0.1 build, in administrator mode ($(State))"
Check (WaitUntil { @(Select-String $log -Pattern 'newer than 0.0.1').Count -gt $checks } 100) "it noticed that $Latest is available"
Start-Sleep 15
Check ((Get-Item $installed).VersionInfo.FileVersion -like '0.0.1*' -and (RunningAs 'admin')) 'it did not install it'
Check (-not (Test-Path "$dir\update")) 'it did not even download it'

"== Updates: administrator mode (silent)"
Settings ($common -replace 'CheckForUpdates=false', 'CheckForUpdates=true')
$code = Setup $OldExe '--install --start-with-windows --work-as-admin --quiet'
Check ($code -eq 0 -and (WaitUntil { RunningAs 'admin' })) "installed the 0.0.1 build over it, in administrator mode ($(State))"
Check ((Get-Item $installed).VersionInfo.FileVersion -like '0.0.1*') 'version 0.0.1 is installed'
Check (WaitUntil { (Get-Item $installed -ErrorAction SilentlyContinue).VersionInfo.FileVersion -like "$Latest*" } 120) "it updated itself to $Latest without a prompt"
Check (WaitUntil { RunningAs 'admin' }) "and still runs as administrator ($(State))"
Check ((Get-ItemProperty $uninstallKey).DisplayVersion -eq $Latest) "Windows' list shows the new version"
Check (-not (Test-Path "$data\update")) 'the download never touched the user''s folder'

"== Updates: normal rights (asks once)"
Settings ($common + "RunWithoutInstalling=true`n")
$code = Setup $OldExe '--install --quiet'
Check ($code -eq 0 -and (WaitUntil { RunningAs 'normal' })) "installed 0.0.1 over the running $Latest, without administrator mode ($(State))"
Check (-not (TaskExists) -and $null -eq (RunKey)) 'no task and no start-up entry'
Check ((Get-Content $ini -Raw) -match 'RunWithoutInstalling=false') 'an earlier Run without installing no longer applies'
$code = AsUser "`$p = Start-Process '$installed' -ArgumentList '--setup-step update --quiet' -Verb RunAs -PassThru; `$null = `$p.Handle; `$p.WaitForExit(); `$global:LASTEXITCODE = `$p.ExitCode"
Check ($code -eq 0 -and (Get-Item $installed).VersionInfo.FileVersion -like "$Latest*") "the update step installed $Latest (exit code $code)"

"== Uninstall"
$code = Setup $Exe '--install --start-with-windows --work-as-admin --quiet'
Check ($code -eq 0 -and (WaitUntil { RunningAs 'admin' })) "this build is installed again ($(State))"
$code = Setup $installed '--uninstall --quiet'
Check ($code -eq 0) "uninstall succeeded (exit code $code)"
Check (WaitUntil { (Running).Count -eq 0 }) 'it stopped running'
Check (WaitUntil { -not (Test-Path $dir) } 60) 'the install folder is gone'
Check (-not (TaskExists)) 'the task is gone'
Check (-not (Test-Path $link)) 'the Start menu entry is gone'
Check (-not (Test-Path $uninstallKey)) 'it is gone from Windows'' list of apps'
Check ($null -eq (RunKey)) 'the start-up entry is gone'
Check (Test-Path $ini) 'the settings were kept'

"== WinGestures log"
Get-Content $log -Tail 80 | Where-Object { $_ -notmatch ' DEBUG ' }
if ($script:failures) { "INSTALLED APP: $($script:failures) CHECK(S) FAILED" } else { 'INSTALLED APP: ALL PASSED' }
Stop-Transcript | Out-Null
$(if ($script:failures) { 'failed' } else { 'passed' }) | Set-Content "$work\result.txt"
