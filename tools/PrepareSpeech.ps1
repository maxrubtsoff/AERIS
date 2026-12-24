# Add the offline, local speaker identification component to the AERIS Python environment.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Dev.ps1"
if (!$env:AERIS_SPEECH_PYTHON) { throw 'Missing AERIS speech environment' }
$dir = Join-Path $env:LOCALAPPDATA 'AERIS\tools\speaker'
New-Item $dir -ItemType Directory -Force | Out-Null
$model = 'wespeaker_en_voxceleb_resnet34_LM.onnx'
$path = Join-Path $dir $model
$sha = 'ce2c5db3fb2c438f1d58de35577c951bc27ea0d41ef74968de4a480a1a59e39b'
if (!(Test-Path -LiteralPath $path)) {
    Invoke-WebRequest -Uri "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/$model" -OutFile "$path.partial" -TimeoutSec 180
    if ((Get-FileHash "$path.partial").Hash -ne $sha) { throw 'Model hash mismatch' }
    Move-Item -LiteralPath "$path.partial" -Destination $path
}
if ((Get-FileHash $path).Hash -ne $sha) { throw 'Model hash mismatch' }
uv pip install --python $env:AERIS_SPEECH_PYTHON --index-url https://pypi.org/simple --only-binary=:all: sherpa-onnx==2.0.4
if ($LASTEXITCODE) { throw 'Speaker recognition setup failed' }
