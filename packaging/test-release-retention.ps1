# Checks the release clean-up rule of build.ps1 (packaging/release-retention.ps1) on lists of release files,
# without GitHub. Run: pwsh -NoProfile -File packaging/test-release-retention.ps1 (build.ps1 runs it with the tests).
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'release-retention.ps1')

$script:failures = 0
function Assert-Deleted {
    param([string]$Name, [object[]]$Releases, [string]$NewTag, [string[]]$Expected)
    $actual = @(Get-ReleasesToDelete -Releases $Releases -NewTag $NewTag | Sort-Object)
    $want = @($Expected | Sort-Object)
    if (($actual -join ',') -ne ($want -join ',')) {
        Write-Host "FAIL $Name : expected [$($want -join ', ')], got [$($actual -join ', ')]"
        $script:failures++
    }
    else {
        Write-Host "ok   $Name"
    }
}
function New-Release { param([string]$Tag, [string[]]$Assets) [pscustomobject]@{ Tag = $Tag; Assets = @($Assets) } }

$win40 = @('gv-rv-setup-v1.0.40-win-x86.exe', 'gv-rv-update-v1.0.40-win-x86.exe')
$all39 = @('gv-rv-setup-v1.0.39-win-x86.exe', 'gv-rv-update-v1.0.39-win-x86.exe',
    'gv-rv-v1.0.39-linux-x64.AppImage', 'gv-live-v1.0.39-linux-x64.AppImage', 'ffmpeg-9.1.tar.xz',
    'gv-rv-v1.0.39-osx-x64.dmg', 'gv-live-v1.0.39-osx-x64.dmg')

Assert-Deleted 'old Windows-only release goes' @((New-Release 'v1.0.40' $win40), (New-Release 'v1.0.39' @('gv-rv-setup-v1.0.39-win-x86.exe'))) 'v1.0.40' @('v1.0.39')
Assert-Deleted 'release with Linux and macOS stays while the new one has Windows only' @((New-Release 'v1.0.40' $win40), (New-Release 'v1.0.39' $all39)) 'v1.0.40' @()
Assert-Deleted 'older ones covered by the kept release go' @((New-Release 'v1.0.40' $win40), (New-Release 'v1.0.39' $all39), (New-Release 'v1.0.38' @('gv-rv-v1.0.38-linux-x64.AppImage', 'gv-live-v1.0.38-linux-x64.AppImage', 'gv-rv-setup-v1.0.38-win-x86.exe'))) 'v1.0.40' @('v1.0.38')
Assert-Deleted 'release with all systems replaces everything' @((New-Release 'v1.0.41' ($all39 -replace '1\.0\.39', '1.0.41')), (New-Release 'v1.0.40' $win40), (New-Release 'v1.0.39' $all39)) 'v1.0.41' @('v1.0.40', 'v1.0.39')
Assert-Deleted 'gv-live package of an OS is kept separately' @((New-Release 'v1.0.40' (@('gv-rv-v1.0.40-linux-x64.AppImage') + $win40)), (New-Release 'v1.0.39' @('gv-rv-v1.0.39-linux-x64.AppImage', 'gv-live-v1.0.39-linux-x64.AppImage'))) 'v1.0.40' @()
Assert-Deleted 'arm64 macOS kept when newer has only x64' @((New-Release 'v1.0.40' (@('gv-rv-v1.0.40-osx-x64.dmg') + $win40)), (New-Release 'v1.0.39' @('gv-rv-v1.0.39-osx-arm64.dmg'))) 'v1.0.40' @()
Assert-Deleted 'release without packages goes' @((New-Release 'v1.0.40' $win40), (New-Release 'v1.0.39' @('ffmpeg-9.1.tar.xz'))) 'v1.0.40' @('v1.0.39')
Assert-Deleted 'versions are compared as numbers' @((New-Release 'v1.0.10' $win40), (New-Release 'v1.0.9' @('gv-rv-setup-v1.0.9-win-x86.exe'))) 'v1.0.10' @('v1.0.9')
Assert-Deleted 'newer release than the new one is not touched' @((New-Release 'v1.0.41' @()), (New-Release 'v1.0.40' $win40)) 'v1.0.40' @()
Assert-Deleted 'non-version tags are not touched' @((New-Release 'v1.0.40' $win40), (New-Release 'nightly' @()), (New-Release 'v1.0.39-beta' @())) 'v1.0.40' @()
Assert-Deleted 'only the new release' @((New-Release 'v1.0.40' $win40)) 'v1.0.40' @()

$draft = [pscustomobject]@{ Tag = 'v1.0.41'; Assets = @('gv-rv-v1.0.41-osx-x64.dmg'); IsDraft = $true; IsPrerelease = $false }
$pre = [pscustomobject]@{ Tag = 'v1.0.38'; Assets = @(); IsDraft = $false; IsPrerelease = $true }
Assert-Deleted 'draft does not replace the published macOS release' @($draft, (New-Release 'v1.0.40' $win40), (New-Release 'v1.0.39' @('gv-rv-v1.0.39-osx-x64.dmg'))) 'v1.0.40' @()
Assert-Deleted 'pre-release is not touched' @((New-Release 'v1.0.40' $win40), $pre) 'v1.0.40' @()

if ($script:failures -gt 0) {
    Write-Host "$script:failures release clean-up check(s) failed."
    exit 1
}
Write-Host 'All release clean-up checks passed.'
