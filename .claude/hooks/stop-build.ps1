# Stop: quiet build of the solution; if it reports warnings or errors, hand them back once so they get fixed.
$data = [Console]::In.ReadToEnd() | ConvertFrom-Json
if ($data.stop_hook_active) { exit 0 }   # already re-prompted once; never loop

Push-Location $env:CLAUDE_PROJECT_DIR
try {
    $changed = & git status --porcelain 2>$null | Where-Object { $_ -match '\.(cs|axaml|csproj|props|targets|slnx|editorconfig)\s*$' }
    if (-not $changed) { exit 0 }   # nothing buildable changed

    # Off Windows (cloud sessions), net*-windows projects cannot build, so build a filter that leaves them out.
    $target = 'OctaGrid.slnx'
    if (-not $IsWindows) {
        $projects = & dotnet sln OctaGrid.slnx list | Where-Object { $_ -match '\.csproj$' } |
            Where-Object { (Get-Content -Raw -LiteralPath $_) -notmatch '<TargetFrameworks?>[^<]*-windows' }
        $target = Join-Path ([IO.Path]::GetTempPath()) 'octagrid-stop-build.slnf'
        @{ solution = @{ path = (Resolve-Path OctaGrid.slnx).Path; projects = @($projects) } } |
            ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $target
    }

    $out = & dotnet build $target -nologo -v:q -clp:NoSummary 2>&1 | ForEach-Object { "$_" }
    $issues = $out | Where-Object { $_ -match ': (warning|error) ' } | Sort-Object -Unique
    if ($issues) {
        [Console]::Error.WriteLine("dotnet build $target reported problems (the build must stay warning-free). Fix them or explain why not:`n" + ($issues -join "`n"))
        exit 2
    }
} finally { Pop-Location }
exit 0
