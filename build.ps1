param([string]$Dotnet='dotnet',[switch]$CompatibilityCompiler,[string]$CompilerPath)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
 $extra=@()
 if($CompatibilityCompiler){
  if(-not $CompilerPath){$CompilerPath=Join-Path $PSScriptRoot '.tools/roslyn-5.9.0/tasks/net472'}
  if(-not(Test-Path (Join-Path $CompilerPath 'csc.exe'))){throw 'Compatibility compiler missing. Run tools/Get-CompatibilityCompiler.ps1.'}
  $extra=@('-p:UseCompatibilityCompiler=true',"-p:CompatibilityCompilerPath=$CompilerPath")
 }
 & $Dotnet publish src/BambuBar/BambuBar.csproj -t:Rebuild -c Release -r win-x64 -o artifacts/publish --nologo -nodeReuse:false @extra
 if($LASTEXITCODE -ne 0){throw "Publish failed: $LASTEXITCODE"}
 Copy-Item LICENSE artifacts/publish/LICENSE.txt -Force
 New-Item -ItemType Directory -Force artifacts/publish/Licenses | Out-Null
 Copy-Item Licenses/* artifacts/publish/Licenses -Recurse -Force
 Copy-Item packaging/安装说明.txt artifacts/publish/安装说明.txt -Force
 Copy-Item src/BambuBar/Resources/CrealityMonitor.png artifacts/publish/Creality-Monitor-icon.png -Force
 Write-Host 'Ready: artifacts/publish/CrealityMonitor.exe'
}finally{Pop-Location}
