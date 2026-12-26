$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot/.."
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path dist/RasmoExplorer.exe)))
Add-Type -Path tests/Checks.cs
[Checks]::Run($app)
