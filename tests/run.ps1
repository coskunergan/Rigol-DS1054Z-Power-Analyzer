# Kullanim: tests\run.ps1 [-Scope 192.168.1.35]   Skop verilirse gercek cihazda da denenir.
param([string]$Scope, [string]$Output = (Join-Path $env:TEMP 'RigolPowerChecks'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
New-Item -ItemType Directory -Force $Output | Out-Null
$exe = Join-Path $Output 'Checks.exe'
$sources = @(Get-ChildItem (Join-Path $root 'src\*.cs') | Where-Object Name -ne 'Program.cs' | ForEach-Object FullName) + (Get-ChildItem (Join-Path $PSScriptRoot '*.cs') | ForEach-Object FullName)
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$framework\csc.exe" /nologo /codepage:65001 /target:exe "/out:$exe" "/win32manifest:$root\app.manifest" /r:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.IO.Compression.dll,System.Xml.dll,System.Xaml.dll "/r:$framework\WPF\PresentationCore.dll" "/r:$framework\WPF\WindowsBase.dll" "/resource:$root\assets\app.ico,RigolPower.Assets.app.ico" "/resource:$root\assets\logo.png,RigolPower.Assets.logo.png" $sources
if ($LASTEXITCODE -ne 0) { throw 'Test derlemesi basarisiz.' }
# Gruplar birbirinden bagimsizdir; ayni anda calisir.
$groups = @(@((Join-Path $Output 'live'), 'live', (Join-Path $PSScriptRoot 'live.bin')), @((Join-Path $Output 'power'), 'power'), @((Join-Path $Output 'harmonics'), 'harmonics'), @((Join-Path $Output 'quad'), 'quad'), @((Join-Path $Output 'fft'), 'fft'), @((Join-Path $Output 'files'), 'files'), @((Join-Path $Output 'emi'), 'emi'), @((Join-Path $Output 'demoemi'), 'demoemi'))
if ($Scope) { $groups += , @((Join-Path $Output 'scope'), $Scope) }
$jobs = @(foreach ($group in $groups) { Start-Job { param($e, $list) & $e @list; "exit=$LASTEXITCODE" } -ArgumentList $exe, $group })
& $exe $Output
$code = $LASTEXITCODE
foreach ($job in $jobs) { $lines = @($job | Wait-Job | Receive-Job); Remove-Job $job; $lines | Where-Object { $_ -notlike 'exit=*' }; if ($lines[-1] -ne 'exit=0') { $code++ } }
exit $code