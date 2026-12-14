$ErrorActionPreference='Stop'
$project=Split-Path $PSScriptRoot -Parent
$dest=Join-Path $project '.tools/roslyn-5.9.0'
$package=Join-Path $project '.tools/microsoft.net.compilers.toolset.5.9.0.nupkg'
New-Item -ItemType Directory -Force (Split-Path $package)|Out-Null
Invoke-WebRequest -UseBasicParsing -Uri 'https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/5.9.0/microsoft.net.compilers.toolset.5.9.0.nupkg' -OutFile $package
$hash=(Get-FileHash -Algorithm SHA256 -LiteralPath $package).Hash.ToLowerInvariant()
if($hash -ne 'b0227910320c5af14d80ec32b5e1a759c1e3cc2ec12e7d9cc8862cf826bd9551'){throw 'Compiler package SHA256 mismatch'}
if(Test-Path $dest){throw 'Directory exists. Inspect it before replacing.'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($package,$dest)
Write-Host 'Compatibility compiler ready.'
