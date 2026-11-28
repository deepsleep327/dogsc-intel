# 生成 DogSC 每用户 MSI 安装包。
# 用法：powershell -ExecutionPolicy Bypass -File windows\installer\build-msi.ps1
param(
    [string]$PublishDir = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64'),
    [string]$MsiPath = ''
)

$ErrorActionPreference = 'Stop'

# 版本号只从应用工程读取，避免 csproj/脚本/文件名三处漂移。
$projectPath = Join-Path $PSScriptRoot '..\src\DogSC.App\DogSC.App.csproj'
[xml]$project = Get-Content $projectPath -Raw
$version = @($project.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
if (-not $version) { throw "无法从 $projectPath 读取 Version。" }
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw "MSI 只支持三段数字版本，当前为 $version。"
}

if ([string]::IsNullOrWhiteSpace($MsiPath)) {
    $MsiPath = Join-Path $PSScriptRoot "..\artifacts\DogSC-$version-win-x64.msi"
}

$publish = (Resolve-Path $PublishDir).Path
$wix = (Resolve-Path (Join-Path $PSScriptRoot '..\.tools\wix.exe')).Path
$MsiPath = [System.IO.Path]::GetFullPath($MsiPath)
$artifactsDir = Split-Path $MsiPath -Parent
New-Item -ItemType Directory -Path $artifactsDir -Force | Out-Null
if (Test-Path $MsiPath) { Remove-Item $MsiPath -Force }

# 发布目录必须来自自包含发布，且带上 WinUI 资源，否则打出的包必然启动失败。
foreach ($required in @('DogSC.App.exe', 'DogSC.App.pri', 'coreclr.dll', 'hostfxr.dll')) {
    if (-not (Test-Path (Join-Path $publish $required))) {
        throw "发布目录缺少 $required，请先运行 windows\installer\publish.ps1。"
    }
}

if (-not (Get-ChildItem $publish -Filter *.xbf -File)) {
    throw "发布目录缺少 WinUI 编译产物（*.xbf），请先运行 windows\installer\publish.ps1。"
}

$workDir = Join-Path ([System.IO.Path]::GetTempPath()) ('dogsc-msi-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workDir -Force | Out-Null

$script:fileIndex = 0
$script:dirIndex = 0
$script:componentIds = New-Object System.Collections.Generic.List[string]

function ConvertTo-XmlAttribute {
    param([string]$Value)
    return [System.Security.SecurityElement]::Escape($Value)
}

# 递归输出目录树：文件生成组件，子目录保留原有层级。
function Get-DirectoryContentXml {
    param([System.IO.DirectoryInfo]$Directory)

    $builder = New-Object System.Text.StringBuilder

    foreach ($file in ($Directory.GetFiles() | Where-Object { $_.Extension -ne '.pdb' } | Sort-Object Name)) {
        $script:fileIndex++
        $componentId = 'cmp{0:D4}' -f $script:fileIndex
        $fileId = 'fil{0:D4}' -f $script:fileIndex
        $script:componentIds.Add($componentId)
        $source = ConvertTo-XmlAttribute $file.FullName
        [void]$builder.AppendLine("        <Component Id=`"$componentId`" Guid=`"*`"><File Id=`"$fileId`" Source=`"$source`" KeyPath=`"yes`" /></Component>")
    }

    foreach ($subDirectory in ($Directory.GetDirectories() | Sort-Object Name)) {
        $script:dirIndex++
        $directoryId = 'dir{0:D3}' -f $script:dirIndex
        $name = ConvertTo-XmlAttribute $subDirectory.Name
        [void]$builder.AppendLine("        <Directory Id=`"$directoryId`" Name=`"$name`">")
        [void]$builder.Append((Get-DirectoryContentXml -Directory $subDirectory))
        [void]$builder.AppendLine('        </Directory>')
    }

    return $builder.ToString()
}

$directoryContent = Get-DirectoryContentXml -Directory (Get-Item $publish)
$componentRefs = ($script:componentIds | ForEach-Object { "      <ComponentRef Id=`"$_`" />" }) -join "`r`n"

$wxs = @"
<?xml version="1.0" encoding="utf-8"?>
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
  <!-- DogSC 每用户安装包：安装到 %LOCALAPPDATA%\Programs\DogSC，不请求管理员权限。 -->
  <Package
    Name="DogSC"
    Manufacturer="DogSC"
    Version="$version"
    UpgradeCode="7F2C1B34-9D4A-4C1E-B8F7-2A6E5D91C3B0"
    Scope="perUser"
    Compressed="yes">

    <MajorUpgrade
      AllowSameVersionUpgrades="yes"
      DowngradeErrorMessage="已安装更新版本的 DogSC。" />
    <MediaTemplate EmbedCab="yes" CompressionLevel="medium" />

    <StandardDirectory Id="LocalAppDataFolder">
      <Directory Id="ProgramsFolder" Name="Programs">
        <Directory Id="INSTALLFOLDER" Name="DogSC" />
      </Directory>
    </StandardDirectory>

    <StandardDirectory Id="ProgramMenuFolder">
      <Directory Id="AppMenuFolder" Name="DogSC" />
    </StandardDirectory>

    <Feature Id="MainFeature" Title="DogSC" Level="1">
      <ComponentGroupRef Id="AppFiles" />
      <ComponentRef Id="StartMenuShortcut" />
    </Feature>
  </Package>

  <Fragment>
    <DirectoryRef Id="INSTALLFOLDER">
$directoryContent    </DirectoryRef>
  </Fragment>

  <Fragment>
    <ComponentGroup Id="AppFiles">
$componentRefs
    </ComponentGroup>
  </Fragment>

  <Fragment>
    <Component Id="StartMenuShortcut" Directory="AppMenuFolder" Guid="C4A7B0D2-5E31-4F68-9A7C-3B2D8E6F1A05">
      <Shortcut
        Id="DogSCShortcut"
        Name="DogSC"
        Description="屏幕录制与编辑"
        Target="[INSTALLFOLDER]DogSC.App.exe"
        WorkingDirectory="INSTALLFOLDER"
        Advertise="no" />
      <RemoveFolder Id="RemoveAppMenuFolder" On="uninstall" />
      <RegistryValue Root="HKCU" Key="Software\DogSC" Name="Installed" Type="integer" Value="1" KeyPath="yes" />
    </Component>
  </Fragment>
</Wix>
"@

$wxsPath = Join-Path $workDir 'DogSC.wxs'
[System.IO.File]::WriteAllText($wxsPath, $wxs, (New-Object System.Text.UTF8Encoding($false)))

Write-Output "FILES=$($script:fileIndex) DIRS=$($script:dirIndex)"
& $wix build $wxsPath -arch x64 -o $MsiPath
if ($LASTEXITCODE -ne 0) { throw "WiX 构建失败：$LASTEXITCODE" }

$msi = Get-Item $MsiPath
Write-Output "MSI=$($msi.FullName) SIZE_MB=$([math]::Round($msi.Length / 1MB, 1))"
