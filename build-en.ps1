# SPDX-License-Identifier: GPL-3.0-only
#requires -Version 7.0
[CmdletBinding()]
param([switch]$Test,[switch]$Package)
$ErrorActionPreference='Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) { throw 'Use PowerShell 7 x64 on Windows.' }
$source=$PSScriptRoot
$dst=Join-Path $source '.english'
$version='0.3.2'
if(Test-Path -LiteralPath $dst){
    if ((Get-Item -Force -LiteralPath $dst).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected staging location' }
    # Never compile old or foreign code in an existing build tree.
    $dst=Join-Path $source ('.en-'+[Guid]::NewGuid().ToString('N').Substring(0,10))
}
New-Item -ItemType Directory -Path $dst | Out-Null
$dict=Get-Content -Raw -LiteralPath (Join-Path $source 'English.json') | ConvertFrom-Json -AsHashtable
function Convert-PortalCopy([string]$text, $pairs, [bool]$literalOnly=$false) {
    $q=if($literalOnly){'"'}else{''}
    foreach($key in ($pairs.Keys|Sort-Object Length -Descending)) {
        $text=$text.Replace($q+$key+$q,$q+$pairs[$key]+$q)
    }
    return $text
}
$windows='Dashboard.cs','Design.cs','PairWizard.cs','Theme.cs','WindowFrame.cs'
foreach($sub in 'client','installer','tests','tests/regression','test-discovery') {
    $outdir=Join-Path $dst $sub
    New-Item -ItemType Directory -Path $outdir -Force | Out-Null
    $items=Get-ChildItem -File -LiteralPath (Join-Path $source $sub)
    foreach ($item in $items) {
        $out=Join-Path $outdir $item.Name
        if($item.Name -in 'Portal.ico','app.manifest'){Copy-Item -LiteralPath $item.FullName -Destination $out;continue}
        if($item.Extension -notin '.cs','.ps1' -or $item.Name -eq 'Cards.cs'){continue}
        $t=[IO.File]::ReadAllText($item.FullName)
        if ($item.Extension -eq '.cs' -and $sub -eq 'installer'){
            $t=Convert-PortalCopy $t $dict.setupLayout
            $t=Convert-PortalCopy $t $dict.installer
        }elseif($item.Name -in ($windows+@('UiSmoke.cs','CaptionTests.cs'))){
            $t=Convert-PortalCopy $t $dict.windows $true
            if($item.Name -eq 'UiSmoke.cs'){$t=$t.Replace('.Contains("below")','.Contains("Below")')}
        }elseif(($sub -eq 'client' -and $item.Extension -eq '.cs') -or $item.Name -eq 'HeartbeatLatencyTests.cs'){
            $t=Convert-PortalCopy $t $dict.client
            if($item.Name -eq 'Desktop.cs'){
                # NotifyIcon.Text on .NET Framework 4.8 has a 63-character limit.
                $t=$t.Replace('if(tray.Text!=t)tray.Text=t;', 'if(t.Length>63)t=t.Substring(0,62)+"…"; if(tray.Text!=t)tray.Text=t;')
            }
        }elseif($item.Name -eq 'controller.ps1'){$t=$t.Replace('传送门 Link','Portal Link')}
        if($item.Name -eq 'regress.ps1'){
            # Keep simulated receive paths under the .NET Framework path limit on a second build.
            $t=$t.Replace('Join-Path $PSScriptRoot (''regress-''','Join-Path ([IO.Path]::GetTempPath()) (''pl-regress-''')
        }
        if($item.Extension -eq '.cs' -and $sub -in 'installer','client'){
            $t=$t.Replace('Microsoft YaHei UI','Segoe UI')
            if($t -match '\p{IsCJKUnifiedIdeographs}') { throw "Missing English copy in $sub/$($item.Name)" }
        }
        [IO.File]::WriteAllText($out,$t,[Text.UTF8Encoding]::new($true))
    }
}
Copy-Item -LiteralPath "$source/guide.en.html" -Destination "$dst/guide.html"
Copy-Item -LiteralPath "$source/build.ps1","$source/LICENSE" -Destination $dst
if ($Package) {
    $pub=[IO.File]::ReadAllText("$source/publish.ps1")
    $pub=$pub.Replace("传送门 Link $version 免费体验版","Portal Link $version English").Replace("$version-x64.exe","$version-en-x64.exe")
    $pub=$pub.Replace('使用说明.html','Guide.html').Replace('界面预览','Screenshots').Replace('01 安装','01 Setup').Replace('02 选择位置','02 Position').Replace('03 确认配对','03 Pairing').Replace('04 连接面板','04 Dashboard').Replace('05 传输进度','05 Transfer')
    [IO.File]::WriteAllText("$dst/publish.ps1",$pub,[Text.UTF8Encoding]::new($true))
}
& "$dst/build.ps1" -Test:$Test -Package:$Package
if ($Package){
    $folder="Portal Link $version English"
    $stage=Join-Path $dst "outputs/$folder"
    if(!(Test-Path -LiteralPath "$stage/PortalLink-Setup-$version-en-x64.exe")){throw 'Unexpected package name'}
    if(Test-Path -LiteralPath "$source/.git"){
        & git -C $source diff --quiet HEAD --
        if($LASTEXITCODE -ne 0){throw 'Commit source changes before packaging.'}
        & git -C $source archive "--prefix=PortalLink-$version/" --format=zip "--output=$stage/PortalLink-$version-source.zip" HEAD
        if($LASTEXITCODE -ne 0){throw 'Cannot export the corresponding source.'}
    }else{Write-Warning 'Use a clean Git checkout to include the source archive for distribution.'}
    $destination=Join-Path $source "outputs/$folder"
    if(Test-Path -LiteralPath $destination){throw "Release already exists. New build retained in $stage"}
    New-Item -ItemType Directory -Path "$source/outputs" -Force|Out-Null
    Copy-Item -LiteralPath $stage -Destination $destination -Recurse
    Write-Output $destination
}
