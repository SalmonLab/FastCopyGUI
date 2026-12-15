# Verify and restore only the randomly named fixture from the UI test.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Log)
$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\artifacts'))
$utf8 = [System.Text.UTF8Encoding]::new($false, $true)
$text = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $Log).Path, $utf8)
$fixture = [regex]::Match($text,'(?m)^Fixture (試験 [a-f0-9]{10})\r?$').Groups[1].Value
$folder = [regex]::Match($text,'(?m)^Recycle test (FCGUI ごみ箱 [a-f0-9]{32})\r?$').Groups[1].Value
$single = [regex]::Match($text,'(?m)^Recycle file (FCGUI 単独 [a-f0-9]{32})\r?$').Groups[1].Value
if (!$fixture -or !$folder) { throw 'Missing fixture identity' }
$parent = Join-Path $root $fixture
$original = Join-Path $parent $folder
if ((Test-Path -LiteralPath $original) -or !(Test-Path -LiteralPath $root)) { throw 'Unexpected test state' }
foreach ($p in $root, $parent) {
    if ((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unsafe test root'
    }
}
$shell = New-Object -ComObject Shell.Application
function Restore-TestFixture([string]$name, [string]$file, [string]$expected) {
    $expectedPath = Join-Path $parent $name
    if (Test-Path -LiteralPath $expectedPath) {throw 'Refusing to overwrite a fixture'}
    $entries = @($shell.NameSpace(10).Items() | Where-Object { $_.Name -ceq $name -and $_.ExtendedProperty('System.Recycle.DeletedFrom') -eq $parent })
    if ($entries.Count -ne 1) {throw "Expected one matching fixture in Recycle Bin, got $($entries.Count)"}
    $verb = @($entries[0].Verbs() | Where-Object { $_.Name -match '^(元に戻す|&?Restore)' })
    if ($verb.Count -ne 1) {throw 'Restore verb unavailable'}
    $verb[0].DoIt()
    for ($i = 0; $i -lt 100 -and !(Test-Path -LiteralPath $file); $i++) {Start-Sleep -Milliseconds 100}
    foreach ($p in $expectedPath, $file) {
        if ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Unexpected link'}
    }
    if ([IO.File]::ReadAllText($file, $utf8) -cne $expected) {throw 'Unexpected restored data'}
}
[IO.Directory]::CreateDirectory($parent) | Out-Null
$file = Join-Path $original '復元.txt'
Restore-TestFixture -name $folder -file $file -expected 'Recycle GUI'
"PASS Recycle Bin origin, restored folder and file contents"
if ($single) {
    $item = Join-Path $parent $single
    Restore-TestFixture -name $single -file $item -expected 'Recycle file'
    "PASS Recycle Bin origin, restored separate file contents"
    Remove-Item -LiteralPath $item
}
Remove-Item -LiteralPath $file
[IO.Directory]::Delete($original, $false)
if (![IO.Directory]::EnumerateFileSystemEntries($parent).GetEnumerator().MoveNext()) {
    [IO.Directory]::Delete($parent, $false)
}
