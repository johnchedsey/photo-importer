# Installs SD Photo Import and adds it to the Windows AutoPlay choices for memory cards.
#   -AllUsers  registers with AutoPlay for the whole PC. Needs an administrator terminal, and is
#              only needed if the app doesn't show up in the AutoPlay settings without it.
param([switch]$AllUsers)
$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot 'publish\SDPhotoImport.exe'
if (-not (Test-Path $source)) { throw "Can't find $source. Build the app first (see README.md)." }
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')
if ($AllUsers -and -not $isAdmin) { throw '-AllUsers needs a terminal opened with "Run as administrator".' }

$folder = Join-Path $env:LOCALAPPDATA 'Programs\SDPhotoImport'
$exe = Join-Path $folder 'SDPhotoImport.exe'
New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item $source $exe -Force

$root = if ($AllUsers) { 'HKLM:\Software' } else { 'HKCU:\Software' }

# What to run, given the card's drive letter
$command = "$root\Classes\SDPhotoImport.Card\shell\import\command"
New-Item $command -Force | Out-Null
Set-Item $command "`"$exe`" `"%1`""

# How it appears in the AutoPlay list
$autoplay = "$root\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers"
$handler = "$autoplay\Handlers\SDPhotoImportOnArrival"
New-Item $handler -Force | Out-Null
$values = @{ Action = 'Import photos'; Provider = 'SD Photo Import'; DefaultIcon = "$exe,0"; InvokeProgID = 'SDPhotoImport.Card'; InvokeVerb = 'import' }
foreach ($name in $values.Keys) { Set-ItemProperty $handler $name $values[$name] }

# Offer it for cards with pictures, videos or a mix. Other apps' entries are left alone.
foreach ($event in 'ShowPicturesOnArrival', 'MixedContentOnArrival', 'PlayVideoFilesOnArrival', 'CameraMemoryOnArrival') {
    $key = "$autoplay\EventHandlers\$event"
    if (-not (Test-Path $key)) { New-Item $key -Force | Out-Null }
    Set-ItemProperty $key 'SDPhotoImportOnArrival' ''
}

$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'SD Photo Import.lnk'))
$shortcut.TargetPath = $exe
$shortcut.Save()

Write-Host "Installed to $folder" -ForegroundColor Green
Write-Host 'Next: open Settings > Bluetooth & devices > AutoPlay, and under "Memory card" choose "Import photos (SD Photo Import)".'
