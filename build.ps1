param([string]$DalamudHome = "")
$ErrorActionPreference = 'Stop'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install the .NET 10 SDK first.' }
if (-not (dotnet --list-sdks | Select-String '^10\.')) { throw 'Install the .NET 10 SDK first.' }
if ($DalamudHome) { $env:DALAMUD_HOME = $DalamudHome }
if (-not $env:DALAMUD_HOME) { $env:DALAMUD_HOME = Join-Path $env:APPDATA 'XIVLauncher\addon\Hooks\dev' }
foreach ($name in @('Dalamud.dll', 'FFXIVClientStructs.dll', 'Dalamud.Bindings.ImGui.dll')) {
    if (-not (Test-Path (Join-Path $env:DALAMUD_HOME $name))) { throw "Cannot find $name in $env:DALAMUD_HOME. Launch the game with Dalamud or specify -DalamudHome." }
}
$project = Join-Path $PSScriptRoot 'HotbarLockAnywhere\HotbarLockAnywhere.csproj'
$out = Join-Path $PSScriptRoot 'build'
dotnet build $project -c Release -o $out --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed. See errors above.' }
foreach ($name in @('HotbarLockAnywhere.dll','HotbarLockAnywhere.json')) {
    if (-not (Test-Path (Join-Path $out $name))) { throw "Build did not produce $name" }
}
Write-Host "Add this DLL to /xlsettings > Experimental > Dev Plugin Locations:"
Write-Host (Join-Path $out 'HotbarLockAnywhere.dll')
