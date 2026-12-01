[CmdletBinding()]
param(
    [string]$LocalModel
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$directory = Join-Path $PSScriptRoot 'models'
$target = Join-Path $directory 'ggml-small-q5_1.bin'
$sha256 = 'ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb'

if ((Test-Path -LiteralPath $target -PathType Leaf) -and
    (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -eq $sha256) {
    Write-Output $target
    return
}
if (Test-Path -LiteralPath $target) {
    throw "An unverified file already exists at $target. Move it elsewhere before trying again."
}

New-Item -ItemType Directory -Path $directory -Force | Out-Null
$partial = "$target.$([Guid]::NewGuid().ToString('N')).partial"
try {
    if ($LocalModel) {
        Copy-Item -LiteralPath $LocalModel -Destination $partial
    } else {
        $url = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin?download=true'
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $partial -TimeoutSec 600
    }
    if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $sha256) {
        throw 'Model SHA-256 mismatch. Check the input file or retry the download.'
    }
    Move-Item -LiteralPath $partial -Destination $target
    Write-Output $target
} finally {
    if (Test-Path -LiteralPath $partial -PathType Leaf) {
        Remove-Item -LiteralPath $partial
    }
}
