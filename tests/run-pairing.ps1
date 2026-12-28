$ErrorActionPreference = 'Stop'
$client = Join-Path (Split-Path -Parent $PSScriptRoot) 'client'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = 'LinkPair.cs','Discovery.cs','Crypto.cs' | ForEach-Object { Join-Path $client $_ }
$sources += Join-Path $PSScriptRoot 'PairingTests.cs'
$target = Join-Path $PSScriptRoot ('loop-pairing-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $target | Out-Null
$exe = Join-Path $target 'PairingTests.exe'
& $compiler /nologo /codepage:65001 /langversion:5 /platform:x64 /target:exe /warnaserror+ /main:PairingTests "/out:$exe" /r:System.dll /r:System.Core.dll /r:System.Security.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'Pairing test compilation failed.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Pairing test failed.' }
