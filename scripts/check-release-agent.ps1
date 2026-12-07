# W35-S18-AC7 (ADR-0076 decision 7): the packaged agent itself, run as the program a family runs, refuses a plain address and a trust
# anchor; not only the configuration that built it. The package is a Release build (package.ps1), so this is what would ship.
#
# A Release agent reads its launch configuration from the user's own folder (%LOCALAPPDATA%\Toesig\launch.json) and nowhere else, so
# this writes that file; and the positive control runs a real Release agent, which also registers its browser bridge for this user and
# writes in that folder. So it runs only on a computer that is thrown away after the run (CI sets CI=true) or when told it may with
# -ThrowawayMachine, it refuses wherever the agent's folder already exists (a CI runner never has one), and it takes away everything the
# runs made, the bridge's registrations and the folder, whether it passes or not.
#
# First the positive control: a configuration a Release agent can use is taken, which the agent says by going on to its link and saying
# it is not enrolled (it connects to nothing); a check that refused everything would fail here. Then each refusal, by its own reason in
# the agent's log, with the agent's own code for no usable configuration (77), from a Release build's start.
#
#   check-release-agent.ps1 -Package <folder holding Toesig.Agent.exe> [-ThrowawayMachine]
param(
    [Parameter(Mandatory = $true)][string]$Package,
    [switch]$ThrowawayMachine
)
$ErrorActionPreference = 'Stop'

# CI here means GitHub's own runner, which sets both: CI=true alone, which a developer might have exported, is not enough. One line, so
# the workflow's test (WorkflowTests) holds the condition and its refusal together.
if (-not $ThrowawayMachine -and ($env:CI -ne 'true' -or $env:GITHUB_ACTIONS -ne 'true')) { throw "this check runs a real Release agent and writes its own launch configuration, so it runs only on GitHub's runner or with -ThrowawayMachine" }

$agent = Join-Path ([System.IO.Path]::GetFullPath($Package)) 'Toesig.Agent.exe'
if (-not (Test-Path -LiteralPath $agent -PathType Leaf)) { throw "no Toesig.Agent.exe in $Package" }
$folder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Toesig'
$configuration = Join-Path $folder 'launch.json'
$log = Join-Path $folder 'agent.log'
if (Test-Path -LiteralPath $folder) { throw "the agent's folder already exists ($folder): this check runs only where the agent has never run" }
$null = New-Item -ItemType Directory -Force -Path $folder
# What the positive control's agent registers for this user's browsers (W35-S14), taken away at the end.
$bridges = @('Software\Google\Chrome\NativeMessagingHosts\com.toesig.bridge', 'Software\Microsoft\Edge\NativeMessagingHosts\com.toesig.bridge',
    'Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.toesig.bridge', 'Software\Mozilla\NativeMessagingHosts\com.toesig.bridge')
$registeredBefore = @($bridges | Where-Object { Test-Path -LiteralPath "HKCU:\$_" })
# A registration left by an agent once installed and since removed would be overwritten by the positive control and not put back: such a
# machine is not one the agent has never run on.
if ($registeredBefore.Count -gt 0) { Remove-Item -LiteralPath $folder -Recurse -Force; throw "the browser bridge is already registered for this user ($($registeredBefore -join ', ')): this check runs only where the agent has never run" }

$failures = 0
function Pass([string]$what) { [Console]::Out.WriteLine("  ok    $what") }
function Fail([string]$what) { [Console]::Out.WriteLine("  FAIL  $what"); $script:failures++ }

# The reserved host the public tree allows, and a pin in its one spelling: base64 of 32 bytes.
$pin = [Convert]::ToBase64String([byte[]]::new(32))
$tenant = [Guid]::NewGuid().ToString('D')
$endpoint = 'api.example.invalid:8443'
function Write-LaunchFile([string]$server, [string]$relay, [string]$anchor) {
    $record = [ordered]@{ version = 1; server = $server; relay = $relay; tenant = $tenant; pins = @($pin) }
    if ($anchor) { $record.trustAnchor = $anchor }
    [System.IO.File]::WriteAllText($configuration, ($record | ConvertTo-Json -Compress), [System.Text.UTF8Encoding]::new($false))
}
function Start-Agent() {
    if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }
    return Start-Process -FilePath $agent -PassThru
}
# Read while the agent may still be writing it: shared, so the agent's open handle never makes the read fail.
function Read-AgentLog() {
    if (-not (Test-Path -LiteralPath $log)) { return '' }
    $stream = [System.IO.File]::Open($log, 'Open', 'Read', 'ReadWrite, Delete')
    try { return (New-Object System.IO.StreamReader($stream)).ReadToEnd() } finally { $stream.Dispose() }
}
# Whether the agent's first line, which says what was started, says a Release build: a development build says so there (ADR-0076
# decision 3). Only that line, since a refusal may itself name a development build ("only a development build may trust ...").
function Test-ReleaseStart([string]$text) {
    $start = ($text -split "`n" | Where-Object { $_ -match 'started, version ' } | Select-Object -First 1)
    return [bool]$start -and $start -notmatch 'development build'
}

