[CmdletBinding()]
param(
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrEmpty($OutputDirectory)) {
    $OutputDirectory = Join-Path $PSScriptRoot "dist"
}

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path -LiteralPath $csc)) {
    throw "C# compiler not found. Install .NET Framework 4.x (Windows 10/11 ships with it)."
}

$source = Join-Path $PSScriptRoot "src\Mp3TitleSorter.cs"
if (-not (Test-Path -LiteralPath $source)) {
    throw "Source file not found: $source"
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$output = Join-Path $OutputDirectory "Mp3TitleSorter.exe"

& $csc /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu "/out:$output" `
    /reference:System.Windows.Forms.dll `
    /reference:System.Drawing.dll `
    /reference:System.Core.dll `
    "$source"
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}
if (-not (Test-Path -LiteralPath $output)) {
    throw "Build finished but output was not created: $output"
}

$item = Get-Item -LiteralPath $output
Write-Host ("Built: {0} ({1} bytes)" -f $item.FullName, $item.Length)
