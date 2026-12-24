# Optional CPU sentence encoder for retrieval within one session.
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Dev.ps1"
$spec = Get-Content -Raw -LiteralPath "$PSScriptRoot\..\src\Aeris\Context\model.json" | ConvertFrom-Json -AsHashtable
$root = Join-Path $env:LOCALAPPDATA 'AERIS\tools\paraphrase-minilm'
$base = "https://huggingface.co/$($spec.repo)/resolve/$($spec.revision)"
[void](New-Item -ItemType Directory -Path $root -Force)
$files = $spec.files
foreach ($name in $files.Keys) {
    $file = Join-Path $root (Split-Path -Leaf $name)
    if (!(Test-Path -LiteralPath $file)) {
        $part = "$file.download"
        & curl.exe -fsSL --proto '=https' --proto-redir '=https' --retry 2 -C - --output $part "$base/$name"
        if ($LASTEXITCODE) {throw 'Semantic search download failed'}
        if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $files[$name]) {
            throw 'Unexpected search file checksum'
        }
        Move-Item -LiteralPath $part -Destination $file
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $files[$name]) {
        throw 'Different local file already present'
    }
    Write-Output "Verified $name"
}
if (!$env:AERIS_SPEECH_PYTHON) { throw 'Missing AERIS Python environment' }
& $env:AERIS_SPEECH_PYTHON -I -B -c 'import numpy, onnxruntime, tokenizers'
if ($LASTEXITCODE) {throw 'Search requires the CPU runtime and tokenizer from the speech environment'}
