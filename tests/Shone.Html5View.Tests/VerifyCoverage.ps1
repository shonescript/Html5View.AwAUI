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
$executions = $results.Count
foreach ($row in $ledger) {
    $id = $row.Id
    if ($seen.ContainsKey($id)) { throw "Duplicate ledger entry $id" }
    $seen[$id] = $true
    if ($row.Status -eq 'Pending') { continue }
    if ($row.Status -notin 'Partial','Passed' -or !$row.Html5ViewTest -or !$row.Result) { throw "Missing evidence for $id" }
    $count = [int]$row.InlineDataCount + [int]$row.MemberDataCount
    if ($row.Kind -eq 'Theory' -and !$count) { throw "Missing theory data count for $id" }
    # A partial theory names the actual reference row that ran. Do not
    # infer the other engines from multiple invocations in the same realm.
    $indices = 1..([Math]::Max(1,$count))
    if ($row.Status -eq 'Partial' -and $count) {
        if ($row.Result -notmatch "^Release $([regex]::Escape($id))\[(\d+)\] ") {
            throw "Missing parameter index for partial theory $id"
        }
        $index = [int]$Matches[1]
        if ($index -lt 1 -or $index -gt $count) { throw "Invalid partial parameter index for $id" }
        $indices = @($index)
    }
    foreach ($i in $indices) {
        $key = if ($count) { "$id[$i]" } else { $id }
        if ($results[$key] -cne $row.Html5ViewTest) { throw "Missing or mismatched $key. Expected $($row.Html5ViewTest)" }
        $results.Remove($key)
    }
    if ($row.Status -eq 'Passed') { $passed++ }
}
if ($results.Count) { throw "Untracked cases: $($results.Keys -join ', ')" }
if ($ledger.Count -ne 660) { throw 'Reference inventory changed. Reconcile the baseline.' }
Write-Host "$executions numbered executions verified. $passed of $($ledger.Count) reference methods marked Passed."
if ($RequireComplete -and $passed -ne $ledger.Count) { throw 'Reference coverage incomplete.' }
