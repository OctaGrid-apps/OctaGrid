#requires -Version 7
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
$target = $null
try {
    # Keep relative project paths valid without modifying the tracked solution.
    [xml]$solution = Get-Content -Raw -LiteralPath OctaGrid.slnx
    foreach ($project in $solution.SelectNodes('//Project[@Path]')) {
        if ((Get-Content -Raw -LiteralPath $project.Path) -match '<TargetFrameworks?>[^<]*-windows') {
            Write-Host "Omitted from build and tests: $($project.Path)"
            $null = $project.ParentNode.RemoveChild($project)
        }
    }

    $target = Join-Path $PSScriptRoot "OctaGrid-portable-$([guid]::NewGuid()).slnx"
    $solution.Save($target)
    dotnet restore $target
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    dotnet build $target --configuration Release --no-restore
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    dotnet test --solution $target --configuration Release --no-build
    exit $LASTEXITCODE
} finally {
    if ($target -and (Test-Path -LiteralPath $target)) {
        Remove-Item -LiteralPath $target
    }
    Pop-Location
}
