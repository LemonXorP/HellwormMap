param([switch]$Test)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$srcDir = Join-Path $PSScriptRoot 'src'
$sources = @(Get-ChildItem -LiteralPath $srcDir -Filter '*.cs' | ForEach-Object FullName)
$options = @('/nologo', '/optimize+', '/codepage:65001', '/warnaserror+',
    '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Xml.Linq.dll',
    ('/win32manifest:' + (Join-Path $srcDir 'app.manifest')))
if ($Test) {
    $binary = Join-Path ([IO.Path]::GetTempPath()) ("HellwormMap-tests-" + [guid]::NewGuid() + ".exe")
    $suite = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter '*.cs' | ForEach-Object FullName)
    try {
        & $compiler @options /target:exe /main:HellwormMap.Checks "/out:$binary" @sources @suite
        if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
        & $binary (Join-Path $PSScriptRoot 'maps')
        if ($LASTEXITCODE -ne 0) { throw 'Checks failed.' }
    } finally {
        if (Test-Path -LiteralPath $binary) { Remove-Item -LiteralPath $binary }
    }
} else {
    $binary = Join-Path $PSScriptRoot 'HellwormMap.exe'
    & $compiler @options /target:winexe "/out:$binary" @sources
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
    Get-Item -LiteralPath $binary | Select-Object FullName, Length
}
