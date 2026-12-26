$buildDirectory = Join-Path $PSScriptRoot 'dist/build'
New-Item -ItemType Directory -Force $buildDirectory | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'folder.ico') -Destination $buildDirectory -Force
