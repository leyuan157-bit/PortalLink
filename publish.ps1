$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$dest=Join-Path $root 'outputs/传送门 Link 0.3.2 免费体验版'
$setup=Join-Path $dest 'PortalLink-Setup-0.3.2-x64.exe'
$incoming=Join-Path $root 'installer/build/PortalLink-Setup.exe'
$client=Join-Path $root 'client/build/PortalLink.exe'
$msi=Join-Path $root 'installer/build/PortalLink.msi'
$show=Join-Path $dest '界面预览'
New-Item -ItemType Directory -Path $show -Force|Out-Null
if((Test-Path -LiteralPath $setup) -and ((Get-FileHash $setup).Hash -ne (Get-FileHash $incoming).Hash)){throw 'An existing release must be versioned separately'}
foreach ($file in @($incoming,$client)){
    $raw=[IO.File]::ReadAllBytes($file)
    $assembly=[Reflection.Assembly]::Load($raw)
    if($assembly.GetName().Version.ToString() -ne '0.3.2.0'){throw 'Wrong version'}
    $resources=@($assembly.GetManifestResourceNames())
    $expected=if ($file -eq $incoming){'PortalLink.msi'}else{'Portal.TrayIcon'}
    if($resources.Count -ne 1 -or $resources[0] -ne $expected){throw 'Unexpected embedded resources'}
    $stream=$assembly.GetManifestResourceStream($expected)
    $refPath=if($file -eq $incoming){$msi}else{Join-Path $root 'client/Portal.ico'}
    try { if((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $refPath).Hash){throw 'Resource mismatch'} }
    finally{$stream.Dispose()}
    foreach($encoding in [Text.Encoding]::ASCII,[Text.Encoding]::Unicode,[Text.Encoding]::UTF8){
        foreach($offset in @(0,1)){
            $text=$encoding.GetString($raw,$offset,$raw.Length-$offset)
            if($text -cmatch 'P1\.[A-Za-z0-9_-]{43}|(?i:wss?://|serverToken|relayUrl|PortalLockedInput|[a-z]:[\\/]+users[\\/]+|-----BEGIN [A-Z ]*PRIVATE KEY-----)|连接配置\.json|PortalLink\.Support\0|(?<![\d.])(?!(?:0|127|255)\.|\d+\.0\.0\.0\b)(?:\d{1,3}\.){3}\d{1,3}(?![\d.])'){throw 'Private configuration marker present'}
        }
    }
    if($file -eq $client){
        if($assembly.GetType('Portal.LinkNic').GetMethod('Loop',[Reflection.BindingFlags]'NonPublic,Static')){throw 'test symbol found'}
        if($assembly.GetType('Portal.LockedInputClient') -or $assembly.GetType('Portal.TrayLink')){throw 'old service found'}
    }
    "Scope OK $expected"
}
if((Get-FileHash -LiteralPath "$root/installer/build/author/verify/PortalExe").Hash -ne (Get-FileHash -LiteralPath $client).Hash){throw 'CAB mismatch'}
$guide=Get-Content -LiteralPath "$root/guide.html" -Raw
$screens=[ordered]@{'setup'='01 安装';'position'='02 选择位置';'confirm'='03 确认配对';'control'='04 连接面板';'progress'='05 传输进度'}
foreach($id in $screens.Keys){
    $png=if($id -eq 'setup'){Join-Path $root 'installer/test-build/first.png'}else{Join-Path $root "tests/$id.png"}
    $bytes=[IO.File]::ReadAllBytes($png)
    if($bytes.Length -lt 5000){throw 'Empty preview'}
    $img='data:image/png;base64,'+[Convert]::ToBase64String($bytes)
    $guide=$guide.Replace('@'+$id,$img)
    Copy-Item -LiteralPath $png -Destination (Join-Path $show ($screens[$id]+'.png'))
}
if($guide -match 'src="@' -or ([regex]::Matches($guide,'data:image/png;base64,')).Count -ne 4){throw 'Bad user guide'}
Set-Content -LiteralPath (Join-Path $dest '使用说明.html') -Value $guide -Encoding utf8
Copy-Item -LiteralPath $incoming -Destination $setup
$license=Join-Path $root 'LICENSE'
if (Test-Path -LiteralPath $license -PathType Leaf) {
    Copy-Item -LiteralPath $license -Destination (Join-Path $dest 'LICENSE.txt')
}
if (Test-Path -LiteralPath (Join-Path $root '.git')) {
    $repo=& git -C $root rev-parse --show-toplevel
    if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath($repo) -ne [IO.Path]::GetFullPath($root)) {throw 'Check repository root.'}
    & git -C $root diff --quiet HEAD --
    if ($LASTEXITCODE -ne 0) {throw 'Commit tracked changes before archiving the release.'}
    $version=[IO.Path]::GetFileName($setup) -replace '^PortalLink-Setup-','' -replace '-x64\.exe$',''
    if ($version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {throw 'Unexpected release filename.'}
    $archive=Join-Path $dest "PortalLink-$version-source.zip"
    & git -C $root archive "--prefix=PortalLink-$version/" --format=zip "--output=$archive" HEAD
    if ($LASTEXITCODE -ne 0) {throw 'Could not export the committed source archive.'}
}
$hash=(Get-FileHash -LiteralPath $setup).Hash
($hash+'  '+[IO.Path]::GetFileName($setup))|Set-Content -LiteralPath (Join-Path $dest 'SHA256.txt') -Encoding ascii
Write-Output $hash
Get-ChildItem -LiteralPath $dest|Select-Object Name,Length