# DoubleHop build script.
#
# Note: parallel MSBuild requires named pipes, which are unavailable in the
# sandboxed environment, so we build with -m:1 -nr:false.
#
#   .\build.ps1                        Debug + self-tests
#   .\build.ps1 -Configuration Release
#   .\build.ps1 -SkipTests

param(
    [string]$Configuration = "Debug",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot

try {
    Write-Host "== build $Configuration ==" -ForegroundColor Cyan
    dotnet build DoubleHop.slnx -c $Configuration -m:1 -nr:false --nologo -v m
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }

    if (-not $SkipTests) {
        Write-Host "== core self-tests ==" -ForegroundColor Cyan
        & ".\tools\DoubleHop.SelfTest\bin\$Configuration\net8.0-windows\DoubleHop.SelfTest.exe"
        if ($LASTEXITCODE -ne 0) { throw "Core self-tests failed" }

        Write-Host "== topology map render check ==" -ForegroundColor Cyan
        & ".\tools\DoubleHop.UiSmoke\bin\$Configuration\net8.0-windows\DoubleHop.UiSmoke.exe"
        if ($LASTEXITCODE -ne 0) { throw "Map render check failed" }
    }

    Write-Host "Done. Run: .\src\DoubleHop.App\bin\$Configuration\net8.0-windows\DoubleHop.exe" -ForegroundColor Green
}
finally {
    Pop-Location
}
