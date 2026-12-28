param([switch]$Test)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
$root=$PSScriptRoot
$build=if($Test){Join-Path $root 'test-build'}else{Join-Path $root 'build'}
$base=Join-Path $build 'author'
foreach ($folder in $root,$build,$base) {
    if ((Test-Path -LiteralPath $folder) -and ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected build path'}
    New-Item -Path $folder -ItemType Directory -Force | Out-Null
}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags=@('/nologo','/langversion:5','/platform:x64','/optimize+','/warnaserror+','/codepage:65001')
$icon=(Resolve-Path -LiteralPath (Join-Path $root '../client/Portal.ico')).Path
$exe=Join-Path $base 'PortalExe'
if ($Test) {
    $inputPath=Join-Path $base 'Mock.exe'
    & $csc $flags /target:winexe "/out:$inputPath" "$root\Mock.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Mock compilation failed' }
} else {
    $inputPath=(Resolve-Path -LiteralPath (Join-Path $root '../client/build/PortalLink.exe')).Path
}
if ((Get-Item -LiteralPath $inputPath).VersionInfo.FileVersion -ne '0.3.2.0'){throw 'Client version mismatch'}
Copy-Item -LiteralPath $inputPath -Destination $exe -Force
$hash=(Get-FileHash -LiteralPath $exe).Hash
$cab=Join-Path $base 'Portal.cab'
$msi=Join-Path $build 'PortalLink.msi'
$author=Join-Path $base 'Author.exe'
$code=[Guid]::NewGuid().ToString("B").ToUpperInvariant()
& $csc $flags /target:exe "/out:$author" "$root\MsiAuthor.cs" "$root\Product.cs"
if ($LASTEXITCODE -ne 0){throw 'MSI authoring compilation failed'}
& "$env:WINDIR\System32\makecab.exe" /D CompressionType=MSZIP /V0 $exe $cab | Out-Null
if ($LASTEXITCODE -ne 0){throw 'CAB generation failed'}
$extract=Join-Path $base 'verify'
New-Item -ItemType Directory -Path $extract -Force|Out-Null
& "$env:WINDIR\System32\expand.exe" '-R' $cab $extract |Out-Null
if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath (Join-Path $extract 'PortalExe')).Hash -ne $hash){throw 'CAB integrity failed'}
& $author $msi $exe $cab $icon $code
if ($LASTEXITCODE -ne 0){throw 'MSI authoring failed'}
$msiHash=(Get-FileHash -LiteralPath $msi).Hash
$identity=Join-Path $base 'Identity.cs'
Set-Content -LiteralPath $identity -Encoding utf8BOM -Value ('internal static class Identity { internal const string Hash="'+$hash+'", MsiHash="'+$msiHash+'", Code="'+$code+'"; }')
$setup=Join-Path $build 'PortalLink-Setup.exe'
$refs=@('/r:System.dll','/r:System.Core.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Security.dll')
$units=@("$root\Product.cs","$root\Setup.cs","$root\View.cs","$root\..\client\WindowFrame.cs",$identity)
$resource="/resource:$msi,PortalLink.msi"
& $csc $flags /target:winexe "/out:$setup" "/win32manifest:$root\app.manifest" "/win32icon:$icon" $refs $resource $units
if ($LASTEXITCODE -ne 0){throw 'Setup compilation failed'}
$assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($setup))
$stream=$assembly.GetManifestResourceStream('PortalLink.msi')
try{if((Get-FileHash -InputStream $stream).Hash -ne $msiHash){throw 'MSI envelope mismatch'}} finally{$stream.Dispose()}
if($Test) {
    $probe=Join-Path $build 'InstallerTests.exe'
    & $csc $flags /target:exe /main:InstallerTests "/out:$probe" "/win32icon:$icon" $refs $resource $units "$root\InstallerTests.cs"
    if ($LASTEXITCODE -ne 0){throw 'Tests compilation failed'}
    & $probe
    if ($LASTEXITCODE -ne 0){throw 'Installer tests failed'}
}
Write-Output $setup


