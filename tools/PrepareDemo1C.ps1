# Creates only new synthetic data. Never consults the user's list of infobases.
[CmdletBinding()]
param([ValidatePattern('^8\.\d+\.\d+\.\d+$')][string] $Version = '8.3.26.1540')

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Dev.ps1"
$exe = Join-Path $env:ProgramFiles "1cv8\$Version\bin\1cv8.exe"
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Не найдена платформа $Version" }
$project = Split-Path $PSScriptRoot
$root = Join-Path $project ("artifacts\night\1c\stand-" + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) { throw 'Папка стенда уже существует' }
$source = Join-Path $root 'xml'
$database = Join-Path $root 'builder'
$inputFolder = Join-Path $root 'files'
foreach ($folder in 'files','training','neighbor','logs') {
    New-Item -ItemType Directory -Path (Join-Path $root $folder) | Out-Null
}
Copy-Item -LiteralPath (Join-Path $project 'tests\Fixtures\OneC') -Destination $source -Recurse
$config = Join-Path $source 'Configuration.xml'
$xml = [IO.File]::ReadAllText($config)
function Invoke-TrainingDesigner([string] $Step, [string[]] $Operations = @()) {
    $log = Join-Path $root "logs\$Step.log"
    $code = Join-Path $root "logs\$Step.code"
    $arguments = if ($Step -eq 'create') {
        @('CREATEINFOBASE', "File=$database;")
    } else {
        @('DESIGNER', '/F', $database) + $Operations
    }
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    $start.WindowStyle = 'Hidden'
    $start.WorkingDirectory = $root
    $start.CreateNoWindow = $true
    foreach ($arg in ($arguments + @('/DisableStartupDialogs', '/DisableStartupMessages', '/Out', $log, '/DumpResult', $code))) {
        $start.ArgumentList.Add($arg)
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (!$process.WaitForExit(90000)) {
            $process.Kill($true)
            throw "Истекло время подготовки $Step"
        }
        if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $code) -or
            (Get-Content -LiteralPath $code -First 1).Trim() -ne '0') {
            if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 8 | Write-Host }
            throw "Ошибка стенда $Step"
        }
        Write-Host "1С $Step выполнено"
    } finally { $process.Dispose() }
}

Invoke-TrainingDesigner create
foreach ($build in 1..3) {
    $template = $xml.Replace('<Version>1.0.0.1</Version>', "<Version>1.0.0.$build</Version>")
    [IO.File]::WriteAllText($config, $template, [Text.UTF8Encoding]::new($true))
    Invoke-TrainingDesigner "load$build" @('/LoadConfigFromFiles', $source, '/UpdateDBCfg')
    switch ($build) {
        1 {
            foreach ($folder in 'training','neighbor') {
                Copy-Item -LiteralPath (Join-Path $database '1Cv8.1CD') -Destination (Join-Path $root $folder)
            }
            $yesterday = Join-Path $inputFolder 'Вчера.dt'
            Invoke-TrainingDesigner yesterday @('/DumpIB', $yesterday)
            [IO.File]::SetLastWriteTime($yesterday, [DateTime]::Today.AddDays(-1).AddHours(12))
        }
        2 { Invoke-TrainingDesigner update @('/DumpCfg', (Join-Path $inputFolder 'Обновление.cf')) }
        3 { Invoke-TrainingDesigner today @('/DumpIB', (Join-Path $inputFolder 'Сегодня.dt')) }
    }
}
foreach ($artifact in 'training\1Cv8.1CD', 'neighbor\1Cv8.1CD', 'files\Обновление.cf', 'files\Вчера.dt', 'files\Сегодня.dt') {
    if ((Get-Item -LiteralPath (Join-Path $root $artifact)).Length -le 0) { throw "Пустой файл $artifact" }
}
[IO.File]::WriteAllText((Join-Path $root 'platform.txt'), $Version)
Write-Output $root
