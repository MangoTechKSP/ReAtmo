[CmdletBinding()]
param(
    [ValidateSet('Menu', 'Verify', 'Publish', 'Merge', 'Backup', 'Restore', 'ListBackups')]
    [string]$Action = 'Menu',
    [string]$ProjectRoot,
    [string]$ToolDirectory,
    [string]$ConfigPath,
    [string]$Message,
    [ValidateSet('Ask', 'Abort', 'Remote', 'Local')]
    [string]$ConflictStrategy = 'Ask',
    [string]$BackupPath,
    [switch]$Yes,
    [switch]$AllowRemoteOverwrite
)

Set-StrictMode -Off
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }
$OutputEncoding = New-Object System.Text.UTF8Encoding($false)
Add-Type -AssemblyName System.IO.Compression | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem | Out-Null

$script:ProjectRootFull = $null
$script:ToolDirFull = $null
$script:StateDir = $null
$script:BackupDir = $null
$script:Rules = $null
$script:ProtectedPaths = @()
$script:IncludeRules = @()
$script:RepoUrl = ''
$script:RepoBranch = ''
$script:AuthorName = ''
$script:AuthorEmail = ''
$script:AssumeYes = $false
$script:AllowOverwrite = $false
$script:DefaultConflictStrategy = 'Ask'
$script:CommitMessageArg = ''
$script:RestorePathArg = ''
$script:ToolProjectRelative = $null
$script:StateProjectRelative = $null
$script:BackupProjectRelative = $null
$script:HardDirSegments = @('obj', 'bin', '.git', '.vs', '__pycache__', '.state')
$script:HardFileNames = @('thumbs.db', '.ds_store', 'desktop.ini')
$script:HardExtensions = @('.zip', '.7z', '.rar', '.dll', '.exe', '.pdb', '.bundle', '.log', '.tmp', '.bak', '.pfx', '.snk', '.key', '.pem', '.env', '.pyc')

