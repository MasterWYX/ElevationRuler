# Runs one host regression script in a separate ORD process on a copy of a drawing.
#
# Isolation: the process gets its own preference root (-ws_USTN_HOMEROOT) inside the staging folder, so its
# preference files are written there, not to the user's. A staged dfltdb.cfg, included after the user's
# Personal.ucf, loads the harness and points the definition-library variable at a copy of the library.
# The user's Personal.ucf is still read by the host (its location cannot be redirected) but never written:
# the harness redirects the plugin's own configuration write to a staged file before exercising it.
# The user's open session and original drawing are not touched.
#
# Usage: powershell -File run-isolated.ps1 -Script <script.txt> -Stage <staging folder> [-Dgn <drawing>]
# The staging folder must already hold the ElevationScale.*.dll under test and ERHarness.dll.
#
# Deployment check (no script): powershell -File run-isolated.ps1 -PluginDir <folder> -NoLibraryVariable -Stage <folder>
# The staging folder then holds only ERProbe.dll (verify/DeployProbe), which references no plugin assembly.
param(
    [string]$Script = '',
    [string]$Stage = (Join-Path $env:TEMP 'ERStage'),
    [string]$Dgn = 'C:\Users\WYX\Desktop\test.dgn',
    [string]$HostExe = 'D:\Program Files\Bentley\OpenRoadsUltimateChina 2025.00\OpenRoadsUltimateChina\OpenRoadsUltimateChina.exe',
    [string]$Library = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'ElevationRuler\ElevationScaleLibrary.xml'),
    # Deployment check: the probe loads the plugin with MDL LOAD "<full path>" from this folder, which is NOT
    # put on MS_ADDINPATH, then reports where the three assemblies came from and whether the tools start.
    [string]$PluginDir = '',
    # Leave the definition-library variable undefined so the plugin falls back to its default library.
    [switch]$NoLibraryVariable,
    # Deployment check on a machine that has never been configured for the plugin: rebuild MS_ADDINPATH from the
    # user's configuration file without the entries that hold the plugin.
    [switch]$CleanAddinPath,
    # Deployment check of the configured way: append the plugin folder to MS_ADDINPATH and load the plugin by name.
    # Without this switch the folder stays off the search path and the probe tries to load it by full path.
    [switch]$PluginOnAddinPath,
    [string]$UserCfg = (Join-Path $env:LOCALAPPDATA 'Bentley\OpenRoadsUltimateChina\25.0.0\prefs\Personal.ucf'),
    [int]$TimeoutSec = 300
)
$ErrorActionPreference = 'Stop'
$direct = $PluginDir -ne ''
if ($direct -eq ($Script -ne '')) { throw 'Give either -Script (regression) or -PluginDir (deployment check)' }
$pluginHome = if ($direct) { $PluginDir } else { $Stage }
$addin = if ($direct) { 'ERProbe' } else { 'ERHarness' }
foreach ($n in 'ElevationScale.Ord.dll', 'ElevationScale.UI.dll', 'ElevationScale.Core.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $pluginHome $n))) { throw "Plugin folder is missing $n" }
    if ($direct -and (Test-Path -LiteralPath (Join-Path $Stage $n))) { throw "Staging folder must not hold $n in a deployment check" }
}
if (-not (Test-Path -LiteralPath (Join-Path $Stage "$addin.dll"))) { throw "Staging folder is missing $addin.dll" }
if (-not $NoLibraryVariable -and -not (Test-Path -LiteralPath $Library)) { throw "Definition library to copy was not found: $Library" }

