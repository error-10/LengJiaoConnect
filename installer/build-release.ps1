param(
    [string]$Version = ""
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Version)) {
    $csproj = Get-Content (Join-Path $root "LengJiaoConnect.Avalonia.csproj") -Raw -Encoding UTF8
    if ($csproj -match '<Version>([^<]+)</Version>') { $Version = $Matches[1].Trim() }
    else { throw "无法从 csproj 读取 Version" }
}

$pubDir  = Join-Path $root "publish"
$distDir = Join-Path $root "dist"
if (Test-Path $pubDir)  { Remove-Item $pubDir -Recurse -Force }
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

Write-Host "=== 1. dotnet publish (v$Version) ==="
dotnet publish (Join-Path $root "LengJiaoConnect.Avalonia.csproj") -c Release -r win-x64 --self-contained false -p:DebugType=None -p:DebugSymbols=false -o $pubDir --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "=== 2. 打包绿色版 ZIP ==="
$zipPath = Join-Path $distDir "LengJiaoConnect-$Version-win64.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path "$pubDir\*" -DestinationPath $zipPath -CompressionLevel Optimal -Force
Write-Host "ZIP  : $zipPath ($([math]::Round((Get-Item $zipPath).Length / 1MB, 2)) MB)"

Write-Host "=== 3. 编译 Inno Setup 安装包 ==="
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "找不到 Inno Setup 6 (ISCC.exe)" }

& $iscc "/DMyAppVersion=$Version" "/DPublishDir=$pubDir" "/DOutputDir=$distDir" (Join-Path $PSScriptRoot "LengJiaoConnect.iss")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$setupPath = Join-Path $distDir "LengJiaoConnect-Setup-$Version.exe"
Write-Host "SETUP: $setupPath ($([math]::Round((Get-Item $setupPath).Length / 1MB, 2)) MB)" -ForegroundColor Green