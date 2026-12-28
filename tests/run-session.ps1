$ErrorActionPreference = 'Stop'
$suite = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$client = Join-Path (Split-Path -Parent $suite) 'client'
$sources = @('LinkPair.cs','Discovery.cs','Crypto.cs','LinkSession.cs','CableChannel.cs','FileBridge.cs','SendQueue.cs') |
    ForEach-Object { (Resolve-Path -LiteralPath (Join-Path $client $_)).Path }
$sources += Join-Path $suite 'SessionTests.cs'
$scratch = Join-Path $suite ('loop-session-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$runner = Join-Path $scratch 'SessionTests.exe'
$savedTemp = $env:TEMP
$savedTmp = $env:TMP
Push-Location -LiteralPath $scratch
try {
    $env:TEMP = $scratch
    $env:TMP = $scratch
    & $compiler /nologo /codepage:65001 /optimize+ /target:exe /platform:x64 /langversion:5 /warnaserror+ /define:PORTALLINK_DISCOVERY_TESTS /main:Portal.SessionTests "/out:$runner" /r:System.dll /r:System.Core.dll /r:System.Security.dll $sources
    if ($LASTEXITCODE -ne 0) { throw 'Loopback test compilation failed.' }
    & $runner | Tee-Object -FilePath (Join-Path $scratch 'result.log')
    if ($LASTEXITCODE -ne 0) { throw "Loopback session test failed. $scratch" }
    Write-Output "Session evidence $scratch"
}
finally {
    $env:TEMP = $savedTemp
    $env:TMP = $savedTmp
    Pop-Location
}
