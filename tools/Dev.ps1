# Dot-source in PowerShell. This only changes the current process.
[CmdletBinding()]
param([switch] $RustGnu)

& {
    $tools = Join-Path $env:LOCALAPPDATA "AERIS\tools"
    $sdk = Join-Path $tools "dotnet"
    $cargo = Join-Path $env:USERPROFILE ".cargo\bin"
    $speech = Join-Path $tools "speech\Scripts\python.exe"
    $gnu = Join-Path $tools "rust\bin"

    if (Test-Path -LiteralPath "$sdk\dotnet.exe") {
        $env:DOTNET_ROOT = $sdk
        if (($env:Path -split ";")[0] -ne $sdk) {
            $env:Path = "$sdk;$env:Path"
        }
    }
    if ((Test-Path -LiteralPath "$cargo\cargo.exe") -and ($env:Path -split ";") -notcontains $cargo) {
        $env:Path = "$env:Path;$cargo"
    }
    if (Test-Path -LiteralPath $speech) {
        $env:AERIS_SPEECH_PYTHON = $speech
    }
    if ($RustGnu) {
        if (!(Test-Path -LiteralPath "$gnu\rustc.exe")) { throw "Missing $gnu\rustc.exe" }
        $env:RUSTC = "$gnu\rustc.exe"
        $env:RUSTDOC = "$gnu\rustdoc.exe"
    }
}
