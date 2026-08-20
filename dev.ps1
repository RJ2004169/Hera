# Dev helpers. `dotnet build` fails with a file lock while the API is running,
# so stopping it first is almost always what you want.
#
#   .\dev.ps1 stop     stop the API
#   .\dev.ps1 build    stop, then build
#   .\dev.ps1 test     stop, then run all tests
#   .\dev.ps1 run      stop, build, start the API in this window
#   .\dev.ps1 web      start the Vite dev server

param([Parameter(Position = 0)][string]$Command = "run")

function Stop-Api {
    Get-Process -Name "dotnet", "Hera.API" -ErrorAction SilentlyContinue |
        Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 1500
}

switch ($Command) {
    "stop"  { Stop-Api; Write-Host "API stopped." }
    "build" { Stop-Api; dotnet build }
    "test"  { Stop-Api; dotnet test }
    "run"   { Stop-Api; dotnet build && dotnet run --project src/Hera.API }
    "web"   { Set-Location web; npm run dev }
    default { Write-Host "Unknown command '$Command'. Use: stop | build | test | run | web" }
}
