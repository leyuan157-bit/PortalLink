$ErrorActionPreference='Stop'
$source=Join-Path (Split-Path -Parent $PSScriptRoot) 'client'
$scratch=Join-Path $PSScriptRoot ('controller-'+[guid]::NewGuid().ToString('N'))
New-Item -Path $scratch -ItemType Directory | Out-Null
$original=Get-Content -LiteralPath "$source\Desktop.cs" -Raw
$test=$original.Replace('var card=await Task.Run(()=>snapshot.Network());','var card=LinkNic.Loop(snapshot.Local,snapshot.Remote);').Replace('new InputBridge(this,b=>Send(s,b))','new InputBridge(this,b=>Send(s,b),new FakePark())').Replace('settings.Inbox','Path.Combine(folder,"Inbox")').Replace('InteractiveDesktopState.Read()==InteractiveDesktopKind.CurrentUserDefault','true').Replace('tray.ShowBalloonTip(3000,"传送门 Link",text,ToolTipIcon.Info)','Console.WriteLine("Synthetic file notice")')
$test=$test.Replace('catch(Exception ex){','catch(Exception ex){Console.WriteLine(settings.Left+ex.ToString());')
if($test -match 'snapshot.Network|settings.Inbox|InteractiveDesktopState.Read' -or !$test.Contains('new FakePark()') -or !$test.Contains('LinkNic.Loop(snapshot.Local,snapshot.Remote)')){throw 'Could not isolate test'}
Set-Content -LiteralPath "$scratch\DesktopFixture.cs" -Value $test -Encoding utf8BOM
$client=@(Get-ChildItem $source -Filter '*.cs'|Where-Object Name -ne 'Desktop.cs'|ForEach-Object {$_.FullName})
$compiler=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $scratch 'ControllerTests.exe'
& $compiler /nologo /codepage:65001 /langversion:5 /platform:x64 /target:exe /define:PORTALLINK_DISCOVERY_TESTS /main:Controllers "/out:$exe" "/resource:$source\Portal.ico,Portal.TrayIcon" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll /r:System.dll $client "$PSScriptRoot\Controller.cs" "$scratch\DesktopFixture.cs"
if($LASTEXITCODE -ne 0){throw 'Controller tests compilation'}
& $exe $scratch | Tee-Object -FilePath "$scratch\tests.log"
if($LASTEXITCODE -ne 0){throw 'Controller tests failure'}
