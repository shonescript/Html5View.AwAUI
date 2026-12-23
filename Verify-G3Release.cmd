@echo off
setlocal
pushd "%~dp0" || exit /b 1
if /i "%~1"=="--smoke" (
  if not "%~2"=="" exit /b 2
  powershell.exe -NoProfile -File "tools\G3ReleaseSmoke.ps1" -Smoke
) else if not "%~1"=="" (
  echo Usage: Verify-G3Release.cmd [--smoke]
  exit /b 2
) else (
  powershell.exe -NoProfile -File "tools\G3ReleaseSmoke.ps1"
)
set "rc=%errorlevel%"
popd
exit /b %rc%
