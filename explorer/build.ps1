$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $framework = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $sdk = dotnet --version
    $roslyn = Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$sdk\Roslyn\bincore\csc.dll"
    $refs = 'mscorlib','Microsoft.CSharp','System','System.Core','System.Data','System.Drawing','System.Xaml','System.Xml','WPF\WindowsBase','WPF\PresentationFramework','WPF\PresentationCore' |
        ForEach-Object { "/reference:$framework\$_.dll" }
    New-Item -ItemType Directory -Force dist | Out-Null
    & .\icon.ps1
    if (!(Test-Path dist/build/assimp.zip)) {
        Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/ultz.native.assimp/6.0.2/ultz.native.assimp.6.0.2.nupkg' -OutFile dist/build/assimp.zip
    }
    if ((Get-FileHash dist/build/assimp.zip).Hash -ne 'B7A8DA0D48EA87BC6E362E3C707ABE09B143718787676FD6007EBF6FEDC1AF2A') { throw 'Invalid Assimp archive' }
    tar.exe -xf dist/build/assimp.zip -C dist/build runtimes/win-x64/native/Assimp64.dll
    if ($LASTEXITCODE) {throw 'Assimp extraction failed'}
    Copy-Item dist/build/runtimes/win-x64/native/Assimp64.dll dist/build/ -Force
    dotnet $roslyn /nologo /nostdlib /unsafe /nowarn:0649 /target:exe /platform:x64 /optimize /out:dist/build/ModelRenderer.exe $refs models/ModelRenderer.cs
    if ($LASTEXITCODE) {throw 'Model renderer build failed'}
    Copy-Item dist/build/ModelRenderer.exe,dist/build/Assimp64.dll,models/Assimp-LICENSE.txt dist/ -Force
    $metadata = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata\10.*\Windows.winmd" | Sort-Object FullName -Descending | Select-Object -First 1
    $refs += "/reference:$($metadata.FullName)","/reference:$framework\Microsoft.VisualBasic.dll"
    $runtime = Get-ChildItem "$env:windir\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\*\System.Runtime.dll" | Select-Object -First 1
    $refs += @("/reference:$runtime","/reference:$framework\System.Runtime.WindowsRuntime.dll")
    if (!(Test-Path dist/build/resvg/resvg.exe)) {
        Invoke-WebRequest 'https://github.com/linebender/resvg/releases/download/v0.51.0/resvg-win-x86_64.zip' -OutFile dist/build/resvg.zip
        if ((Get-FileHash dist/build/resvg.zip).Hash -ne 'a8cf69ee6452141d1014db2474de27bdcbcc7c2c3f0985c30006282bce580762') {throw 'Invalid resvg archive'}
        Expand-Archive dist/build/resvg.zip dist/build/resvg -Force
    }
    if ((Get-FileHash dist/build/resvg/resvg.exe).Hash -ne '8073A55DDD245B317338E6AD6FDBBFC70A0B46976C25C2A16068DC60F2C27D46') {throw 'Invalid resvg executable'}
    Copy-Item dist/build/resvg/resvg.exe dist/build/resvg.exe -Force
    Copy-Item dist/build/resvg/resvg.exe dist/resvg.exe -Force
    & .\editor\prepare.ps1
    $refs += @("/reference:$framework\System.Web.Extensions.dll","/reference:dist/build/Microsoft.Web.WebView2.Core.dll","/reference:dist/build/Microsoft.Web.WebView2.Wpf.dll")
    dotnet $roslyn /nologo /nostdlib /target:winexe /platform:x64 /optimize /win32icon:dist/build/folder.ico /out:dist/build/RasmoExplorer.exe /resource:Theme.xaml,Theme.xaml /resource:Grabbing.cur,Grabbing.cur $refs *.cs
    if ($LASTEXITCODE) { throw 'Build failed' }
    $staged = Join-Path $PSScriptRoot 'dist/build/RasmoExplorer.exe'
    $outputPath = Join-Path $PSScriptRoot 'dist/RasmoExplorer.exe'
    if (Test-Path -LiteralPath $outputPath) {
        # Avoid Windows retaining the previous image as a locked ~RF temporary file.
        $probe = [System.IO.File]::Open($outputPath, 'Open', 'ReadWrite', 'None')
        $probe.Dispose()
        [System.IO.File]::Replace($staged, $outputPath, [System.Management.Automation.Language.NullString]::Value)
    } else {
        [System.IO.File]::Move($staged, $outputPath)
    }
    Get-ChildItem -LiteralPath dist -File -Filter 'RasmoExplorer*' |
        Where-Object Name -Match '^RasmoExplorer(?:[-.].+\.(exe|bak|old)|\.exe~RF[0-9a-f]+\.TMP)$' |
        ForEach-Object {
            try { Remove-Item -LiteralPath $_.FullName }
            catch { Write-Warning $_.Exception.Message }
        }
    Get-Item dist/RasmoExplorer.exe | Select-Object FullName,Length
} finally {
    try {
        $stagedFile = 'dist/build/RasmoExplorer.exe'
        if (Test-Path -LiteralPath $stagedFile) { Remove-Item -LiteralPath $stagedFile -Force }
    } finally {
        Pop-Location
    }
}
