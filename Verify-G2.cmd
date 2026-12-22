@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "out=artifacts\g2-%RANDOM%-%RANDOM%"
mkdir "%out%" || goto fail
echo G2 correctness preflight: %CD%\%out%
call Verify-G1.cmd > "%out%\g1.log" || goto fail
set "checks=tests\Shone.Html5.Checks\bin\Release\net11.0\Shone.Html5.Checks.dll"
set "native=tools\Shone.Html5.GpuProbe\bin\Release\net11.0\Shone.Html5.GpuProbe.dll"
set "web=tools\Shone.Html5.WebViewProbe\bin\Release\net11.0\Shone.Html5.WebViewProbe.dll"
echo Testing the dynamic document, layout, scripts, resources and input...
dotnet "%checks%" --g2 > "%out%\checks.log" || goto fail
echo Running the same offline document in separate D3D11 and WebView2 processes...
dotnet "%native%" --g2 > "%out%\native.jsonl" || goto fail
dotnet "%web%" --g2 > "%out%\webview.jsonl" || goto fail
dotnet "%checks%" --compare-g2 "%out%" || goto fail
popd
exit /b 0
:fail
echo G2 preflight failed. Review %CD%\%out%
popd
exit /b 1
