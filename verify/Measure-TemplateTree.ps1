param([Parameter(Mandatory)][string]$Dll)
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Dll).Path
$hash = (Get-FileHash -LiteralPath $path).Hash
$null = [Reflection.Assembly]::LoadFrom($path)
foreach ($size in 100,1000,10000) {
    [string[]]$paths = 1..$size | ForEach-Object { "Road\Branch$_\Main" }
    for ($trial = 0; $trial -le 9; $trial++) {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $tree = [ElevationScale.Core.TemplateCatalog]::BuildTree($paths)
        $watch.Stop()
        if ($tree.Count -ne 1 -or $tree[0].Text -cne 'Road' -or $tree[0].Children.Count -ne $size) { throw 'Root mismatch' }
        for ($i=0; $i -lt $size; $i++) {
            $group = $tree[0].Children[$i]
            if ($group.Text -cne "Branch$($i+1)" -or $group.Children.Count -ne 1 -or
                $group.Children[0].FullPath -cne $paths[$i] -or !$group.Children[0].IsLeaf) { throw "Mismatch at $i" }
        }
        if ($trial) {
            [pscustomobject]@{ SHA256=$hash; Paths=$size; Trial=$trial; Milliseconds=$watch.Elapsed.TotalMilliseconds }
        }
    }
}
