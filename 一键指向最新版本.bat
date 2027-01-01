@echo off
setlocal
chcp 65001 >nul
set "AES_BAT=%~f0"
if /I "%~1"=="--dry-run" set "AES_DRY_RUN=1"
if /I "%~1"=="/nopause" set "AES_NO_PAUSE=1"
if /I "%~2"=="/nopause" set "AES_NO_PAUSE=1"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop';$t=[IO.File]::ReadAllText($env:AES_BAT,[Text.Encoding]::UTF8);$m='#__AES_PS_BEGIN__';$i=$t.LastIndexOf($m);if($i -lt 0){throw 'missing script body'};Invoke-Expression ($t.Substring($i+$m.Length))"
set "RC=%ERRORLEVEL%"
if not "%AES_NO_PAUSE%"=="1" pause
exit /b %RC%
#__AES_PS_BEGIN__
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

$MainRepo = 'Adzuki-hd/ADOFAIEditorStudio'
$ManifestRepo = 'Adzuki-hd/ADOFAIEditorStudio-manifest'
$DryRun = ($env:AES_DRY_RUN -eq '1')
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Write-Step([string]$Text) {
    Write-Host ''
    Write-Host ('== ' + $Text + ' ==') -ForegroundColor Cyan
}

function Invoke-GhText {
    param([string[]]$GhArguments)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $script:GhExe
    $quoted = @()
    foreach ($arg in $GhArguments) {
        if ($arg -match '[\s"]') {
            $quoted += ('"' + ($arg -replace '"', '\"') + '"')
        } else {
            $quoted += $arg
        }
    }
    $psi.Arguments = $quoted -join ' '
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $Utf8NoBom
    $psi.StandardErrorEncoding = $Utf8NoBom
    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    if (-not $proc.Start()) { throw '无法启动 gh。' }
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    if (-not $proc.WaitForExit(120000)) {
        try { $proc.Kill() } catch {}
        throw 'gh 超过 120 秒仍未返回，已停止。'
    }
    $stdout = $outTask.Result
    $stderr = $errTask.Result
    if ($proc.ExitCode -ne 0) {
        $detail = ($stderr + ' ' + $stdout).Trim()
        throw ('gh 调用失败（退出码 ' + $proc.ExitCode + '）：' + $detail)
    }
    return $stdout
}

function Get-GhJson {
    param([string]$Endpoint)
    return ((Invoke-GhText @('api', $Endpoint)) | ConvertFrom-Json)
}

function Get-Sha256([byte[]]$Bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash($Bytes))).Replace('-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Get-GhFileBytes {
    # 传入的是 gh api 转换出来的对象（content / encoding / sha）；写成 [string] 会被转成
    # 类型名字符串，三个属性全都读不到，回读校验必然报「没有可校验的内容」。
    param([object]$ContentObject)
    $bytes = $null
    if ($ContentObject.encoding -eq 'base64' -and $ContentObject.content) {
        $bytes = [Convert]::FromBase64String((([string]$ContentObject.content) -replace '\s', ''))
    } elseif ($ContentObject.sha) {
        $blob = Get-GhJson ('repos/' + $ManifestRepo + '/git/blobs/' + [string]$ContentObject.sha)
        if ($blob.encoding -ne 'base64' -or -not $blob.content) {
            throw '清单仓库文件返回了无法读取的内容编码。'
        }
        $bytes = [Convert]::FromBase64String((([string]$blob.content) -replace '\s', ''))
    } else {
        throw '清单仓库文件没有可校验的内容。'
    }
    return $bytes
}

