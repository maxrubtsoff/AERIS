# By default, exercise the published directory in a separate, isolated desktop process.
[CmdletBinding(DefaultParameterSetName = 'Verify')]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9._-]{0,60}$')] [string] $Name = 'AERIS',
    [Parameter(ParameterSetName = 'Verify')] [switch] $Speech,
    [Parameter(ParameterSetName = 'Package')] [switch] $PackageOnly
)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Dev.ps1"
Push-Location (Split-Path $PSScriptRoot)
try {
    $id = [Guid]::NewGuid().ToString('N').Substring(0, 10)
    $target = [IO.Path]::GetFullPath("artifacts\release\$Name")
    if (Test-Path -LiteralPath $target) { $target = "$target-$id" }
    $work = [IO.Path]::GetFullPath("artifacts\night\package-$id")
    $icon = & "$PSScriptRoot\NewIcon.ps1" -Directory $work
    if (!$PackageOnly) {
        & "$PSScriptRoot\Check.ps1"
        if ($LASTEXITCODE) { throw 'Preflight checks failed' }
    }
    # Keep RID-specific NuGet assets separate so ordinary offline builds still work after publishing.
    dotnet publish src\Aeris\Aeris.csproj -c Release -r win-x64 --self-contained true -o $target `
        --artifacts-path "$work\dotnet" "-p:AerisIcon=$icon" -p:DebugSymbols=false -p:DebugType=none
    if ($LASTEXITCODE) { throw 'Publish failed' }
    $exe = Join-Path $target 'Aeris.exe'
    $guide = Join-Path $target 'Первый запуск.txt'
    $plain = (Get-Content -LiteralPath 'docs/START.md' -Raw -Encoding utf8) -replace '(?m)^#{1,2} ', '' -replace '\*\*|`', ''
    Set-Content -LiteralPath $guide -Value $plain -NoNewline -Encoding utf8BOM
    if ((Get-Content -LiteralPath $guide -Raw -Encoding utf8) -cne $plain) {
        throw 'Startup guide mismatch'
    }
    # Keep the shortcut inside this installation only. No desktop or startup changes.
    $path = Join-Path $target 'Учебный режим.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $target
    $link.Arguments = '--practice'
    $link.Description = 'Знакомство с уведомлением без микрофона и облака'
    $link.Save()
    $saved = $shell.CreateShortcut($path)
    if ($saved.TargetPath -ne $exe -or $saved.Arguments -cne '--practice' -or $saved.WorkingDirectory -ne $target) {
        throw 'Invalid practice shortcut'
    }
    foreach ($item in 'Aeris.exe','Первый запуск.txt','Учебный режим.lnk','Aeris.dll','coreclr.dll','PresentationFramework.dll','Aeris.Cloud.dll',
        'Aeris.runtimeconfig.json','Aeris.deps.json','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll',
        'Aeris.Core.dll','WebView2Loader.dll','Speech\worker.py','Speech\engines.py','Speech\duplex.py',
        'Context\encode.py','Context\model.json') {
        if (!(Test-Path -LiteralPath (Join-Path $target $item) -PathType Leaf)) { throw "Missing $item" }
    }
    $runtime = (Get-Content -LiteralPath (Join-Path $target 'Aeris.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
    if ($runtime.framework -or $runtime.frameworks -or
        $runtime.includedFrameworks.name -notcontains 'Microsoft.NETCore.App' -or
        $runtime.includedFrameworks.name -notcontains 'Microsoft.WindowsDesktop.App') {
        throw 'AERIS requires a self-contained desktop runtime'
    }
    $files = Get-ChildItem -LiteralPath $target -Recurse -File
    $blocked = $files | Where-Object {
        $_.Extension -in '.dpapi','.voice','.wav','.aerclip','.sqlite','.pt','.onnx','.pdb','.log','.pyc' -or
        $_.Name -match '^(Aeris\.(Probes|Tests|WindowsTests)|Invoices|settings\.json)'
    }
    if ($blocked) { throw 'Unexpected content in package' }
    if (!$PackageOnly) {
        & "$PSScriptRoot\..\tests\CheckProduct.ps1" -Directory $target
        & .\artifacts\dotnet\bin\Aeris.WindowsTests\release\Aeris.WindowsTests.exe --published $exe
        if ($LASTEXITCODE) { throw 'Packaged application test failed' }
    }
    if ($Speech) {
        & "$env:LOCALAPPDATA\AERIS\tools\speech\Scripts\python.exe" -I -B -u tests\speech\distribution.py $target
        if ($LASTEXITCODE) { throw 'Local speech check from package failed' }
    }
    $sum = ($files | Measure-Object Length -Sum).Sum
    Write-Host ("AERIS win-x64 · {0} files · {1:N1} MiB" -f $files.Count, ($sum / 1MB))
    Write-Host "EXE SHA256 $((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash)"
    Write-Host $exe
} finally { Pop-Location }
