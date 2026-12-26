$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot/.."
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path dist/RasmoExplorer.exe))
$flags=[Reflection.BindingFlags]'NonPublic,Static,Public'
$instance=[Reflection.BindingFlags]'NonPublic,Instance,Public'
$root=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ('RasmoFeature-'+[guid]::NewGuid().ToString('N'))))
try {
    $q=$app.GetType('Rasmo.Explorer.NameQuery')
    $query=$q.GetConstructors($instance)[0].Invoke(@('كتاب AND علمي NOT old OR final'))
    $accept=$q.GetMethod('Accept',$instance)
    if(!$accept.Invoke($query,@('کتاب‌علمی.pdf')) -or $accept.Invoke($query,@('کتاب علمی old.pdf')) -or !$accept.Invoke($query,@('Final.pdf'))){throw 'Search mismatch'}
    'PASS Persian text, half spaces, AND OR NOT'
    $file=Join-Path $root.FullName 'book.txt'
    [IO.File]::WriteAllText($file,'book')
    $lock=[IO.File]::Open($file,'Open','ReadWrite','None')
    try {
        $params=[object[]]::new(1);$params[0]=[string[]]@($file)
        $owners=$app.GetType('Rasmo.Explorer.FileOwners').GetMethod('Lookup',$flags).Invoke($null,$params)
        if(!($owners -match "$PID")){throw 'Locker was not identified'}
        'PASS lock owner identification'
    } finally {$lock.Dispose()}
    $folder=[IO.Directory]::CreateDirectory((Join-Path $root.FullName 'sub'))
    $done=[Collections.Generic.List[string]]::new()
    $moved=[Collections.Generic.List[string]]::new()
    $errors=[Collections.Generic.List[string]]::new()
    $progress=[Progress[double]]::new()
    $job=$app.GetType('Rasmo.Explorer.ShellTransfer').GetMethod('Track',$flags).Invoke($null,@([IntPtr]::Zero,$folder.FullName,[string[]]@($file),$false,$done,$moved,$errors,$progress))
    if(!$job.Wait(8000) -or $done.Count -ne 1 -or $errors.Count -gt 0){throw "Transfer failed $errors"}
    'PASS shell operation with progress sink'
    $scan=$app.GetType('Rasmo.Explorer.Scan')
    $skip=[Action]{throw 'Unexpected skipped directory'}
    $token=[Threading.CancellationToken]::None
    $total=$scan.GetMethod('Size',$flags).Invoke($null,@($root.FullName,$token,$skip))
    if($total -ne 8){throw "Size $total"}
    'PASS recursive size'
} finally {
    if($root.Parent.FullName.TrimEnd('\') -eq [IO.Path]::GetTempPath().TrimEnd('\') -and $root.Name -match '^RasmoFeature-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $root.FullName -Recurse -Force
    }
}
