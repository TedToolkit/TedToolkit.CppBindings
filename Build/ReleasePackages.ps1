#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Version', 'Projects', 'Record', 'Validate', 'Publish')]
    [string] $Mode,

    [ValidateSet('win-x64', 'linux-x64', 'osx-arm64')]
    [string] $Lane,

    [string] $Directory,

    [ValidatePattern('^[0-9a-f]{40}$', Options = 'CultureInvariant')]
    [string] $Commit,

    [ValidatePattern('^(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}(\.[1-9][0-9]*)?(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$')]
    [string] $Version,

    [ValidatePattern('^(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}$')]
    [string] $BaseVersion,

    [AllowEmptyCollection()]
    [AllowNull()]
    [string[]] $ExistingTags,

    [ValidateRange(0, 300)]
    [int] $RetryDelaySeconds = 10
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'PackageVerification.psm1')

$packagePrefix = 'TedToolkit.CppBindings'
$manifestName = 'release-manifest.json'
$platforms = [ordered]@{
    'win-x64' = 'Windows'
    'linux-x64' = 'Linux'
    'osx-arm64' = 'MacOS'
}
$providers = @('Occt', 'Cgal', 'Fcl', 'Manifold', 'Smlib')

function Resolve-ReleaseVersion {
    param(
        [string] $TargetCommit,
        [string] $DateVersion,
        [AllowEmptyCollection()]
        [AllowNull()]
        [string[]] $TagLines
    )

    if (-not $DateVersion) {
        $timestamp = (& git show -s --format=%ct $TargetCommit) | Select-Object -First 1
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($timestamp)) {
            throw "Unable to resolve commit timestamp for '$TargetCommit'."
        }
        $utc = [DateTimeOffset]::FromUnixTimeSeconds([long] $timestamp.Trim()).UtcDateTime
        $DateVersion = "$($utc.Year).$($utc.Month).$($utc.Day)"
    }
    if ($null -eq $TagLines) {
        $TagLines = @(& git ls-remote --tags origin "refs/tags/$DateVersion" "refs/tags/$DateVersion.*")
        if ($LASTEXITCODE -ne 0) {
            throw "Unable to query existing release tags for '$DateVersion'."
        }
    }

    $tagCommits = @{}
    foreach ($line in $TagLines) {
        if ($line -match '^([0-9a-fA-F]{40})\s+refs/tags/([^\s]+?)(\^\{\})?$') {
            $name = $Matches[2]
            if ($Matches.ContainsKey(3) -or -not $tagCommits.ContainsKey($name)) {
                $tagCommits[$name] = $Matches[1].ToLowerInvariant()
            }
        }
    }

    $pattern = '^' + [regex]::Escape($DateVersion) + '(?:\.([0-9]+))?$'
    $commitRev = -1
    $maxRev = -1
    foreach ($entry in $tagCommits.GetEnumerator()) {
        if ($entry.Key -notmatch $pattern) { continue }
        $rev = if ($Matches.ContainsKey(1)) { [int] $Matches[1] } else { 0 }
        if ($entry.Value -ceq $TargetCommit.ToLowerInvariant() -and $rev -gt $commitRev) { $commitRev = $rev }
        if ($rev -gt $maxRev) { $maxRev = $rev }
    }

    $selected = if ($commitRev -ge 0) { $commitRev } elseif ($maxRev -ge 0) { $maxRev + 1 } else { 0 }
    if ($selected -eq 0) { return $DateVersion }
    return "$DateVersion.$selected"
}

function Push-ReleasePackage([string] $Path) {
    $PSNativeCommandUseErrorActionPreference = $false
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $global:LASTEXITCODE = 0
        & dotnet nuget push $Path --source $env:NUGET_SOURCE --api-key $env:NUGET_API_KEY --timeout 900 --skip-duplicate
        if ($LASTEXITCODE -eq 0) {
            return
        }
        if ($attempt -eq 3) {
            throw "Publishing '$Path' failed with exit code $LASTEXITCODE."
        }
        Write-Warning "Publishing '$Path' failed on attempt $attempt. Retrying."
        if ($RetryDelaySeconds -gt 0) {
            Start-Sleep -Seconds ($RetryDelaySeconds * $attempt)
        }
    }
}

function Get-ReleaseProjects([string] $RuntimeId) {
    if ($RuntimeId -ceq 'win-x64') {
        "src/shared/$packagePrefix.Runtime/$packagePrefix.Runtime.csproj"
        "src/shared/$packagePrefix.Generator/$packagePrefix.Generator.csproj"
        "src/tools/$packagePrefix.Analyzers/$packagePrefix.Analyzers.csproj"
        foreach ($provider in $providers) {
            $folder = $provider.ToLowerInvariant()
            $id = "$packagePrefix.$provider.Generator"
            "src/providers/$folder/$id/$id.csproj"
            if ($provider -cne 'Smlib') {
                $id = "$packagePrefix.$provider.Runtime"
                "src/providers/$folder/$id/$id.csproj"
            }
        }
    }

    foreach ($provider in $providers) {
        $folder = $provider.ToLowerInvariant()
        $id = "$packagePrefix.$provider.$($platforms[$RuntimeId])"
        "src/providers/$folder/$id/$id.csproj"
    }
}

