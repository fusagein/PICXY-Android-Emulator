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
    (%LOCALAPPDATA%\PICXY\Android Emulator). Every <Component> is emitted *inside* its
    <Directory> element — the most robust WiX 3 pattern (no Component/@Directory
    cross-references between sections, which the linker resolves unreliably for deeply
    nested folders).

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
# path relative to the publish root.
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

function Escape-Xml([string]$text) {
    return $text.Replace('&', '&amp;').Replace('<', '&lt;').Replace('>', '&gt;').Replace('"', '&quot;')
}

# ── Build an in-memory folder tree: node = @{ Name; Id; Files; Children } ─────
$rootNode = @{ Name = ''; Id = ''; Files = New-Object System.Collections.Generic.List[object]; Children = @{} }
$dirCount = 0
$fileComponents = New-Object System.Collections.Generic.List[string]
$componentId = 0
$fileIndex = 0

function Get-Node($pathParts) {
    $node = $rootNode
    foreach ($part in $pathParts) {
        if ($part -eq '') { continue }
        if (-not $node.Children.ContainsKey($part)) {
            $script:dirCount++
            $node.Children[$part] = @{
                Name     = $part
                Id       = ('dir' + $script:dirCount)
                Files    = New-Object System.Collections.Generic.List[object]
                Children = @{}
            }
        }
        $node = $node.Children[$part]
    }
    return $node
}

foreach ($file in (Get-ChildItem -Path $source -Recurse -File | Sort-Object FullName)) {
    $relative = $file.FullName.Substring($source.Length).TrimStart('\').Replace('\', '/')
    $parts = @($relative -split '/')
    $fileName = $parts[-1]
    $dirParts = @()
    if ($parts.Count -gt 1) { $dirParts = $parts[0..($parts.Count - 2)] }
    $node = Get-Node $dirParts
    $node.Files.Add(@{ Path = $file.FullName; Name = $fileName; Relative = $relative })
}

# ── Emit XML: the folder tree goes into its own buffer first ────────────────
$treeSb = New-Object System.Text.StringBuilder
function Add-Tree([string]$line) { $null = $treeSb.AppendLine($line) }
$sb = New-Object System.Text.StringBuilder
function Add([string]$line) { $null = $sb.AppendLine($line) }

$removeRefs = New-Object System.Collections.Generic.List[string]
$fileRefs = New-Object System.Collections.Generic.List[string]

function Write-Node($node, [int]$indent) {
    $pad = ' ' * $indent
    foreach ($file in $node.Files) {
        $id = $script:componentId
        $script:componentId++
        Add-Tree ($pad + ('<Component Id="cmp{0:D4}" Guid="{1}">' -f $id, (Get-StableGuid $file.Relative)))
        # Components nested in the Directory tree still have to be referenced by a Feature
        # (ICE21), so collect their ids for the ComponentRef block below.
        $script:fileRefs.Add(('cmp{0:D4}' -f $id))
        # Per-user installs key each component on an HKCU registry value (WiX ICE38).
        Add-Tree ($pad + ('  <RegistryValue Root="HKCU" Key="Software\PICXY\AndroidEmulator\Components" Name="cmp{0:D4}" Type="integer" Value="1" KeyPath="yes" />' -f $id))
        Add-Tree ($pad + ('  <File Id="fil{0:D4}" Source="{1}" />' -f $script:fileIndex, (Escape-Xml $file.Path)))
        Add-Tree ($pad + '</Component>')
        $script:fileIndex++
    }
    foreach ($name in ($node.Children.Keys | Sort-Object)) {
        $child = $node.Children[$name]
        Add-Tree ($pad + ('<Directory Id="{0}" Name="{1}">' -f $child.Id, (Escape-Xml $child.Name)))
        # Per-user folders must be removed on uninstall (ICE64). The component lives inside
        # its Directory element, which is also the only place WiX accepts it (CNDL0062).
        $n = $script:removeIndex
        $script:removeIndex++
        Add-Tree ($pad + ('  <Component Id="rmdir{0}" Guid="{1}">' -f $n, (Get-StableGuid ('folder/' + (Get-NodePath $child.Id)))))
        Add-Tree ($pad + ('    <RegistryValue Root="HKCU" Key="Software\PICXY\AndroidEmulator\Components" Name="rmdir{0}" Type="integer" Value="1" KeyPath="yes" />' -f $n))
        Add-Tree ($pad + ('    <RemoveFolder Id="rmf{0}" On="uninstall" />' -f $n))
        Add-Tree ($pad + '  </Component>')
        $script:removeRefs.Add(('rmdir{0}' -f $n))
        Write-Node $child ($indent + 2)
        Add-Tree ($pad + '</Directory>')
    }
}

# Path of a directory id, used for stable GUIDs of the RemoveFolder components.
$script:pathById = @{}
function Index-Paths($node, [string]$prefix) {
    foreach ($name in $node.Children.Keys) {
        $child = $node.Children[$name]
        $full = if ($prefix -eq '') { $name } else { $prefix + '/' + $name }
        $script:pathById[$child.Id] = $full
        Index-Paths $child $full
    }
}
Index-Paths $rootNode ''
function Get-NodePath([string]$id) { return $script:pathById[$id] }

$script:removeIndex = 0
$script:removeRefs = $removeRefs
$script:fileRefs = $fileRefs
Write-Node $rootNode 12

Add '<?xml version="1.0" encoding="UTF-8"?>'
Add '<!-- GENERATED by build/scripts/generate-wix.ps1 - do not edit by hand. -->'
Add '<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi">'
Add "  <Product Id=`"$productId`" Name=`"$productName`" Language=`"1033`" Version=`"$Version`" Manufacturer=`"$manufacturer`" UpgradeCode=`"$upgradeCode`">"
Add '    <Package InstallerVersion="500" Compressed="yes" InstallScope="perUser" Platform="x64"'
Add '             Description="PICXY Android Emulator - native Windows Android emulator"'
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
foreach ($line in $treeSb.ToString().TrimEnd().Split("`n")) { Add $line.TrimEnd("`r") }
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
foreach ($id in $fileRefs) { Add "      <ComponentRef Id=`"$id`" />" }
foreach ($id in $removeRefs) { Add "      <ComponentRef Id=`"$id`" />" }
Add '    </Feature>'
Add ''
Add '    <Property Id="WIXUI_INSTALLDIR" Value="INSTALLFOLDER" />'
Add '    <UIRef Id="WixUI_InstallDir" />'
Add '    <UIRef Id="WixUI_ErrorProgressText" />'
Add '  </Product>'
Add '</Wix>'

$outPath = Join-Path $root $OutputFile
New-Item -ItemType Directory -Force -Path (Split-Path $outPath) | Out-Null
Set-Content -Path $outPath -Value $sb.ToString() -Encoding UTF8
Write-Host "Generated WiX source: $outPath ($($fileIndex) files, $dirCount folders)"
