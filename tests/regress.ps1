$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$client=Join-Path $root 'client'
$templates=Join-Path $PSScriptRoot 'regression'
$compiler=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src=@(Get-ChildItem -LiteralPath $client -Filter '*.cs'|ForEach-Object {$_.FullName})
$target=Join-Path $PSScriptRoot ('regress-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $target|Out-Null
$saveTemp=$env:TEMP;$saveTmp=$env:TMP
Push-Location $target
try {
$env:TEMP=$target;$env:TMP=$target
foreach($test in 'InputHandoffTests','InputDragReturnTests','NumericKeypadTests','InputLatencyTests','CursorOwnershipTests','ReceivePumpTests','InputTests','FileTests','EdgePainterTests','EdgeDockTests','PhysicalKeyTrackingTests','InputDiagnosticTests','PairedLockTests','PointerMotionTests','QueueTests','HeartbeatLatencyTests'){
    $main=if($test -eq 'FileTests'){'Tests'}else{$test}
    $spec=if($test -eq "EdgeDockTests"){Join-Path $PSScriptRoot "EdgeDockTests.cs"}else{Join-Path $templates "$test.cs"}
    $file=Join-Path $target "$test.exe"
    $log=Join-Path $target "$test.log"
    & $compiler /nologo /codepage:65001 /langversion:5 /warnaserror+ /platform:x64 /target:exe "/main:$main" "/out:$file" "/resource:$client\Portal.ico,Portal.TrayIcon" "/win32manifest:$client\app.manifest" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll /r:System.dll $src "$spec" *> $log
    if ($LASTEXITCODE -ne 0){Get-Content $log -TotalCount 10;throw "$test compile failed"}
    & $file *> $log
    if ($LASTEXITCODE -ne 0){Get-Content $log -Tail 10;throw "$test failed"}
    "$test result=$LASTEXITCODE $(Get-Content $log -Tail 1)"
}
}finally{Pop-Location;$env:TEMP=$saveTemp;$env:TMP=$saveTmp}
$target
