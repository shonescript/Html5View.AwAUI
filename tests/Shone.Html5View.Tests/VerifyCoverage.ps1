param([switch]$RequireComplete)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$ledger = Import-Csv -Encoding UTF8 (Join-Path $root 'docs/Html5View测试逐项追踪.csv')
$results = @{}
$directory = New-Item -Force -ItemType Directory -Path (Join-Path $root 'artifacts/compatibility')
$failed = $false
foreach ($suite in 'Shone.Html5View.Tests', 'Shone.Html5View.AwAUI.Tests') {
    $project = Join-Path $root "tests/$suite"
    $log = Join-Path $directory.FullName "$suite.log"
    & dotnet run -c Release --no-build --project $project 2>&1 | Tee-Object -FilePath $log | ForEach-Object {
        $line = $_.ToString()
        Write-Host $line
        if ($line -match '^PASS ([AH]-\d{4}(?:\[\d+\])?) (?:\(\) => )?(\w+)') {
            $key = $Matches[1]
            if ($results.ContainsKey($key)) { throw "Duplicate case $key" }
            $results[$key] = "$suite.Program." + $Matches[2]
        }
    }
    if ($LASTEXITCODE) { $failed = $true }
}
if ($failed) { throw 'Compatibility suite failed. See artifacts/compatibility.' }
$seen = @{}
$passed = 0
$pending = 0
$abandoned = 0
$executions = $results.Count
foreach ($row in $ledger) {
    $id = $row.Id
    if ($seen.ContainsKey($id)) { throw "Duplicate ledger entry $id" }
    $seen[$id] = $true
    if ($row.Status -notin 'Pending','Passed','Abandoned') { throw "Invalid status for ${id}: $($row.Status)" }
    if (!$row.ReferenceBehavior -or !$row.AssertionMap -or !$row.Equivalence) { throw "Missing behavior mapping for $id" }
    $count = [int]$row.InlineDataCount + [int]$row.MemberDataCount
    if ($row.Kind -eq 'Theory' -and !$count) { throw "Missing theory data count for $id" }
    if ($row.Status -eq 'Pending') {
        if (!$row.Gap) { throw "Pending item lacks a gap for $id" }
        if ($row.ExecutedParameters) {
            $indices = @($row.ExecutedParameters -split ';' | ForEach-Object { [int]$_ } | Sort-Object -Unique)
            if ($indices | Where-Object { $_ -lt 1 -or $_ -gt [Math]::Max(1,$count) }) { throw "Invalid recorded parameter index for $id" }
            foreach ($i in $indices) {
                $key = if ($count) { "$id[$i]" } else { $id }
                $actualKey = $key
                if (!$results.ContainsKey($actualKey) -and $count -and $i -eq 1 -and $results.ContainsKey($id)) { $actualKey = $id }
                $expectedTests = $row.Html5ViewTest -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ }
                if ($results[$actualKey] -notin $expectedTests) { throw "Missing or mismatched executed case $key. Expected $($row.Html5ViewTest)" }
                $results.Remove($actualKey)
            }
        }
        $pending++
        continue
    }
    if ($row.Status -eq 'Abandoned') {
        if ($row.Equivalence -notin 'WasmUnsupported','WebGLUnsupported','IntlUnsupported' -or !$row.AbandonReason) { throw "Abandonment is not an allowed unsupported capability for $id" }
        if ($row.ReferenceBehavior -notmatch '(?i)wasm|webgl|intl' -and $row.Gap -notmatch '(?i)wasm|webgl|intl') { throw "Abandoned item does not identify wasm, WebGL or Intl for $id" }
        $abandoned++
        continue
    }
    if ($row.AssertionMap -match '^Unreviewed' -or !$row.Result -or $row.Gap -or $row.AbandonReason) { throw "Passed item lacks audited behavior evidence for $id" }
    $indices = 1..([Math]::Max(1,$count))
    if ($row.ExecutedParameters) {
        $indices = @($row.ExecutedParameters -split ';' | ForEach-Object { [int]$_ } | Sort-Object -Unique)
        if ($indices | Where-Object { $_ -lt 1 -or $_ -gt [Math]::Max(1,$count) }) { throw "Invalid executed parameter index for $id" }
        if ($count -and $indices.Count -ne $count) { throw "Passed theory has incomplete parameter coverage for $id" }
    }
    foreach ($i in $indices) {
        $key = if ($count) { "$id[$i]" } else { $id }
        $actualKey = $key
        if (!$results.ContainsKey($actualKey) -and $count -and $i -eq 1 -and $results.ContainsKey($id)) { $actualKey = $id }
        $expectedTests = $row.Html5ViewTest -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ }
        if ($results[$actualKey] -notin $expectedTests) { throw "Missing or mismatched $key. Expected $($row.Html5ViewTest)" }
        $results.Remove($actualKey)
    }
    $passed++
}
if ($results.Count) { throw "Untracked cases: $($results.Keys -join ', ')" }
if ($ledger.Count -ne 660) { throw 'Reference inventory changed. Reconcile the baseline.' }
Write-Host "$executions numbered executions verified. $passed audited behavior mappings Passed; $pending Pending; $abandoned explicitly Abandoned."
if ($RequireComplete -and $pending -ne 0) { throw 'Reference coverage has Pending items.' }
