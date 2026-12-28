param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'build'))
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object { $_.FullName }
$extra=@()
if(Test-Path -LiteralPath "$PSScriptRoot\\support.png") { $extra += "/resource:$PSScriptRoot\\support.png,PortalLink.Support" }
& $compiler @extra /nologo /codepage:65001 /warnaserror+ /target:winexe /platform:x64 /optimize+ /langversion:5 "/win32icon:$PSScriptRoot\Portal.ico" "/resource:$PSScriptRoot\Portal.ico,Portal.TrayIcon" "/out:$OutputDirectory\PortalLink.exe" "/win32manifest:$PSScriptRoot\app.manifest" /r:System.Management.dll /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Security.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Output (Join-Path $OutputDirectory 'PortalLink.exe')

