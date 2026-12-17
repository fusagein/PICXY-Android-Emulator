#Requires -Version 5.1
<#
.SYNOPSIS
    Generates the complete WiX v3 source for the PICXY MSI from the published app directory.

.DESCRIPTION
    The shipped layout (identical to the portable archive) is:

        PICXY.exe        native launcher, the single click target
        README.txt       quick start
        app\             the self-contained WinUI 3 application (runtime + DLLs, incl. app\tools\)

    This script mirrors exactly that layout into the per-user install folder
    (%LOCALAPPDATA%\PICXY\Android Emulator): one <Component> per file, one <Directory>
    per sub-folder, Start-menu and desktop shortcuts pointing at PICXY.exe.

    The generated file is self-contained and compiles with:
        candle -arch x64 installer/wix/PICXY.generated.wxs -o build/wix/PICXY.wixobj
        light build/wix/PICXY.wixobj -ext WixUIExtension -cultures:en-us -o PICXY.msi

.OUTPUTS
    installer/wix/PICXY.generated.wxs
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
if (-not (Test-Path (Join-Path $source 'PICXY.exe'))) { throw "Launcher not found: $source\PICXY.exe (run build-all.ps1 first)" }

$productId = '{7C1B2C4E-9D3A-4F6B-8A21-5E0D3C9B7F10}'
$upgradeCode = '{B4E8F1A2-3C5D-4E7F-9A0B-1C2D3E4F5A6B}'
$manufacturer = 'PICXY STUDIO'
$productName = 'PICXY Android Emulator'

# Deterministic, collision-free component GUIDs: UUID-v5 style name-based hash of the
# file's path relative to the publish root.
function Get-StableGuid([string]$name) {
    $sha1 = [System.Security.Cryptography.SHA1]::Create()
    try {
        $bytes = $sha1.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("PICXY.AndroidEmulator.Component." + $name))
    } finally { $sha1.Dispose() }
    $guid = New-Object byte[] 16
    [Array]::Copy($bytes, $guid, 16)
    $guid[7] = ($guid[7] -band 0x0F) -bor 0x50   # version 5
    $guid[8] = ($guid[8] -band 0x3F) -bor 0x80   # RFC 4122 variant
    return ([guid]::new($guid)).ToString().ToUpperInvariant()
}

# ── Collect the directory tree (relative paths, '/' separated) ────────────────
$allFiles = Get-ChildItem -Path $source -Recurse -File
$dirIds = @{}          # relative dir ("app", "app/tools") -> WiX directory Id
$dirOrder = New-Object System.Collections.Generic.List[string]
$dirCounter = 0

