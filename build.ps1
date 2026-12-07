param([switch]$RunTests)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if ($RunTests) {
        dotnet run --project tests/CraftBoard.Tests -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Core tests failed.' }
        dotnet run --project tests/CraftBoard.WeatherTests -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Weather tests failed.' }
    }
    dotnet publish src/CraftBoard/CraftBoard.csproj -c Release -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=10.0.12 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o artifacts/CraftBoard-win-x64
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    Copy-Item -LiteralPath README.md -Destination artifacts/CraftBoard-win-x64/README.md -Force
    Compress-Archive -Path artifacts/CraftBoard-win-x64/* -DestinationPath artifacts/CraftBoard-win-x64.zip -Force
    Get-Item artifacts/CraftBoard-win-x64/CraftBoard.exe,artifacts/CraftBoard-win-x64.zip | Select-Object FullName,Length
} finally { Pop-Location }
