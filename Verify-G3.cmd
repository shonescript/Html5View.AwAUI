@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "out=artifacts\g3-%RANDOM%-%RANDOM%"
mkdir "%out%" || goto fail
echo G3 document and semantic preflight: %CD%\%out%
call Verify-G2.cmd > "%out%\g2.log" 2>&1 || goto fail
set "checks=tests\Shone.Html5.Checks\bin\Release\net11.0\Shone.Html5.Checks.dll"
set "gpu=tools\Shone.Html5.GpuProbe\bin\Release\net11.0\Shone.Html5.GpuProbe.dll"
set "web=tools\Shone.Html5.WebViewProbe\bin\Release\net11.0\Shone.Html5.WebViewProbe.dll"
dotnet "%checks%" --g3-all > "%out%\checks.log" 2>&1 || goto fail
dotnet "%checks%" --g3-lifetime > "%out%\lifetime.log" 2>&1 || goto fail
for %%s in (tasks semantics responsive box flex interaction images observers canvas) do (
  dotnet "%gpu%" --g3-%%s > "%out%\%%s-gpu.log" 2>&1 || goto fail
  dotnet "%web%" --g3-%%s > "%out%\%%s-webview.log" 2>&1 || goto fail
)
dotnet "%gpu%" --g3-demo > "%out%\demo-window.log" 2>&1 || goto fail
dotnet "%web%" --g3 > "%out%\webview.log" 2>&1 || goto fail
set "DOTNET_TieredCompilation=0"
dotnet "%checks%" --bench-parse > "%out%\parse.log" 2>&1 || goto fail
dotnet "%checks%" --bench-g3 > "%out%\tasks-bench.log" 2>&1 || goto fail
dotnet "%checks%" --bench-responsive > "%out%\responsive-bench.log" 2>&1 || goto fail
echo PASS: G3 implemented slices only, not screen performance or G3 release acceptance.
popd
exit /b 0
:fail
echo G3 preflight incomplete. See %CD%\%out%
popd
exit /b 1