function Register-Dir([string]$relativeDir) {
    if ($relativeDir -eq '' -or $dirIds.ContainsKey($relativeDir)) { return }
    $script:dirCounter++
    $dirIds[$relativeDir] = ('dir' + $script:dirCounter)
    $dirOrder.Add($relativeDir)
}
foreach ($file in $allFiles) {
    $relative = $file.FullName.Substring($source.Length).TrimStart('\').Replace('\', '/')
    $dir = ($relative -replace '/[^/]+$', '')
    while ($dir -ne '' -and -not $dirIds.ContainsKey($dir)) {
        Register-Dir $dir
        $dir = ($dir -replace '/[^/]+$', '')
    }
}

# ── Components (one per file) ─────────────────────────────────────────────────
$components = New-Object System.Collections.Generic.List[string]
$index = 0
foreach ($file in ($allFiles | Sort-Object FullName)) {
    $relative = $file.FullName.Substring($source.Length).TrimStart('\').Replace('\', '/')
    $dir = ($relative -replace '/[^/]+$', '')
    $guid = Get-StableGuid $relative
    $directoryAttr = ''
    if ($dir -ne '') { $directoryAttr = " Directory=`"$($dirIds[$dir])`"" }
    $components.Add(("      <Component Id=`"cmp{0:D4}`" Guid=`"$guid`"$directoryAttr>" -f $index))
    # Per-user installs must key each component on an HKCU registry value (WiX ICE38).
    $components.Add(("        <RegistryValue Root=`"HKCU`" Key=`"Software\PICXY\AndroidEmulator\Components`" Name=`"cmp{0:D4}`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />" -f $index))
    $components.Add(("        <File Id=`"fil{0:D4}`" Source=`"$($file.FullName)`" />" -f $index))
    $components.Add('      </Component>')
    $index++
}

# ── Directory elements for the collected folders, nested recursively ─────────
$dirTree = New-Object System.Collections.Generic.List[string]
$removeRefs = New-Object System.Collections.Generic.List[string]
$script:removeIndex = 0
function Add-DirNodes([string]$parent, [int]$indent) {
    $prefix = $parent + '/'
    $children = $dirOrder | Where-Object {
        $_.StartsWith($prefix) -and (($_.Substring($prefix.Length)) -notmatch '/')
    }
    foreach ($child in ($children | Sort-Object)) {
        $name = ($child -split '/')[-1]
        $pad = ' ' * $indent
        $dirTree.Add("$pad<Directory Id=`"$($dirIds[$child])`" Name=`"$name`">")
        # Per-user folders must be removed on uninstall (ICE64). The component has to live
        # inside its Directory element - a Component/@Directory attribute on a component that
        # is nested under a DirectoryRef is rejected by candle (CNDL0062).
        $n = $script:removeIndex
        $pad2 = ' ' * ($indent + 2)
        $dirTree.Add("$pad2<Component Id=`"rmdir$n`" Guid=`"$(Get-StableGuid ('folder/' + $child))`">")
        $dirTree.Add("$pad2  <RegistryValue Root=`"HKCU`" Key=`"Software\PICXY\AndroidEmulator\Components`" Name=`"rmdir$n`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
        $dirTree.Add("$pad2  <RemoveFolder Id=`"rmf$n`" On=`"uninstall`" />")
        $dirTree.Add("$pad2</Component>")
        $removeRefs.Add("      <ComponentRef Id=`"rmdir$n`" />")
        $script:removeIndex++
        Add-DirNodes $child ($indent + 2)
        $dirTree.Add("$pad</Directory>")
    }
}
Add-DirNodes '' 12

$sb = New-Object System.Text.StringBuilder
function Add([string]$line) { $null = $sb.AppendLine($line) }

Add '<?xml version="1.0" encoding="UTF-8"?>'
Add '<!-- GENERATED by build/scripts/generate-wix.ps1 — do not edit by hand. -->'
Add '<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi">'
Add "  <Product Id=`"$productId`" Name=`"$productName`" Language=`"1033`" Version=`"$Version`" Manufacturer=`"$manufacturer`" UpgradeCode=`"$upgradeCode`">"
Add '    <Package InstallerVersion="500" Compressed="yes" InstallScope="perUser" Platform="x64"'
Add '             Description="PICXY Android Emulator — native Windows Android emulator"'
Add '             Comments="Installs the PICXY desktop application and native companion tools." />'
Add '    <MajorUpgrade DowngradeErrorMessage="A newer version of PICXY Android Emulator is already installed." />'
Add '    <MediaTemplate EmbedCab="yes" />'
Add '    <Property Id="ARPPRODUCTICON" Value="PicxyIcon" />'
Add '    <Icon Id="PicxyIcon" SourceFile="assets\branding\picxy.ico" />'
Add ''
Add '    <Directory Id="TARGETDIR" Name="SourceDir">'
Add '      <Directory Id="LocalAppDataFolder">'
Add '        <Directory Id="ProgramsFolder" Name="PICXY">'
Add '          <Directory Id="INSTALLFOLDER" Name="Android Emulator">'
foreach ($line in $dirTree) { Add $line }
Add '          </Directory>'
Add '        </Directory>'
Add '      </Directory>'
Add '      <Directory Id="ProgramMenuFolder">'
Add '        <Directory Id="ApplicationProgramsFolder" Name="PICXY Android Emulator" />'
Add '      </Directory>'
Add '      <Directory Id="DesktopFolder" />'
Add '    </Directory>'
Add ''
Add '    <DirectoryRef Id="ApplicationProgramsFolder">'
Add ("      <Component Id=`"StartMenuShortcut`" Guid=`"$(Get-StableGuid 'shortcut/startmenu')`">")
Add '        <Shortcut Id="StartMenuShortcut" Name="PICXY Android Emulator"'
Add '                  Description="Native Windows Android emulator"'
Add '                  Target="[INSTALLFOLDER]PICXY.exe" WorkingDirectory="INSTALLFOLDER" Icon="PicxyIcon" />'
Add '        <RemoveFolder Id="RemoveApplicationProgramsFolder" On="uninstall" />'
Add '        <RegistryValue Root="HKCU" Key="Software\PICXY\AndroidEmulator" Name="StartMenuShortcut" Type="integer" Value="1" KeyPath="yes" />'
Add '      </Component>'
Add '    </DirectoryRef>'
Add ''
Add '    <DirectoryRef Id="DesktopFolder">'
Add ("      <Component Id=`"DesktopShortcut`" Guid=`"$(Get-StableGuid 'shortcut/desktop')`">")
Add '        <Shortcut Id="DesktopShortcut" Name="PICXY Android Emulator"'
Add '                  Target="[INSTALLFOLDER]PICXY.exe" WorkingDirectory="INSTALLFOLDER" Icon="PicxyIcon" />'
Add '        <RegistryValue Root="HKCU" Key="Software\PICXY\AndroidEmulator" Name="DesktopShortcut" Type="integer" Value="1" KeyPath="yes" />'
Add '      </Component>'
Add '    </DirectoryRef>'
Add ''
Add '    <DirectoryRef Id="INSTALLFOLDER">'
Add ("      <Component Id=`"InstallFolder`" Guid=`"$(Get-StableGuid 'folder/install')`">")
Add '        <RegistryValue Root="HKCU" Key="Software\PICXY\AndroidEmulator\Components" Name="InstallFolder" Type="integer" Value="1" KeyPath="yes" />'
Add '        <RemoveFolder Id="RemoveInstallFolder" On="uninstall" />'
Add '      </Component>'
Add '    </DirectoryRef>'
Add ''
Add '    <DirectoryRef Id="ProgramsFolder">'
Add ("      <Component Id=`"ProgramsFolder`" Guid=`"$(Get-StableGuid 'folder/programs')`">")
Add '        <RegistryValue Root="HKCU" Key="Software\PICXY\AndroidEmulator\Components" Name="ProgramsFolder" Type="integer" Value="1" KeyPath="yes" />'
Add '        <RemoveFolder Id="RemoveProgramsFolder" On="uninstall" />'
Add '      </Component>'
Add '    </DirectoryRef>'
Add ''
Add '    <!-- Uninstaller: the MSI removes every installed file and the Start-menu folder.'
Add '         Devices, Android images and logs in %LOCALAPPDATA%\PICXY\Emulator are kept on purpose:'
Add '         silently deleting user devices would be destructive. -->'
Add '    <Feature Id="MainFeature" Title="PICXY Android Emulator" Level="1">'
Add '      <ComponentRef Id="StartMenuShortcut" />'
Add '      <ComponentRef Id="DesktopShortcut" />'
Add '      <ComponentRef Id="InstallFolder" />'
Add '      <ComponentRef Id="ProgramsFolder" />'
foreach ($line in $removeRefs) { Add $line }
Add '      <ComponentGroupRef Id="AppFiles" />'
Add '    </Feature>'
Add ''
Add '    <Property Id="WIXUI_INSTALLDIR" Value="INSTALLFOLDER" />'
Add '    <UIRef Id="WixUI_InstallDir" />'
Add '    <UIRef Id="WixUI_ErrorProgressText" />'
Add '  </Product>'
Add ''
Add '  <Fragment>'
Add '    <ComponentGroup Id="AppFiles">'
foreach ($line in $components) { Add $line }
Add '    </ComponentGroup>'
Add '  </Fragment>'
Add '</Wix>'

$outPath = Join-Path $root $OutputFile
New-Item -ItemType Directory -Force -Path (Split-Path $outPath) | Out-Null
Set-Content -Path $outPath -Value $sb.ToString() -Encoding UTF8
Write-Host "Generated WiX source: $outPath ($index files, $($dirOrder.Count) folders)"
