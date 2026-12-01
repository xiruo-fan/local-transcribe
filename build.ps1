[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'This project requires Windows x64 and the .NET Framework C# compiler.'
}

$executable = Join-Path $PSScriptRoot 'LocalTranscribe.exe'
$sources = @('App.cs', 'Transcription.cs') | ForEach-Object {
    Join-Path (Join-Path $PSScriptRoot 'src') $_
}
$arguments = @(
    '/nologo'
    '/target:winexe'
    '/platform:x64'
    '/optimize+'
    '/codepage:65001'
    '/reference:System.Windows.Forms.dll'
    '/reference:System.Drawing.dll'
    '/reference:Microsoft.VisualBasic.dll'
    "/out:$executable"
)
& $compiler @arguments @sources
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}
Write-Output $executable
