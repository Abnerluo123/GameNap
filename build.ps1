param([switch]$Test,[switch]$Icon)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
 $csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
 $argsCommon=@('/nologo','/codepage:65001','/optimize+','/platform:x64','/r:System.Web.Extensions.dll','/win32manifest:src\app.manifest')
 New-Item -Path build -ItemType Directory -Force | Out-Null
 if ($Icon -or !(Test-Path src\GameNap.ico)){
   & $csc @argsCommon /main:GameNap.Logo /out:build\MakeLogo.exe src\*.cs tests\Logo.cs
   if($LASTEXITCODE){throw 'Icon tool failed'}
   & .\build\MakeLogo.exe
   if($LASTEXITCODE){throw 'Icon generation failed'}
 }
 & $csc @argsCommon /win32icon:src\GameNap.ico /target:winexe /main:GameNap.Entry /out:build\GameNap.exe src\*.cs
 if($LASTEXITCODE){throw 'Compile failed'}
 & $csc @argsCommon /target:winexe /out:build\NapLab.exe tests\NapLab.cs
 if($LASTEXITCODE){throw 'Companion test build failed'}
 if($Test){
   & $csc @argsCommon /target:winexe /out:build\Mock.exe tests\Mock.cs
   if($LASTEXITCODE){throw 'Mock build failed'}
   & $csc @argsCommon /win32icon:src\GameNap.ico /define:CHECKS /r:System.Management.dll /main:GameNap.Tests /out:build\Checks.exe src\*.cs tests\Checks.cs
   if($LASTEXITCODE){throw 'Test compile failed'}
   & $csc @argsCommon /win32icon:src\GameNap.ico /target:winexe /define:CHECKS /r:System.Management.dll /main:GameNap.Tests /out:build\ChecksWin.exe src\*.cs tests\Checks.cs
   if($LASTEXITCODE){throw 'GUI test compile failed'}
   Set-Location build
   & .\Checks.exe
   if($LASTEXITCODE){throw 'Tests failed'}
 }
} finally {Pop-Location}
