param([switch]$Smoke)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $root (Join-Path 'artifacts' ("g3-release-{0}-{1}" -f $stamp, [guid]::NewGuid().ToString('N').Substring(0,8)))
$snapshot = Join-Path $out 'input'
New-Item -ItemType Directory -Force -Path $snapshot | Out-Null

function Invoke-Logged([string]$name, [string]$exe, [string[]]$arguments) {
    $log = Join-Path $out ($name + '.log')
    $stdout = Join-Path $out ($name + '.stdout.log')
    $stderr = Join-Path $out ($name + '.stderr.log')
    "RUN: $exe $($arguments -join ' ')" | Set-Content -Encoding utf8 $log
    # PowerShell 5 joins ArgumentList with spaces. Quote all arguments, including
    # the absolute publish directory. Preserve the child process output verbatim.
    $quoted = foreach ($arg in $arguments) { '"' + $arg + '"' }
    $process = Start-Process -FilePath $exe -ArgumentList $quoted -WorkingDirectory (Get-Location).Path `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr -Wait -PassThru
    "exit=$($process.ExitCode)" | Add-Content -Encoding utf8 $log
    if ($process.ExitCode -ne 0) { throw "$name failed (exit $($process.ExitCode)); see $log" }
}
function Get-PublishedExe([string]$dir, [string]$name) {
    $path = Join-Path $dir ($name + '.exe')
    if (-not (Test-Path -LiteralPath $path)) { throw "Published executable missing: $path" }
    return $path
}
function Publish([string]$project, [string]$name, [string]$mode) {
    $dir = Join-Path $out ("publish\{0}-{1}" -f $name, $mode)
    $flags = @('-c','Release','-r','win-x64','--self-contained','true','-p:PublishTrimmed=true')
    if ($mode -eq 'aot') { $flags += '-p:PublishAot=true' }
    $flags += @('-o',$dir)
    Invoke-Logged "publish-$name-$mode" 'dotnet' (@('publish',$project) + $flags)
    $notices = @('Jaunt.LICENSE.txt','Jaunt.THIRD_PARTY_NOTICES.md','AwAUI.Canvas2D.LICENSE.txt','SimdCodecs.LICENSE.txt')
    if ($name -eq 'Shone.Html5View.Demo') { $notices += 'SharpH26X.LICENSE.txt' }
    foreach ($notice in $notices) {
        if (-not (Test-Path -LiteralPath (Join-Path $dir $notice) -PathType Leaf)) { throw "Missing $notice in $dir" }
    }
    # Only the Windows comparison hosts use WebView. The renderer and GPU probe remain independent.
    $comparisonHost = $mode -eq 'trim' -and $name -in @('Shone.Html5View.Demo','Shone.Html5.Checks')
    foreach ($dll in Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.dll') {
        if ($comparisonHost -and $dll.Name -in @('AwAUI.WebView.dll','AwAUI.WebView.Desktop.dll','AwAUI.WebView.Win32.dll')) { continue }
        if ($dll.Name -match '^(AwAUI\.WebView.*|AwAUI\.Canvas2D|Jaunt\.Jit|Jaunt\.Generators|Microsoft\.CodeAnalysis.*|SharpMP4)\.dll$' -or
            ($name -ne 'Shone.Html5View.Demo' -and $dll.Name -in @('SharpH26X.dll','SharpMP4Common.dll')) -or
            ($mode -eq 'aot' -and $dll.Name -match '^(coreclr|clrjit|hostfxr|hostpolicy|Shone\..*)\.dll$')) {
            throw "Unexpected runtime dependency $($dll.FullName)"
        }
    }
    return (Get-PublishedExe $dir $name)
}
function Run-Checks([string]$exe, [string]$tag) {
    foreach ($case in @(
        @('g3-all','--g3-all'), @('g2','--g2'), @('browser-shell','--browser-shell'),
        @('g4-table','--g4'), @('g4-grid','--g4-grid'), @('g4-flow','--g4-flow'), @('g4-nesting','--g4-nesting'),
        @('g4-runtime','--g4-runtime'), @('g4-pseudo','--g4-pseudo'), @('g3-lifetime','--g3-lifetime')
    )) { Invoke-Logged "$tag-$($case[0])" $exe @($case[1]) }
}

try {
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'dotnet --version failed' }
    $head = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Unable to read input Git HEAD' }
    $jaunt = Join-Path $root 'external\Jaunt.X'
    $dirty = (& git -C $jaunt status --porcelain)
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Jaunt.X must be present and clean before release validation' }
    $jauntHead = (& git -C $jaunt rev-parse HEAD).Trim()
    $expectedJaunt = '61d274150c98f27ff520033c2473bd24eff73bd5'
    $gitlink = (& git ls-tree HEAD external/Jaunt.X).Trim()
    if ($LASTEXITCODE -ne 0 -or $jauntHead -ne $expectedJaunt -or $gitlink -notmatch [regex]::Escape($expectedJaunt)) {
        throw "Jaunt.X must be clean at $expectedJaunt and match the committed gitlink; got $jauntHead / $gitlink"
    }

    $paths = @(& git ls-files -co --exclude-standard -- src tests tools samples props global.json Html5View.slnx Directory.Build.props)
    if ($LASTEXITCODE -ne 0 -or $paths.Count -eq 0) { throw 'Unable to enumerate allowed release inputs' }
    foreach ($relative in $paths) {
        if ([string]::IsNullOrWhiteSpace($relative)) { continue }
        $source = Join-Path $root $relative
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { continue }
        $dest = Join-Path $snapshot $relative
        New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
        Copy-Item -LiteralPath $source -Destination $dest
    }
    $jauntDir = Join-Path $snapshot 'external\Jaunt.X'
    New-Item -ItemType Directory -Force -Path $jauntDir | Out-Null
    $archive = Join-Path $out 'jaunt.tar'
    & git -C $jaunt archive --format=tar HEAD -o $archive
    if ($LASTEXITCODE -ne 0) { throw 'git archive of clean Jaunt.X failed' }
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $archive -C $jauntDir
    if ($LASTEXITCODE -ne 0) { throw 'tar extraction of Jaunt.X failed' }

    $manifest = Join-Path $out 'environment.txt'
    @(
        "utc=$([DateTime]::UtcNow.ToString('o'))", "host=$env:COMPUTERNAME", "os=$([System.Environment]::OSVersion.VersionString)",
        "dotnet=$sdk", "input.git.head=$head", "jaunt.head=$jauntHead", "jaunt.gitlink=$gitlink",
        'input.policy=git ls-files -co --exclude-standard (src tests tools samples props global.json Html5View.slnx Directory.Build.props) + fixed clean Jaunt git archive'
    ) | Set-Content -Encoding utf8 $manifest
    Get-ChildItem -LiteralPath $snapshot -File -Recurse | Sort-Object FullName | ForEach-Object {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash.ToLowerInvariant()
        "input.sha256 $hash $($_.FullName.Substring($snapshot.Length + 1))" | Add-Content -Encoding utf8 $manifest
    }

    Push-Location $snapshot
    try {
        Invoke-Logged 'restore-locked' 'dotnet' @('restore','Html5View.slnx','--locked-mode')
        # Inspect the inputs too: native linking may hide dependencies from the DLL scan.
        foreach ($project in @('src/Shone.Html5.Core','src/Shone.Html5View','tools/Shone.Html5.GpuProbe')) {
            $assets = Get-Content -LiteralPath "$project/obj/project.assets.json" -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($library in $assets.libraries.PSObject.Properties.Name) {
                if ($library -match '^(AwAUI\.WebView[^/]*|SharpH26X|SharpMP4Common|SharpMP4|Jaunt\.Jit)/') {
                    throw "Unexpected dependency $library in $project"
                }
            }
        }
        foreach ($tag in @('trim','aot')) {
            $demo = Publish 'samples/Shone.Html5View.Demo/Shone.Html5View.Demo.csproj' 'Shone.Html5View.Demo' $tag
            Invoke-Logged "$tag-demo-smoke" $demo @('--smoke')
            if ($Smoke) { continue }
            $checks = Publish 'tests/Shone.Html5.Checks/Shone.Html5.Checks.csproj' 'Shone.Html5.Checks' $tag
            Run-Checks $checks "$tag-checks"
            $gpu = Publish 'tools/Shone.Html5.GpuProbe/Shone.Html5.GpuProbe.csproj' 'Shone.Html5.GpuProbe' $tag
            foreach ($g4 in @('g4','g4-grid','g4-flow','g4-nesting')) {
                Invoke-Logged "$tag-gpu-$g4" $gpu @("--$g4")
            }
            foreach ($slice in @('tasks','semantics','responsive','box','flex','interaction','images','observers','canvas','demo')) {
                Invoke-Logged "$tag-gpu-g3-$slice" $gpu @("--g3-$slice")
            }
        }
    } finally { Pop-Location }

    Get-ChildItem -LiteralPath (Join-Path $out 'publish') -File -Recurse | Sort-Object FullName | ForEach-Object {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash.ToLowerInvariant()
        "publish.sha256 $hash $($_.FullName.Substring($out.Length + 1))" | Add-Content -Encoding utf8 $manifest
    }
    if ($Smoke) {
        'SMOKE ONLY: both published demo --smoke processes exited 0; this does not validate G3 release gates.' | Set-Content -Encoding utf8 (Join-Path $out 'STATUS.txt')
        Write-Host "SMOKE ONLY (exit 0): both demo publishes exited successfully. Results: $out"
        exit 0
    }
    @(
        'INCOMPLETE: build/publish and bounded correctness probes are not G3 release acceptance.',
        'External screen-present traces, full B1-B9 paired results, process memory and long-run data are still required by section 7.'
    ) | Set-Content -Encoding utf8 (Join-Path $out 'STATUS.txt')
    Write-Host "INCOMPLETE (expected exit 2): G3 release gates not evidenced. Results: $out"
    exit 2
} catch {
    $_ | Out-String | Add-Content -Encoding utf8 (Join-Path $out 'failure.log')
    [Console]::Error.WriteLine("G3 release validation failed/incomplete: $_. Results: $out")
    exit 1
}