$run = Join-Path $Stage 'script.txt'
$log = "$run.log"
$copy = Join-Path $Stage 'ERTestRun.dgn'             # the harness and the probe only run on files named ERTest*
$homeDir = Join-Path $Stage 'home'
$prefs = Join-Path $homeDir 'prefs'
$libraryCopy = Join-Path $Stage 'ERTestLibrary.xml'
$utf8 = New-Object Text.UTF8Encoding($false)
function Fwd([string]$p) { $p.Replace('\', '/') }

if (-not $direct) {
    # %OUT% becomes the staging folder. The plugin is loaded by full path from the staging folder and the script
    # ends with an assertion that the loaded assemblies really come from there.
    $scriptText = [IO.File]::ReadAllText($Script, [Text.Encoding]::UTF8).Replace('%OUT%', $Stage)
    if ($scriptText -match '(?m)^keyin MDL LOAD ElevationScale\.Ord\.dll\s*$') {
        $scriptText = [regex]::Replace($scriptText, '(?m)^keyin MDL LOAD ElevationScale\.Ord\.dll[ \t]*(\r?)$',
            ('keyin MDL LOAD "' + (Join-Path $Stage 'ElevationScale.Ord.dll').Replace('$', '$$') + '"$1'))
        $scriptText = $scriptText.TrimEnd() + "`r`nassert-stage-plugin`r`n"
    }
    [IO.File]::WriteAllText($run, $scriptText, $utf8)
}
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
if (Test-Path -LiteralPath $homeDir) { Remove-Item -LiteralPath $homeDir -Recurse -Force }
[void](New-Item -ItemType Directory -Path $prefs)
Copy-Item -LiteralPath $Dgn -Destination $copy -Force
$staged = @('ER_ROUTE_DFLTDB = 1')
if ($CleanAddinPath) {
    # The user's file is only read. Its MS_ADDINPATH lines are repeated here without the plugin folders; the
    # leading "=" line replaces the value the user's file built.
    $lines = @(Get-Content -LiteralPath $UserCfg -Encoding UTF8 | Where-Object { $_ -match '^\s*MS_ADDINPATH\s*[=<>]' })
    if ($lines.Count -eq 0 -or $lines[0] -notmatch '^\s*MS_ADDINPATH\s*=') { throw 'The user configuration does not define MS_ADDINPATH completely; a clean search path cannot be derived from it' }
    $kept = @($lines | Where-Object {
            $value = ($_ -replace '^\s*MS_ADDINPATH\s*[=<>]\s*', '').Trim()
            $value -match '\$\(' -or -not (Test-Path -LiteralPath (Join-Path $value 'ElevationScale.Ord.dll'))
        })
    if ($kept.Count -eq 0 -or $kept[0] -notmatch '^\s*MS_ADDINPATH\s*=') { throw 'Unexpected MS_ADDINPATH layout in the user configuration' }
    Write-Output "Clean search path: dropped $($lines.Count - $kept.Count) plugin folder(s) from MS_ADDINPATH for this process"
    $staged += $kept
}
$staged += @(
    "MS_ADDINPATH < $(Fwd $Stage)/",
    "MS_DGNAPPS > $addin")
if ($PluginOnAddinPath) {
    if (-not $direct) { throw '-PluginOnAddinPath belongs to the deployment check' }
    $staged += "MS_ADDINPATH > $(Fwd $PluginDir)/"
}
if ($NoLibraryVariable) { $staged += '%undef CIMROADS_ELEVATION_SCALEBAR_DEFFILE' }
else {
    Copy-Item -LiteralPath $Library -Destination $libraryCopy -Force
    $staged += "CIMROADS_ELEVATION_SCALEBAR_DEFFILE = $libraryCopy"
}
# msconfig.cfg includes <prefs>/dfltdb.cfg at User level after the user's Personal.ucf (which the host locates
# itself and cannot be redirected). The staged file therefore wins: staging folder first in MS_ADDINPATH,
# harness loaded with the drawing, library variable pointing at the copy.
[IO.File]::WriteAllLines((Join-Path $prefs 'dfltdb.cfg'), $staged, (New-Object Text.UTF8Encoding($true)))

Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices;
namespace ERIsolated {
  public static class Win {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);

    // Confirms the alert of the given process. Messages are posted to that window only: the foreground
    // window and the mouse are left alone. The alert has no child windows, so positions are used.
    // Two layouts occur:
    //   - one button, bottom centre (no active WorkSet is remembered);
    //   - two options and "Open" / "Cancel" (cache.ucf remembers an active WorkSpace / WorkSet): the second
    //     option, "open as No WorkSet", is chosen so the run does not depend on the user's active WorkSet.
    // The clicks for both layouts are posted in turn; each falls on empty space in the other layout.
    static void Click(IntPtr h, int x, int y) {
      IntPtr at = (IntPtr)((y << 16) | (x & 0xffff));
      PostMessage(h, 0x0200, IntPtr.Zero, at);
      PostMessage(h, 0x0201, (IntPtr)1, at);
      PostMessage(h, 0x0202, IntPtr.Zero, at);
    }
    public static string ConfirmAlert(int pid, string[] titles) {
      string hit = null;
      EnumWindows((h, l) => {
        uint p; GetWindowThreadProcessId(h, out p);
        if (p != (uint)pid || !IsWindowVisible(h)) return true;
        var t = new StringBuilder(200); GetWindowTextW(h, t, 200);
        if (Array.IndexOf(titles, t.ToString()) < 0) return true;
        RECT r; GetClientRect(h, out r);
        Click(h, 22, r.B - 52);
        Click(h, r.R - 179, r.B - 24);
        Click(h, r.R / 2, r.B - 21);
        hit = t.ToString();
        return false;
      }, IntPtr.Zero);
      return hit;
    }

    // Titles of the visible top-level windows of the process, to explain a run that never started.
    public static string Titles(int pid) {
      var list = new System.Collections.Generic.List<string>();
      EnumWindows((h, l) => {
        uint p; GetWindowThreadProcessId(h, out p);
        if (p != (uint)pid || !IsWindowVisible(h)) return true;
        var t = new StringBuilder(200); GetWindowTextW(h, t, 200);
        if (t.Length > 0) list.Add("'" + t + "'");
        return true;
      }, IntPtr.Zero);
      return string.Join(", ", list);
    }
  }
}
'@
# "No WorkSet Alert" in Chinese, built from code points so the script does not depend on its own encoding.
$alerts = @((-join [char[]](0x6CA1, 0x6709, 0x5DE5, 0x4F5C, 0x96C6, 0x8B66, 0x62A5)), 'No WorkSet Alert')

if ($direct) {
    $dll = Join-Path $PluginDir 'ElevationScale.Ord.dll'
    $env:ER_PROBE_LOG = $log
    $env:ER_PROBE_PLUGIN = $PluginDir
    $env:ER_PROBE_ON_PATH = if ($PluginOnAddinPath) { '1' } else { '0' }
    $env:ER_PROBE_EXPECT_LOAD = if ($PluginOnAddinPath) { '1' } else { $null }
    # By full path: the MDL LOAD key-in, then the key-in the MDL dialog issues when a file is browsed to.
    $env:ER_PROBE_KEYINS = if ($PluginOnAddinPath) { 'MDL LOAD ElevationScale.Ord.dll' } else { "MDL LOAD `"$dll`"|MDL DLOGLOAD `"$dll`"" }
}
else { $env:ER_HARNESS_SCRIPT = $run }
$process = $null
$text = ''
try {
    $process = Start-Process -FilePath $HostExe -ArgumentList @($copy, "-ws_USTN_HOMEROOT=$(Fwd $homeDir)/") -PassThru
    Write-Output "Isolated ORD pid=$($process.Id)"
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    $nextAlertCheck = Get-Date
    while ((Get-Date) -lt $deadline) {
        $process.Refresh()
        if ($process.HasExited) { Write-Output "Isolated ORD exited: $($process.ExitCode)"; break }
        if (Test-Path -LiteralPath $log) {
            $s = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite')
            $r = New-Object IO.StreamReader($s)
            try { $text = $r.ReadToEnd() } finally { $r.Dispose() }
            if ($text -match '(?m) DONE\s*$|REFUSED|FATAL') { break }
        }
        if ($text -notmatch 'START' -and (Get-Date) -ge $nextAlertCheck) {
            # A fresh preference root has no WorkSet, so the host asks for confirmation before opening the drawing.
            $nextAlertCheck = (Get-Date).AddSeconds(5)
            if ([ERIsolated.Win]::ConfirmAlert($process.Id, $alerts)) { Write-Output 'Confirmed the No WorkSet alert of the isolated host' }
        }
        Start-Sleep -Milliseconds 700
    }
    if ($text -notmatch 'START' -and -not $process.HasExited) {
        Write-Output "The test add-in never started. Visible windows of the isolated host: $([ERIsolated.Win]::Titles($process.Id))"
    }
}
finally {
    $env:ER_HARNESS_SCRIPT = $null
    $env:ER_PROBE_LOG = $null
    $env:ER_PROBE_PLUGIN = $null
    $env:ER_PROBE_ON_PATH = $null
    $env:ER_PROBE_EXPECT_LOAD = $null
    $env:ER_PROBE_KEYINS = $null
    if ($process) {
        $process.Refresh()
        # The copy may hold unsaved changes; only the process started here is ended.
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force; [void]$process.WaitForExit(15000) }
    }
    if (Test-Path -LiteralPath $copy) { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue }
}
$name = if ($direct) { 'direct-load' } else { [IO.Path]::GetFileNameWithoutExtension($Script) }
$out = Join-Path $Stage "$name.log"
[IO.File]::WriteAllText($out, $text, $utf8)
Remove-Item -LiteralPath $homeDir -Recurse -Force -ErrorAction SilentlyContinue
$done = $text -match '(?m) DONE\s*$'
$pass = ([regex]::Matches($text, '(?m)^\s*\d+\s+PASS')).Count
$fail = ([regex]::Matches($text, '(?m)^\s*\d+\s+(FAIL|ERROR|FATAL)')).Count
Write-Output "${name}: done=$done pass=$pass fail=$fail log=$out"
if (-not $done -or $fail -gt 0) { exit 1 }
