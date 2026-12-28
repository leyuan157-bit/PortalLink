# SPDX-License-Identifier: GPL-3.0-only
#requires -Version 7.0
[CmdletBinding()]
param([switch]$Test,[switch]$Package)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) { throw 'Use PowerShell 7 x64 on Windows.' }
Push-Location -LiteralPath $PSScriptRoot
try {
    & ./client/build.ps1
    if ($Test) {
        foreach ($suite in 'caption','run-vertical-input','run-pairing','run-session','controller','regress') {
            & "./tests/$suite.ps1"
        }
        & ./test-discovery/run.ps1
    }
    if ($Test -or $Package) {
        & ./tests/ui.ps1
        & ./installer/build.ps1 -Test
    }
    if ($Package) {
        & ./installer/build.ps1
        & ./publish.ps1
    }
} finally {
    Pop-Location
}
