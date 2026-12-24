# Optional local test weights for tests/LocalAgent.py. Never used by the desktop application.
$ErrorActionPreference = 'Stop'
$root = if ($env:AERIS_ASSETS) { $env:AERIS_ASSETS } else { (Join-Path $env:LOCALAPPDATA 'AERIS\assets') }
[void](New-Item -ItemType Directory -Path $root -Force)
$name = 'Qwen3.5-4B-Q4_K_M.gguf'
$file = Join-Path $root "4-$name"
$hash = '00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4'
if (!(Test-Path -LiteralPath $file)) {
    $part = "$file.download"
    $url = "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/e87f176479d0855a907a41277aca2f8ee7a09523/$name"
    & curl.exe -fsSL --proto '=https' --proto-redir '=https' --retry 2 -C - --output $part $url
    if ($LASTEXITCODE) {throw 'Local test model download failed'}
    if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $hash) {throw 'Unexpected local model checksum'}
    Move-Item -LiteralPath $part -Destination $file
} elseif ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) {
    throw 'Different local file already present'
}
Write-Output 'Local test weights verified'
