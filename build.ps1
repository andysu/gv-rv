[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Version = '',
    [ValidateSet('None', 'Patch', 'Minor', 'Major')]
    [string]$Bump = 'None',
    [string]$CodecSource = '',
    [switch]$SkipTests,
    [switch]$RefreshPrereqs,
    [switch]$RequireCodec,
    [switch]$AllowWithoutCodecs,
    [switch]$KeepStaging,
    [switch]$PublishRelease,
    # Publish only the full installer. Use for a release that changes the required .NET runtime: the built-in update
    # then falls back to the full package, which installs the runtime (item 60).
    [switch]$FullOnlyRelease,
    [string]$ReleaseNotes = ''
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $PSScriptRoot 'dist'
}

function Resolve-DotNet {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    $standardPath = 'C:\Program Files\dotnet\dotnet.exe'
    if (Test-Path $standardPath) {
        return $standardPath
    }

    throw 'dotnet CLI not found. Install .NET 10 SDK first.'
}

function Resolve-InnoSetupCompiler {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )

    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            return $candidate
        }
    }

    throw 'Inno Setup 6 (ISCC.exe) not found. Install it via: winget install JRSoftware.InnoSetup --scope user'
}

function Resolve-BuildVersion {
    param(
        [string]$PropsPath,
        [string]$RequestedVersion,
        [string]$BumpMode
    )

    if (-not (Test-Path $PropsPath)) {
        throw "Directory.Build.props not found at: $PropsPath"
    }

    [xml]$xml = Get-Content -Path $PropsPath -Encoding UTF8
    $versionNode = $xml.Project.PropertyGroup.SelectSingleNode('Version')
    if (-not $versionNode) {
        throw "Missing <Version> element in $PropsPath"
    }

    if (-not [string]::IsNullOrWhiteSpace($RequestedVersion)) {
        if ($RequestedVersion -notmatch '^\d+\.\d+\.\d+$') {
            throw "Version '$RequestedVersion' must follow Major.Minor.Patch format (e.g. 1.0.1)."
        }
        $versionNode.InnerText = $RequestedVersion
        $xml.Save($PropsPath)
        return $RequestedVersion
    }

    $current = $versionNode.InnerText.Trim()
    if ($current -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
        throw "Current version '$current' in $PropsPath must follow Major.Minor.Patch format."
    }

    $major = [int]$matches[1]
    $minor = [int]$matches[2]
    $patch = [int]$matches[3]

    switch ($BumpMode) {
        'Major' { $major++; $minor = 0; $patch = 0 }
        'Minor' { $minor++; $patch = 0 }
        'Patch' { $patch++ }
    }

    $resolved = "$major.$minor.$patch"
    if ($BumpMode -ne 'None') {
        $versionNode.InnerText = $resolved
        $xml.Save($PropsPath)
        Write-Host "==> Bumped version ($BumpMode): $current -> $resolved" -ForegroundColor Cyan
    }

    return $resolved
}

function Ensure-CachedDownload {
    param(
        [string]$TargetPath,
        [string]$Url,
        [long]$MinBytes,
        [string]$ExpectedSha256 = '',
        [switch]$ForceRefresh
    )

    $parent = Split-Path $TargetPath -Parent
    New-Item -Path $parent -ItemType Directory -Force | Out-Null

    if ($ForceRefresh -or -not (Test-Path $TargetPath) -or ((Get-Item $TargetPath).Length -lt $MinBytes)) {
        Write-Host "==> Downloading $(Split-Path $TargetPath -Leaf) from $Url ..." -ForegroundColor Cyan
        $tempFile = "$TargetPath.tmp"
        if (Test-Path $tempFile) {
            Remove-Item $tempFile -Force
        }

        $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
        if ($curl) {
            & $curl.Source -fSL --retry 3 -o $tempFile $Url
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to download $Url via curl (exit code $LASTEXITCODE)."
            }
        }
        else {
            Invoke-WebRequest -Uri $Url -OutFile $tempFile -UseBasicParsing
        }

        if (-not (Test-Path $tempFile) -or ((Get-Item $tempFile).Length -lt $MinBytes)) {
            throw "Downloaded file looks incomplete: $TargetPath"
        }

        if (-not [string]::IsNullOrWhiteSpace($ExpectedSha256)) {
            $actualHash = (Get-FileHash -Path $tempFile -Algorithm SHA256).Hash
            if ($actualHash -ne $ExpectedSha256) {
                Remove-Item $tempFile -Force
                throw "SHA256 mismatch for $(Split-Path $TargetPath -Leaf): expected $ExpectedSha256, got $actualHash"
            }
        }

        Move-Item -Path $tempFile -Destination $TargetPath -Force
    }
    else {
        Write-Host "==> Using cached $(Split-Path $TargetPath -Leaf): $TargetPath" -ForegroundColor DarkCyan
    }
}

