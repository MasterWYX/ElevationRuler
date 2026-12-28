# Renders the manager for each UI font and DPI and lists every editor or section frame that is cut off.
# Build first: dotnet build verify\LayoutProbe -c Release [-p:PluginDir=<folder with the three plugin DLLs>]
# DPI other than 96 is simulated inside a DPI-unaware process; PNGs go to the given folder.
param([string]$Out = (Join-Path $env:TEMP 'ERLayout'), [int[]]$Dpis = @(96, 120, 144), [string[]]$Fonts = @('Segoe UI', 'Microsoft YaHei UI', 'SimSun', 'Tahoma', 'Microsoft Sans Serif'), [switch]$Adjust)
$d = $PSScriptRoot; [void](New-Item -ItemType Directory -Path $Out -Force)
$exe = "$d\bin\Release\net48\LayoutProbe.exe"
$rows = foreach ($fn in $Fonts) {
    foreach ($dpi in $Dpis) {
        $n = ($fn -replace ' ', '') + "-$dpi" + $(if ($Adjust) { '-adjust' })
        $a = @("$Out\$n.png", '--font', $fn, '--quiet')
        if ($dpi -ne 96) { $a += @('--sim', "$dpi") }
        if ($Adjust) { $a += '--adjust' }
        $o = & $exe @a
        $why = ($o -match '^  BAD') | ForEach-Object {
            if ($_ -match 'frame') { ($_ -replace '^.*pane=\S+ ', '') } else { ($_ -split '\}')[-1].Trim() }
        } | ForEach-Object { $_ -replace '\{.*?\}', '' -replace '\d+px', 'Npx' } | Select-Object -Unique
        [pscustomobject]@{
            Font = $fn; Dpi = $dpi
            Form = (($o -match '^form=')[0] -replace '^form=\{Width=(\d+), Height=(\d+)\}.*', '$1x$2')
            Cols = (($o -match '^cols=')[0] -replace '^cols=(\S+) .*', '$1')
            Scroll = (($o -match '^params')[0] -replace '^.*scroll=', '')
            Bad = (($o -match '^BAD=')[0] -replace 'BAD=', '')
            Why = ($why -join ' | ')
        }
    }
}
$rows | Format-Table -AutoSize -Wrap | Out-String -Width 200
