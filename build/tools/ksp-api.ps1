# Dumps public members of KSP / Unity types from the game's own assemblies.
# Usage: powershell -NoProfile -File ksp-api.ps1 -Types "CelestialBody:atmo|afg;Sun"
# Entries are separated by ';'. Each entry is TypeName or TypeName:regexFilter. Runs in a child process so the DLLs are not kept locked.
param(
    [string[]]$Types,
    [string]$Managed = "E:\SteamLibrary\steamapps\common\Kerbal Space Program\KSP_x64_Data\Managed",
    [string]$Find = ""
)

$all = New-Object System.Collections.ArrayList
foreach ($dll in Get-ChildItem $Managed -Filter *.dll) {
    if ($dll.Name -notmatch '^(Assembly-CSharp|UnityEngine)') { continue }
    try {
        $asm = [Reflection.Assembly]::LoadFrom($dll.FullName)
        try { $ts = $asm.GetTypes() }
        catch [Reflection.ReflectionTypeLoadException] { $ts = $_.Exception.Types | Where-Object { $_ } }
        foreach ($t in $ts) { [void]$all.Add($t) }
    } catch { }
}

if ($Find) {
    "=== types matching /$Find/"
    $all | Where-Object { $_.FullName -match $Find } | ForEach-Object { "  " + $_.FullName + " : " + $_.BaseType }
}

$flags = [Reflection.BindingFlags]'Public,Instance,Static,DeclaredOnly'
$entries = ($Types -join ';').Split(';') | Where-Object { $_ }
foreach ($entry in $entries) {
    $parts = $entry.Split(':', 2)
    $name = $parts[0]
    $filter = if ($parts.Length -gt 1) { $parts[1] } else { '.' }
    $matches2 = $all | Where-Object { $_.FullName -eq $name -or $_.Name -eq $name }
    if (-not $matches2) { "=== $name : NOT FOUND"; continue }
    foreach ($t in $matches2) {
        "=== " + $t.FullName + " : " + $t.BaseType
        if ($t.IsEnum) { "  enum: " + ([Enum]::GetNames($t) -join ', '); continue }
        foreach ($m in $t.GetMembers($flags)) {
            if ($m.Name -notmatch $filter) { continue }
            if ($m.MemberType -eq 'Method' -and $m.IsSpecialName) { continue }
            try {
                $s = $m.ToString()
                if ($m.MemberType -eq 'Field' -or $m.MemberType -eq 'Method') { if ($m.IsStatic) { $s = "static " + $s } }
                "  [" + $m.MemberType + "] " + $s
            } catch { "  [" + $m.MemberType + "] " + $m.Name + " (unresolvable signature)" }
        }
    }
}
