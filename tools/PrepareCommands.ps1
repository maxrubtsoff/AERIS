# The two data files and SHA256 values are pinned by the sherpa-onnx recipe:
# https://k2-fsa.github.io/sherpa/onnx/pretrained_models/offline-ctc/nemo/gigaam-v4.html
[CmdletBinding()]
param([string] $SourceDirectory)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Dev.ps1"
$dir = Join-Path $env:LOCALAPPDATA 'AERIS\tools\gigaam-v4'
[IO.Directory]::CreateDirectory($dir) | Out-Null
$source = 'https://huggingface.co/ai-babai/gigaam-v4-onnx/resolve/d39e2a200f596315acef7003d246b65a73e9a327/ctc-e2e'
$files = [ordered]@{
    'tokens.txt' = 'c6a37fab667d53c37e66835c90083808daa116c3993c5e93ce518b5a3896de6e'
    'model.int8.onnx' = '0f61ec8ca69517cb68e24531c5000053b80ab84cf7071cc294571edfae493462'
}
foreach ($name in $files.Keys) {
    $target = Join-Path $dir $name
    if (!(Test-Path -LiteralPath $target)) {
        $part = "$target.$([Guid]::NewGuid().ToString('N')).partial"
        try {
            if ($SourceDirectory) {
                Copy-Item -LiteralPath (Join-Path $SourceDirectory $name) -Destination $part
            } else {
                curl.exe --proto '=https' --proto-redir '=https' -fsSL --connect-timeout 15 --max-time 300 --retry 2 -o $part "$source/$name"
                if ($LASTEXITCODE) { throw "Download failed: $name" }
            }
            if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $files[$name]) { throw "Wrong hash: $name" }
            Move-Item -LiteralPath $part -Destination $target
        } finally {
            if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part }
        }
    }
    if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $files[$name]) { throw "Wrong hash: $name" }
    Write-Output "Verified $name"
}
