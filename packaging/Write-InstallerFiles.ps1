[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SourceDir,
    [Parameter(Mandatory)][string]$OutputFile
)

# A component for each directory keeps all the installed files in that
# directory together. The per-user key path and component GUID are stable
# across staging folders. Uninstall removes only listed files and empty folders.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path -LiteralPath $SourceDir).Path
$schema = 'http://wixtoolset.org/schemas/v4/wxs'
$doc = New-Object System.Xml.XmlDocument
$sha = [Security.Cryptography.SHA256]::Create()

function Add-InstallerElement([Xml.XmlNode]$parent, [string]$type, [hashtable]$attributes) {
    $element = $doc.CreateElement($type, $schema)
    foreach ($k in $attributes.Keys) { $element.SetAttribute($k, [string]$attributes[$k]) }
    $null = $parent.AppendChild($element)
    return $element
}

function Write-InstallerDirectory([Xml.XmlNode]$parent, [string]$folder) {
    $relative = $folder.Substring($root.Length).Replace('/', '\').ToLowerInvariant()
    $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("Tullivo.x64.AppFiles.v1$relative"))
    $id = [BitConverter]::ToString($hash[0..14]).Replace('-', '')
    $guid = [guid]::new([byte[]]$hash[0..15]).ToString('D')
    $directory = $parent
    if ($relative) {
        $directory = Add-InstallerElement $parent 'Directory' @{ Id = "dir$id"; Name = (Split-Path -Leaf $folder) }
    }
    $component = Add-InstallerElement $directory 'Component' @{ Id = "cmp$id"; Guid = $guid; Bitness = 'always64' }
    $null = Add-InstallerElement $group 'ComponentRef' @{ Id = "cmp$id" }
    $null = Add-InstallerElement $component 'RegistryValue' @{
        Root = 'HKCU'; Key = 'Software\Tullivo\Installer'; Name = "dir$id"; Type = 'integer'; Value = '1'; KeyPath = 'yes'
    }
    if ($relative) {
        $null = Add-InstallerElement $component 'RemoveFolder' @{ Id = "clean$id"; On = 'uninstall' }
    }
    foreach ($child in Get-ChildItem -LiteralPath $folder -Force | Sort-Object Name) {
        if ($child.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'A link was found in the installer files.' }
        if ($child.PSIsContainer) { Write-InstallerDirectory $directory $child.FullName }
        else {
            $fileHash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($child.FullName.Substring($root.Length).ToLowerInvariant()))
            $fileId = [BitConverter]::ToString($fileHash[0..14]).Replace('-', '')
            $null = Add-InstallerElement $component 'File' @{ Id = "file$fileId"; Source = $child.FullName; Name = $child.Name }
        }
    }
}

try {
    $wix = Add-InstallerElement $doc 'Wix' @{}
    $fragment = Add-InstallerElement $wix 'Fragment' @{}
    $group = Add-InstallerElement $fragment 'ComponentGroup' @{ Id = 'ApplicationFiles' }
    $base = Add-InstallerElement $fragment 'DirectoryRef' @{ Id = 'INSTALLFOLDER' }
    Write-InstallerDirectory $base $root
    $doc.Save([IO.Path]::GetFullPath($OutputFile))
} finally {
    $sha.Dispose()
}