function ConvertTo-SafeRelativePath {
    param([string]$Path, [string]$Label = '路径')
    if ($null -eq $Path) { throw "$Label 为空。" }
    $p = $Path.Trim().Replace('\', '/')
    while ($p.StartsWith('./')) { $p = $p.Substring(2) }
    if ($p -eq '' -or $p -eq '.') { throw "$Label 不能为空或指向根目录：$Path" }
    if ([IO.Path]::IsPathRooted($Path)) { throw "$Label 必须为相对路径：$Path" }
    foreach ($seg in $p.Split('/')) {
        if ($seg -eq '' -or $seg -eq '.' -or $seg -eq '..') { throw "$Label 含无效路径片段：$Path" }
        if ($seg.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or $seg.Contains(':')) { throw "$Label 含非法字符：$Path" }
    }
    return $p
}

function Get-RootedFullPath {
    param([string]$Root, [string]$Relative, [string]$Label)
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\', '/'))
    $full = [IO.Path]::GetFullPath((Join-Path $rootFull ($Relative.Replace('/', '\'))))
    $prefix = $rootFull + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "$Label 超出允许的目录：$Relative" }
    return $full
}

function Get-RelativeToRoot {
    param([string]$Root, [string]$FullPath)
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\', '/'))
    $full = [IO.Path]::GetFullPath($FullPath).TrimEnd([char[]]@('\', '/'))
    if ($full.Equals($rootFull, [StringComparison]::OrdinalIgnoreCase)) { return '' }
    $prefix = $rootFull + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { return $null }
    return $full.Substring($prefix.Length).Replace('\', '/')
}

function Test-PathCoveredByPrefix {
    param([string]$Path, [string]$Prefix)
    $p = $Path.Replace('\', '/').TrimEnd('/')
    $q = $Prefix.Replace('\', '/').TrimEnd('/')
    if ($q -eq '') { return $true }
    return ($p.Equals($q, [StringComparison]::OrdinalIgnoreCase) -or $p.StartsWith($q + '/', [StringComparison]::OrdinalIgnoreCase))
}

function Test-OverlapsProtected {
    param([string]$Relative)
    foreach ($protected in $script:ProtectedPaths) {
        if ((Test-PathCoveredByPrefix $Relative $protected) -or (Test-PathCoveredByPrefix $protected $Relative)) { return $true }
    }
    return $false
}

function Test-IsProtectedTarget {
    param([string]$Relative)
    foreach ($protected in $script:ProtectedPaths) {
        if (Test-PathCoveredByPrefix $Relative $protected) { return $true }
    }
    return $false
}

function Test-HardExcluded {
    param([string]$Relative)
    $segments = $Relative.Replace('\', '/').Split('/')
    foreach ($seg in $segments) {
        if ($script:HardDirSegments -contains $seg.ToLowerInvariant()) { return $true }
    }
    $leaf = $segments[$segments.Length - 1]
    $leafLower = $leaf.ToLowerInvariant()
    if ($script:HardFileNames -contains $leafLower) { return $true }
    if ($leafLower.StartsWith('.env')) { return $true }
    $ext = [IO.Path]::GetExtension($leaf).ToLowerInvariant()
    if ($ext -ne '' -and ($script:HardExtensions -contains $ext)) { return $true }
    return $false
}

function Test-RuleExcluded {
    param($Rule, [string]$Relative)
    $rel = $Relative.Replace('\', '/')
    if (Test-HardExcluded $rel) { return $true }
    $leaf = $rel.Split('/')
    $leafName = $leaf[$leaf.Length - 1]
    foreach ($pattern in $Rule.Excludes) {
        if ($pattern.Contains('/')) {
            if ($rel -like $pattern) { return $true }
        }
        elseif ($leafName -like $pattern) { return $true }
    }
    return $false
}

function Get-FileSha256 {
    param([string]$Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
        try {
            $bytes = $sha.ComputeHash($stream)
            return ([BitConverter]::ToString($bytes) -replace '-', '').ToLowerInvariant()
        }
        finally { $stream.Dispose() }
    }
    finally { $sha.Dispose() }
}

function Get-ZipEntrySha256 {
    param($Entry)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = $Entry.Open()
        try {
            $bytes = $sha.ComputeHash($stream)
            return ([BitConverter]::ToString($bytes) -replace '-', '').ToLowerInvariant()
        }
        finally { $stream.Dispose() }
    }
    finally { $sha.Dispose() }
}

function Assert-ManagedDirectoryExcluded {
    param([string]$RelativeDir, [string]$Label)
    foreach ($rule in $script:IncludeRules) {
        if (-not $rule.IsDirectory) { continue }
        if (Test-PathCoveredByPrefix $RelativeDir $rule.Source) {
            $sub = ''
            if ($RelativeDir.Length -gt $rule.Source.Length) { $sub = $RelativeDir.Substring($rule.Source.Length + 1) }
            $probe = if ($sub -eq '') { '__reatmo_probe__' } else { $sub + '/__reatmo_probe__' }
            if (-not (Test-RuleExcluded $rule $probe)) {
                $hint = if ($sub -eq '') { '**' } else { $sub + '/**' }
                throw "发布规则会把 $Label（$RelativeDir）纳入开源。请在对应规则的 exclude 中加入 `"$hint`"。"
            }
        }
    }
}

function Initialize-Context {
    param([string]$ProjectRootArg, [string]$ToolDirectoryArg, [string]$ConfigPathArg)

    if ([string]::IsNullOrWhiteSpace($ProjectRootArg)) {
        if (-not [string]::IsNullOrWhiteSpace($ToolDirectoryArg)) {
            $ProjectRootArg = Split-Path -Parent ([IO.Path]::GetFullPath($ToolDirectoryArg))
        }
        else { $ProjectRootArg = Split-Path -Parent $PSScriptRoot }
    }
    if ([string]::IsNullOrWhiteSpace($ToolDirectoryArg)) { $ToolDirectoryArg = $PSScriptRoot }
    $project = [IO.Path]::GetFullPath($ProjectRootArg).TrimEnd([char[]]@('\', '/'))
    $tool = [IO.Path]::GetFullPath($ToolDirectoryArg).TrimEnd([char[]]@('\', '/'))
    if (-not [IO.Directory]::Exists($project)) { throw "项目根目录不存在：$project" }
    if (-not [IO.Directory]::Exists($tool)) { throw "工具目录不存在：$tool" }
    $script:ProjectRootFull = $project
    $script:ToolDirFull = $tool

    if ([string]::IsNullOrWhiteSpace($ConfigPathArg)) { $ConfigPathArg = Join-Path $tool 'publish-rules.json' }
    $config = [IO.Path]::GetFullPath($ConfigPathArg)
    if (-not [IO.File]::Exists($config)) { throw "找不到发布规则文件：$config" }

    try {
        $rules = (Get-Content -LiteralPath $config -Raw -Encoding UTF8) | ConvertFrom-Json
    }
    catch { throw "发布规则文件不是有效的 JSON：$config`n$($_.Exception.Message)" }
    if ($null -eq $rules) { throw "发布规则文件为空：$config" }

    foreach ($name in @('repositoryUrl', 'branch', 'authorName', 'authorEmail', 'includes')) {
        if ($null -eq $rules.PSObject.Properties[$name]) { throw "发布规则缺少字段：$name" }
    }

    $url = ([string]$rules.repositoryUrl).Trim()
    if ($url -eq '' -or $url.StartsWith('-') -or $url -match '[\r\n]') { throw 'repositoryUrl 不能为空、不能以 - 开头，也不能包含换行。' }
    $branch = ([string]$rules.branch).Trim()
    if ($branch -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]*$' -or $branch.Contains('..') -or $branch.Contains('//') -or $branch.EndsWith('/') -or $branch.EndsWith('.lock')) {
        throw "branch 不是安全的 Git 分支名：$branch"
    }
    $authorName = ([string]$rules.authorName).Trim()
    $authorEmail = ([string]$rules.authorEmail).Trim()
    if ($authorName -eq '' -or $authorName -match '[\r\n]' -or $authorName.StartsWith('-')) { throw 'authorName 无效。' }
    if ($authorEmail -eq '' -or $authorEmail -match '[\r\n]' -or $authorEmail.StartsWith('-')) { throw 'authorEmail 无效。' }
    $script:RepoUrl = $url
    $script:RepoBranch = $branch
    $script:AuthorName = $authorName
    $script:AuthorEmail = $authorEmail

    $protectedList = New-Object 'System.Collections.Generic.List[string]'
    foreach ($p in @('GameData', 'Resources')) { [void]$protectedList.Add($p) }
    if ($null -ne $rules.PSObject.Properties['protectedPaths']) {
        foreach ($p in @($rules.protectedPaths)) {
            $safe = ConvertTo-SafeRelativePath ([string]$p) 'protectedPaths'
            if (-not $protectedList.Contains($safe)) { [void]$protectedList.Add($safe) }
        }
    }
    $script:ProtectedPaths = @($protectedList | Sort-Object -Unique)

    $stateRel = '.state'
    if ($null -ne $rules.PSObject.Properties['stateDirectory'] -and -not [string]::IsNullOrWhiteSpace([string]$rules.stateDirectory)) {
        $stateRel = ConvertTo-SafeRelativePath ([string]$rules.stateDirectory) 'stateDirectory'
    }
    $backupRel = 'Backups'
    if ($null -ne $rules.PSObject.Properties['backupDirectory'] -and -not [string]::IsNullOrWhiteSpace([string]$rules.backupDirectory)) {
        $backupRel = ConvertTo-SafeRelativePath ([string]$rules.backupDirectory) 'backupDirectory'
    }
    $stateFull = Get-RootedFullPath $tool $stateRel 'stateDirectory'
    $backupFull = Get-RootedFullPath $tool $backupRel 'backupDirectory'
    if ((Test-PathCoveredByPrefix $stateFull $backupFull) -or (Test-PathCoveredByPrefix $backupFull $stateFull)) {
        throw 'stateDirectory 与 backupDirectory 不能相同或互相嵌套。'
    }
    $script:StateDir = $stateFull
    $script:BackupDir = $backupFull

    $rawIncludes = @($rules.includes)
    if ($rawIncludes.Count -eq 0) { throw 'includes 至少需要一条发布规则。' }
    $compiled = @()
    $index = 0
    foreach ($inc in $rawIncludes) {
        if ($null -eq $inc -or $null -eq $inc.PSObject.Properties['source'] -or $null -eq $inc.PSObject.Properties['target']) {
            throw "includes[$index] 必须同时包含 source 和 target。"
        }
        $src = ConvertTo-SafeRelativePath ([string]$inc.source) "includes[$index].source"
        $tgt = ConvertTo-SafeRelativePath ([string]$inc.target) "includes[$index].target"
        if (Test-OverlapsProtected $src) { throw "includes[$index] 的 source 与硬性保护目录重叠，禁止开源：$src" }
        if (Test-OverlapsProtected $tgt) { throw "includes[$index] 的 target 与硬性保护目录重叠，禁止开源：$tgt" }
        if (($src.Split('/') -contains '.git') -or ($tgt.Split('/') -contains '.git')) { throw "includes[$index] 不能涉及 .git：$src -> $tgt" }
        $srcFull = Get-RootedFullPath $project $src "includes[$index].source"
        $sourceExists = Test-Path -LiteralPath $srcFull
        $isDir = $false
        if ($sourceExists) {
            $item = Get-Item -LiteralPath $srcFull -Force
            $isDir = (($item.Attributes -band [IO.FileAttributes]::Directory) -ne 0)
        }
        else {
            $rawSrc = [string]$inc.source
            $rawTgt = [string]$inc.target
            $isDir = ($null -ne $inc.PSObject.Properties['exclude']) -or $rawSrc.EndsWith('/') -or $rawSrc.EndsWith('\') -or $rawTgt.EndsWith('/') -or $rawTgt.EndsWith('\')
            Write-Host "[提示] 白名单来源当前不存在，本次跳过：$src" -ForegroundColor DarkYellow
        }
        $excludes = @()
        if ($null -ne $inc.PSObject.Properties['exclude']) {
            foreach ($rawPattern in @($inc.exclude)) {
                $pattern = ([string]$rawPattern).Trim().Replace('\', '/')
                if ($pattern -eq '') { continue }
                if ($pattern.EndsWith('/')) { $pattern = $pattern + '**' }
                $excludes += $pattern
            }
        }
        $compiled += [pscustomobject]@{ Source = $src; Target = $tgt; SourceFull = $srcFull; IsDirectory = $isDir; Missing = (-not $sourceExists); Excludes = $excludes }
        $index++
    }
    $script:IncludeRules = $compiled
    $script:Rules = $rules

    $toolRel = Get-RelativeToRoot $project $tool
    $script:ToolProjectRelative = $toolRel
    if ($null -ne $toolRel) {
        $stateProj = if ($toolRel -eq '') { $stateRel } else { $toolRel + '/' + $stateRel }
        $backupProj = if ($toolRel -eq '') { $backupRel } else { $toolRel + '/' + $backupRel }
        $script:StateProjectRelative = $stateProj
        $script:BackupProjectRelative = $backupProj
        Assert-ManagedDirectoryExcluded $stateProj '状态目录'
        Assert-ManagedDirectoryExcluded $backupProj '备份目录'
    }

    $script:AssumeYes = [bool]$Yes
    $script:AllowOverwrite = [bool]$AllowRemoteOverwrite
    $script:DefaultConflictStrategy = $ConflictStrategy
    $script:CommitMessageArg = if ($null -eq $Message) { '' } else { $Message.Trim() }
    $script:RestorePathArg = if ($null -eq $BackupPath) { '' } else { $BackupPath.Trim() }
}

function Get-LocalSnapshot {
    $map = New-Object 'System.Collections.Generic.Dictionary[string, object]' ([StringComparer]::OrdinalIgnoreCase)
    for ($i = 0; $i -lt $script:IncludeRules.Count; $i++) {
        $rule = $script:IncludeRules[$i]
        if ($rule.Missing) { continue }
        if ($rule.IsDirectory) {
            $files = @(Get-ChildItem -LiteralPath $rule.SourceFull -Recurse -File -Force -ErrorAction Stop)
            foreach ($file in $files) {
                $rel = $file.FullName.Substring($rule.SourceFull.Length).TrimStart([char[]]@('\', '/')).Replace('\', '/')
                if (Test-RuleExcluded $rule $rel) { continue }
                $target = $rule.Target + '/' + $rel
                $localRel = $rule.Source + '/' + $rel
                if (Test-IsProtectedTarget $target) { throw "内部保护触发：拒绝纳入受保护路径 $target" }
                if ($map.ContainsKey($target)) { throw "发布规则的目标路径重复：$target（$($map[$target].LocalRelative) 与 $localRel）" }
                $map[$target] = [pscustomobject]@{
                    Target = $target; LocalRelative = $localRel; FullPath = $file.FullName
                    Hash = Get-FileSha256 $file.FullName; Length = [long]$file.Length; IncludeIndex = $i
                }
            }
        }
        else {
            $leaf = [IO.Path]::GetFileName($rule.Source)
            if (Test-RuleExcluded $rule $leaf) { continue }
            $target = $rule.Target
            $localRel = $rule.Source
            if (Test-IsProtectedTarget $target) { throw "内部保护触发：拒绝纳入受保护路径 $target" }
            if ($map.ContainsKey($target)) { throw "发布规则的目标路径重复：$target（$($map[$target].LocalRelative) 与 $localRel）" }
            $item = Get-Item -LiteralPath $rule.SourceFull -Force
            $map[$target] = [pscustomobject]@{
                Target = $target; LocalRelative = $localRel; FullPath = $rule.SourceFull
                Hash = Get-FileSha256 $rule.SourceFull; Length = [long]$item.Length; IncludeIndex = $i
            }
        }
    }
    $entries = @($map.Values | Sort-Object Target)
    $total = [long]0
    foreach ($entry in $entries) { $total += $entry.Length }
    return [pscustomobject]@{ Map = $map; Files = $entries; TotalCount = $entries.Count; TotalBytes = $total }
}

function Get-RemoteSnapshot {
    param([string]$RepoDir)
    $map = New-Object 'System.Collections.Generic.Dictionary[string, object]' ([StringComparer]::OrdinalIgnoreCase)
    $ignored = New-Object 'System.Collections.Generic.List[string]'
    $repoFull = [IO.Path]::GetFullPath($RepoDir).TrimEnd([char[]]@('\', '/'))
    $gitPrefix = (Join-Path $repoFull '.git') + [IO.Path]::DirectorySeparatorChar
    $files = @(Get-ChildItem -LiteralPath $repoFull -Recurse -File -Force)
    foreach ($file in $files) {
        $full = [IO.Path]::GetFullPath($file.FullName)
        if ($full.StartsWith($gitPrefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $rel = $full.Substring($repoFull.Length + 1).Replace('\', '/')
        $match = $null
        for ($i = 0; $i -lt $script:IncludeRules.Count; $i++) {
            $rule = $script:IncludeRules[$i]
            if ($rule.IsDirectory -or $rule.Missing) {
                $prefix = $rule.Target + '/'
                if ($rel.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                    $sub = $rel.Substring($prefix.Length)
                    if (Test-RuleExcluded $rule $sub) { continue }
                    if ($null -ne $match) { throw "远程路径匹配了多条发布规则：$rel" }
                    $match = @{ LocalRelative = ($rule.Source + '/' + $sub); IncludeIndex = $i }
                }
                if ($rule.Missing -and $rel.Equals($rule.Target, [StringComparison]::OrdinalIgnoreCase)) {
                    if ($null -ne $match) { throw "远程路径匹配了多条发布规则：$rel" }
                    $match = @{ LocalRelative = $rule.Source; IncludeIndex = $i }
                }
            }
            elseif ($rel.Equals($rule.Target, [StringComparison]::OrdinalIgnoreCase)) {
                if ($null -ne $match) { throw "远程路径匹配了多条发布规则：$rel" }
                $match = @{ LocalRelative = $rule.Source; IncludeIndex = $i }
            }
        }
        if ($null -eq $match -or (Test-IsProtectedTarget $rel)) {
            [void]$ignored.Add($rel)
            continue
        }
        $localFull = Get-RootedFullPath $script:ProjectRootFull $match.LocalRelative '远程文件对应的本地路径'
        if ($map.ContainsKey($rel)) { throw "远程允许路径重复：$rel" }
        $map[$rel] = [pscustomobject]@{
            Target = $rel; RemoteRelative = $rel; RemoteFullPath = $full; LocalRelative = $match.LocalRelative
            LocalFullPath = $localFull; Hash = Get-FileSha256 $full; Length = [long]$file.Length; IncludeIndex = $match.IncludeIndex
        }
    }
    return [pscustomobject]@{ Map = $map; Files = @($map.Values | Sort-Object Target); Ignored = @($ignored | Sort-Object) }
}

function Read-SyncBase {
    $path = Join-Path $script:StateDir 'base.json'
    $map = New-Object 'System.Collections.Generic.Dictionary[string, object]' ([StringComparer]::OrdinalIgnoreCase)
    $result = [pscustomobject]@{ Exists = $false; Commit = $null; Map = $map; SyncedAt = $null }
    if (-not [IO.File]::Exists($path)) { return $result }
    try {
        $json = (Get-Content -LiteralPath $path -Raw -Encoding UTF8) | ConvertFrom-Json
        if ([int]$json.format -ne 1) { throw '不支持的基线格式版本。' }
        if ([string]$json.repository -ne $script:RepoUrl -or [string]$json.branch -ne $script:RepoBranch) {
            Write-Host '[提示] 仓库地址或分支已变化，旧同步基线不再适用，本次按首次同步处理。' -ForegroundColor Yellow
            return $result
        }
        $commit = ([string]$json.commit).Trim()
        if ($commit -notmatch '^[0-9a-fA-F]{7,64}$') { throw '基线提交号无效。' }
        if ($null -eq $json.PSObject.Properties['files']) { throw '基线缺少 files。' }
        foreach ($prop in $json.files.PSObject.Properties) {
            $target = ConvertTo-SafeRelativePath ([string]$prop.Name) '同步基线路径'
            $hash = ([string]$prop.Value).ToLowerInvariant()
            if ($hash -notmatch '^[0-9a-f]{64}$') { throw "基线哈希无效：$target" }
            $map[$target] = [pscustomobject]@{ Hash = $hash }
        }
        $result.Exists = $true
        $result.Commit = $commit
        $result.Map = $map
        $result.SyncedAt = [string]$json.syncedAtUtc
        return $result
    }
    catch {
        Write-Host "[提示] 同步基线不可用，本次按首次同步处理：$($_.Exception.Message)" -ForegroundColor Yellow
        $empty = New-Object 'System.Collections.Generic.Dictionary[string, object]' ([StringComparer]::OrdinalIgnoreCase)
        return [pscustomobject]@{ Exists = $false; Commit = $null; Map = $empty; SyncedAt = $null }
    }
}

function Save-SyncBase {
    param([string]$Commit, $Map)
    if ($Commit -notmatch '^[0-9a-fA-F]{7,64}$') { throw '内部错误：同步基线提交号无效。' }
    $files = [ordered]@{}
    foreach ($key in @($Map.Keys | Sort-Object)) {
        $entry = $Map[$key]
        if ($entry -is [string]) { $hash = $entry }
        else { $hash = [string]$entry.Hash }
        if ($hash -notmatch '^[0-9a-fA-F]{64}$') { throw "内部错误：同步基线哈希无效：$key" }
        $files[$key] = $hash.ToLowerInvariant()
    }
    $payload = [ordered]@{
        format = 1
        repository = $script:RepoUrl
        branch = $script:RepoBranch
        commit = $Commit.ToLowerInvariant()
        syncedAtUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ')
        files = $files
    } | ConvertTo-Json -Depth 8
    if (-not (Test-Path -LiteralPath $script:StateDir)) { New-Item -ItemType Directory -Force -Path $script:StateDir | Out-Null }
    $target = Join-Path $script:StateDir 'base.json'
    $temp = Join-Path $script:StateDir ('base.json.tmp-' + [Guid]::NewGuid().ToString('N'))
    try {
        [IO.File]::WriteAllText($temp, $payload, (New-Object System.Text.UTF8Encoding($false)))
        Move-Item -LiteralPath $temp -Destination $target -Force
    }
    finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    }
}

function Get-EntryHash {
    param($Entry)
    if ($null -eq $Entry) { return $null }
    if ($Entry -is [string]) { return $Entry }
    return [string]$Entry.Hash
}

function Invoke-GitCommand {
    param([string[]]$GitArgs, [string]$WorkingDirectory)
    $lines = New-Object System.Collections.ArrayList
    Push-Location -LiteralPath $WorkingDirectory
    $oldErrorAction = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $global:LASTEXITCODE = 0
        & git @GitArgs 2>&1 | ForEach-Object {
            if ($_ -is [System.Management.Automation.ErrorRecord]) { [void]$lines.Add($_.ToString()) }
            else { [void]$lines.Add([string]$_) }
        }
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $oldErrorAction
        Pop-Location
    }
    return [pscustomobject]@{ ExitCode = $code; Lines = @($lines); Text = ($lines -join "`n") }
}

function Assert-GitAvailable {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        throw '未找到 Git。请先安装 Git for Windows（https://git-scm.com/download/win），重新打开工具后再试。'
    }
}

function Get-RemoteObjectFormat {
    $oldTrace = $env:GIT_TRACE_PACKET
    try {
        $env:GIT_TRACE_PACKET = '1'
        $r = Invoke-GitCommand -GitArgs @('-c', 'protocol.version=0', 'ls-remote', $script:RepoUrl) -WorkingDirectory $script:ProjectRootFull
    }
    finally {
        if ($null -eq $oldTrace) { Remove-Item Env:\GIT_TRACE_PACKET -ErrorAction SilentlyContinue }
        else { $env:GIT_TRACE_PACKET = $oldTrace }
    }
    if ($r.ExitCode -ne 0) {
        throw "读取远程仓库失败（$($script:RepoUrl)，分支 $($script:RepoBranch)）。请检查网络、仓库地址、分支名以及 Git 凭据。`n$($r.Text)"
    }
    $m = [regex]::Match(($r.Lines -join "`n"), 'object-format=(sha1|sha256)\b', [Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if ($m.Success) { return $m.Groups[1].Value.ToLowerInvariant() }
    return 'sha1'
}

function Update-Staging {
    Assert-GitAvailable
    if (-not (Test-Path -LiteralPath $script:StateDir)) { New-Item -ItemType Directory -Force -Path $script:StateDir | Out-Null }
    $repo = Join-Path $script:StateDir 'repo'
    if (Test-Path -LiteralPath $repo -PathType Leaf) { throw "状态目录中的 repo 是文件而不是目录：$repo" }
    $objectFormat = Get-RemoteObjectFormat
    if (-not (Test-Path -LiteralPath $repo)) { New-Item -ItemType Directory -Force -Path $repo | Out-Null }
    $gitDir = Join-Path $repo '.git'
    $resetCache = $false
    if (Test-Path -LiteralPath $gitDir -PathType Container) {
        $fmt = Invoke-GitCommand -GitArgs @('rev-parse', '--show-object-format') -WorkingDirectory $repo
        $fmtText = ([string]($fmt.Lines | Select-Object -First 1)).Trim()
        if ($fmt.ExitCode -ne 0 -or $fmtText -ne $objectFormat) { $resetCache = $true }
    }
    if ($resetCache) {
        $stateFull = [IO.Path]::GetFullPath($script:StateDir).TrimEnd([char[]]@('\', '/'))
        $repoFull = [IO.Path]::GetFullPath($repo).TrimEnd([char[]]@('\', '/'))
        if (-not $repoFull.StartsWith($stateFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $repoFull) -ne 'repo') {
            throw "内部错误：拒绝重置非工具缓存目录：$repo"
        }
        Remove-Item -LiteralPath $repoFull -Recurse -Force
        [void](New-Item -ItemType Directory -Force -Path $repoFull)
        $gitDir = Join-Path $repoFull '.git'
    }
    if (-not (Test-Path -LiteralPath $gitDir -PathType Container)) {
        $existing = @(Get-ChildItem -LiteralPath $repo -Force)
        if ($existing.Count -gt 0) { throw "Git 缓存目录不完整：$repo。请删除该缓存目录后重试（不会影响项目文件）。" }
        $initArgs = @('init', '-q')
        if ($objectFormat -ne 'sha1') { $initArgs += "--object-format=$objectFormat" }
        $r = Invoke-GitCommand -GitArgs $initArgs -WorkingDirectory $repo
        if ($r.ExitCode -ne 0) { throw "初始化 Git 缓存失败（对象格式 $objectFormat）：`n$($r.Text)" }
        $r = Invoke-GitCommand -GitArgs @('remote', 'add', 'origin', $script:RepoUrl) -WorkingDirectory $repo
    }
    else {
        $r = Invoke-GitCommand -GitArgs @('remote', 'set-url', 'origin', $script:RepoUrl) -WorkingDirectory $repo
    }
    if ($r.ExitCode -ne 0) { throw "配置远程仓库地址失败：`n$($r.Text)" }
    $r = Invoke-GitCommand -GitArgs @('config', 'core.autocrlf', 'false') -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "配置 Git 缓存行尾策略失败：`n$($r.Text)" }
    $refspec = "+refs/heads/$($script:RepoBranch):refs/remotes/origin/$($script:RepoBranch)"
    $r = Invoke-GitCommand -GitArgs @('fetch', '--prune', 'origin', $refspec) -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) {
        throw "读取远程仓库失败（$($script:RepoUrl)，分支 $($script:RepoBranch)）。请检查网络、仓库地址、分支名以及 Git 凭据。`n$($r.Text)"
    }
    $remoteRef = "origin/$($script:RepoBranch)"
    $r = Invoke-GitCommand -GitArgs @('checkout', '-q', '-B', $script:RepoBranch, $remoteRef) -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "切换到远程分支失败：`n$($r.Text)" }
    $r = Invoke-GitCommand -GitArgs @('reset', '-q', '--hard', $remoteRef) -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "重置 Git 缓存失败：`n$($r.Text)" }
    $r = Invoke-GitCommand -GitArgs @('clean', '-q', '-fdx') -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "清理 Git 缓存失败：`n$($r.Text)" }
    $r = Invoke-GitCommand -GitArgs @('rev-parse', 'HEAD') -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "无法取得远程提交号：`n$($r.Text)" }
    $commit = ([string]($r.Lines | Select-Object -First 1)).Trim()
    return [pscustomobject]@{ RepoDir = $repo; Commit = $commit }
}

function Clear-StagingWorkingTree {
    param([string]$RepoDir)
    $repoFull = [IO.Path]::GetFullPath($RepoDir).TrimEnd([char[]]@('\', '/'))
    if (-not [IO.Directory]::Exists((Join-Path $repoFull '.git'))) { throw '内部错误：拒绝清理非 Git 缓存目录。' }
    $items = @(Get-ChildItem -LiteralPath $repoFull -Force | Where-Object { $_.Name -ne '.git' })
    foreach ($item in $items) { Remove-Item -LiteralPath $item.FullName -Recurse -Force }
}

function Confirm-Interactive {
    param([string]$Prompt)
    if ($script:AssumeYes) { return $true }
    $answer = Read-Host "$Prompt [y/N]"
    return ([string]$answer).Trim() -match '^(y|yes|是)$'
}

function Get-WebRepoUrl {
    $web = $script:RepoUrl
    if ($web.EndsWith('.git')) { $web = $web.Substring(0, $web.Length - 4) }
    return $web.TrimEnd('/')
}

function Invoke-PublishAction {
    $snap = Get-LocalSnapshot
    $staging = Update-Staging
    $base = Read-SyncBase
    $mb = [math]::Round(($snap.TotalBytes / 1MB), 2)
    Write-Host ''
    Write-Host "即将开源到：$($script:RepoUrl)（分支 $($script:RepoBranch)）" -ForegroundColor Cyan
    Write-Host ("本地清单：{0} 个文件，{1} MB。按本地原路径直接上传并覆盖仓库中的现有文件。" -f $snap.TotalCount, $mb)
    Write-Host '未列入清单的仓库文件会被移除，发布结果与本地白名单快照一致。'
    Write-Host ("硬性排除：{0}；以及压缩包、二进制/缓存、状态与备份目录。" -f ($script:ProtectedPaths -join '、')) -ForegroundColor DarkGray

    $prompt = '确认执行一键开源？'
    $remoteShort = $staging.Commit.Substring(0, 7)
    $needsOverwrite = $false
    if ($base.Exists -and $base.Commit -ne $staging.Commit) {
        $localShort = $base.Commit.Substring(0, 7)
        Write-Host ("[提醒] 远程仓库自上次同步后有了新提交（同步基线 {0}，远程 {1}）。" -f $localShort, $remoteShort) -ForegroundColor Yellow
        $needsOverwrite = $true
        if ($script:AllowOverwrite) { Write-Host '已指定 -AllowRemoteOverwrite：将用本地白名单快照覆盖远程新提交。' -ForegroundColor Yellow }
        else { $prompt = '确认用本地白名单快照覆盖远程的新提交并继续开源？' }
    }
    elseif (-not $base.Exists) {
        Write-Host ("[提醒] 尚未建立本地同步基线（首次开源，或状态目录被清理）。远程当前提交：{0}。" -f $remoteShort) -ForegroundColor Yellow
        Write-Host '本次将先以远程当前提交为比对基线，再用本地白名单快照覆盖远程现有文件。'
        $needsOverwrite = $true
        if ($script:AllowOverwrite) { Write-Host '已指定 -AllowRemoteOverwrite：允许首次发布覆盖远程现有文件。' -ForegroundColor Yellow }
        else { $prompt = '确认用本地白名单快照覆盖远程现有文件并发布？' }
    }
    if ($needsOverwrite -and $script:AssumeYes -and -not $script:AllowOverwrite) {
        throw "远程尚未与本地建立同步基线，或已有新提交。非交互发布需要显式加 -AllowRemoteOverwrite 才会覆盖远程；日常更新请直接使用菜单 [1]。"
    }
    if (-not (Confirm-Interactive $prompt)) { Write-Host '已取消发布。' -ForegroundColor Yellow; return 0 }

    $repo = $staging.RepoDir
    Clear-StagingWorkingTree $repo
    foreach ($entry in $snap.Files) {
        $dest = Get-RootedFullPath $repo $entry.Target '发布目标路径'
        $parent = [IO.Path]::GetDirectoryName($dest)
        if (-not [IO.Directory]::Exists($parent)) { [void][IO.Directory]::CreateDirectory($parent) }
        [IO.File]::Copy($entry.FullPath, $dest, $true)
    }

    $repoFull = [IO.Path]::GetFullPath($repo).TrimEnd([char[]]@('\', '/'))
    $gitPrefix = (Join-Path $repoFull '.git') + [IO.Path]::DirectorySeparatorChar
    $stagedFiles = @(Get-ChildItem -LiteralPath $repoFull -Recurse -File -Force | Where-Object { -not ([IO.Path]::GetFullPath($_.FullName)).StartsWith($gitPrefix, [StringComparison]::OrdinalIgnoreCase) })
    if ($stagedFiles.Count -ne $snap.TotalCount) { throw "发布快照校验失败：预期 $($snap.TotalCount) 个文件，暂存区有 $($stagedFiles.Count) 个。" }
    foreach ($entry in $snap.Files) {
        $dest = Get-RootedFullPath $repo $entry.Target '发布目标路径'
        if (-not [IO.File]::Exists($dest)) { throw "发布快照缺少文件：$($entry.Target)" }
        if ((Get-FileSha256 $dest) -ne $entry.Hash) { throw "发布快照哈希不一致：$($entry.Target)" }
    }

    $r = Invoke-GitCommand -GitArgs @('add', '-A', '-f', '.') -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "暂存开源文件失败：`n$($r.Text)" }
    $r = Invoke-GitCommand -GitArgs @('-c', 'core.quotepath=false', 'status', '--porcelain') -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "读取 Git 状态失败：`n$($r.Text)" }
    if ($r.Text.Trim() -eq '') {
        Save-SyncBase -Commit $staging.Commit -Map $snap.Map
        Write-Host '远程内容已与本地白名单快照一致，没有需要提交的改动。' -ForegroundColor Green
        Write-Host "已记录同步基线：$($staging.Commit.Substring(0, 7))（$($snap.TotalCount) 个文件）"
        return 0
    }

    $commitMessage = $script:CommitMessageArg
    if ($commitMessage -eq '') { $commitMessage = 'Sync ReAtmo open-source snapshot (' + (Get-Date -Format 'yyyy-MM-dd HH:mm') + ')' }
    $r = Invoke-GitCommand -GitArgs @('-c', "user.name=$($script:AuthorName)", '-c', "user.email=$($script:AuthorEmail)", 'commit', '-q', '-m', $commitMessage) -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "创建发布提交失败：`n$($r.Text)" }
    $r = Invoke-GitCommand -GitArgs @('push', 'origin', "HEAD:refs/heads/$($script:RepoBranch)") -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) {
        $hint = '请检查网络与 GitHub 推送权限（Git Credential Manager 登录或 gh auth login）；工具不会读取或保存你的令牌。'
        if ($r.Text -match 'rejected|non-fast-forward|fetch first') { $hint = '远程仓库在同步期间出现了新提交。请重新执行 [2] 一键合并，然后再发布。' }
        elseif ($r.Text -match 'Authentication failed|could not read Username|Permission denied|401|403') { $hint = 'GitHub 认证失败：请先配置 Git 凭据（Git Credential Manager 登录，或 gh auth login）。工具不会读取或保存令牌。' }
        throw "推送失败：$hint`n$($r.Text)"
    }
    $r = Invoke-GitCommand -GitArgs @('rev-parse', 'HEAD') -WorkingDirectory $repo
    if ($r.ExitCode -ne 0) { throw "推送后读取提交号失败：`n$($r.Text)" }
    $commit = ([string]($r.Lines | Select-Object -First 1)).Trim()
    Save-SyncBase -Commit $commit -Map $snap.Map
    Write-Host ''
    Write-Host '一键开源完成。' -ForegroundColor Green
    Write-Host ("提交：{0}    文件：{1} 个，{2} MB" -f $commit.Substring(0, 7), $snap.TotalCount, $mb)
    Write-Host ("仓库：{0}/tree/{1}" -f (Get-WebRepoUrl), $script:RepoBranch)
    return 0
}

function Get-MergePlan {
    param($LocalSnap, $RemoteSnap, $BaseSnap)
    $keys = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($key in $LocalSnap.Map.Keys) { [void]$keys.Add($key) }
    foreach ($key in $RemoteSnap.Map.Keys) { [void]$keys.Add($key) }
    if ($BaseSnap.Exists) { foreach ($key in $BaseSnap.Map.Keys) { [void]$keys.Add($key) } }
    $changes = @()
    $conflicts = @()
    foreach ($key in @($keys | Sort-Object)) {
        $localEntry = $null
        if ($LocalSnap.Map.ContainsKey($key)) { $localEntry = $LocalSnap.Map[$key] }
        $remoteEntry = $null
        if ($RemoteSnap.Map.ContainsKey($key)) { $remoteEntry = $RemoteSnap.Map[$key] }
        $baseEntry = $null
        if ($BaseSnap.Exists -and $BaseSnap.Map.ContainsKey($key)) { $baseEntry = $BaseSnap.Map[$key] }
        $l = Get-EntryHash $localEntry
        $r = Get-EntryHash $remoteEntry
        $b = Get-EntryHash $baseEntry
        $localEqRemote = ($null -eq $l -and $null -eq $r) -or ($null -ne $l -and $null -ne $r -and $l -eq $r)
        if ($localEqRemote) { continue }
        $remoteEqBase = ($null -eq $r -and $null -eq $b) -or ($null -ne $r -and $null -ne $b -and $r -eq $b)
        if ($remoteEqBase) { continue }
        $localEqBase = ($null -eq $l -and $null -eq $b) -or ($null -ne $l -and $null -ne $b -and $l -eq $b)
        if ($localEqBase) {
            if ($null -eq $r) {
                $changes += [pscustomobject]@{ Kind = 'Delete'; Target = $key; LocalEntry = $localEntry; RemoteEntry = $null; LocalHash = $l; RemoteHash = $r; BaseHash = $b }
            }
            else {
                $changes += [pscustomobject]@{ Kind = 'Write'; Target = $key; LocalEntry = $localEntry; RemoteEntry = $remoteEntry; LocalHash = $l; RemoteHash = $r; BaseHash = $b }
            }
            continue
        }
        $type = '本地与远程修改了同一文件'
        if ($null -eq $l) { $type = '本地已删除，远程已修改' }
        elseif ($null -eq $r) { $type = '本地已修改，远程已删除' }
        elseif ($null -eq $b) { $type = '本地与远程同时新增了不同内容' }
        $conflicts += [pscustomobject]@{ Type = $type; Target = $key; LocalEntry = $localEntry; RemoteEntry = $remoteEntry; LocalHash = $l; RemoteHash = $r; BaseHash = $b }
    }
    return [pscustomobject]@{ Changes = @($changes); Conflicts = @($conflicts) }
}

function Invoke-MergeAction {
    $localSnap = Get-LocalSnapshot
    $staging = Update-Staging
    $remoteSnap = Get-RemoteSnapshot $staging.RepoDir
    $base = Read-SyncBase
    $plan = Get-MergePlan -LocalSnap $localSnap -RemoteSnap $remoteSnap -BaseSnap $base

    Write-Host ''
    Write-Host "远程提交：$($staging.Commit.Substring(0, 7))    本地受管文件：$($localSnap.TotalCount)    远程受管文件：$($remoteSnap.TotalCount)"
    if ($remoteSnap.Ignored.Count -gt 0) {
        $sample = @($remoteSnap.Ignored | Select-Object -First 5) -join '、'
        Write-Host "[提示] 远程有 $($remoteSnap.Ignored.Count) 个不在开源清单内的文件，不会写入本地：$sample" -ForegroundColor Yellow
    }

    if ($plan.Changes.Count -eq 0 -and $plan.Conflicts.Count -eq 0) {
        Save-SyncBase -Commit $staging.Commit -Map $remoteSnap.Map
        Write-Host '远程没有需要合并的新改动；本地文件未改动，本地领先于远程的改动会保留。' -ForegroundColor Green
        Write-Host "同步基线已更新：$($staging.Commit.Substring(0, 7))"
        return 0
    }

    $backup = New-ReAtmoBackup -Kind 'auto-before-merge' -Reason "合并前自动备份（远程 $($staging.Commit.Substring(0, 7))）"
    Write-Host "已先自动备份本地受管文件：$($backup.Path)" -ForegroundColor Cyan

    $strategy = $script:DefaultConflictStrategy
    if ($plan.Conflicts.Count -gt 0) {
        Write-Host ''
        Write-Host "检测到 $($plan.Conflicts.Count) 个合并冲突：" -ForegroundColor Yellow
        foreach ($conflict in $plan.Conflicts) { Write-Host ("  - {0}（{1}）" -f $conflict.Target, $conflict.Type) }
        if ($strategy -eq 'Ask') {
            if ($script:AssumeYes) { $strategy = 'Abort' }
            else {
                Write-Host ''
                Write-Host '  [1] 取消合并，本地文件保持不变（默认）'
                Write-Host '  [2] 用远程版本覆盖冲突文件'
                Write-Host '  [3] 保留本地冲突版本（非冲突的远程改动仍会合并）'
                $answer = Read-Host '请选择冲突处理方式 [1/2/3]'
                switch (([string]$answer).Trim()) {
                    '2' { $strategy = 'Remote' }
                    '3' { $strategy = 'Local' }
                    default { $strategy = 'Abort' }
                }
            }
        }
        if ($strategy -eq 'Abort') {
            Write-Host '已取消合并，本地文件没有改动。自动备份已保留，可用于对照或恢复。' -ForegroundColor Yellow
            return 2
        }
    }

    $writes = @()
    $deletes = @()
    $skipped = @()
    foreach ($change in $plan.Changes) {
        if ($change.Kind -eq 'Write') { $writes += [pscustomobject]@{ Target = $change.Target; LocalEntry = $change.LocalEntry; RemoteEntry = $change.RemoteEntry } }
        else { $deletes += [pscustomobject]@{ Target = $change.Target; LocalEntry = $change.LocalEntry } }
    }
    foreach ($conflict in $plan.Conflicts) {
        if ($strategy -eq 'Remote') {
            if ($null -eq $conflict.RemoteEntry) { $deletes += [pscustomobject]@{ Target = $conflict.Target; LocalEntry = $conflict.LocalEntry } }
            else { $writes += [pscustomobject]@{ Target = $conflict.Target; LocalEntry = $conflict.LocalEntry; RemoteEntry = $conflict.RemoteEntry } }
        }
        else { $skipped += $conflict }
    }

    foreach ($op in $writes) {
        $dest = Get-RootedFullPath $script:ProjectRootFull $op.RemoteEntry.LocalRelative '合并目标路径'
        $parent = [IO.Path]::GetDirectoryName($dest)
        if (-not [IO.Directory]::Exists($parent)) { [void][IO.Directory]::CreateDirectory($parent) }
        [IO.File]::Copy($op.RemoteEntry.RemoteFullPath, $dest, $true)
    }
    foreach ($op in $deletes) {
        if ($null -eq $op.LocalEntry) { continue }
        $dest = Get-RootedFullPath $script:ProjectRootFull $op.LocalEntry.LocalRelative '合并删除路径'
        if ([IO.File]::Exists($dest)) { [IO.File]::Delete($dest) }
    }

    foreach ($op in $writes) {
        $dest = Get-RootedFullPath $script:ProjectRootFull $op.RemoteEntry.LocalRelative '合并校验路径'
        if (-not [IO.File]::Exists($dest)) { throw "合并校验失败：$($op.Target) 不存在。请用备份恢复：$($backup.Path)" }
        if ((Get-FileSha256 $dest) -ne $op.RemoteEntry.Hash) { throw "合并校验失败：$($op.Target) 内容与远程不一致。请用备份恢复：$($backup.Path)" }
    }
    foreach ($op in $deletes) {
        if ($null -eq $op.LocalEntry) { continue }
        $dest = Get-RootedFullPath $script:ProjectRootFull $op.LocalEntry.LocalRelative '合并校验路径'
        if ([IO.File]::Exists($dest)) { throw "合并校验失败：$($op.Target) 应已删除。请用备份恢复：$($backup.Path)" }
    }
    foreach ($conflict in $skipped) {
        if ($null -ne $conflict.LocalEntry) {
            if (-not [IO.File]::Exists($conflict.LocalEntry.FullPath) -or (Get-FileSha256 $conflict.LocalEntry.FullPath) -ne $conflict.LocalHash) {
                throw "合并校验失败：保留的本地冲突文件发生变化：$($conflict.Target)"
            }
        }
        elseif ([IO.File]::Exists((Get-RootedFullPath $script:ProjectRootFull $conflict.RemoteEntry.LocalRelative '合并校验路径'))) {
            throw "合并校验失败：已删除的本地冲突文件被重新写入：$($conflict.Target)"
        }
    }

    Save-SyncBase -Commit $staging.Commit -Map $remoteSnap.Map
    Write-Host ''
    Write-Host '一键合并完成，已直接写回现有本地文件路径（没有另建副本）。' -ForegroundColor Green
    Write-Host ("写入/覆盖：{0}    删除：{1}    保留本地冲突：{2}" -f $writes.Count, $deletes.Count, $skipped.Count)
    Write-Host "合并前自动备份：$($backup.Path)"
    Write-Host "同步基线已更新：$($staging.Commit.Substring(0, 7))"
    return 0
}

function New-ReAtmoBackup {
    param([string]$Kind, [string]$Reason)
    $snap = Get-LocalSnapshot
    if (-not (Test-Path -LiteralPath $script:BackupDir)) { New-Item -ItemType Directory -Force -Path $script:BackupDir | Out-Null }
    $now = Get-Date
    $stamp = $now.ToString('yyyyMMdd-HHmmss-fff')
    $fileName = "ReAtmo-backup-$stamp-$Kind.zip"
    $zipPath = Join-Path $script:BackupDir $fileName
    $suffix = 2
    while (Test-Path -LiteralPath $zipPath) {
        $fileName = "ReAtmo-backup-$stamp-$Kind-$suffix.zip"
        $zipPath = Join-Path $script:BackupDir $fileName
        $suffix++
    }
    $partial = $zipPath + '.partial'
    $fileManifest = @()
    foreach ($entry in $snap.Files) {
        $fileManifest += [ordered]@{ path = $entry.LocalRelative; sha256 = $entry.Hash; length = $entry.Length }
    }
    $manifest = [ordered]@{
        format = 1
        kind = $Kind
        note = $Reason
        createdAtUtc = $now.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ')
        createdAtLocal = $now.ToString('yyyy-MM-dd HH:mm:ss')
        fileCount = $snap.TotalCount
        files = $fileManifest
    }
    $json = $manifest | ConvertTo-Json -Depth 6
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    try {
        $zip = [IO.Compression.ZipFile]::Open($partial, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $manifestEntry = $zip.CreateEntry('_reatmo-backup.json', [IO.Compression.CompressionLevel]::Optimal)
            $writerStream = $manifestEntry.Open()
            try {
                $manifestBytes = $utf8.GetBytes($json)
                $writerStream.Write($manifestBytes, 0, $manifestBytes.Length)
            }
            finally { $writerStream.Dispose() }
            foreach ($entry in $snap.Files) {
                $zipEntry = $zip.CreateEntry($entry.LocalRelative, [IO.Compression.CompressionLevel]::Optimal)
                $outStream = $zipEntry.Open()
                try {
                    $inStream = [IO.File]::Open($entry.FullPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
                    try { $inStream.CopyTo($outStream) }
                    finally { $inStream.Dispose() }
                }
                finally { $outStream.Dispose() }
            }
        }
        finally { $zip.Dispose() }
        [void](Read-BackupArchive -ZipPath $partial)
        Move-Item -LiteralPath $partial -Destination $zipPath -Force
    }
    catch {
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue }
        throw "创建备份失败，未完成合并/恢复操作：$($_.Exception.Message)"
    }
    return [pscustomobject]@{
        Path = $zipPath; FileName = $fileName; FileCount = $snap.TotalCount; Length = [long](Get-Item -LiteralPath $zipPath).Length
        Kind = $Kind; CreatedAtLocal = $now.ToString('yyyy-MM-dd HH:mm:ss'); Sha256 = Get-FileSha256 $zipPath
    }
}

function Test-RestorePathAllowed {
    param([string]$Relative)
    if (Test-IsProtectedTarget $Relative) { return $false }
    foreach ($seg in $Relative.Split('/')) {
        if ($seg.Equals('.git', [StringComparison]::OrdinalIgnoreCase)) { return $false }
    }
    foreach ($dir in @($script:StateProjectRelative, $script:BackupProjectRelative)) {
        if (-not [string]::IsNullOrEmpty($dir) -and (Test-PathCoveredByPrefix $Relative $dir)) { return $false }
    }
    return $true
}

function Read-BackupArchive {
    param([string]$ZipPath)
    $full = [IO.Path]::GetFullPath($ZipPath)
    if (-not [IO.File]::Exists($full)) { throw "备份文件不存在：$ZipPath" }
    $zip = $null
    try { $zip = [IO.Compression.ZipFile]::Open($full, [IO.Compression.ZipArchiveMode]::Read) }
    catch { throw "无法打开备份压缩包（文件损坏或不是 zip）：$ZipPath。$($_.Exception.Message)" }
    try {
        $manifestEntry = $zip.GetEntry('_reatmo-backup.json')
        if ($null -eq $manifestEntry) { throw "备份缺少清单 _reatmo-backup.json：$ZipPath" }
        $reader = New-Object IO.StreamReader($manifestEntry.Open(), [Text.Encoding]::UTF8)
        try { $manifestText = $reader.ReadToEnd() }
        finally { $reader.Dispose() }
        try { $manifest = $manifestText | ConvertFrom-Json }
        catch { throw "备份清单不是有效的 JSON：$ZipPath" }
        if ([int]$manifest.format -ne 1) { throw "不支持的备份格式版本：$ZipPath" }
        if ($null -eq $manifest.PSObject.Properties['files']) { throw "备份清单缺少 files：$ZipPath" }
        $files = @($manifest.files)
        if ($files.Count -ne [int]$manifest.fileCount) { throw "备份清单文件数量不一致：$ZipPath" }
        if ($zip.Entries.Count -ne $files.Count + 1) { throw "备份压缩包含有多余或缺失的条目：$ZipPath" }
        $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        $verifiedFiles = @()
        foreach ($f in $files) {
            $path = ConvertTo-SafeRelativePath ([string]$f.path) '备份文件路径'
            if (-not (Test-RestorePathAllowed $path)) { throw "备份包含不允许恢复的路径：$path" }
            if (-not $seen.Add($path)) { throw "备份清单包含重复路径：$path" }
            $expectedHash = ([string]$f.sha256).ToLowerInvariant()
            if ($expectedHash -notmatch '^[0-9a-f]{64}$') { throw "备份清单哈希无效：$path" }
            $entry = $zip.GetEntry($path)
            if ($null -eq $entry) { throw "备份压缩包缺少文件：$path" }
            if ([long]$entry.Length -ne [long]$f.length) { throw "备份文件大小不一致：$path" }
            $actualHash = Get-ZipEntrySha256 $entry
            if ($actualHash -ne $expectedHash) { throw "备份校验失败（哈希不一致）：$path" }
            $verifiedFiles += [pscustomobject]@{ Path = $path; Hash = $actualHash; Length = [long]$f.length }
        }
        return [pscustomobject]@{ Manifest = $manifest; Files = $verifiedFiles; ZipPath = $full }
    }
    finally { $zip.Dispose() }
}

function Restore-FromArchive {
    param([string]$ZipPath)
    $archive = Read-BackupArchive -ZipPath $ZipPath
    if (-not (Test-Path -LiteralPath $script:StateDir)) { New-Item -ItemType Directory -Force -Path $script:StateDir | Out-Null }
    $temp = Join-Path $script:StateDir ('restore-tmp-' + [Guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Force -Path $temp)
    try {
        $zip = [IO.Compression.ZipFile]::Open($archive.ZipPath, [IO.Compression.ZipArchiveMode]::Read)
        try {
            for ($i = 0; $i -lt $archive.Files.Count; $i++) {
                $file = $archive.Files[$i]
                $tempFile = Join-Path $temp ("item-{0:D6}.bin" -f $i)
                $entry = $zip.GetEntry($file.Path)
                $inStream = $entry.Open()
                try {
                    $outStream = [IO.File]::Create($tempFile)
                    try { $inStream.CopyTo($outStream) }
                    finally { $outStream.Dispose() }
                }
                finally { $inStream.Dispose() }
                if ((Get-FileSha256 $tempFile) -ne $file.Hash) { throw "恢复前校验失败（解压临时文件哈希不一致）：$($file.Path)" }
            }
        }
        finally { $zip.Dispose() }

        $current = Get-LocalSnapshot
        $restorePaths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in $archive.Files) { [void]$restorePaths.Add($file.Path) }
        $toDelete = @($current.Files | Where-Object { -not $restorePaths.Contains($_.LocalRelative) })

        for ($i = 0; $i -lt $archive.Files.Count; $i++) {
            $file = $archive.Files[$i]
            if (-not (Test-RestorePathAllowed $file.Path)) { throw "恢复路径被保护规则拒绝：$($file.Path)" }
            $dest = Get-RootedFullPath $script:ProjectRootFull $file.Path '恢复目标路径'
            $parent = [IO.Path]::GetDirectoryName($dest)
            if (-not [IO.Directory]::Exists($parent)) { [void][IO.Directory]::CreateDirectory($parent) }
            [IO.File]::Copy((Join-Path $temp ("item-{0:D6}.bin" -f $i)), $dest, $true)
        }
        foreach ($entry in $toDelete) {
            $dest = Get-RootedFullPath $script:ProjectRootFull $entry.LocalRelative '恢复删除路径'
            if ([IO.File]::Exists($dest)) { [IO.File]::Delete($dest) }
        }

        foreach ($file in $archive.Files) {
            $dest = Get-RootedFullPath $script:ProjectRootFull $file.Path '恢复校验路径'
            if (-not [IO.File]::Exists($dest)) { throw "恢复校验失败：文件不存在：$($file.Path)" }
            if ((Get-FileSha256 $dest) -ne $file.Hash) { throw "恢复校验失败：文件哈希不一致：$($file.Path)" }
        }
        foreach ($entry in $toDelete) {
            $dest = Get-RootedFullPath $script:ProjectRootFull $entry.LocalRelative '恢复校验路径'
            if ([IO.File]::Exists($dest)) { throw "恢复校验失败：备份后新增的受管文件未被移除：$($entry.LocalRelative)" }
        }
        return [pscustomobject]@{ Restored = $archive.Files.Count; Deleted = $toDelete.Count }
    }
    finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

function Get-BackupKindLabel {
    param([string]$Kind)
    switch ($Kind) {
        'manual' { return '手动备份' }
        'auto-before-merge' { return '合并前自动备份' }
        'auto-before-restore' { return '恢复前自动备份' }
        default { return $Kind }
    }
}

function Get-BackupList {
    $list = @()
    if (-not (Test-Path -LiteralPath $script:BackupDir -PathType Container)) { return @() }
    $files = @(Get-ChildItem -LiteralPath $script:BackupDir -Filter 'ReAtmo-backup-*.zip' -File | Sort-Object Name -Descending)
    foreach ($file in $files) {
        try {
            $archive = Read-BackupArchive -ZipPath $file.FullName
            $list += [pscustomobject]@{
                Path = $file.FullName; FileName = $file.Name; Length = [long]$file.Length; Valid = $true
                Manifest = $archive.Manifest; Files = $archive.Files; Error = $null
            }
        }
        catch {
            $list += [pscustomobject]@{
                Path = $file.FullName; FileName = $file.Name; Length = [long]$file.Length; Valid = $false
                Manifest = $null; Files = @(); Error = $_.Exception.Message
            }
        }
    }
    return $list
}

function Show-BackupList {
    param($List)
    if ($List.Count -eq 0) { Write-Host '暂无备份。选择 [3] 手动备份，或执行合并时会自动创建。' -ForegroundColor Yellow; return }
    for ($i = 0; $i -lt $List.Count; $i++) {
        $item = $List[$i]
        if ($item.Valid) {
            Write-Host ("  [{0}] {1}" -f ($i + 1), $item.FileName)
            Write-Host ("      {0}    {1} 个文件    {2:N1} KB    {3}" -f ([string]$item.Manifest.createdAtLocal), $item.Files.Count, ($item.Length / 1KB), (Get-BackupKindLabel ([string]$item.Manifest.kind))) -ForegroundColor DarkGray
        }
        else {
            Write-Host ("  [{0}] {1}    [备份损坏或无法读取：{2}]" -f ($i + 1), $item.FileName, $item.Error) -ForegroundColor Red
        }
    }
}

function Invoke-BackupAction {
    $backup = New-ReAtmoBackup -Kind 'manual' -Reason '手动备份'
    Write-Host ''
    Write-Host '手动备份完成。' -ForegroundColor Green
    Write-Host ("文件：{0}    {1} 个受管文件    {2:N1} KB" -f $backup.Path, $backup.FileCount, ($backup.Length / 1KB))
    Write-Host '备份范围：当前开源清单中的本地受管文件。GameData、Resources、压缩包与缓存不在备份内，也不会被恢复操作改写。'
    return 0
}

function Invoke-ListBackupsAction {
    $list = @(Get-BackupList)
    Show-BackupList -List $list
    return 0
}

function Invoke-RestoreAction {
    $list = @(Get-BackupList)
    if ($script:RestorePathArg -ne '') {
        $candidate = $script:RestorePathArg
        if (-not [IO.Path]::IsPathRooted($candidate)) { $candidate = Join-Path $script:BackupDir $candidate }
        $candidate = [IO.Path]::GetFullPath($candidate)
        if (-not [IO.File]::Exists($candidate)) { throw "指定的备份不存在：$candidate" }
        $archive = Read-BackupArchive -ZipPath $candidate
    }
    else {
        Write-Host ''
        Write-Host '可用备份（按时间倒序）：'
        Show-BackupList -List $list
        if ($list.Count -eq 0) { return 0 }
        $selection = Read-Host '请输入要恢复的备份编号（直接回车取消）'
        if ([string]::IsNullOrWhiteSpace([string]$selection)) { Write-Host '已取消恢复。' -ForegroundColor Yellow; return 0 }
        $index = 0
        if (-not [int]::TryParse(([string]$selection).Trim(), [ref]$index) -or $index -lt 1 -or $index -gt $list.Count) { throw "无效的备份编号：$selection" }
        $chosen = $list[$index - 1]
        if (-not $chosen.Valid) { throw "所选备份已损坏，无法恢复：$($chosen.Error)" }
        $archive = Read-BackupArchive -ZipPath $chosen.Path
    }

    Write-Host ''
    Write-Host ("将恢复备份：{0}" -f $archive.ZipPath) -ForegroundColor Cyan
    Write-Host ("备份创建时间：{0}    类型：{1}    文件：{2} 个" -f ([string]$archive.Manifest.createdAtLocal), (Get-BackupKindLabel ([string]$archive.Manifest.kind)), $archive.Files.Count)
    Write-Host '恢复会直接覆盖当前同路径文件，并移除备份之后新增的受管文件；GameData、Resources 及清单外内容不会被改写。'
    if (-not (Confirm-Interactive '确认恢复这个备份？')) { Write-Host '已取消恢复。' -ForegroundColor Yellow; return 0 }

    $safety = New-ReAtmoBackup -Kind 'auto-before-restore' -Reason "恢复前自动备份（目标：$([IO.Path]::GetFileName($archive.ZipPath))）"
    Write-Host "已先创建恢复前自动备份：$($safety.Path)" -ForegroundColor Cyan
    $result = Restore-FromArchive -ZipPath $archive.ZipPath
    Write-Host ''
    Write-Host '手动恢复完成。' -ForegroundColor Green
    Write-Host ("恢复：{0} 个文件    移除备份后新增的受管文件：{1} 个" -f $result.Restored, $result.Deleted)
    Write-Host "恢复前自动备份：$($safety.Path)"
    Write-Host '说明：恢复只作用于本地受管文件；GitHub 远程仓库与同步基线不会被这次恢复修改。'
    return 0
}

function Show-Manifest {
    $snap = Get-LocalSnapshot
    Write-Host ''
    Write-Host "项目根目录：$($script:ProjectRootFull)"
    Write-Host "远程仓库：$($script:RepoUrl)（分支 $($script:RepoBranch)）"
    Write-Host ("硬性保护目录（永不进入开源清单、备份与合并写入）：{0}" -f ($script:ProtectedPaths -join '、')) -ForegroundColor Yellow
    Write-Host '开源规则（source -> target，按本地原路径映射）：'
    for ($i = 0; $i -lt $script:IncludeRules.Count; $i++) {
        $rule = $script:IncludeRules[$i]
        $items = @($snap.Files | Where-Object { $_.IncludeIndex -eq $i })
        $bytes = [long]0
        foreach ($item in $items) { $bytes += $item.Length }
        $kind = if ($rule.IsDirectory) { '目录' } else { '文件' }
        Write-Host ("  [{0}] {1} -> {2}  （{3}，{4} 个文件，{5:N2} MB）" -f ($i + 1), $rule.Source, $rule.Target, $kind, $items.Count, ($bytes / 1MB))
    }
    Write-Host ("合计开源：{0} 个文件，{1:N2} MB" -f $snap.TotalCount, ($snap.TotalBytes / 1MB)) -ForegroundColor Green
    Write-Host '硬性排除：GameData、Resources 以及 .zip/.7z/.rar、二进制与调试文件、日志、缓存、Git 元数据、状态与备份目录。'
    foreach ($protected in $script:ProtectedPaths) {
        $full = Get-RootedFullPath $script:ProjectRootFull $protected '受保护目录'
        if (Test-Path -LiteralPath $full) { Write-Host "  已确认：$protected 存在于项目中，且不在开源快照内。" -ForegroundColor DarkGray }
    }
    Write-Host '清单校验通过：允许清单生成成功，未发现受保护路径、状态目录或备份目录混入。'
}

function Start-Menu {
    while ($true) {
        Clear-Host
        Write-Host '============================================================' -ForegroundColor DarkCyan
        Write-Host '  ReAtmo 开源 / 合并 / 备份工具' -ForegroundColor Cyan
        Write-Host '============================================================' -ForegroundColor DarkCyan
        Write-Host ("  项目：{0}" -f $script:ProjectRootFull)
        Write-Host ("  仓库：{0}  [{1}]" -f $script:RepoUrl, $script:RepoBranch)
        Write-Host ("  硬性排除：{0}" -f ($script:ProtectedPaths -join '、')) -ForegroundColor Yellow
        Write-Host ''
        Write-Host '  [1] 一键开源    白名单文件按原路径直接上传，覆盖仓库现有文件'
        Write-Host '  [2] 一键合并    先自动备份，再把远程改动原地合并到现有文件'
        Write-Host '  [3] 手动备份    保存当前受管项目文件的本地快照'
        Write-Host '  [4] 手动恢复    从备份原地还原（恢复前自动再备份）'
        Write-Host '  [5] 检查清单    预览将开源的内容，不联网、不改文件'
        Write-Host '  [6] 打开备份文件夹'
        Write-Host '  [0] 退出'
        Write-Host ''
        $choice = Read-Host '请输入功能编号'
        if ($null -eq $choice) { return 0 }
        $choice = ([string]$choice).Trim()
        if ($choice -eq '0') { return 0 }
        if (@('1', '2', '3', '4', '5', '6') -notcontains $choice) {
            Write-Host '无效编号，请输入 0 到 6 之间的数字。' -ForegroundColor Yellow
            Start-Sleep -Milliseconds 700
            continue
        }
        $exitCode = 0
        try {
            switch ($choice) {
                '1' { $exitCode = Invoke-PublishAction }
                '2' { $exitCode = Invoke-MergeAction }
                '3' { $exitCode = Invoke-BackupAction }
                '4' { $exitCode = Invoke-RestoreAction }
                '5' { Show-Manifest; $exitCode = 0 }
                '6' {
                    if (-not (Test-Path -LiteralPath $script:BackupDir)) { New-Item -ItemType Directory -Force -Path $script:BackupDir | Out-Null }
                    Start-Process -FilePath 'explorer.exe' -ArgumentList ('"' + $script:BackupDir + '"')
                    Write-Host "已打开备份文件夹：$($script:BackupDir)"
                    $exitCode = 0
                }
            }
            if ($exitCode -ne 0) { Write-Host "操作未完成（退出码 $exitCode）。" -ForegroundColor Yellow }
        }
        catch {
            Write-Host ''
            Write-Host ("[错误] {0}" -f $_.Exception.Message) -ForegroundColor Red
        }
        Write-Host ''
        $wait = Read-Host '按回车返回菜单'
        if ($null -eq $wait) { return $exitCode }
    }
}

try {
    Initialize-Context -ProjectRootArg $ProjectRoot -ToolDirectoryArg $ToolDirectory -ConfigPathArg $ConfigPath
    $exitCode = 0
    switch ($Action) {
        'Menu' { $exitCode = Start-Menu }
        'Verify' { Show-Manifest; $exitCode = 0 }
        'ListBackups' { $exitCode = Invoke-ListBackupsAction }
        'Backup' { $exitCode = Invoke-BackupAction }
        'Publish' { $exitCode = Invoke-PublishAction }
        'Merge' { $exitCode = Invoke-MergeAction }
        'Restore' { $exitCode = Invoke-RestoreAction }
    }
    exit $exitCode
}
catch {
    Write-Host ''
    Write-Host ("[错误] {0}" -f $_.Exception.Message) -ForegroundColor Red
    exit 1
}
