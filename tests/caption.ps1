$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$frame=(Resolve-Path -LiteralPath (Join-Path $base 'client/WindowFrame.cs')).Path
$test=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'CaptionTests.cs')).Path
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $PSScriptRoot ("CaptionTests-"+[Guid]::NewGuid().ToString('N')+".exe")
if(Test-Path -LiteralPath $exe){throw 'Unexpected test artifact'}
try {
    & $compiler /nologo /codepage:65001 /platform:x64 /target:exe /langversion:5 /warnaserror+ /main:CaptionTests "/win32manifest:$base\client\app.manifest" "/out:$exe" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll $frame $test
    if($LASTEXITCODE -ne 0){throw 'Caption tests build failed'}
    & $exe
    if($LASTEXITCODE -ne 0){throw 'Caption tests failed'}
}finally{
    if(Test-Path -LiteralPath $exe -PathType Leaf){Remove-Item -LiteralPath $exe}
}

