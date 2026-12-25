param([switch]$RequireComplete)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$ledger = Import-Csv -Encoding UTF8 (Join-Path $root 'docs/Html5View测试逐项追踪.csv')
$branchAbandonments = Import-Csv -Encoding UTF8 (Join-Path $root 'docs/Html5View测试分支放弃.csv')

function ConvertTo-ParameterIndices {
    param([string]$Value, [string]$Context)
    if ([string]::IsNullOrWhiteSpace($Value)) { return @() }
    $parts = @($Value -split ';')
    $indices = @()
    foreach ($part in $parts) {
        if ($part -notmatch '^[1-9]\d*$') { throw "Invalid parameter index '$part' for $Context" }
        $indices += [int]$part
    }
    if (@($indices | Sort-Object -Unique).Count -ne $indices.Count) { throw "Duplicate parameter index for $Context" }
    return $indices
}

$branchesById = @{}
foreach ($branch in $branchAbandonments) {
    if (!$branch.Id -or !$branch.Parameters -or !$branch.Reason -or $branch.Reason -notmatch '(?i)wasm|webgl|intl') {
        throw 'Invalid unsupported-feature branch record.'
    }
    if ($branchesById.ContainsKey($branch.Id)) { throw "Duplicate branch abandonment for $($branch.Id)" }
    [void](ConvertTo-ParameterIndices $branch.Parameters "branch abandonment $($branch.Id)")
    $branchesById[$branch.Id] = $branch
}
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
$unreviewed = 0
$pending = 0
$abandoned = 0
$abandonedBranches = 0
$executions = $results.Count
foreach ($row in $ledger) {
    $id = $row.Id
    if ($seen.ContainsKey($id)) { throw "Duplicate ledger entry $id" }
    $seen[$id] = $true
    if ($row.Status -notin 'Pending','Passed','Abandoned') { throw "Invalid status for ${id}: $($row.Status)" }
    if ($row.Equivalence -notin 'General','JauntReplacement','WebViewReplacement','WasmUnsupported','WebGLUnsupported','IntlUnsupported') {
        throw "Invalid equivalence classification for ${id}: $($row.Equivalence)"
    }
    if (!$row.ReferenceBehavior -or !$row.AssertionMap -or !$row.Equivalence) { throw "Missing behavior mapping for $id" }
    $count = [int]$row.InlineDataCount + [int]$row.MemberDataCount
    if ($row.Kind -eq 'Theory' -and !$count) { throw "Missing theory data count for $id" }
    if ($branchesById.ContainsKey($id)) {
        $branch = $branchesById[$id]
        if ($row.Status -ne 'Pending') { throw "Branch abandonment must remain attached to a pending method for $id" }
        if ($row.Equivalence -in 'WasmUnsupported','WebGLUnsupported','IntlUnsupported') { throw "Mixed branch abandonment cannot mark the entire method unsupported for $id" }
        $abandonedIndices = @(ConvertTo-ParameterIndices $branch.Parameters "branch abandonment $id")
        if (!$count -or ($abandonedIndices | Where-Object { $_ -lt 1 -or $_ -gt $count })) { throw "Invalid abandoned parameter for $id" }
        $executedIndices = @(ConvertTo-ParameterIndices $row.ExecutedParameters "executed parameter mapping $id")
        if ($abandonedIndices | Where-Object { $_ -in $executedIndices }) { throw "Abandoned parameter was also executed for $id" }
        $abandonedBranches += $abandonedIndices.Count
    }
    if ($row.Status -eq 'Pending') {
        if (!$row.Gap) { throw "Pending item lacks a gap for $id" }
        if ($row.ExecutedParameters) {
            $indices = @(ConvertTo-ParameterIndices $row.ExecutedParameters "executed parameter mapping $id")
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
        $unsupportedPattern = switch ($row.Equivalence) {
            'WasmUnsupported' { '(?i)wasm|webassembly' }
            'WebGLUnsupported' { '(?i)webgl' }
            'IntlUnsupported' { '(?i)intl|ecma-?402|numberformat' }
        }
        $unsupportedEvidence = "$($row.ReferenceBehavior) $($row.Gap) $($row.AbandonReason)"
        if ($unsupportedEvidence -notmatch $unsupportedPattern) { throw "Abandoned item does not identify its unsupported capability for $id" }
        $abandoned++
        continue
    }
    $unreviewedMapping = $row.AssertionMap -match '^Unreviewed' -or $row.Gap -match 'not yet been manually audited'
    if (!$row.Result -or $row.AbandonReason -or $row.Gap -and !$unreviewedMapping) { throw "Passed item has incomplete behavior evidence for $id" }
    if ($unreviewedMapping) { $unreviewed++ }
    $indices = 1..([Math]::Max(1,$count))
    if ($row.ExecutedParameters) {
        $indices = @(ConvertTo-ParameterIndices $row.ExecutedParameters "executed parameter mapping $id")
        if ($indices | Where-Object { $_ -lt 1 -or $_ -gt [Math]::Max(1,$count) }) { throw "Invalid executed parameter index for $id" }
        if ($count -and $indices.Count -ne $count -and $row.Equivalence -ne 'JauntReplacement') {
            throw "Passed theory has incomplete parameter coverage for $id"
        }
        if ($row.Equivalence -eq 'JauntReplacement' -and !$indices.Count) { throw "Jaunt replacement lacks an executed branch for $id" }
    } elseif ($row.Equivalence -eq 'JauntReplacement' -and $count) {
        throw "Jaunt replacement lacks an executed parameter mapping for $id"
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
foreach ($id in $branchesById.Keys) {
    if (!$seen.ContainsKey($id)) { throw "Branch abandonment refers to unknown method $id" }
}
if ($results.Count) { throw "Untracked cases: $($results.Keys -join ', ')" }
if ($ledger.Count -ne 660) { throw 'Reference inventory changed. Reconcile the baseline.' }
Write-Host "$executions numbered executions verified. $passed Passed ($unreviewed mappings not yet audited); $pending Pending; $abandoned explicitly Abandoned; $abandonedBranches branches Abandoned."
if ($RequireComplete -and ($pending -ne 0 -or $unreviewed -ne 0)) { throw 'Reference coverage has Pending or unaudited Passed mappings.' }
