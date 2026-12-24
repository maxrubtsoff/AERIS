# Device tests use the speakers and microphone only when explicitly selected. No paid API.
[CmdletBinding()]
param([switch] $Windows, [switch] $Devices, [switch] $Speech, [switch] $Designer, [switch] $NoRestore)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Dev.ps1"
Push-Location (Split-Path $PSScriptRoot)
try {
    $flags = @()
    if ($NoRestore) { $flags += '--no-restore' }
    dotnet build Aeris.slnx -c Release @flags
    if ($LASTEXITCODE) { throw 'Build failed' }
    & "$PSScriptRoot\..\tests\CheckProduct.ps1" -Directory .\artifacts\dotnet\bin\Aeris\release
    dotnet test tests/Aeris.Tests -c Release --no-build --results-directory artifacts/night/tests
    if ($LASTEXITCODE) { throw 'Unit tests failed' }
    & .\artifacts\dotnet\bin\Aeris.Probes\release\Aeris.Probes.exe
    if ($LASTEXITCODE) { throw 'Local budget simulation failed' }
    if ($env:OS -eq 'Windows_NT') {
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --native-context
        if ($LASTEXITCODE) { throw 'Native agent context tests failed' }
    }
    if ($Windows) {
        # Use the apphost for the PerMonitorV2 manifest on mixed-DPI desktops.
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe
        if ($LASTEXITCODE) { throw 'Windows tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --windows-only
        if ($LASTEXITCODE) { throw 'Window placement tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --choose-window
        if ($LASTEXITCODE) { throw 'Window instance selection failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --clarify
        if ($LASTEXITCODE) { throw 'Clarification tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --illustrations
        if ($LASTEXITCODE) { throw 'Local illustration tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --sources
        if ($LASTEXITCODE) { throw 'Read-only source comparison failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --widgets-only
        if ($LASTEXITCODE) { throw 'Window control tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --mouse-only
        if ($LASTEXITCODE) { throw 'Named mouse operations failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --fragments-only
        if ($LASTEXITCODE) { throw 'Selected text tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --range-only
        if ($LASTEXITCODE) { throw 'Caret and text selection failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --clipboard-blocks
        if ($LASTEXITCODE) { throw 'Isolated clipboard memory tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --clipboard-only
        if ($LASTEXITCODE) { throw 'Clipboard editing tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --languages-only
        if ($LASTEXITCODE) { throw 'Input language tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --system-only
        if ($LASTEXITCODE) { throw 'Read-only device detection and isolated controls failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --page-speed
        if ($LASTEXITCODE) { throw 'List navigation tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --scroll-areas
        if ($LASTEXITCODE) { throw 'Scroll region selection or movement failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --settings-only
        if ($LASTEXITCODE) { throw 'Preferences tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --file-tools
        if ($LASTEXITCODE) { throw 'External file tool tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --folders
        if ($LASTEXITCODE) { throw 'Registered folder tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --tab-boundary
        if ($LASTEXITCODE) { throw 'Browser page boundary failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --tabs-only
        if ($LASTEXITCODE) { throw 'Browser tab selection failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --browser-only
        if ($LASTEXITCODE) { throw 'Isolated WebView2 tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --web-layout
        if ($LASTEXITCODE) { throw 'Protected page layout tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --web-keys
        if ($LASTEXITCODE) { throw 'Page navigation tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --web-visit
        if ($LASTEXITCODE) { throw 'Requested link tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --verify-focus
        if ($LASTEXITCODE) { throw 'UI result verification tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --reordered-cells
        if ($LASTEXITCODE) { throw 'Cell reordering tests failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --recovery
        if ($LASTEXITCODE) { throw 'Plan recovery failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --dialogs
        if ($LASTEXITCODE) { throw 'Modal window transitions failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --watch-only
        if ($LASTEXITCODE) { throw 'Local observation failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --long-operation
        if ($LASTEXITCODE) { throw 'Delayed result failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --partial-input
        if ($LASTEXITCODE) { throw 'Partial input failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --side-questions
        if ($LASTEXITCODE) { throw 'Interrupted task and parallel question failed' }
    }
    if ($Designer) {
        $training = & "$PSScriptRoot\PrepareDemo1C.ps1"
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --one-c $training
        if ($LASTEXITCODE) { throw 'Isolated 1C Designer verification failed' }
        if ($Speech) {
            $training = & "$PSScriptRoot\PrepareDemo1C.ps1"
            & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --spoken-one-c $training
            if ($LASTEXITCODE) { throw 'Offline speech and isolated 1C Designer failed' }
        }
    }
    if ($Speech -or $Devices) {
        $env:PYTHONUTF8 = '1'
        $env:HF_HUB_OFFLINE = '1'
        & $env:AERIS_SPEECH_PYTHON -B -u tests/test_measure_speech.py
        if ($LASTEXITCODE) { throw 'Speech measurements failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/test_local_agent.py
        if ($LASTEXITCODE) { throw 'Local agent test pipe failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/LocalAgentFailure.py
        if ($LASTEXITCODE) { throw 'Local agent shutdown failed' }
        if (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'AERIS\tools\paraphrase-minilm')) {
            & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/retrieval.py
            if ($LASTEXITCODE) { throw 'Sentence retrieval failed' }
            if ($Windows) {
                & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --session-index
                if ($LASTEXITCODE) { throw 'Local context retrieval failed' }
            }
        } else { Write-Output 'Optional context search not installed, skipped' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/replay.py
        if ($LASTEXITCODE) { throw 'Synthetic echo failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/session.py
        if ($LASTEXITCODE) { throw 'Speech reset failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/warm.py
        if ($LASTEXITCODE) { throw 'Speech warmup failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/turns.py
        if ($LASTEXITCODE) { throw 'Overlapping speech turns failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/offsets.py
        if ($LASTEXITCODE) { throw 'Local word times failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/emergency.py
        if ($LASTEXITCODE) { throw 'Emergency recognition failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/interruption.py
        if ($LASTEXITCODE) { throw 'Simultaneous speech failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/offline.py
        if ($LASTEXITCODE) { throw 'Offline speech failed' }
        if ($Windows) {
            & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --speech-failures
            if ($LASTEXITCODE) { throw 'Private speech process recovery failed' }
            & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --dialogue
            if ($LASTEXITCODE) { throw 'Digital voice-to-desktop failed' }
            & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --spoken-work
            if ($LASTEXITCODE) { throw 'Spoken work scenarios failed' }
            & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --spoken-input
            if ($LASTEXITCODE) { throw 'Spoken browser or gesture test failed' }
            foreach ($voice in 'aidar', 'kseniya') {
                & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --spoken-names $voice
                if ($LASTEXITCODE) { throw "Spoken application name test failed for $voice" }
            }
        }
    }
    if ($Devices) {
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --audio-taps
        if ($LASTEXITCODE) { throw 'Isolated WASAPI tracks failed' }
        & $env:AERIS_SPEECH_PYTHON -B -u tests/speech/acoustic.py --devices
        if ($LASTEXITCODE) { throw 'Acoustic probe failed' }
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --devices
        if ($LASTEXITCODE) { throw 'Voice-to-desktop failed' }
    }
} finally { Pop-Location }
