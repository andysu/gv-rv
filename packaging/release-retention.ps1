# Which old GitHub releases build.ps1 may delete after publishing a new one.
# Rule: the newest release of every OS (and on macOS/Linux of every application) stays. An older release is
# deleted only when every package kind it has is also in a newer kept release. Only releases older than the new
# one are deleted; drafts, pre-releases and releases whose tag is not a version (vX.Y.Z) are never touched and do not
# count as the newest release of an OS (users and the built-in update do not see them).

# Package kinds of a release: 'win-x86' (one installer for both applications) and '<app>:<rid>' for macOS and Linux,
# where gv-rv and gv-live have a package each.
function Get-ReleasePlatforms {
    param([string[]]$AssetNames)

    $platforms = @()
    foreach ($name in $AssetNames) {
        if ($name -like 'gv-rv-setup-v*-win-x86.exe' -or $name -like 'gv-rv-update-v*-win-x86.exe') {
            $platforms += 'win-x86'
        }
        elseif ($name -match '^(gv-rv|gv-live)-v\d+\.\d+\.\d+-(osx-x64|osx-arm64)\.dmg$' -or
                $name -match '^(gv-rv|gv-live)-v\d+\.\d+\.\d+-(linux-x64|linux-arm64)\.AppImage$') {
            $platforms += "$($Matches[1]):$($Matches[2])"
        }
    }
    return @($platforms | Sort-Object -Unique)
}

# $Releases: objects with Tag (string), Assets (string[]) and optional IsDraft / IsPrerelease. Returns the tags to delete.
function Get-ReleasesToDelete {
    param(
        [object[]]$Releases,
        [string]$NewTag
    )

    $versioned = @()
    foreach ($release in $Releases) {
        $text = ([string]$release.Tag) -replace '^[vV]', ''
        $version = $null
        if ($release.IsDraft -or $release.IsPrerelease) {
            continue
        }
        if ($text -match '^\d+\.\d+\.\d+$' -and [version]::TryParse($text, [ref]$version)) {
            $versioned += [pscustomobject]@{ Tag = [string]$release.Tag; Version = $version; Assets = @($release.Assets) }
        }
    }

    $newText = $NewTag -replace '^[vV]', ''
    $newVersion = $null
    if (-not [version]::TryParse($newText, [ref]$newVersion)) {
        throw "New release tag '$NewTag' is not a version."
    }

    $covered = @{}
    $toDelete = @()
    foreach ($release in ($versioned | Sort-Object -Property Version -Descending)) {
        $platforms = Get-ReleasePlatforms -AssetNames $release.Assets
        $needed = @($platforms | Where-Object { -not $covered.ContainsKey($_) })
        if ($release.Version -ge $newVersion -or $needed.Count -gt 0) {
            foreach ($platform in $platforms) { $covered[$platform] = $true }
        }
        else {
            $toDelete += $release.Tag
        }
    }

    return @($toDelete)
}
