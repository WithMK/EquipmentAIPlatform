# Windows x64 bundle only. Use synthetic inputs in an isolated directory.
param([switch]$Week)
$ErrorActionPreference = 'Stop'
$demo = Join-Path $env:LOCALAPPDATA ('EquipmentAIPlatform-Demo-' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $PSScriptRoot 'demo-hub\sample'
$meta = Get-Content (Join-Path $source 'snapshot.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($meta.synthetic -ne $true) { throw 'Expected synthetic inputs' }
$culture = [Globalization.CultureInfo]::InvariantCulture
$first = [datetime]::new(2026, 5, 12)
$count = 1
if ($Week) {
    $first = [datetime]::UtcNow.AddHours(9).Date.AddDays(-7)
    $count = 7
}
$start = $first.ToString('yyyyMMdd', $culture)
$end = $first.AddDays($count - 1).ToString('yyyyMMdd', $culture)
$pcs = foreach ($file in $meta.files) {
    $pc = Join-Path $demo $file.pc
    $sample = [System.IO.File]::ReadAllText((Join-Path $source ($file.file_id + '.log')))
    for ($i = 0; $i -lt $count; $i++) {
        $date = $first.AddDays($i)
        $day = Join-Path $pc ($date.ToString('yyyyMMdd', $culture))
        $hour = Join-Path $day 'H-08'
        New-Item -ItemType Directory -Path $hour -Force | Out-Null
        $content = $sample.Replace('2026-05-12', $date.ToString('yyyy-MM-dd', $culture))
        if ($Week -and $i -eq 6) { $content = $content.Replace('08:02:01.', '08:02:05.') }
        [System.IO.File]::WriteAllText((Join-Path $hour 'station.log'), $content)
        Set-Content (Join-Path $day 'closed.json') '{"revision":1,"files":1}' -Encoding ASCII
    }
    @{ id = $file.pc; root = $pc }
}
$machine = @{
    id = $meta.machine; enabled = $true; synthetic = $true; pcs = @($pcs)
    deployment = $meta.deployment; alarm_type = $meta.alarm_type
    alarm_status = $meta.alarm_status; execution_rule = $meta.execution_rule
}
$store = Join-Path $demo 'store'
$config = Join-Path $demo 'demo.json'
$json = @{storage = $store; first_day = $start; machines = @($machine)} | ConvertTo-Json -Depth 8
[System.IO.File]::WriteAllText($config, $json)
& (Join-Path $PSScriptRoot 'collector\DatasetHub.exe') $config --range $start $end
if ($LASTEXITCODE -ne 0) { throw 'Collection failed' }
$env:Platform__HubRoot = Join-Path $store 'exports'
$env:Platform__HubMachines__0 = $meta.machine
$env:Platform__DataDir = Join-Path $demo 'state'
$env:Platform__RecoveryDriver = 'off'
$exe = Join-Path $PSScriptRoot 'Platform.exe'
Write-Host "Demo directory $demo"
Write-Host 'Open http://127.0.0.1:8780/ai/ and sign in with this analyst key'
& $exe --issue analyst
if ($LASTEXITCODE -ne 0) { throw 'Key creation failed' }
& $exe
