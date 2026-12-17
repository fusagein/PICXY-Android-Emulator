#Requires -Version 5.1
<#
.SYNOPSIS
    Generates the WiX 3 source for the PICXY MSI from the published app directory.

.DESCRIPTION
    The generated file contains one <Component> per file in artifacts/app plus the
    per-user data cleanup, so the installer stays correct when the .NET output changes.
    Output: installer/wix/PICXY.generated.wxs
#>
param(
    [string]$Version = '0.1.0',
    [string]$SourceDir = 'artifacts/app',
    [string]$OutputFile = 'installer/wix/PICXY.generated.wxs'
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root

$source = Join-Path $root $SourceDir
if (-not (Test-Path $source)) { throw "Published app directory not found: $source" }

$appId = '{{7C1B2C4E-9D3A-4F6B-8A21-5E0D3C9B7F10}}'
$upgradeCode = '{{B4E8F1A2-3C5D-4E7F-9A0B-1C2D3E4F5A6B}}'
$manufacturer = 'PICXY STUDIO'
$productName = 'PICXY Android Emulator'

$sb = New-Object System.Text.StringBuilder
$null = $sb.AppendLine('<?xml version="1.0" encoding="UTF-8"?>')
$null = $sb.AppendLine('<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi">')
$null = $sb.AppendLine("  <Product Id=`"$appId`" Name=`"$productName`" Language=`"1033`" Version=`"$Version`" Manufacturer=`"$manufacturer`" UpgradeCode=`"$upgradeCode`">")
$null = $sb.AppendLine('    <Package InstallerVersion="500" Compressed="yes" InstallScope="perUser" Platform="x64" Description="PICXY Android Emulator" />')
$null = $sb.AppendLine('    <MajorUpgrade DowngradeErrorMessage="A newer version of PICXY Android Emulator is already installed." />')
$null = $sb.AppendLine('    <MediaTemplate EmbedCab="yes" />')
$null = $sb.AppendLine('    <Property Id="ARPPRODUCTICON" Value="PicxyIcon" />')
$null = $sb.AppendLine('    <Icon Id="PicxyIcon" SourceFile="assets\branding\picxy.ico" />')
$null = $sb.AppendLine('    <Directory Id="TARGETDIR" Name="SourceDir">')
$null = $sb.AppendLine('      <Directory Id="LocalAppDataFolder">')
$null = $sb.AppendLine('        <Directory Id="ProgramsFolder" Name="PICXY">')
$null = $sb.AppendLine('          <Directory Id="INSTALLFOLDER" Name="Android Emulator">')
$null = $sb.AppendLine('            <Directory Id="ToolsFolder" Name="tools" />')
$null = $sb.AppendLine('          </Directory>')
$null = $sb.AppendLine('        </Directory>')
$null = $sb.AppendLine('      </Directory>')
$null = $sb.AppendLine('    </Directory>')

# Feature + component groups
$null = $sb.AppendLine('    <Feature Id="MainFeature" Title="PICXY Android Emulator" Level="1">')

$files = Get-ChildItem -Path $source -Recurse -File | Where-Object { $_.FullName -notmatch '\\tools\\' }
$index = 0
$null = $sb.AppendLine("      <ComponentGroup Id=`"AppFiles`" Directory=`"INSTALLFOLDER`">")
foreach ($file in $files) {
    $relative = $file.FullName.Substring($source.Length).TrimStart('\')
    $id = "cmp{0:D4}" -f $index
    $fileId = "fil{0:D4}" -f $index
    $null = $sb.AppendLine("        <Component Id=`"$id`" Guid=`"*`">")
    $null = $sb.AppendLine("          <File Id=`"$fileId`" Source=`"$($file.FullName)`" KeyPath=`"yes`" />")
    $null = $sb.AppendLine('        </Component>')
    $index++
}
$null = $sb.AppendLine('      </ComponentGroup>')
$null = $sb.AppendLine("      <ComponentRef Id=`"AppFiles`" />")

# Native tools (Rust + C++) next to the app
$toolsDir = Join-Path $source 'tools'
if (Test-Path $toolsDir) {
    $tools = Get-ChildItem -Path $toolsDir -File -Filter '*.exe'
    if ($tools.Count -gt 0) {
        $null = $sb.AppendLine("      <ComponentGroup Id=`"ToolFiles`" Directory=`"ToolsFolder`">")
        $t = 0
        foreach ($tool in $tools) {
            $null = $sb.AppendLine("        <Component Id=`"cmptool{0:D2}`" Guid=`"*`">" -f $t)
            $null = $sb.AppendLine("          <File Id=`"filtool{0:D2}`" Source=`"$($tool.FullName)`" KeyPath=`"yes`" />" -f $t)
            $null = $sb.AppendLine('        </Component>')
            $t++
        }
        $null = $sb.AppendLine('      </ComponentGroup>')
        $null = $sb.AppendLine("      <ComponentRef Id=`"ToolFiles`" />")
    }
}

$null = $sb.AppendLine('    </Feature>')
$null = $sb.AppendLine('    <Property Id="WIXUI_INSTALLDIR" Value="INSTALLFOLDER" />')
$null = $sb.AppendLine('    <UIRef Id="WixUI_InstallDir" />')
$null = $sb.AppendLine('    <UIRef Id="WixUI_ErrorProgressText" />')
$null = $sb.AppendLine('  </Product>')
$null = $sb.AppendLine('</Wix>')

$outPath = Join-Path $root $OutputFile
New-Item -ItemType Directory -Force -Path (Split-Path $outPath) | Out-Null
Set-Content -Path $outPath -Value $sb.ToString() -Encoding UTF8
Write-Host "Generated WiX source: $outPath ($index app files)"
