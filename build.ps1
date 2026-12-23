param(
    [ValidateSet('restore', 'build', 'test', 'publish', 'clean', 'all')]
    [string]$Target = 'all',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$Root = $PSScriptRoot
$Sln = Join-Path $Root 'CafeStock.sln'
$ApiProj = Join-Path $Root 'src\CafeStock.Api\CafeStock.Api.csproj'
$WebProj = Join-Path $Root 'src\CafeStock.Web\CafeStock.Web.csproj'
$Artifacts = Join-Path $Root 'artifacts'

function Invoke-Step {
    param([string]$Label, [scriptblock]$Action)
    Write-Host "==> $Label" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "$Label failed with exit code $LASTEXITCODE"
    }
}

function Run-Restore {
    Invoke-Step 'Restore .NET solution (CPM)' { dotnet restore $Sln }
}

function Run-Build {
    Invoke-Step 'Build 3-tier .NET solution' { dotnet build $Sln -c $Configuration --no-restore }
}

function Run-Test {
    Invoke-Step 'Run unit, API, and 3-tier Web integration tests' {
        dotnet test $Sln -c $Configuration --no-build --verbosity normal
    }
}

function Run-Publish {
    if (Test-Path $Artifacts) { Remove-Item -Recurse -Force $Artifacts }
    Invoke-Step 'Publish Tier 2 API (CafeStock.Api)' {
        dotnet publish $ApiProj -c $Configuration -o (Join-Path $Artifacts 'api') --no-build
    }
    Invoke-Step 'Publish Tier 1 Web (CafeStock.Web)' {
        dotnet publish $WebProj -c $Configuration -o (Join-Path $Artifacts 'web') --no-build
    }
    Write-Host "Artifacts ready in $Artifacts" -ForegroundColor Green
}

function Run-Clean {
    Invoke-Step 'Clean .NET solution' { dotnet clean $Sln -c $Configuration }
    if (Test-Path $Artifacts) { Remove-Item -Recurse -Force $Artifacts }
    $LASTEXITCODE = 0
}

switch ($Target) {
    'restore' { Run-Restore }
    'build'   { Run-Build }
    'test'    { Run-Test }
    'publish' { Run-Publish }
    'clean'   { Run-Clean }
    'all'     { Run-Restore; Run-Build; Run-Test; Run-Publish }
}
