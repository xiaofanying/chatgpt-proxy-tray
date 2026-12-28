# ChatGPT 代理助手 —— 纯单元测试（不启动 ChatGPT，不修改配置/注册表）
# 用法（在仓库根目录）：
#   pwsh -NoProfile -ExecutionPolicy Bypass -File test-unit.ps1
$ErrorActionPreference = 'Stop'

try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$sourceDir = Join-Path $root 'src'
$testFile = Join-Path $root 'tests\UnitTests.cs'
$distDir = Join-Path $root 'dist'
$runner = Join-Path $distDir 'unit-tests.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $compiler)) {
    Write-Host ("找不到 csc.exe（需要 .NET Framework 4.x）: " + $compiler) -ForegroundColor Red
    exit 1
}
if (-not (Test-Path $testFile)) {
    Write-Host ("找不到单元测试源文件: " + $testFile) -ForegroundColor Red
    exit 1
}

New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$sources = @(Get-ChildItem -Path $sourceDir -Filter *.cs | Sort-Object Name | ForEach-Object { $_.FullName })
$sources += $testFile

$compilerArgs = @(
    '/nologo'
    '/target:exe'
    '/platform:x64'
    '/codepage:65001'
    '/utf8output'
    '/optimize+'
    '/main:ChatGptProxyTray.UnitTests'
    ('/out:' + $runner)
) + $sources

& $compiler $compilerArgs
if ($LASTEXITCODE -ne 0) {
    Write-Host ("单元测试编译失败，csc 退出码 " + $LASTEXITCODE) -ForegroundColor Red
    exit 1
}

& $runner
exit $LASTEXITCODE
