@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "out=artifacts\g4-%RANDOM%-%RANDOM%"
mkdir "%out%" || goto fail
echo G4 table, Grid and flow preflight: %CD%\%out%
call Verify-G3.cmd > "%out%\g3.log" 2>&1 || goto fail
set "checks=tests\Shone.Html5.Checks\bin\Release\net11.0\Shone.Html5.Checks.dll"
set "gpu=tools\Shone.Html5.GpuProbe\bin\Release\net11.0\Shone.Html5.GpuProbe.dll"
set "web=tools\Shone.Html5.WebViewProbe\bin\Release\net11.0\Shone.Html5.WebViewProbe.dll"
dotnet "%checks%" --g4 > "%out%\checks.log" 2>&1 || goto fail
dotnet "%gpu%" --g4 > "%out%\gpu.log" 2>&1 || goto fail
dotnet "%web%" --g4 > "%out%\webview.log" 2>&1 || goto fail
dotnet "%checks%" --g4-grid > "%out%\grid-checks.log" 2>&1 || goto fail
dotnet "%gpu%" --g4-grid > "%out%\grid-gpu.log" 2>&1 || goto fail
dotnet "%web%" --g4-grid > "%out%\grid-webview.log" 2>&1 || goto fail
dotnet "%checks%" --g4-flow > "%out%\flow-checks.log" 2>&1 || goto fail
dotnet "%gpu%" --g4-flow > "%out%\flow-gpu.log" 2>&1 || goto fail
dotnet "%web%" --g4-flow > "%out%\flow-webview.log" 2>&1 || goto fail
set "DOTNET_TieredCompilation=0"
dotnet "%checks%" --bench-table > "%out%\table.log" 2>&1 || goto fail
dotnet "%checks%" --bench-grid > "%out%\grid-bench.log" 2>&1 || goto fail
dotnet "%checks%" --bench-flow > "%out%\flow-bench.log" 2>&1 || goto fail
dotnet "%checks%" --g4-nesting > "%out%\nesting-checks.log" 2>&1 || goto fail
dotnet "%gpu%" --g4-nesting > "%out%\nesting-gpu.log" 2>&1 || goto fail
dotnet "%web%" --g4-nesting > "%out%\nesting-webview.log" 2>&1 || goto fail
dotnet "%checks%" --bench-nesting > "%out%\nesting-bench.log" 2>&1 || goto fail
echo PASS: G4 table, Grid, flow and bounded nesting preflight only, not screen performance or G4 release acceptance.
popd
exit /b 0
:fail
echo G4 preflight incomplete. See %CD%\%out%
popd
exit /b 1
