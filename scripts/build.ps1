param([ValidateSet('win-x64','win-x86','win-arm64')][string]$Runtime = 'win-x64')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'src\FileTransferStation\FileTransferStation.csproj'
dotnet publish $project -c Release -r $Runtime --self-contained true "-p:PlatformTarget=$($Runtime.Substring(4))" -o (Join-Path $repo "artifacts\$Runtime")
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