try {
    Write-Host 'ADOFAI Editor Studio — 将自动更新指向最新正式版' -ForegroundColor White
    if ($DryRun) { Write-Host '（演练模式：只下载校验并显示计划，不写入 GitHub。）' -ForegroundColor Yellow }

    Write-Step '检查本机 GitHub 登录'
    $ghCommand = Get-Command gh.exe -ErrorAction SilentlyContinue
    if ($null -eq $ghCommand) { throw '未找到 gh.exe。请先安装 GitHub CLI 并登录。' }
    $script:GhExe = $ghCommand.Source
    Invoke-GhText @('auth', 'status') | Out-Null
    $repoInfo = Get-GhJson ('repos/' + $ManifestRepo)
    if ($null -eq $repoInfo.permissions -or -not $repoInfo.permissions.push) {
        throw ('当前 gh 账号没有写入 ' + $ManifestRepo + ' 的权限。')
    }
    Write-Host ('  gh 已登录；清单仓库有写入权限；默认分支：' + $repoInfo.default_branch)
    if ($repoInfo.default_branch -ne 'main') { throw '清单仓库默认分支不再是 main，请先核对下载地址模板。' }

    Write-Step '查找最新正式版'
    $releases = (Invoke-GhText @('api', ('repos/' + $MainRepo + '/releases?per_page=100'))) | ConvertFrom-Json
    $candidates = @()
    foreach ($rel in $releases) {
        if ($rel.draft -or $rel.prerelease) { continue }
        $versionMatch = [regex]::Match([string]$rel.tag_name, '^v?(\d+(?:\.\d+){1,3})$')
        if (-not $versionMatch.Success) { continue }
        $parsedVersion = $null
        if (-not [version]::TryParse($versionMatch.Groups[1].Value, [ref]$parsedVersion)) { continue }
        $candidates += New-Object psobject -Property @{
            Version = $parsedVersion
            VersionText = $versionMatch.Groups[1].Value
            Release = $rel
        }
    }
    if ($candidates.Count -eq 0) { throw '没有找到可用的正式版 Release。' }
    $latest = @($candidates | Sort-Object -Property Version -Descending)[0]
    $version = [string]$latest.VersionText
    $release = $latest.Release
    Write-Host ('  最新正式版：v' + $version + '（Release ' + [string]$release.tag_name + '）')

    $assetName = 'ADOFAIEditorStudio-v' + $version + '.zip'
    $assets = @($release.assets | Where-Object { $_.name -ceq $assetName })
    if ($assets.Count -ne 1) { throw ('最新 Release 中没有唯一的发布包资产 ' + $assetName + '。') }
    $asset = $assets[0]
    $digestMatch = [regex]::Match([string]$asset.digest, '^sha256:([0-9a-fA-F]{64})$')
    if (-not $digestMatch.Success) { throw 'GitHub Release 没有提供发布包的 SHA-256 摘要，已停止。' }
    $expectedHash = $digestMatch.Groups[1].Value.ToLowerInvariant()
    Write-Host ('  发布包：' + $assetName + '，' + $asset.size + ' 字节')
    Write-Host ('  Release 摘要：' + $expectedHash)

    $workDir = Join-Path ([IO.Path]::GetTempPath()) ('aes-update-target-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $workDir | Out-Null
    try {
        $zipPath = Join-Path $workDir $assetName
        Write-Host '  下载发布包并校验...'
        Invoke-GhText @('release', 'download', [string]$release.tag_name, '--repo', $MainRepo, '--pattern', $assetName, '--dir', $workDir, '--clobber') | Out-Null
        if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) { throw '下载结束后没有找到发布包。' }
        $zipFile = Get-Item -LiteralPath $zipPath
        if ([int64]$zipFile.Length -ne [int64]$asset.size) { throw '下载的发布包大小与 Release 不一致。' }
        $actualHash = Get-Sha256 ([IO.File]::ReadAllBytes($zipPath))
        if ($actualHash -ne $expectedHash) { throw '下载的发布包 SHA-256 与 Release 摘要不一致。' }

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            $infoEntries = @($archive.Entries | Where-Object { $_.Name -ieq 'Info.json' })
            if ($infoEntries.Count -ne 1) { throw '发布包中应恰好有一份 Info.json。' }
            $reader = New-Object IO.StreamReader($infoEntries[0].Open(), [Text.Encoding]::UTF8, $true)
            try { $packedInfo = ($reader.ReadToEnd() | ConvertFrom-Json) } finally { $reader.Dispose() }
            if ([string]$packedInfo.Version -ne $version) {
                throw ('发布包 Info.json 版本是 ' + [string]$packedInfo.Version + '，与 Release 版本 ' + $version + ' 不一致。')
            }
        } finally {
            $archive.Dispose()
        }
        Write-Host '  通过：大小、SHA-256、包内 Info.json 版本均一致。'

        Write-Step '读取当前自动更新清单'
        $manifestMeta = Get-GhJson ('repos/' + $ManifestRepo + '/contents/version.json?ref=main')
        $manifest = (($Utf8NoBom.GetString([Convert]::FromBase64String((([string]$manifestMeta.content) -replace '\s', ''))) ).TrimStart([char]0xFEFF)) | ConvertFrom-Json
        Write-Host ('  当前：min=' + [string]$manifest.min + '，latest=' + [string]$manifest.latest)
        Write-Host ('  当前：url=' + [string]$manifest.url)

        foreach ($field in @('min', 'latest')) {
            $currentVersion = $null
            if ([version]::TryParse([string]$manifest.$field, [ref]$currentVersion) -and $currentVersion -gt $latest.Version) {
                throw ('清单的 ' + $field + '=' + [string]$manifest.$field + ' 高于公开最新正式版，拒绝自动降级。')
            }
        }

        $assetUrl = 'https://testingcf.jsdelivr.net/gh/' + $ManifestRepo + '@main/' + $assetName
        $note = [string]$release.body
        if ($null -eq $note) { $note = '' }
        $note = $note.TrimStart([char]0xFEFF).Replace("`r`n", "`n").Replace("`r", "`n").Trim()
        if ([string]::IsNullOrWhiteSpace($note)) { $note = 'ADOFAI Editor Studio ' + $version + ' 更新公告' }

        Write-Step '核对清单仓库里的发布包'
        $rootEntries = (Invoke-GhText @('api', ('repos/' + $ManifestRepo + '/contents?ref=main'))) | ConvertFrom-Json
        $existingAsset = $null
        foreach ($entry in $rootEntries) {
            if ($entry.type -eq 'file' -and $entry.name -ceq $assetName) { $existingAsset = $entry; break }
        }
        $assetReady = $false
        if ($null -eq $existingAsset) {
            Write-Host ('  ' + $assetName + ' 尚未存入清单仓库，运行时需要先上传它。')
        } else {
            $existingAssetFull = Get-GhJson ('repos/' + $ManifestRepo + '/contents/' + $assetName + '?ref=main')
            $existingHash = Get-Sha256 (Get-GhFileBytes $existingAssetFull)
            if ($existingHash -ne $actualHash) {
                throw ('清单仓库已有同名 ' + $assetName + '，但内容与最新 Release 不一致。为免覆盖已发布包，未修改清单。')
            }
            $assetReady = $true
            Write-Host '  已存在同名且 SHA-256 完全一致的发布包，无需重复上传。'
        }

        $manifestNeedsUpdate = (
            [string]$manifest.min -ne $version -or
            [string]$manifest.latest -ne $version -or
            [string]$manifest.url -ne $assetUrl -or
            [string]$manifest.note -ne $note
        )
        Write-Host ''
        Write-Host '计划结果：'
        Write-Host ('  min / latest : ' + $version + ' / ' + $version)
        Write-Host ('  url          : ' + $assetUrl)
        Write-Host ('  note         : 最新 Release 更新公告（' + $note.Length + ' 字符）')
        Write-Host ('  清单仓库     : ' + $(if ($assetReady) { '包已就绪' } else { '上传 ' + $assetName }) + '；version.json ' + $(if ($manifestNeedsUpdate) { '需要更新' } else { '无需修改' }))

        if ($DryRun) {
            Write-Host ''
            Write-Host '演练通过：没有向 GitHub 上传文件、修改清单或创建提交。' -ForegroundColor Green
            exit 0
        }

        $defaultBranch = [string]$repoInfo.default_branch
        if (-not $assetReady) {
            Write-Step '上传发布包到自动更新仓库'
            $assetPayloadPath = Join-Path $workDir 'asset-payload.json'
            $assetPayload = [ordered]@{
                message = 'release ' + $version
                content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($zipPath))
                branch = $defaultBranch
            }
            [IO.File]::WriteAllText($assetPayloadPath, ($assetPayload | ConvertTo-Json -Compress), $Utf8NoBom)
            Invoke-GhText @('api', '--method', 'PUT', ('repos/' + $ManifestRepo + '/contents/' + $assetName), '--input', $assetPayloadPath, '--silent') | Out-Null
            Write-Host ('  已上传：' + $assetName)
        }

        if ($manifestNeedsUpdate) {
            Write-Step '更新 version.json 并提交'
            $manifest.min = $version
            $manifest.latest = $version
            $manifest.url = $assetUrl
            $manifest.note = $note
            $manifestJson = ($manifest | ConvertTo-Json -Depth 20) + "`n"
            $manifestBytes = $Utf8NoBom.GetBytes($manifestJson)
            $manifestPayloadPath = Join-Path $workDir 'manifest-payload.json'
            $manifestPayload = [ordered]@{
                message = 'point auto-update target to ' + $version
                content = [Convert]::ToBase64String($manifestBytes)
                sha = [string]$manifestMeta.sha
                branch = $defaultBranch
            }
            [IO.File]::WriteAllText($manifestPayloadPath, ($manifestPayload | ConvertTo-Json -Compress), $Utf8NoBom)
            Invoke-GhText @('api', '--method', 'PUT', ('repos/' + $ManifestRepo + '/contents/version.json'), '--input', $manifestPayloadPath, '--silent') | Out-Null
            Write-Host '  已提交新的自动更新清单。'
        }

        Write-Step '回读验证'
        $verifiedMeta = Get-GhJson ('repos/' + $ManifestRepo + '/contents/version.json?ref=main')
        $verified = (($Utf8NoBom.GetString([Convert]::FromBase64String((([string]$verifiedMeta.content) -replace '\s', ''))) ).TrimStart([char]0xFEFF)) | ConvertFrom-Json
        if ([string]$verified.min -ne $version -or [string]$verified.latest -ne $version -or [string]$verified.url -ne $assetUrl -or [string]$verified.note -ne $note) {
            throw '回读的 version.json 与刚写入的目标不一致。'
        }
        if ($manifestNeedsUpdate -and $verifiedMeta.sha -eq $manifestMeta.sha) {
            throw '更新 version.json 后回读的文件摘要没有变化。'
        }
        $verifiedAsset = Get-GhJson ('repos/' + $ManifestRepo + '/contents/' + $assetName + '?ref=main')
        if ((Get-Sha256 (Get-GhFileBytes $verifiedAsset)) -ne $actualHash) {
            throw '回读的清单仓库发布包 SHA-256 不一致。'
        }
        if ($manifestNeedsUpdate) {
            Write-Host ('  version.json 已更新，文件摘要：' + [string]$verifiedMeta.sha) -ForegroundColor Green
        } else {
            Write-Host '  version.json 已指向最新正式版，无需修改。' -ForegroundColor Green
        }
        Write-Host ('  发布包已在清单仓库中，SHA-256：' + $actualHash) -ForegroundColor Green
        Write-Host ''
        Write-Host ('完成：自动更新已指向 v' + $version + '。低于 ' + $version + ' 的版本下次启动会被要求更新。') -ForegroundColor Green
        Write-Host '下一步：用已装好的最新版重启游戏，确认更新器不再提示安装旧版本。'
        exit 0
    } finally {
        if (Test-Path -LiteralPath $workDir) {
            Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
} catch {
    Write-Host ''
    Write-Host ('未完成：' + $_.Exception.Message) -ForegroundColor Red
    Write-Host '自动更新是否被改动，以 GitHub 清单仓库最新提交为准；修正原因后可直接重跑。'
    exit 1
}
