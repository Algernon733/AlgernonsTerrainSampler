<#
.SYNOPSIS
    Checks what the sampler answers against the land a real server makes with your mods. No window, no player, no graphics card.
.DESCRIPTION
    Starts the game's dedicated server on a data folder of its own with the sampler, this check and the mods you name, has it
    make four squares of 5 x 5 chunks in a new world, and compares every column's height and top rock with the sampler's.
    Each terrain module is also run past the rules for modules. About a minute. It exits 0 when all is good.
    Your own worlds and settings are not touched: everything is in -Data, by default tools/worldcheck/work/<port>.
.PARAMETER Mods
    The zips or folders of the mods to check, with everything they need.
.PARAMETER Game
    The game's folder; by default the one in Directory.Build.props.
.PARAMETER Sampler
    A sampler zip or folder to use in place of the one built from this repository.
.PARAMETER Seed
    The new world's seed. A world that is already in -Data keeps its own.
.PARAMETER WorldHeight
    The new world's height, 256 by default.
.PARAMETER Radius
    How far each of the four squares goes from its middle, in chunks: 2 makes 5 x 5 chunks, 6 makes 13 x 13.
.PARAMETER Keep
    Goes on with the world in -Data, in place of a new one: the same chunks for another build of the sampler.
.PARAMETER Dump
    A file for the sampler's answers at 67,600 columns, to compare two builds by.
.EXAMPLE
    ./tools/worldcheck/check.ps1 -Mods examples/ExampleHills/bin/ExampleHills.zip, examples/ExampleHillsSampler/bin/ExampleHillsSampler.zip
    From inside PowerShell 7: started as "pwsh check.ps1 -Mods a, b" from another shell, a list comes as one word.
#>
param(
    [string[]]$Mods = @(),
    [string]$Game,
    [string]$Sampler,
    [string]$Data,
    [string]$Seed = '123456',
    [int]$WorldHeight = 256,
    [int]$Port = 42499,
    [int]$Radius = 2,
    [string]$Dump,
    [switch]$Keep,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (-not $Game) { $Game = ([xml](Get-Content -Raw (Join-Path $repo 'Directory.Build.props'))).Project.PropertyGroup.GameDirectory }
$server = Join-Path $Game 'VintagestoryServer.exe'
if (-not (Test-Path -LiteralPath $server)) { throw "There is no VintagestoryServer.exe in $Game." }
$paths = @($Mods | ForEach-Object { (Resolve-Path -LiteralPath $_).Path })   # said now, not after the build

if (-not $NoBuild) {
    dotnet build (Join-Path $PSScriptRoot 'WorldCheckMod.csproj') -c Release -nologo -v q -clp:NoSummary "-p:GameDirectory=$Game" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'The check did not build.' }
}

if (-not $Data) { $Data = Join-Path $PSScriptRoot "work/$Port" }
$Data = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Data)   # whole: the server starts in another folder
$marker = Join-Path $Data 'worldcheck.txt'
# Only ever a folder this script made: its worlds are played on, and its mods are replaced.
if ((Test-Path -LiteralPath $Data) -and -not (Test-Path -LiteralPath $marker)) { throw "$Data was not made by this script. Name another folder." }
if ((Test-Path -LiteralPath $Data) -and -not $Keep) { Remove-Item -LiteralPath $Data -Recurse -Force }
$modFolder = Join-Path $Data 'Mods'
New-Item -ItemType Directory -Force $modFolder | Out-Null
Set-Content -LiteralPath $marker 'Made by tools/worldcheck/check.ps1, which deletes this folder at its next run.'
Get-ChildItem -LiteralPath $modFolder -Filter 'algernonsterrainsampler*' | Remove-Item -Recurse -Force
$built = if ($Sampler) { (Resolve-Path -LiteralPath $Sampler).Path } else { Join-Path $repo 'AlgernonsTerrainSampler/bin/Release/Mods/algernonsterrainsampler' }
foreach ($mod in @($built) + $paths) { Copy-Item -LiteralPath $mod -Destination $modFolder -Recurse -Force }
$check = Join-Path $modFolder 'samplerworldcheck'
New-Item -ItemType Directory -Force $check | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/samplerworldcheck.dll') -Destination $check -Force
Set-Content -LiteralPath (Join-Path $check 'modinfo.json') '{ "type": "code", "modid": "samplerworldcheck", "name": "Sampler world check", "version": "1.0.0", "side": "Server", "requiredOnClient": false, "dependencies": { "algernonsterrainsampler": "" } }'

$config = "{ Port: $Port, AdvertiseServer: false, WorldConfig: { Seed: '$Seed', MapSizeY: $WorldHeight, WorldConfiguration: { worldHeight: '$WorldHeight' } } }"
$start = [Diagnostics.ProcessStartInfo]::new($server)
$start.WorkingDirectory = $Game
$start.UseShellExecute = $false
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
foreach ($argument in '--dataPath', $Data, '--port', "$Port", '--withconfig', $config) { $start.ArgumentList.Add($argument) }
$start.Environment['SAMPLER_WORLDCHECK_RADIUS'] = "$Radius"
if ($Dump) { $start.Environment['SAMPLER_WORLDCHECK_DUMP'] = [IO.Path]::GetFullPath($Dump) }
$process = [Diagnostics.Process]::Start($start)
$output = $process.StandardOutput.ReadToEndAsync()
$errors = $process.StandardError.ReadToEndAsync()
if (-not $process.WaitForExit(15 * 60 * 1000)) { $process.Kill($true); throw 'The server did not stop within 15 minutes, so it was stopped.' }
Set-Content -LiteralPath (Join-Path $Data 'stdout.txt') $output.Result
Set-Content -LiteralPath (Join-Path $Data 'stderr.txt') $errors.Result

$log = Join-Path $Data 'Logs/server-main.log'
$lines = @(Get-Content -LiteralPath $log | Where-Object { $_ -match '\[worldcheck\]|AlgernonsTerrainSampler:|\[(Error|Fatal)\]' })
$lines | ForEach-Object { $_ -replace '^\S+ \S+ ', '' }
if (-not ($lines -match 'RESULT: good')) { Write-Host "Not good: see $log"; exit 1 }
