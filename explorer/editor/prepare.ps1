$ErrorActionPreference='Stop'
if (!(Test-Path dist/build/wv/lib/net462/Microsoft.Web.WebView2.Core.dll)) {
    Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.3537.50/microsoft.web.webview2.1.0.3537.50.nupkg' -OutFile dist/build/wv.zip
    if ((Get-FileHash dist/build/wv.zip).Hash -ne '5EA526BBD728ADDA0DA4D31219267E96460494A427E4894C4E09D9F320F4B9AA') { throw 'Invalid WebView2 archive' }
    Expand-Archive dist/build/wv.zip dist/build/wv -Force
}
if (!(Test-Path editor/node_modules/.bin/esbuild.cmd)) {
    npm.cmd ci --prefix editor --no-fund --no-audit
    if ($LASTEXITCODE) {throw 'Failed to install editor dependencies'}
}
& .\editor\node_modules\.bin\esbuild.cmd editor/main.js --bundle --outfile=dist/build/editor/main.js --minify --legal-comments=linked
if ($LASTEXITCODE) {throw 'Failed to build the document editor'}
Copy-Item editor/index.html,editor/main.css dist/build/editor/ -Force
foreach ($dest in 'dist/build','dist') {
    foreach ($dll in 'lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.Wpf.dll','runtimes/win-x64/native/WebView2Loader.dll') {
        $target=Join-Path $dest (Split-Path $dll -Leaf)
        if (!(Test-Path $target) -or (Get-FileHash "dist/build/wv/$dll").Hash -ne (Get-FileHash $target).Hash) {
            Copy-Item "dist/build/wv/$dll" $target -Force
        }
    }
}
New-Item -ItemType Directory -Force dist/editor | Out-Null
Copy-Item dist/build/editor/* dist/editor -Force
