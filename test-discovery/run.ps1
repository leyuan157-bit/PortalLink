$ErrorActionPreference='Stop'
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src=Join-Path $PSScriptRoot '..\client\Discovery.cs'
$test=Join-Path $PSScriptRoot 'Test.cs'
$exe=Join-Path $PSScriptRoot 'Test.exe'
& $csc /nologo /codepage:65001 /langversion:5 /target:library /platform:x64 /optimize+ /warnaserror "/out:$PSScriptRoot\Discovery.dll" $src
if($LASTEXITCODE -ne 0){throw 'Client module compilation failed.'}
& $csc /nologo /codepage:65001 /langversion:5 /target:exe /platform:x64 /optimize+ /warnaserror /define:PORTALLINK_DISCOVERY_TESTS "/out:$exe" $src $test
if($LASTEXITCODE -ne 0){throw 'Test build failed.'}
& $exe | Tee-Object -FilePath (Join-Path $PSScriptRoot 'test.log')
if($LASTEXITCODE -ne 0){throw 'Loopback test failed.'}
