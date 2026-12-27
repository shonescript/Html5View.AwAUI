@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "out=artifacts\g1-%RANDOM%-%RANDOM%"
mkdir "%out%" || goto fail
echo G1 results: %CD%\%out%
if not exist external\Jaunt.X\src\Jaunt\Jaunt.csproj (
  echo Missing Jaunt.X. Run git submodule update --init --recursive
  goto fail
)
git -C external/Jaunt.X rev-parse HEAD > "%out%\revision.txt" || goto fail
git -C external/Jaunt.X status --porcelain > "%out%\changes.txt" || goto fail
dotnet --info > "%out%\environment.log" || goto fail
dotnet restore Html5View.slnx --locked-mode || goto fail
dotnet build Html5View.slnx -c Release --no-restore || goto fail
dotnet publish samples/Shone.DemoBrowser/Shone.DemoBrowser.csproj -c Release --no-restore -o "%out%\demo" || goto fail
set "checks=tests\Shone.Html5.Checks\bin\Release\net11.0\Shone.Html5.Checks.dll"
set "web=tools\Shone.Html5.WebViewProbe\bin\Release\net11.0\Shone.Html5.WebViewProbe.dll"
dotnet "%checks%" --audit "%out%" || goto fail
echo Checking Jaunt bindings, Canvas and headless input...
dotnet "%checks%" > "%out%\headless.log" || goto fail
echo Measuring Canvas batch submission on D3D11...
dotnet tools\Shone.Html5.GpuProbe\bin\Release\net11.0\Shone.Html5.GpuProbe.dll --raw > "%out%\gpu.log" || goto fail
echo Checking WebView2 snapshots and injected faults...
dotnet "%web%" --self-test > "%out%\detector.log" || goto fail
dotnet "%web%" > "%out%\webview.log" || goto fail
dotnet "%web%" --inject-faults > "%out%\faults.log" || goto fail
copy /Y tools\Shone.Html5.WebViewProbe\bin\Release\net11.0\probe-injected-*.png "%out%\" >nul || goto fail
echo PASS: G1 calibration only, not display performance or WebView parity.
popd
exit /b 0
:fail
echo G1 incomplete. See %CD%\%out%
popd
exit /b 1
