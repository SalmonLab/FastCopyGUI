[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\FastCopyGUI\FastCopyGUI.csproj'
$out = Join-Path $root 'dist'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $out
if ($LASTEXITCODE -ne 0) {throw "dotnet publish failed ($LASTEXITCODE)"}
$exe = Join-Path $out 'FastCopyGUI.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {throw 'Missing executable'}
Get-FileHash -LiteralPath $exe -Algorithm SHA256 | Format-List Path, Hash
