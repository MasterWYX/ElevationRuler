# 在独立 ORD 实例中运行验收脚本。不接触用户已打开的会话与原图。
# 用法: powershell -File run.ps1 -Script <脚本> [-Dgn <源图>] [-KeepOpen]
param(
    [Parameter(Mandatory)][string]$Script,
    [string]$Dgn = 'C:\Users\WYX\Desktop\elevation ruler.dgn',
    [string]$HostExe = 'D:\Program Files\Bentley\OpenRoadsUltimateChina 2025.00\OpenRoadsUltimateChina\OpenRoadsUltimateChina.exe',
    [string]$PluginDir = 'D:\WYX-AI Study\ElevationRuler\dist\ORDCN2025-Interact',
    [int]$TimeoutSec = 240
)
$ErrorActionPreference = 'Stop'
$work = Join-Path $env:TEMP 'ERH'
$copy = Join-Path $work ("ERTest{0:HHmmss}.dgn" -f (Get-Date))
$run = Join-Path $work 'script.txt'
$log = "$run.log"
Copy-Item -LiteralPath $Dgn -Destination $copy
Copy-Item -LiteralPath $Script -Destination $run -Force
# MDL LOAD 对托管插件只接受 MS_ADDINPATH 中的短名，验收器临时放到插件目录，结束后移除。
$dll = Join-Path $PluginDir 'ERHarness.dll'
Copy-Item -LiteralPath "$work\ERHarness.dll" -Destination $dll -Force
if (Test-Path $log) { Remove-Item -LiteralPath $log }

Add-Type -AssemblyName UIAutomationClient
Add-Type -Name Win -Namespace ERRun -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,int m,int w,int l);
'@
$A = [Windows.Automation.AutomationElement]
$env:ER_HARNESS_SCRIPT = $run
# 仅在启动期间把插件搜索路径指向待测目录，窗口就绪后立即还原，不影响用户下次启动的版本。
$ucf = Join-Path $env:LOCALAPPDATA 'Bentley\OpenRoadsUltimateChina\25.0.0\prefs\Personal.ucf'
$ucfBytes = [IO.File]::ReadAllBytes($ucf)
$ucfText = [IO.File]::ReadAllText($ucf)
$dirRx = 'MS_ADDINPATH > D:/WYX-AI Study/ElevationRuler/dist/[^/\r\n]+/'
if ($ucfText -notmatch $dirRx) { throw '未找到插件搜索路径' }
[IO.File]::WriteAllText($ucf, [regex]::Replace($ucfText, $dirRx, 'MS_ADDINPATH > ' + $PluginDir.Replace('\', '/') + '/'), (New-Object Text.UTF8Encoding $true))
try {
$p = Start-Process $HostExe -ArgumentList @($copy) -PassThru
$title = [IO.Path]::GetFileName($copy)
for ($i = 0; $i -lt 60 -and $p.MainWindowTitle -notlike "$title*"; $i++) { Start-Sleep 2; $p.Refresh() }
}
finally { [IO.File]::WriteAllBytes($ucf, $ucfBytes) }
if ($p.MainWindowTitle -notlike "$title*") { throw "窗口未就绪: $($p.MainWindowTitle)" }
Start-Sleep 4
$main = $A::FromHandle($p.MainWindowHandle)
function KeyinBox { $A::RootElement.FindAll('Children', (New-Object Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id))) | ForEach-Object { $_; $_.FindAll('Children', [Windows.Automation.Condition]::TrueCondition) } | Where-Object { $_.Current.Name -eq '键入命令' } | Select-Object -First 1 }
function ByName($n) { $main.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition($A::NameProperty, $n))) }

$loaded = $false
for ($try = 0; $try -lt 4 -and -not $loaded; $try++) {
    $el = $null
    for ($i = 0; $i -lt 30 -and -not $el; $i++) { $el = ByName 'VpWindow 1'; if (-not $el) { Start-Sleep 1 } }
    if (-not $el) { continue }
    $v = $el.Current
    if ($v.ProcessId -ne $p.Id) { throw 'wrong view' }
    $k = KeyinBox
    if (-not $k) {
        [void][ERRun.Win]::PostMessage($v.NativeWindowHandle, 256, 120, 0x430001)
        [void][ERRun.Win]::PostMessage($v.NativeWindowHandle, 257, 120, 0xC0430001)
        Start-Sleep 2
        $k = KeyinBox
    }
    if ($k) {
        $h = $k.Current.NativeWindowHandle
        foreach ($c in "MDL LOAD ERHarness.dll".ToCharArray()) { [void][ERRun.Win]::PostMessage($h, 258, [int]$c, 1) }
        Start-Sleep -Milliseconds 500
        [void][ERRun.Win]::PostMessage($h, 256, 13, 0x1C0001)
        [void][ERRun.Win]::PostMessage($h, 257, 13, 0xC01C0001)
    }
    for ($i = 0; $i -lt 8 -and -not $loaded; $i++) { Start-Sleep 1; $loaded = Test-Path $log }
}
if ($loaded) {
    $end = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $end -and -not $p.HasExited -and -not (Select-String -LiteralPath $log -Pattern ' DONE$|REFUSED|FATAL' -Quiet)) { Start-Sleep 1 }
}
"pid=$($p.Id) loaded=$loaded exited=$($p.HasExited)"
if (Test-Path $log) { Get-Content -LiteralPath $log -Encoding UTF8 }
# 副本可能有未保存修改；仅结束本脚本启动的进程。
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; $p.WaitForExit(15000) | Out-Null }
Remove-Item -LiteralPath $copy -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $dll -ErrorAction SilentlyContinue
