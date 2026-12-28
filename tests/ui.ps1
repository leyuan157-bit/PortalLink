$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$client=Join-Path $root 'client'
$compiler=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$test=Join-Path $PSScriptRoot 'UiSmoke.exe'
$src=@(Get-ChildItem -LiteralPath $client -Filter *.cs|ForEach-Object {$_.FullName})
& $compiler /nologo /codepage:65001 /langversion:5 /warnaserror+ /platform:x64 /target:exe /main:UiSmoke "/out:$test" "/resource:$client\Portal.ico,Portal.TrayIcon" "/win32manifest:$client\app.manifest" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll /r:System.dll $src "$PSScriptRoot\UiSmoke.cs"
if($LASTEXITCODE -ne 0){throw 'Test compile failure'}
& $test $PSScriptRoot
if($LASTEXITCODE -ne 0){throw 'Test failure'}