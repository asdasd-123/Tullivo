@echo off
cd /d "%~dp0"
if exist "artifacts\Tullivo\Tullivo.exe" (
  start "" "artifacts\Tullivo\Tullivo.exe" %*
) else if exist ".tools\dotnet10\dotnet.exe" (
  ".tools\dotnet10\dotnet.exe" run --project src\Tullivo.Prototype -c Release -r win-x64 --self-contained true -- %*
  if errorlevel 1 pause
) else (
  dotnet run --project src\Tullivo.Prototype -c Release -r win-x64 --self-contained true -- %*
  if errorlevel 1 pause
)