function Assert-ReleaseEntries {
    param(
        [string] $Path,
        [string[]] $ExpectedNames,
        [switch] $Directories
    )

    $entries = @(Get-ChildItem -LiteralPath $Path -Force)
    foreach ($entry in $entries) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $entry.PSIsContainer -ne $Directories.IsPresent -or
            $entry.Name -cnotin $ExpectedNames) {
            throw "Unexpected release entry '$($entry.FullName)'."
        }
    }

    $names = @($entries | ForEach-Object { $_.Name })
    foreach ($name in $ExpectedNames) {
        if ($name -cnotin $names) {
            throw "Missing release entry '$name' in '$Path'."
        }
    }
}

function Assert-ProviderPackageRuntime([string] $Path, [string] $RuntimeId) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $runtimeEntries = @($archive.Entries | Where-Object {
            $_.Name -ne '' -and $_.FullName.StartsWith('runtimes/', [StringComparison]::OrdinalIgnoreCase)
        })
        $nativeRoot = "runtimes/$RuntimeId/native/"
        if (-not ($runtimeEntries | Where-Object {
                $_.FullName.StartsWith($nativeRoot, [StringComparison]::Ordinal)
            })) {
            throw "Package '$Path' has no native assets for '$RuntimeId'."
        }
        foreach ($entry in $runtimeEntries) {
            if (-not $entry.FullName.StartsWith("runtimes/$RuntimeId/", [StringComparison]::Ordinal)) {
                throw "Package '$Path' includes an asset for an unexpected runtime: '$($entry.FullName)'."
            }
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Get-ReleaseLane {
    param(
        [string] $Path,
        [string] $RuntimeId,
        [switch] $ValidateManifest
    )

    $projects = @(Get-ReleaseProjects $RuntimeId)
    $packageIds = @($projects | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
    $expectedNames = @($packageIds | ForEach-Object { "$_.$Version.nupkg" })
    $manifestPath = Join-Path $Path $manifestName
    if ($ValidateManifest -or (Test-Path -LiteralPath $manifestPath)) {
        $expectedNames += $manifestName
    }
    Assert-ReleaseEntries -Path $Path -ExpectedNames $expectedNames

    $packages = foreach ($id in $packageIds) {
        $artifact = Get-NuGetPackageArtifact -Feed $Path -PackageId $id
        if ($artifact.Version -cne $Version) {
            throw "Package '$id' has version '$($artifact.Version)', expected '$Version'."
        }
        if ($id.EndsWith(".$($platforms[$RuntimeId])", [StringComparison]::Ordinal)) {
            Assert-ProviderPackageRuntime $artifact.Path $RuntimeId
        }
        [pscustomobject] [ordered] @{
            id = $id
            file = [IO.Path]::GetFileName($artifact.Path)
            sha256 = (Get-FileHash -LiteralPath $artifact.Path -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }

    $manifest = [ordered] @{
        schema = 1
        lane = $RuntimeId
        commit = $Commit
        version = $Version
        packages = @($packages)
    } | ConvertTo-Json -Depth 4 -Compress

    if ($ValidateManifest) {
        $recorded = Get-Content -LiteralPath $manifestPath -Raw
        if ($recorded -cne $manifest) {
            throw "Release manifest for '$RuntimeId' does not match commit '$Commit', version '$Version', or the current package hashes."
        }
        foreach ($package in $packages) {
            Join-Path $Path $package.file
        }
    }
    else {
        Set-Content -LiteralPath $manifestPath -Value $manifest -Encoding utf8NoBOM -NoNewline
    }
}

if ($Mode -eq 'Version') {
    if (-not $Commit) {
        throw "Specify -Commit for '$Mode'."
    }
    $tagLines = if ($PSBoundParameters.ContainsKey('ExistingTags')) { $ExistingTags } else { $null }
    Resolve-ReleaseVersion -TargetCommit $Commit -DateVersion $BaseVersion -TagLines $tagLines
    return
}
if ($Mode -in @('Projects', 'Record') -and -not $Lane) {
    throw "Specify -Lane for '$Mode'."
}
if ($Mode -eq 'Projects') {
    Get-ReleaseProjects $Lane
    return
}
if (-not $Directory -or -not $Commit -or -not $Version) {
    throw "Specify -Directory, -Commit, and -Version for '$Mode'."
}
if ($Mode -eq 'Record') {
    Get-ReleaseLane -Path $Directory -RuntimeId $Lane
    return
}
if ($Lane) {
    throw "The '$Mode' mode requires the full release directory."
}

Assert-ReleaseEntries -Path $Directory -ExpectedNames @($platforms.Keys) -Directories
$paths = @(
    foreach ($runtimeId in $platforms.Keys) {
        Get-ReleaseLane -Path (Join-Path $Directory $runtimeId) -RuntimeId $runtimeId -ValidateManifest
    }
)
Write-Output "Verified $($paths.Count) NuGet packages for $Commit at version $Version."

if ($Mode -eq 'Publish') {
    if ($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REF -cne 'refs/heads/main' -or $env:GITHUB_SHA -cne $Commit) {
        throw 'NuGet publication requires a GitHub Actions run for the verified main commit.'
    }
    if (-not $env:NUGET_SOURCE -or -not $env:NUGET_API_KEY) {
        throw 'NuGet publication requires NUGET_SOURCE and NUGET_API_KEY.'
    }
    foreach ($path in $paths) {
        Push-ReleasePackage $path
    }
}
