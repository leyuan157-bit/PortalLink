$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$client = Join-Path (Split-Path -Parent $PSScriptRoot) 'client'
$sources = @('InputBridge.cs','CursorParking.cs','NumericKeyPolicy.cs','PointerMotion.cs') |
    ForEach-Object { Join-Path $client $_ }
$test = Join-Path $PSScriptRoot 'VerticalInputTests.cs'
$binary = Join-Path $PSScriptRoot ('VerticalInputTests-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    & $compiler /nologo /codepage:65001 /langversion:5 /warnaserror+ /platform:x64 /target:exe /main:VerticalInputTests "/out:$binary" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Security.dll $sources $test
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)" }
    & $binary
    if ($LASTEXITCODE -ne 0) { throw "Input simulation failed ($LASTEXITCODE)" }
} finally {
    if (Test-Path -LiteralPath $binary) { Remove-Item -LiteralPath $binary }
}
