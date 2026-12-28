[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$KeepStage
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $root 'src'
$distDir = Join-Path $root 'dist'
$releaseDir = Join-Path $distDir 'release'
$stageDir = Join-Path $releaseDir 'stage'
$verifyDir = Join-Path $releaseDir 'verify'
$exeName = 'ChatGptProxyTray.exe'
$exePath = Join-Path $distDir $exeName

$asmInfoPath = Join-Path $srcDir 'AssemblyInfo.cs'
$manifestPath = Join-Path $srcDir 'app.manifest'
$readmePath = Join-Path $root 'README.md'
$configPath = Join-Path $root 'config.ini'
$licensePath = Join-Path $root 'LICENSE'

foreach ($required in @($asmInfoPath, $manifestPath, $readmePath, $configPath, $licensePath)) {
    if (-not (Test-Path $required)) { throw ("缺少发布所需文件: " + $required) }
}

$asmInfo = Get-Content $asmInfoPath -Raw -Encoding UTF8
if ($asmInfo -notmatch 'AssemblyVersion\("(\d+\.\d+\.\d+)\.0"\)') {
    throw '无法从 src\AssemblyInfo.cs 读取 AssemblyVersion（需要 x.y.z.0 格式）'
}
$version = $Matches[1]
$fileVersion = $version + '.0'
$tag = 'v' + $version
$zipName = 'ChatGptProxyTray-' + $tag + '-win-x64.zip'
$notesPath = Join-Path $root ('docs\releases\' + $tag + '.md')

if ($asmInfo -notmatch ('AssemblyFileVersion\("' + [regex]::Escape($fileVersion) + '"\)')) {
    throw ("AssemblyInfo.cs 的 AssemblyFileVersion 不是 " + $fileVersion)
}
$manifest = Get-Content $manifestPath -Raw -Encoding UTF8
if ($manifest -notmatch ('assemblyIdentity version="' + [regex]::Escape($fileVersion) + '"')) {
    throw ("app.manifest 的 assemblyIdentity version 不是 " + $fileVersion)
}
$readme = Get-Content $readmePath -Raw -Encoding UTF8
if ($readme.IndexOf($zipName) -lt 0) {
    throw ("README.md 的 Release 下载文件名未更新为 " + $zipName)
}
if (-not (Test-Path $notesPath)) {
    throw ("缺少发布说明模板: " + $notesPath)
}
$configText = Get-Content $configPath -Raw -Encoding UTF8
if ($configText -match '(?m)^[ \t]*api_secret[ \t]*=[ \t]*\S+') {
    throw 'config.ini 的 api_secret 非空，拒绝把密钥打进发布包'
}

Write-Host ("发布版本: " + $tag + " (" + $fileVersion + ")")

if (-not $SkipBuild) {
    Write-Host '[1/5] 编译（build.ps1 -Clean -ResetConfig）...'
    & (Join-Path $root 'build.ps1') -Clean -ResetConfig
    if ($LASTEXITCODE -ne 0) { throw ("build.ps1 失败，退出码 " + $LASTEXITCODE) }
}
if (-not (Test-Path $exePath)) { throw ("找不到编译产物: " + $exePath) }

if (Test-Path $releaseDir) { Remove-Item -Path $releaseDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

$packageFiles = @($exeName, 'config.ini', 'LICENSE', 'README.md')
Copy-Item -Path $exePath -Destination (Join-Path $stageDir $exeName) -Force
Copy-Item -Path $configPath -Destination (Join-Path $stageDir 'config.ini') -Force
Copy-Item -Path $licensePath -Destination (Join-Path $stageDir 'LICENSE') -Force
Copy-Item -Path $readmePath -Destination (Join-Path $stageDir 'README.md') -Force

Write-Host '[2/5] 校验 exe 文件版本...'
$versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stageDir $exeName))
if ($versionInfo.FileVersion -ne $fileVersion) {
    throw ("exe FileVersion=" + $versionInfo.FileVersion + "，期望 " + $fileVersion + "；请重新编译")
}
if ($versionInfo.ProductVersion -ne $fileVersion) {
    throw ("exe ProductVersion=" + $versionInfo.ProductVersion + "，期望 " + $fileVersion + "；请重新编译")
}

Write-Host '[3/5] 生成 zip 并校验条目...'
$zipPath = Join-Path $releaseDir $zipName
Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $zipPath -CompressionLevel Optimal

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
}
finally {
    $archive.Dispose()
}
if ($entries.Count -ne $packageFiles.Count) {
    throw ("zip 条目数量异常: " + ($entries -join ', '))
}
foreach ($expected in $packageFiles) {
    if ($entries -notcontains $expected) { throw ("zip 缺少条目: " + $expected) }
}

Write-Host '[4/5] 解压比对并生成 SHA256 / 发布说明...'
Expand-Archive -Path $zipPath -DestinationPath $verifyDir
foreach ($item in $packageFiles) {
    $sourceHash = (Get-FileHash -Path (Join-Path $stageDir $item) -Algorithm SHA256).Hash
    $extractedHash = (Get-FileHash -Path (Join-Path $verifyDir $item) -Algorithm SHA256).Hash
    if ($sourceHash -ne $extractedHash) { throw ("zip 解压后内容不一致: " + $item) }
}

$zipHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path (Join-Path $releaseDir 'SHA256SUMS.txt') -Value ($zipHash + '  ' + $zipName) -Encoding ASCII

$notes = Get-Content $notesPath -Raw -Encoding UTF8
$hashPattern = 'SHA256（zip）：`[0-9a-f]{64}`'
if ($notes.IndexOf('{{SHA256_ZIP}}') -ge 0) {
    $notes = $notes.Replace('{{SHA256_ZIP}}', $zipHash)
}
elseif ($notes -match $hashPattern) {
    $notes = [regex]::Replace($notes, $hashPattern, ('SHA256（zip）：`' + $zipHash + '`'))
}
else {
    throw ("发布说明缺少 {{SHA256_ZIP}} 占位符或 SHA256（zip）校验行: " + $notesPath)
}
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $releaseDir ('release-notes-' + $tag + '.md')), $notes, $utf8NoBom)

Write-Host '[5/5] 清理暂存目录...'
if (-not $KeepStage) {
    Remove-Item -Path $stageDir -Recurse -Force
    Remove-Item -Path $verifyDir -Recurse -Force
}

Write-Host ''
Write-Host ("发布包: " + $zipPath)
Write-Host ("大小: " + (Get-Item $zipPath).Length + " bytes")
Write-Host ("条目: " + ($packageFiles -join ', '))
Write-Host ("SHA256: " + $zipHash)
Write-Host ("说明: " + (Join-Path $releaseDir ('release-notes-' + $tag + '.md')))
Write-Host ("校验: " + (Join-Path $releaseDir 'SHA256SUMS.txt'))
