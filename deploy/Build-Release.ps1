[CmdletBinding()]
param(
    [string]$ReleaseDirectory
)

$ErrorActionPreference = 'Stop'
function Assert-NativeSuccess([string]$operation) {
    if ($LASTEXITCODE -ne 0) { throw "$operation failed with exit code $LASTEXITCODE." }
}
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ReleaseDirectory)) {
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $ReleaseDirectory = Join-Path $repositoryRoot "artifacts\release-$stamp"
}

$resolvedParent = [System.IO.Path]::GetFullPath((Split-Path -Parent $ReleaseDirectory))
$artifactsRoot = [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts'))
$artifactsPrefix = $artifactsRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
if ($resolvedParent -ne $artifactsRoot -and -not $resolvedParent.StartsWith($artifactsPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'ReleaseDirectory must be a new directory under the repository artifacts folder.'
}
if (Test-Path -LiteralPath $ReleaseDirectory) {
    throw "Release directory already exists: $ReleaseDirectory"
}

New-Item -ItemType Directory -Path $ReleaseDirectory | Out-Null
$apiDirectory = Join-Path $ReleaseDirectory 'api'
$frontendDirectory = Join-Path $ReleaseDirectory 'frontend'
$frontendWorkspace = Join-Path $ReleaseDirectory '.work\frontend'
$migrationScript = Join-Path $ReleaseDirectory 'margin-migrations.sql'

Push-Location $repositoryRoot
try {
    dotnet tool restore
    Assert-NativeSuccess 'dotnet tool restore'
    dotnet restore Margin.slnx
    Assert-NativeSuccess 'dotnet restore'
    dotnet build Margin.slnx -c Release --no-restore
    Assert-NativeSuccess 'dotnet build'
    dotnet test Margin.slnx -c Release --no-build --no-restore --verbosity minimal
    Assert-NativeSuccess 'dotnet test'
    dotnet tool run dotnet-ef migrations script --idempotent --configuration Release `
        --project backend\Margin.Api `
        --startup-project backend\Margin.Api `
        --output $migrationScript
    Assert-NativeSuccess 'dotnet-ef migrations script'

    $destructiveSql = Select-String -LiteralPath $migrationScript -Pattern '^\s*(DROP\s+(TABLE|SCHEMA|DATABASE)|TRUNCATE|DELETE\s+FROM)\b' -CaseSensitive:$false
    if ($destructiveSql) {
        throw "Generated migration script contains a destructive statement at line $($destructiveSql[0].LineNumber). Review it before release."
    }

    dotnet publish backend\Margin.Api\Margin.Api.csproj -c Release --no-restore -o $apiDirectory
    Assert-NativeSuccess 'dotnet publish'
    Compress-Archive -Path (Join-Path $apiDirectory '*') -DestinationPath (Join-Path $ReleaseDirectory 'margin-api.zip')

    New-Item -ItemType Directory -Path $frontendWorkspace | Out-Null
    $frontendRoot = Join-Path $repositoryRoot 'frontend'
    foreach ($file in @('index.html', 'package.json', 'package-lock.json', 'tsconfig.json', 'tsconfig.app.json', 'tsconfig.node.json', 'vite.config.ts')) {
        Copy-Item -LiteralPath (Join-Path $frontendRoot $file) -Destination $frontendWorkspace
    }
    foreach ($directory in @('src', 'tests', 'public')) {
        Copy-Item -LiteralPath (Join-Path $frontendRoot $directory) -Destination $frontendWorkspace -Recurse
    }
    $chapterReviewContractDirectory = Join-Path $ReleaseDirectory '.work\backend\Margin.Api\ChapterReviews'
    New-Item -ItemType Directory -Path $chapterReviewContractDirectory | Out-Null
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'backend\Margin.Api\ChapterReviews\ChapterReviewService.cs') `
        -Destination $chapterReviewContractDirectory

    Push-Location $frontendWorkspace
    try {
        npm.cmd ci
        Assert-NativeSuccess 'npm ci'
        npm.cmd run test
        Assert-NativeSuccess 'frontend tests'
        npm.cmd run build
        Assert-NativeSuccess 'frontend build'
        Copy-Item -Path dist -Destination $frontendDirectory -Recurse
    }
    finally { Pop-Location }

    $resolvedWorkspace = [System.IO.Path]::GetFullPath($frontendWorkspace)
    $resolvedRelease = [System.IO.Path]::GetFullPath($ReleaseDirectory).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    if (-not $resolvedWorkspace.StartsWith($resolvedRelease, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to remove a frontend workspace outside the new release directory.'
    }
    Remove-Item -LiteralPath (Join-Path $ReleaseDirectory '.work') -Recurse -Force

    Get-ChildItem -LiteralPath $ReleaseDirectory -File -Recurse |
        Sort-Object FullName |
        Get-FileHash -Algorithm SHA256 |
        ForEach-Object { "{0}  {1}" -f $_.Hash.ToLowerInvariant(), $_.Path.Substring($ReleaseDirectory.Length + 1) } |
        Set-Content -LiteralPath (Join-Path $ReleaseDirectory 'SHA256SUMS.txt') -Encoding utf8

    Write-Output "Release artifacts created at $ReleaseDirectory"
}
finally { Pop-Location }