$dotnet = Resolve-DotNet
$iscc = Resolve-InnoSetupCompiler
$repoRoot = $PSScriptRoot
$propsPath = Join-Path $repoRoot 'Directory.Build.props'
$appProjectPath = Join-Path $repoRoot 'gv-rv\gv-rv.csproj'
$liveProjectPath = Join-Path $repoRoot 'gv-live\gv-live.csproj'
$testsProjectPath = Join-Path $repoRoot 'gv-rv.Tests\gv-rv.Tests.csproj'
$issPath = Join-Path $repoRoot 'installer\gv-rv.iss'
$stagingAppDir = Join-Path $OutputDir '_staging\gv-rv'
$stagingLiveDir = Join-Path $OutputDir '_staging\gv-live'
$stagingCodecDir = Join-Path $OutputDir '_staging\codecs'

$resolvedVersion = Resolve-BuildVersion -PropsPath $propsPath -RequestedVersion $Version -BumpMode $Bump

Write-Host "==> Using dotnet : $dotnet" -ForegroundColor Cyan
Write-Host "==> Using ISCC   : $iscc" -ForegroundColor Cyan
Write-Host "==> App version  : $resolvedVersion" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host '==> Running unit tests...' -ForegroundColor Cyan
    & $dotnet test $testsProjectPath -c $Configuration -p:Version=$resolvedVersion
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE."
    }

    Write-Host '==> Checking the release clean-up rule...' -ForegroundColor Cyan
    & (Join-Path $repoRoot 'packaging\test-release-retention.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw 'Release clean-up checks failed.'
    }
}

Write-Host "==> Preparing output & staging directories in: $OutputDir" -ForegroundColor Cyan
New-Item -Path $OutputDir -ItemType Directory -Force | Out-Null
$stagingRoot = Join-Path $OutputDir '_staging'
if (Test-Path $stagingRoot) {
    Remove-Item -Path $stagingRoot -Recurse -Force
}
New-Item -Path $stagingAppDir -ItemType Directory -Force | Out-Null
New-Item -Path $stagingLiveDir -ItemType Directory -Force | Out-Null

function Publish-WinX86App {
    param([string]$ProjectPath, [string]$OutDir, [string]$AppName)

    Write-Host "==> Publishing $AppName v$resolvedVersion (win-x86, framework-dependent, multi-file, en/uk)..." -ForegroundColor Cyan
    & $dotnet publish $ProjectPath -c $Configuration -p:Version=$resolvedVersion -p:DebugType=none -p:DebugSymbols=false -o $OutDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish ($AppName) failed with exit code $LASTEXITCODE."
    }

    $allowedFolders = @('en', 'uk', 'runtimes')
    $unexpectedCultures = Get-ChildItem -Path $OutDir -Directory |
        Where-Object { $allowedFolders -notcontains $_.Name }
    if ($unexpectedCultures) {
        $names = ($unexpectedCultures | ForEach-Object { $_.Name }) -join ', '
        throw "Unexpected satellite/output folders found in $AppName publish output: $names"
    }
}

Publish-WinX86App -ProjectPath $appProjectPath -OutDir $stagingAppDir -AppName 'gv-rv'
Publish-WinX86App -ProjectPath $liveProjectPath -OutDir $stagingLiveDir -AppName 'gv-live'

# 1. Ensure .NET 10 Desktop Runtime (x86) and VC++ 2008 SP1 (x86) installers are cached
$dotnetCachedFile = Join-Path $repoRoot 'prereqs\dotnet\windowsdesktop-runtime-10-win-x86.exe'
Ensure-CachedDownload `
    -TargetPath $dotnetCachedFile `
    -Url 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x86.exe' `
    -MinBytes 10MB `
    -ForceRefresh:$RefreshPrereqs

$vc2008CachedFile = Join-Path $repoRoot 'prereqs\vcredist\vcredist_2008_x86.exe'
Ensure-CachedDownload `
    -TargetPath $vc2008CachedFile `
    -Url 'https://download.microsoft.com/download/5/D/8/5D8C65CB-C849-4025-8E95-C3966CAFD8AE/vcredist_x86.exe' `
    -MinBytes 2MB `
    -ExpectedSha256 '8742BCBF24EF328A72D2A27B693CC7071E38D3BB4B9B44DEC42AA3D2C8D61D92' `
    -ForceRefresh:$RefreshPrereqs

