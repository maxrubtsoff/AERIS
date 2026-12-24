# Regression checks belong with acceptance fixtures. Shipping code does not know these names.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$rules = [ordered]@{
    'special application' = '(?i:битрикс|bitrix|1с(?=\W|$)|один эс|1cv8|1cd\b|Aeris\.OneC|DesignerRequest|DesignerProgress|LoadCfg|RestoreIB|DumpConfigToFiles|UpdateDBCfg|\bмакс\b|["«]max["»]|www\.bing\.com)|\bMAX\b'
    'browser list' = '(?i:\b(?:msedge|firefox|chrome|vivaldi|opera|brave|хром|хрон|яндекс|yandex)\b)'
    'application examples' = '(?i:\b(?:notepad|excel|winword|mspaint|outlook|telegram|whatsapp|блокнот|эксель|ворд)\b)'
    'spoken trial' = '(?i:чуть (?:по)?ниже|сделай окно со счетами|дай максимум места|пусть рукопись|выключить blue+t+o+th|освободи полосу|прибавить громкость|перетащи вс[её] окно|голубой карточке)'
    'acceptance fixture' = '(?i:WorkFile\.(?:exe|dll)|Invoices\.exe|SENTINEL|SPLITLOCK|учебную базу|поиграй в 2048|реши 2048|tile-position-|game-container|["«]2048["»])'
}
function Test-AerisText([string]$Text, [string]$Origin) {
    foreach ($pair in $rules.GetEnumerator()) {
        if ($Text -cmatch $pair.Value) { throw "Product boundary: $($pair.Key) in $Origin ($($Matches[0]))" }
    }
}

# Exercise both the positives and commonplace programming words on every invocation.
foreach ($example in 'Открой 1С', 'Bitrix24', 'В MAX', '1cv8.exe', 'SPLITLOCK', '"chrome"', 'Гугл Хром', 'Хрон', 'Открой Яндекс Почту', 'yandex.ru', 'tile-position-3',
    'Например notepad.', 'EXCEL.EXE', 'Сдвинь чуть пониже', 'выключить bluettooth', 'Перетащи всё окно') {
    $caught = $false
    try { Test-AerisText $example 'self-test' }
    catch { if ($_.Exception.Message -notlike 'Product boundary:*') { throw }; $caught = $true }
    if (!$caught) { throw 'Broken application-name regression test' }
}
Test-AerisText 'Math.Max(x, y); np.argmax(z); n += 2048 * frames' 'self-test'

$sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -File -Recurse |
    Where-Object { $_.Extension -in '.cs','.xaml','.csproj','.py','.manifest','.js','.json','.html','.txt','.resx' })
if (!$sources.Count) { throw 'Missing sources' }
foreach ($item in $sources) {
    Test-AerisText $item.Name 'source file name'
    Test-AerisText ([IO.File]::ReadAllText($item.FullName)) $item.Name
}
$files = @(Get-ChildItem -LiteralPath $Directory -File -Recurse)
if ($files.Name -match '^(WorkFile|Invoices|Aeris\.(Probes|Tests|WindowsTests))\.') { throw 'Test-only binary in product' }
$code = @($files | Where-Object { $_.Name -match '^Aeris(\.Core|\.Cloud)?\.(dll|exe|deps\.json)$' -or
    $_.Extension -in '.py','.js','.html','.xaml','.resx' -or $_.Name -eq 'Первый запуск.txt' })
foreach ($required in 'Aeris.exe','Aeris.dll','Aeris.Core.dll','Aeris.Cloud.dll','worker.py','engines.py','duplex.py') {
    if ($required -notin $code.Name) { throw "Missing application file $required" }
}
foreach ($item in $code) {
    $bytes = [IO.File]::ReadAllBytes($item.FullName)
    Test-AerisText ([Text.Encoding]::UTF8.GetString($bytes)) $item.Name
    if ($item.Extension -in '.dll','.exe') {
        # Managed strings in the #US heap can begin at either byte alignment.
        foreach ($offset in 0,1) {
            Test-AerisText ([Text.Encoding]::Unicode.GetString($bytes, $offset, $bytes.Length - $offset)) $item.Name
        }
    }
}
Write-Host "Product boundary PASS: $($sources.Count) source files, $($code.Count) application files, no fixture binaries"
