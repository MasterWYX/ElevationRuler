param(
    [string[]]$Hosts = @('ORDCN2025'),
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\ElevationScale.Ord\ElevationScale.Ord.csproj'
$defaults = @{
    'ORD2026'   = 'D:\Program Files\Bentley\OpenRoads Designer 2026.00\OpenRoadsDesigner'
    'ORDCN2025' = 'D:\Program Files\Bentley\OpenRoadsUltimateChina 2025.00\OpenRoadsUltimateChina'
    'MS2026'    = 'C:\Program Files\Bentley\MicroStation 2026\MicroStation'
}

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'tests\ElevationScale.Core.Tests\ElevationScale.Core.Tests.csproj') -c Release -nologo
    if ($LASTEXITCODE) { throw 'Tests failed; distribution not updated.' }
}

foreach ($h in $Hosts) {
    $dir = $defaults[$h]
    if (-not $dir -or -not (Test-Path -LiteralPath (Join-Path $dir 'ustation.dll'))) {
        Write-Warning "Skipping $h (host not installed at '$dir')."
        continue
    }
    dotnet build $project -c Release -nologo "-p:HostFlavor=$h" "-p:IntermediateOutputPath=obj\$h\Release\"
    if ($LASTEXITCODE) { throw "Build failed for $h." }
    $bin = Join-Path $root "src\ElevationScale.Ord\bin\$h\Release"
    $outputRoot = if ($h -eq 'ORDCN2025') { 'dist' } else { 'bin\compat' }
    $dist = Join-Path $root "$outputRoot\$h"
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    Get-ChildItem -LiteralPath $dist -Filter '*.locked.*.bak' -ErrorAction SilentlyContinue | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
    }
    foreach ($name in 'ElevationScale.Ord.dll', 'ElevationScale.UI.dll', 'ElevationScale.Core.dll') {
        $src = Join-Path $bin $name
        $dst = Join-Path $dist $name
        try {
            Copy-Item -LiteralPath $src -Destination $dst -Force
        } catch {
            $bak = "$dst.locked.$([DateTime]::UtcNow.Ticks).bak"
            Move-Item -LiteralPath $dst -Destination $bak -Force
            Copy-Item -LiteralPath $src -Destination $dst -Force
        }
    }
    $hash = (Get-FileHash -LiteralPath (Join-Path $dist 'ElevationScale.Ord.dll') -Algorithm SHA256).Hash
    Write-Output "$h -> $dist (ElevationScale.Ord.dll SHA256 $hash)"
}
