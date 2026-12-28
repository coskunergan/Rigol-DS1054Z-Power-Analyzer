$ErrorActionPreference = 'Stop'
$builder = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'
& $builder (Join-Path $PSScriptRoot 'RigolPowerAnalyzer.csproj') /t:Rebuild /p:Configuration=Release /nologo /verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw 'Derleme basarisiz.' }
Write-Output (Join-Path $PSScriptRoot 'bin\RigolPowerAnalyzer.exe')
