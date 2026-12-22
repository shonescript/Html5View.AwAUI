@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "out=artifacts\g3-%RANDOM%-%RANDOM%"
mkdir "%out%" || goto fail
echo G3 document and semantic preflight: %CD%\%out%
call Verify-G2.cmd > "%out%\g2.log" || goto fail
set "checks=tests\Shone.Html5.Checks\bin\Release\net11.0\Shone.Html5.Checks.dll"
set "web=tools\Shone.Html5.WebViewProbe\bin\Release\net11.0\Shone.Html5.WebViewProbe.dll"
dotnet "%checks%" --g3 > "%out%\checks.log" || goto fail
dotnet "%web%" --g3 > "%out%\webview.log" || goto fail
set "DOTNET_TieredCompilation=0"
dotnet "%checks%" --bench-parse > "%out%\parse.log" || goto fail
echo PASS: G3 document slice only, not screen performance or G3 release acceptance.
popd
exit /b 0
:fail
echo G3 preflight incomplete. See %CD%\%out%
popd
exit /b 1
