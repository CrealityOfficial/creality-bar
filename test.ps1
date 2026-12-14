param([string]$Dotnet='dotnet',[switch]$CompatibilityCompiler,[string]$CompilerPath)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
 $extra=@()
 if($CompatibilityCompiler){
  if(-not $CompilerPath){$CompilerPath=Join-Path $PSScriptRoot '.tools/roslyn-5.9.0/tasks/net472'}
  $extra=@('-p:UseCompatibilityCompiler=true',"-p:CompatibilityCompilerPath=$CompilerPath")
 }
 & $Dotnet run --project tests/CrealityBar.Verification/CrealityBar.Verification.csproj -c Release @extra -- tests/CrealityBar.Verification/Fixtures
 if($LASTEXITCODE -ne 0){throw "Regression failed: $LASTEXITCODE"}
}finally{Pop-Location}
