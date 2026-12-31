# Removes SD Photo Import. Your photos are not touched.
#   -RemoveSettings  also deletes the saved options and the list of already imported photos.
param([switch]$RemoveSettings)
$ErrorActionPreference = 'Stop'

foreach ($root in 'HKCU:\Software', 'HKLM:\Software') {
    $autoplay = "$root\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers"
    if (-not (Test-Path "$autoplay\Handlers\SDPhotoImportOnArrival")) { continue }
    foreach ($event in 'ShowPicturesOnArrival', 'MixedContentOnArrival', 'PlayVideoFilesOnArrival', 'CameraMemoryOnArrival') {
        Remove-ItemProperty "$autoplay\EventHandlers\$event" 'SDPhotoImportOnArrival' -ErrorAction SilentlyContinue
    }
    Remove-Item "$autoplay\Handlers\SDPhotoImportOnArrival" -Recurse
    Remove-Item "$root\Classes\SDPhotoImport.Card" -Recurse
}

$paths = @((Join-Path ([Environment]::GetFolderPath('Programs')) 'SD Photo Import.lnk'), (Join-Path $env:LOCALAPPDATA 'Programs\SDPhotoImport'))
if ($RemoveSettings) { $paths += Join-Path $env:APPDATA 'SDPhotoImport' }
foreach ($path in $paths) { if (Test-Path $path) { Remove-Item $path -Recurse -Force } }
Write-Host 'SD Photo Import was removed. Choose another app under Settings > Bluetooth & devices > AutoPlay if you want one.'
