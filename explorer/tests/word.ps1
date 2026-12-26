$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot/.."
Add-Type -AssemblyName System.IO.Compression
$base64=node tests/word.mjs
if($LASTEXITCODE){throw 'Word export failed'}
$stream=[IO.MemoryStream]::new([Convert]::FromBase64String($base64))
$zip=[IO.Compression.ZipArchive]::new($stream)
try {
    $reader=[IO.StreamReader]::new($zip.GetEntry('word/document.xml').Open())
    $xml=$reader.ReadToEnd()
    $reader.Dispose()
    if(!$xml.Contains('سلام') -or !$xml.Contains('<w:bidi') -or !$xml.Contains('<w:rtl') -or !$xml.Contains('<w:bCs')){throw 'Missing Persian text, direction or formatting'}
    'PASS Persian DOCX direction and bold'
} finally {$zip.Dispose();$stream.Dispose()}
