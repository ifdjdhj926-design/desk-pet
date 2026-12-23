# WS4 v22.7 physics geometry tests - offline runner.
# Compiles the LIVE PetCore sources with the locally installed .NET SDK + Unity managed assemblies; no Unity editor,
# no game build, no network. Build artifacts and the test log go to temp/v227/ws4/.
param(
    [switch]$NoLog
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = (Resolve-Path (Join-Path $here "..\..\..")).Path
$outDir = Join-Path $repo "temp\v227\ws4"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$log = Join-Path $outDir "physics_geometry_tests.log"
$env:DESKPET_REPO_ROOT = $repo
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$proj = Join-Path $here "PhysicsGeometryTests.csproj"
if ($NoLog) {
    & dotnet run --project $proj -c Release --nologo
    exit $LASTEXITCODE
}
& dotnet run --project $proj -c Release --nologo 2>&1 | Tee-Object -FilePath $log
$code = $LASTEXITCODE
Write-Output ("[physics_geometry_tests] exit=" + $code + " log=" + $log)
exit $code