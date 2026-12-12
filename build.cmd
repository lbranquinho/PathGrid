@echo off
rem PathGrid - compila com o csc.exe do .NET Framework 4.8 que ja vem no Windows.
rem   build.cmd        compila bin\PathGrid.exe
rem   build.cmd test   compila e roda bin\PathGridTests.exe
rem   build.cmd dev    compila bin\PathGridDev.exe (com /define:DEV)
rem   build.cmd bench  compila bin\PathGridBench.exe
rem   build.cmd setup  compila bin\PathGrid.exe e o instalador bin\PathGridSetup.exe (com o programa dentro)
setlocal EnableDelayedExpansion
cd /d "%~dp0"
rem um alvo digitado errado nao pode virar o build padrao sem aviso
if "%~1"=="" goto :alvo_ok
for %%A in (test dev bench setup) do if /i "%~1"=="%%A" goto :alvo_ok
echo ERRO: alvo desconhecido "%~1". Alvos validos: test, dev, bench, setup ^(ou nenhum, para bin\PathGrid.exe^).
exit /b 2
:alvo_ok
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set CSC=%FW%\csc.exe
if not exist bin mkdir bin

set REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:"%FW%\System.Web.Extensions.dll" /r:Microsoft.CSharp.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
set OPTS=/nologo /platform:x64 /optimize+ /debug- /unsafe /nowarn:1591,0649,0169,0414 /utf8output /codepage:65001
rem sem WinForms nem Drawing: o compilador garante que o Core nao depende da interface
set CORE_REFS=/r:System.dll /r:System.Core.dll /r:"%FW%\System.Web.Extensions.dll" /r:Microsoft.CSharp.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll

if /i "%1"=="test" goto :test
if /i "%1"=="dev" goto :dev
if /i "%1"=="bench" goto :bench
set SETUP=0
if /i "%1"=="setup" set SETUP=1

"%CSC%" %OPTS% %REFS% /target:winexe /out:bin\PathGrid.exe /win32manifest:app.manifest /win32icon:assets\pathgrid.ico /resource:assets\pathgrid.ico,pathgrid.ico /recurse:src\*.cs
if errorlevel 1 exit /b 1
echo OK: bin\PathGrid.exe
if "%SETUP%"=="0" exit /b 0
"%CSC%" %OPTS% %REFS% /target:winexe /out:bin\PathGridSetup.exe /win32manifest:app.manifest /win32icon:assets\pathgrid.ico /resource:bin\PathGrid.exe,PathGrid.exe /recurse:src\Core\*.cs src\App\AssemblyInfo.cs /recurse:tools\setup\*.cs
if errorlevel 1 exit /b 1
echo OK: bin\PathGridSetup.exe
exit /b 0

:dev
"%CSC%" %OPTS% %REFS% /define:DEV /target:winexe /out:bin\PathGridDev.exe /win32manifest:app.manifest /win32icon:assets\pathgrid.ico /resource:assets\pathgrid.ico,pathgrid.ico /recurse:src\*.cs
if errorlevel 1 exit /b 1
echo OK: bin\PathGridDev.exe
exit /b 0

:test
"%CSC%" %OPTS% %CORE_REFS% /target:exe /out:bin\PathGridTests.exe /win32manifest:app.manifest /recurse:src\Core\*.cs /recurse:tests\*.cs
if errorlevel 1 exit /b 1
bin\PathGridTests.exe %2 %3 %4
exit /b %errorlevel%

:bench
if not exist bench\Bench.cs (
  echo ERRO: bench\Bench.cs nao existe ainda ^(chega na Tarefa 15^).
  exit /b 1
)
"%CSC%" %OPTS% %CORE_REFS% /target:exe /out:bin\PathGridBench.exe /recurse:src\Core\*.cs /recurse:bench\*.cs
if errorlevel 1 exit /b 1
echo OK: bin\PathGridBench.exe
exit /b 0