# 2. Resolve GeoCodecReg directory
$resolvedCodecDir = ''
if (-not [string]::IsNullOrWhiteSpace($CodecSource)) {
    if (-not (Test-Path $CodecSource)) {
        throw "CodecSource path does not exist: $CodecSource"
    }
    $resolvedCodecDir = (Resolve-Path $CodecSource).Path
}
else {
    $defaultCodecDir = Join-Path $repoRoot 'prereqs\codecs\GeoCodecReg'
    if (Test-Path (Join-Path $defaultCodecDir 'GEOX.inf')) {
        $resolvedCodecDir = $defaultCodecDir
    }
    else {
        $codecsRoot = Join-Path $repoRoot 'prereqs\codecs'
        if (Test-Path $codecsRoot) {
            $nonReadme = Get-ChildItem -Path $codecsRoot -Force | Where-Object { $_.Name -ne 'README.txt' -and $_.Name -ne '.gitkeep' }
            if ($nonReadme) {
                New-Item -Path $stagingCodecDir -ItemType Directory -Force | Out-Null
                foreach ($item in $nonReadme) {
                    Copy-Item -Path $item.FullName -Destination $stagingCodecDir -Recurse -Force
                }
                $resolvedCodecDir = $stagingCodecDir
            }
        }
    }
}

if ([string]::IsNullOrWhiteSpace($resolvedCodecDir)) {
    $msg = "GeoCodec 8.9.1 files were not found in 'prereqs\codecs\GeoCodecReg' (and -CodecSource was not provided)."
    if ($RequireCodec -or ($PublishRelease -and -not $AllowWithoutCodecs)) {
        throw "$msg Pass -AllowWithoutCodecs to publish without codecs."
    }
    Write-Warning "$msg Building installer WITHOUT bundled codecs."
}

# 3. Compile Inno Setup installer packages (full + lite update-only)
Get-ChildItem -Path $OutputDir -Filter 'gv-rv-setup-*.exe' -ErrorAction SilentlyContinue | Remove-Item -Force
Get-ChildItem -Path $OutputDir -Filter 'gv-rv-update-*.exe' -ErrorAction SilentlyContinue | Remove-Item -Force

$installerBaseName = "gv-rv-setup-v$resolvedVersion-win-x86"
$isccArgs = @(
    "/DAppVersion=$resolvedVersion",
    "/DPublishDir=$stagingAppDir",
    "/DLivePublishDir=$stagingLiveDir",
    "/DDotNetInstaller=$dotnetCachedFile",
    "/DVCRedist2008Installer=$vc2008CachedFile",
    "/DOutputDir=$OutputDir",
    "/DOutputBaseFilename=$installerBaseName"
)
if (-not [string]::IsNullOrWhiteSpace($resolvedCodecDir)) {
    $isccArgs += "/DCodecDir=$resolvedCodecDir"
}
$isccArgs += $issPath

Write-Host '==> Building full Inno Setup installer package...' -ForegroundColor Cyan
& $iscc @isccArgs
if ($LASTEXITCODE -ne 0) {
    throw "ISCC (full) failed with exit code $LASTEXITCODE."
}

# The lite update downloads the full installer from the release when .NET 10 is missing; it checks this hash.
$fullInstallerSha256 = (Get-FileHash -Algorithm SHA256 -Path (Join-Path $OutputDir "$installerBaseName.exe")).Hash.ToLowerInvariant()

$liteInstallerBaseName = "gv-rv-update-v$resolvedVersion-win-x86"
$liteIsccArgs = @(
    "/DLiteInstaller=1",
    "/DFullInstallerSha256=$fullInstallerSha256",
    "/DAppVersion=$resolvedVersion",
    "/DPublishDir=$stagingAppDir",
    "/DLivePublishDir=$stagingLiveDir",
    "/DOutputDir=$OutputDir",
    "/DOutputBaseFilename=$liteInstallerBaseName",
    $issPath
)

Write-Host '==> Building lite update-only Inno Setup installer package...' -ForegroundColor Cyan
& $iscc @liteIsccArgs
if ($LASTEXITCODE -ne 0) {
    throw "ISCC (lite) failed with exit code $LASTEXITCODE."
}

