function Get-ReAtmoShaderSourceHash([string]$ProjectRoot) {
    $project = [IO.Path]::GetFullPath($ProjectRoot).TrimEnd('\', '/')
    $shaderRoot = Join-Path $project 'Assets/ReAtmo/Shaders'
    [string[]]$paths = @(
        'Assets/ReAtmo/Editor/BuildBundles.cs'
        'ProjectSettings/ProjectVersion.txt'
        Get-ChildItem -LiteralPath $shaderRoot -Recurse -File | ForEach-Object {
            $_.FullName.Substring($project.Length + 1).Replace('\', '/')
        }
    )
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $records = foreach ($path in $paths) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $project $path) -Algorithm SHA256).Hash
        "$hash $path"
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($records -join "`n")
        return ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-', '')
    } finally {
        $sha.Dispose()
    }
}
