# Run the assistant against the original external site in a new private session.
[CmdletBinding()]
param([switch]$Fetch, [switch]$NoRestore, [switch]$Play, [switch]$FromLink)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Dev.ps1"
Push-Location (Split-Path $PSScriptRoot)
try {
    $revision = '478b6ec346e3787f589e4af751378d06ded4cbbc'
    $expected = 'ABA89E4AA20419312F712D7F6D4D038F0E25096591120E2F483F7364108CED29'
    $sites = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath('artifacts\night\sites')).FullName
    $zip = Join-Path $sites "2048-$revision.zip"
    if (!(Test-Path -LiteralPath $zip -PathType Leaf)) {
        if (!$Fetch) { throw 'Site archive missing. Use -Fetch once to download the original from GitHub.' }
        $target = Join-Path $sites ("download-" + [Guid]::NewGuid().ToString('N') + '.zip')
        Invoke-WebRequest "https://codeload.github.com/gabrielecirulli/2048/zip/$revision" -OutFile $target
        if ((Get-FileHash -LiteralPath $target).Hash -ne $expected) { throw 'Unexpected site archive hash' }
        [IO.File]::Copy($target, $zip, $false)
    }
    if ((Get-FileHash -LiteralPath $zip).Hash -ne $expected) { throw 'Site archive changed' }
    $flags = @()
    if ($NoRestore) { $flags += '--no-restore' }
    dotnet build Aeris.slnx -c Release @flags
    if ($LASTEXITCODE) { throw 'Build failed' }
    $action = @('--web-observe')
    if ($Play -or $FromLink) { $action = @('--web-task') }
    if ($FromLink) { $action += '--from-link' }
    & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe @action
    if ($LASTEXITCODE) { throw 'Browser task failed' }
} finally { Pop-Location }
