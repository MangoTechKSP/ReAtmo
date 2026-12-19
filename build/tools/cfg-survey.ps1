# Surveys KSP cfg files: for every node path, lists the value keys seen, how often, and one example value.
# Used to design importer field mappings from real configs instead of from memory.
# Usage: powershell -File cfg-survey.ps1 -Roots "EVE_CLOUDS;Scatterer_atmosphere" -Dirs "C:\a;C:\b"
param(
    [string]$Dirs,
    [string]$Roots = "EVE_CLOUDS;Scatterer_atmosphere;EVE_TEXTURE_CONFIG;Scatterer_planetsList",
    [int]$MaxExample = 70
)

$rootSet = @{}
foreach ($r in $Roots.Split(';')) { if ($r) { $rootSet[$r] = $true } }
$stats = @{}      # path -> key -> @{count; example}
$nodeCount = @{}  # path -> count

function Normalize([string]$name) {
    $n = $name.Trim()
    $n = $n -replace '^[@%!+\-\$]+', ''
    $n = $n -replace '\[.*$', ''
    $n = $n -replace ':.*$', ''
    $n = $n -replace ',.*$', ''
    return $n
}

foreach ($dir in $Dirs.Split(';')) {
    if (-not $dir -or -not (Test-Path $dir)) { continue }
    foreach ($file in Get-ChildItem $dir -Recurse -Filter *.cfg) {
        $stack = New-Object System.Collections.ArrayList
        $pending = $null
        foreach ($raw in [System.IO.File]::ReadAllLines($file.FullName)) {
            $line = $raw
            $ci = $line.IndexOf('//')
            if ($ci -ge 0) { $line = $line.Substring(0, $ci) }
            $line = $line.Trim()
            if ($line.Length -eq 0) { continue }

            # A node may open on the same line as its name.
            if ($line.EndsWith('{') -and $line.Length -gt 1 -and $line.IndexOf('=') -lt 0) {
                $pending = $line.Substring(0, $line.Length - 1).Trim()
                $line = '{'
            }
            if ($line -eq '{') {
                [void]$stack.Add((Normalize $pending))
                $pending = $null
                $path = $stack -join '/'
                if ($rootSet.ContainsKey($stack[0])) {
                    if (-not $nodeCount.ContainsKey($path)) { $nodeCount[$path] = 0; $stats[$path] = @{} }
                    $nodeCount[$path]++
                }
                continue
            }
            if ($line -eq '}') {
                if ($stack.Count -gt 0) { $stack.RemoveAt($stack.Count - 1) }
                continue
            }
            $eq = $line.IndexOf('=')
            if ($eq -lt 0) { $pending = $line; continue }
            if ($stack.Count -eq 0 -or -not $rootSet.ContainsKey($stack[0])) { continue }

            $key = Normalize ($line.Substring(0, $eq) -replace '\s*[/\*\+\-\^]$', '')
            $val = $line.Substring($eq + 1).Trim()
            $path = $stack -join '/'
            $s = $stats[$path]
            if (-not $s.ContainsKey($key)) { $s[$key] = @{ count = 0; example = $val; distinct = @{} } }
            $s[$key].count++
            if ($s[$key].distinct.Count -lt 40) { $s[$key].distinct[$val] = $true }
        }
    }
}

foreach ($path in ($nodeCount.Keys | Sort-Object)) {
    "[$path]  x$($nodeCount[$path])"
    $s = $stats[$path]
    foreach ($key in ($s.Keys | Sort-Object)) {
        $ex = $s[$key].example
        if ($ex.Length -gt $MaxExample) { $ex = $ex.Substring(0, $MaxExample) + '...' }
        $d = $s[$key].distinct.Count
        "    {0,-34} x{1,-4} distinct={2,-3} e.g. {3}" -f $key, $s[$key].count, $(if ($d -ge 40) { '40+' } else { $d }), $ex
    }
}