try {
    [Console]::Out.WriteLine("== the positive control: a configuration a Release agent can use is taken")
    Write-LaunchFile ('https' + '://' + $endpoint) ('wss' + '://' + $endpoint + '/ws') $null
    $process = Start-Agent
    $taken = $false
    for ($i = 0; $i -lt 40 -and -not $process.HasExited; $i++) {
        if ((Read-AgentLog).Contains('no connection to the relay: this computer is not enrolled')) { $taken = $true; break }
        Start-Sleep -Milliseconds 500
    }
    $text = Read-AgentLog
    if ($taken) { Pass "the agent took the configuration and went on to its link, which says this computer is not enrolled" } else { Fail "the agent never went on past a usable configuration (exited: $($process.HasExited)): $text" }
    if (Test-ReleaseStart $text) { Pass "its log says it started, as a Release build" } else { Fail "its log does not show a Release build starting: $text" }
    if ($text -notmatch 'no usable launch configuration') { Pass "and it found nothing wrong with the configuration" } else { Fail "a usable configuration was refused: $text" }
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit(10000) | Out-Null }

    $cases = @(
        @{ What = 'a plain server address'; Server = 'http' + '://' + $endpoint; Relay = 'wss' + '://' + $endpoint + '/ws'; Anchor = $null; Reason = 'the server must use https://' },
        @{ What = 'a plain relay address'; Server = 'https' + '://' + $endpoint; Relay = 'ws' + '://' + $endpoint + '/ws'; Anchor = $null; Reason = 'the relay must use wss://' },
        @{ What = 'a trust anchor'; Server = 'https' + '://' + $endpoint; Relay = 'wss' + '://' + $endpoint + '/ws'; Anchor = 'C:\toesig-check\anchor.crt'; Reason = 'a release build accepts no trust anchor' }
    )
    foreach ($case in $cases) {
        [Console]::Out.WriteLine("== $($case.What) is refused by the packaged agent")
        Write-LaunchFile $case.Server $case.Relay $case.Anchor
        $process = Start-Agent
        if (-not $process.WaitForExit(30000)) {
            Stop-Process -Id $process.Id -Force
            Fail "$($case.What): the agent ran on, taking it"
            continue
        }
        $text = Read-AgentLog
        if ($process.ExitCode -eq 77) { Pass "it stops with its code for no usable configuration (77)" } else { Fail "it stopped with code $($process.ExitCode), not 77: $text" }
        if ($text.Contains('no usable launch configuration') -and $text.Contains($case.Reason)) { Pass "its log gives the reason: $($case.Reason)" } else { Fail "its log does not give the reason '$($case.Reason)': $text" }
        if (Test-ReleaseStart $text) { Pass "and it started as a Release build" } else { Fail "the packaged agent did not start as a Release build: $text" }
    }
}
finally {
    Get-CimInstance Win32_Process -Filter "Name = 'Toesig.Agent.exe'" | Where-Object { $_.ExecutablePath -eq $agent } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 500
    foreach ($bridge in $bridges) {
        if ($registeredBefore -notcontains $bridge -and (Test-Path -LiteralPath "HKCU:\$bridge")) { Remove-Item -LiteralPath "HKCU:\$bridge" -Recurse -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
}

$left = @($bridges | Where-Object { $registeredBefore -notcontains $_ -and (Test-Path -LiteralPath "HKCU:\$_") })
if ($left.Count -gt 0 -or (Test-Path -LiteralPath $folder)) { Fail "the runs left something behind: $($left -join ', ') $(if (Test-Path -LiteralPath $folder) { $folder })" }
if ($failures -gt 0) { [Console]::Out.WriteLine("check-release-agent: $failures failure(s)"); exit 1 }
[Console]::Out.WriteLine("check-release-agent: passed")