if (-not $KeepStaging -and (Test-Path $stagingRoot)) {
    Remove-Item -Path $stagingRoot -Recurse -Force
}

$setupExePath = Join-Path $OutputDir "$installerBaseName.exe"
$setupSizeMb = [math]::Round((Get-Item $setupExePath).Length / 1MB, 2)
$updateExePath = Join-Path $OutputDir "$liteInstallerBaseName.exe"
$updateSizeMb = [math]::Round((Get-Item $updateExePath).Length / 1MB, 2)

Write-Host ''
Write-Host '==> Installer packages built successfully!' -ForegroundColor Green
Write-Host "    Version   : $resolvedVersion"
Write-Host "    Full      : $setupExePath ($setupSizeMb MB)"
Write-Host "    Lite      : $updateExePath ($updateSizeMb MB)"
Write-Host '    DotNet    : windowsdesktop-runtime-10-win-x86.exe (auto if missing, full only)'
Write-Host '    VC++ 2008 : vcredist_2008_x86.exe (auto if missing, full only)'
Write-Host "    Codecs    : $(if ($resolvedCodecDir) { "$resolvedCodecDir (silent INF install if missing, full only)" } else { 'none' })"

if ($PublishRelease) {
    $ghCmd = Get-Command gh -ErrorAction SilentlyContinue
    $ghExe = if ($ghCmd) { $ghCmd.Source } elseif (Test-Path 'C:\Program Files\GitHub CLI\gh.exe') { 'C:\Program Files\GitHub CLI\gh.exe' } else { $null }
    if (-not $ghExe) {
        throw 'GitHub CLI (gh) not found. Install gh or publish release manually.'
    }

    $tagName = "v$resolvedVersion"
    $notesText = if (-not [string]::IsNullOrWhiteSpace($ReleaseNotes)) {
        $ReleaseNotes
    } elseif ($FullOnlyRelease) {
        "Повний інсталятор ($installerBaseName.exe). Легкого оновлення в цьому випуску немає: потрібен новий .NET Desktop Runtime, його встановлює повний інсталятор."
    } else {
        "Повний інсталятор ($installerBaseName.exe) та легке оновлення ($liteInstallerBaseName.exe)."
    }
    $releaseAssets = if ($FullOnlyRelease) { @($setupExePath) } else { @($setupExePath, $updateExePath) }

    Write-Host "==> Publishing GitHub Release $tagName..." -ForegroundColor Cyan
    & $ghExe release create $tagName @releaseAssets --title "gv-rv $tagName" --notes $notesText
    if ($LASTEXITCODE -ne 0) {
        throw "gh release create failed with exit code $LASTEXITCODE."
    }

    # Older releases are removed only when every OS they have a package for has a newer release with it:
    # the newest release of each OS stays (packaging/release-retention.ps1).
    . (Join-Path $repoRoot 'packaging\release-retention.ps1')
    $cleanupFailed = "Release $tagName is published; only the clean-up of old releases failed, do not publish again."
    $releaseJson = & $ghExe release list --limit 100 --json tagName,isDraft,isPrerelease
    if ($LASTEXITCODE -ne 0) {
        throw "gh release list failed with exit code $LASTEXITCODE. $cleanupFailed"
    }

    $releases = @()
    # Assigned first: Windows PowerShell 5.1 outputs a parsed JSON array as one object, foreach then enumerates it.
    $releaseItems = ($releaseJson -join "`n") | ConvertFrom-Json
    foreach ($item in $releaseItems) {
        $assetNames = @(& $ghExe release view $item.tagName --json assets --jq '.assets[].name')
        if ($LASTEXITCODE -ne 0) {
            throw "gh release view $($item.tagName) failed with exit code $LASTEXITCODE. $cleanupFailed"
        }
        $releases += [pscustomobject]@{
            Tag = $item.tagName; Assets = $assetNames; IsDraft = $item.isDraft; IsPrerelease = $item.isPrerelease
        }
    }

    foreach ($oldTag in (Get-ReleasesToDelete -Releases $releases -NewTag $tagName)) {
        Write-Host "    Removing old release $oldTag (a newer release has packages for all its systems)..." -ForegroundColor Yellow
        & $ghExe release delete $oldTag --yes --cleanup-tag
        # Delete the local tag only if it exists: a missing tag makes git write to stderr, which stops the script.
        if (git tag --list $oldTag) {
            git tag -d $oldTag | Out-Null
        }
    }
}
