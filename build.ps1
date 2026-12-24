param(
    [ValidateSet('restore', 'build', 'test', 'publish', 'clean', 'all')]
    [string]$Target = 'all',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$Root = $PSScriptRoot
$TestProj = Join-Path $Root 'tests\CafeStock.Tests\CafeStock.Tests.csproj'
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
    Invoke-Step 'Restore BeanLedger' { dotnet restore (Join-Path $Root 'BeanLedger.csproj') }
}

function Run-Build {
    Invoke-Step 'Build BeanLedger' { dotnet build (Join-Path $Root 'BeanLedger.csproj') -c $Configuration --no-restore }
}

function Run-Test {
    Invoke-Step 'Run unit + full-stack integration tests' {
        dotnet test $TestProj -c $Configuration --verbosity normal
    }
}

function Run-Publish {
    if (Test-Path $Artifacts) { Remove-Item -Recurse -Force $Artifacts }
    Invoke-Step 'Publish single deployable app' {
        dotnet publish (Join-Path $Root 'BeanLedger.csproj') -c $Configuration -o (Join-Path $Artifacts 'app') --no-build
    }
    Write-Host "Artifact ready in $Artifacts\app" -ForegroundColor Green
}

function Run-Clean {
    Invoke-Step 'Clean BeanLedger' { dotnet clean (Join-Path $Root 'BeanLedger.csproj') -c $Configuration }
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
