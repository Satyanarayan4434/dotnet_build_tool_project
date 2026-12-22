param(
    [ValidateSet('restore', 'build', 'test', 'publish', 'clean', 'all')]
    [string]$Target = 'all',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$Root = $PSScriptRoot
$Sln = Join-Path $Root 'CafeStock.sln'
$ApiProj = Join-Path $Root 'src\CafeStock.Api\CafeStock.Api.csproj'
$WebDir = Join-Path $Root 'src\web'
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
    Invoke-Step 'Restore .NET solution' { dotnet restore $Sln }
    Invoke-Step 'Restore web dependencies' {
        Push-Location $WebDir
        try { npm ci } finally { Pop-Location }
    }
}

function Run-Build {
    Invoke-Step 'Build .NET solution' { dotnet build $Sln -c $Configuration --no-restore }
    Invoke-Step 'Build React/Vite bundle' {
        Push-Location $WebDir
        try { npm run build } finally { Pop-Location }
    }
}

function Run-Test {
    Invoke-Step 'Run .NET unit and MongoDB integration tests' {
        dotnet test $Sln -c $Configuration --no-build --verbosity normal
    }
    Invoke-Step 'Run frontend helper tests' {
        Push-Location $WebDir
        try { npm test } finally { Pop-Location }
    }
}

function Run-Publish {
    if (Test-Path $Artifacts) { Remove-Item -Recurse -Force $Artifacts }
    New-Item -ItemType Directory -Path (Join-Path $Artifacts 'web') -Force | Out-Null

    Invoke-Step 'Publish API artifacts' {
        dotnet publish $ApiProj -c $Configuration -o (Join-Path $Artifacts 'api') --no-build
    }
    Write-Host '==> Copy web dist to artifacts/web' -ForegroundColor Cyan
    Copy-Item -Recurse -Force (Join-Path $WebDir 'dist\*') (Join-Path $Artifacts 'web')
    Write-Host "Artifacts ready in $Artifacts" -ForegroundColor Green
}

function Run-Clean {
    Invoke-Step 'Clean .NET solution' { dotnet clean $Sln -c $Configuration }
    foreach ($dir in @($Artifacts, (Join-Path $WebDir 'dist'))) {
        if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    }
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
