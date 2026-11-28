# 生成 DogSC 的自包含 win-x64 发布目录，并校验 WinUI 资源是否齐全。
# 用法：powershell -ExecutionPolicy Bypass -File windows\installer\publish.ps1
param(
    [string]$Configuration = 'Release',
    [string]$PublishDir = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64')
)

$ErrorActionPreference = 'Stop'

$dotnet = if (-not [string]::IsNullOrWhiteSpace($env:DOTNET_ROOT)) {
    Join-Path $env:DOTNET_ROOT 'dotnet.exe'
}
else {
    'dotnet'
}

if (-not (Get-Command $dotnet -ErrorAction SilentlyContinue)) {
    throw "找不到 dotnet：$dotnet。请安装 .NET 9 SDK 或设置 DOTNET_ROOT。"
}

$project = Join-Path $PSScriptRoot '..\src\DogSC.App\DogSC.App.csproj'
$PublishDir = [System.IO.Path]::GetFullPath($PublishDir)
if (Test-Path $PublishDir) {
    Remove-Item $PublishDir -Recurse -Force
}

& $dotnet publish $project `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -o $PublishDir `
    --nologo `
    /nodeReuse:false

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败：$LASTEXITCODE"
}

foreach ($required in @('DogSC.App.exe', 'DogSC.App.pri', 'coreclr.dll', 'hostfxr.dll')) {
    if (-not (Test-Path (Join-Path $PublishDir $required))) {
        throw "发布目录缺少 $required。"
    }
}

if (-not (Get-ChildItem $PublishDir -Filter *.xbf -File)) {
    throw "发布目录缺少 WinUI 编译产物（*.xbf）。"
}

# 分发版不需要调试符号；Windows App SDK 元包带入的 AI/ML 运行时也未在本应用中使用。
$prunePatterns = @(
    '*.pdb',
    'onnxruntime.dll',
    'DirectML.dll',
    'Microsoft.ML.OnnxRuntime.dll',
    'Microsoft.Windows.AI*',
    'Microsoft.Windows.Workloads*',
    'Microsoft.Windows.Private.Workloads*',
    'Microsoft.Windows.Internal.AI*',
    'Microsoft.Asg.SemanticIndex*',
    'workloads*.json'
)

$pruned = 0
foreach ($pattern in $prunePatterns) {
    Get-ChildItem $PublishDir -File -Filter $pattern | ForEach-Object {
        Remove-Item $_.FullName -Force
        $pruned++
    }
}
Write-Output "PRUNED=$pruned"

$files = Get-ChildItem $PublishDir -Recurse -File
$sizeMb = [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1)
Write-Output "PUBLISH=$PublishDir FILES=$($files.Count) SIZE_MB=$sizeMb"
