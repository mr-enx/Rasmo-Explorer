param([int]$Rounds=3,[switch]$Document,[string]$SearchRoot,[string]$Needle,[string]$ExpectedPath)
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot/../dist"
Add-Type -AssemblyName PresentationFramework
$env:PATH="$pwd;$env:PATH"
foreach($name in 'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll','RasmoExplorer.exe') {
    $assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path $name))
}
$app=[Windows.Application]::new()
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($app.Dispatcher))
$app.ShutdownMode='OnExplicitShutdown'
$stream=$assembly.GetManifestResourceStream('Theme.xaml')
$app.Resources=[Windows.Markup.XamlReader]::Load($stream)
$stream.Dispose()
$flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
function Read-Field($instance,$name) { $instance.GetType().GetField($name,$flags).GetValue($instance) }
function Invoke-Instance($instance,$method,[object[]]$params) {
    $instance.GetType().GetMethod($method,$flags).Invoke($instance,$params)
}
function Test-SelectionScroll($files,$scroll) {
    $surface=Read-Field $files surface
    $height=$surface.ActualHeight
    $width=$surface.ActualWidth
    $anchor=$files.GetType().GetField('selectionStart',$flags)
    $bottom=[Windows.Point]::new($width-1,$height)
    $top=[Windows.Point]::new($width-1,0)
    $anchor.SetValue($files,[Windows.Point]::new(0,0))
    Invoke-Instance $files UpdateBox @($bottom)
    if((Invoke-Instance $files SelectionScrollStep @($bottom)) -le 0){throw 'Selection did not trigger downward scrolling'}
    $count=$files.SelectionCount
    $scroll.Value=$scroll.Maximum
    Invoke-Instance $files UpdateBox @($bottom)
    if($count -eq $files.Count -or $files.SelectionCount -ne $files.Count){throw 'Selection lost items while scrolling'}
    $scroll.Value=0
    Invoke-Instance $files UpdateBox @($bottom)
    if($files.SelectionCount -ne $count){throw 'Selection did not shrink when the drag was reversed'}
    Invoke-Instance $files ClearGesture @()
    $scroll.Value=$scroll.Maximum
    $anchor.SetValue($files,[Windows.Point]::new(0,$height+$scroll.Value))
    Invoke-Instance $files UpdateBox @($top)
    if((Invoke-Instance $files SelectionScrollStep @($top)) -ge 0){throw 'Selection did not trigger upward scrolling'}
    $scroll.Value=0
    Invoke-Instance $files UpdateBox @($top)
    if($files.SelectionCount -ne $files.Count){throw 'Selection lost items while scrolling up'}
    Invoke-Instance $files ClearGesture @()
    Invoke-Instance $files Select @($null)
    "PASS selection across scroll offsets in $($files.Mode)"
}
function Wait-Layout([int]$ms) {
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[TimeSpan]::FromMilliseconds($ms)
    $timer.Add_Tick({$timer.Stop();$frame.Continue=$false})
    $timer.Start()
    try {[Windows.Threading.Dispatcher]::PushFrame($frame)} catch {Write-Host $_.Exception.ToString();throw}
}
$root=[IO.Directory]::CreateDirectory([IO.Path]::Combine([IO.Path]::GetTempPath(),('RasmoUI-'+[guid]::NewGuid().ToString('N'))))
try {
    foreach($i in 1..218) { [IO.File]::WriteAllText((Join-Path $root.FullName "sample$i.txt"),"text $i") }
    [IO.File]::WriteAllBytes((Join-Path $root.FullName 'preview.png'),[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='))
    [IO.File]::WriteAllText((Join-Path $root.FullName 'broken.jpg'),'test bad image')
    $w=$assembly.GetType('Rasmo.Explorer.Explorer').GetConstructors($flags)[0].Invoke(@($root.FullName,$false,$false,$null))
    $w.GetType().GetField("restoreTabs",$flags).SetValue($w,$false)
    $w.ShowActivated=$false
    $w.ShowInTaskbar=$false
    $w.WindowStartupLocation='Manual'
    $w.Left=-12000
    $w.Show()
    Wait-Layout 1100
    $files=Read-Field $w files
    $mode=$assembly.GetType('Rasmo.Explorer.Mode')
    $search=Read-Field $w search
    if($SearchRoot) {
        $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w View @([Enum]::Parse($mode,'Details'),$false)})
        Wait-Layout 100
        $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w Navigate @($SearchRoot)})
        Wait-Layout 750
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $null=$app.Dispatcher.InvokeAsync([Action]{$search.Text=$Needle})
        do {
            Wait-Layout 80
            $matchesFound=(Read-Field $files items) | Where-Object Path -eq $ExpectedPath
        } until($matchesFound -or $clock.ElapsedMilliseconds -gt 30000 -or !(Read-Field $w treeRequest))
        if(!$matchesFound -or $w.OwnedWindows.Count){throw "Missing $ExpectedPath $((Read-Field $w status).Text)"}
        "PASS $Needle -> $($matchesFound.Path) after $($clock.ElapsedMilliseconds) ms"
        $search.Text=''
        return
    }
    $p=[Diagnostics.Process]::GetCurrentProcess()
    foreach($round in 1..$Rounds) {
        foreach($view in 'Details','ExtraLarge','Large','Medium','Small','List','Tiles','Content','Board','Masonry','Details') {
            $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w View @([Enum]::Parse($mode,$view),$false)})
            if($round -eq 1){Write-Host $view}
            Wait-Layout 80
            if($files.Count -ne 220 -or $files.Mode.ToString() -ne $view){throw "Wrong state $view count $($files.Count)"}
            $w.Width=900
            Wait-Layout 30
            $w.Width=1050
            $w.UpdateLayout()
            $scroll=Read-Field $files scroll
            $scroll.Value=$scroll.Maximum
            $scroll.Value=0
            if($round -eq 1 -and $view -in 'Details','Masonry'){Test-SelectionScroll $files $scroll}
            if($view -eq 'Details'){
                Invoke-Instance $files ResizeColumns @(0,[double]8)
            }
            if($view -eq 'Board'){
                if($round -eq 1) {
                    $board=Read-Field $files gridLayout
                    $cell=[Activator]::CreateInstance($assembly.GetType("Rasmo.Explorer.Cell"))
                    $mark=$assembly.GetType("Rasmo.Explorer.BoardMark").GetConstructors()[0].Invoke(@("Note",$cell,8,8,"Check","#test"))
                    if(!$board.Change($null,$mark)){throw "Unable to save fixture"}
                    Invoke-Instance $files SelectMark @($mark)
                    $all=$files.GetType().GetField("items",$flags).GetValue($files)
                    $dest=$board.GetType().GetConstructors()[0].Invoke(@($root.FullName,$all,5,$null,"test",$false))
                    if(!(Invoke-Instance $files SendSelection @($dest,$true)) -or $dest.Marks.Count -ne 1 -or $board.Marks.Count -ne 0){throw "Board move failed"}
                    'PASS move note between pages'
                    $bitmap=Invoke-Instance $files BoardImage @($true)
                    if($bitmap.PixelWidth -le 0){throw 'Empty export'}
                    "PASS board image $($bitmap.PixelWidth)x$($bitmap.PixelHeight)"
                    $bitmap=$null
                }
                $files.Scale(0.2)
                $files.Scale(2)
                $files.Scale(2.5)
            }
        }
        $search.Text='sample123'
        Wait-Layout 60
        if($files.Count -ne 1){throw "Filter failed"}
        $search.Text=''
        Invoke-Instance $files SelectAllItems @()
        if($files.SelectionCount -ne 220){throw "Selection failed"}
        [gc]::Collect();[gc]::WaitForPendingFinalizers();Wait-Layout 100
        $p.Refresh()
        "Round $round managed MB $([math]::Round([gc]::GetTotalMemory($true)/1MB,1)) private MB $([math]::Round($p.PrivateMemorySize64/1MB,1)) handles $($p.HandleCount)"
    }
    $scroll.Value=125
    $search.Text='sample123'
    Wait-Layout 700
    if($files.Count -ne 1 -or $w.OwnedWindows.Count){throw 'Inline search failed'}
    $search.Text=''
    $nested=[IO.Directory]::CreateDirectory((Join-Path $root.FullName 'projects\Game\frames of heaven'))
    Wait-Layout 750
    $null=$app.Dispatcher.InvokeAsync([Action]{$search.Text='sample';$search.Text='FRam'})
    foreach($i in 1..50){Wait-Layout 100;if(!(Read-Field $w treeRequest)){break}}
    $hits=@(Read-Field $files items)
    if($files.Count -ne 1 -or $hits[0].Path -ne $nested.FullName -or $w.OwnedWindows.Count){throw "Nested search failed $($files.Count) $($hits.Path) $((Read-Field $w status).Text)"}
    $search.Text='sample'
    $search.Text=''
    [IO.Directory]::Delete((Join-Path $root.FullName 'projects'),$true)
    Wait-Layout 900
    if($files.Count -ne 220){throw 'Stale search results'}
    'PASS inline recursive search and cancellation'
    $dupe=Join-Path $root.FullName 'dupe.txt'
    [IO.File]::WriteAllText($dupe,'text 1')
    $job=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w FindDuplicates @()})
    Wait-Layout 1100
    if($job.Task.IsFaulted){throw $job.Task.Exception}
    $found=$w.OwnedWindows[0]
    $results=$found.Content.Children | Where-Object {$_ -is [Windows.Controls.ListBox]}
    if($results.Items.Count -ne 2){throw "Duplicate group mismatch $($results.Items.Count)"}
    $found.Close()
    [IO.File]::Delete($dupe)
    Wait-Layout 650
    'PASS duplicate comparison'
    $search.Text=''
    Invoke-Instance $files SelectAllItems @()
    $scroll.Value=125
    $tab=Read-Field $w current
    $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w NewTab @($root.FullName,$true)})
    Wait-Layout 600
    $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w CloseTab @((Read-Field $w current))})
    Wait-Layout 600
    if((Read-Field $w current) -ne $tab -or $files.Count -ne 220){throw "Tab navigation failed. Count $($files.Count) same tab $((Read-Field $w current) -eq $tab)"}
    if($files.SelectionCount -ne 220 -or [math]::Abs($scroll.Value-125) -gt 1){throw "Selection or scroll mismatch $($files.SelectionCount) $($scroll.Value)"}
    'PASS tab selection and offset'
    $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w NewTab @($root.FullName,$true)})
    Wait-Layout 500
    Invoke-Instance $files SelectAllItems @()
    $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w CloseTab @((Read-Field $w current))})
    Wait-Layout 500
    if($files.SelectionCount -ne 0){throw 'Old selection restored after selection in other tab'}
    'PASS tab switch and restore'
    $source=[Windows.PresentationSource]::FromVisual($w)
    $surface=Read-Field $files surface
    foreach($key in 'Home','Down','PageDown','PageUp','End','Up','Escape','F4','Escape','F5'){
        $event=[Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,$source,0,[Enum]::Parse([Windows.Input.Key],$key))
        $event.RoutedEvent=[Windows.Input.Keyboard]::KeyDownEvent
        if($key -in 'F4','F5' -or ($key -eq 'Escape' -and (Read-Field $w address).IsVisible)){
            $null=$app.Dispatcher.Invoke([Action]{Invoke-Instance $w Keys @($w,$event)})
        } else {$surface.RaiseEvent($event)}
        if(!$event.Handled){throw "Key not handled $key"}
    }
    Wait-Layout 700
    'PASS keyboard navigation and refresh'
    $new=Join-Path $root.FullName 'watch.txt'
    [IO.File]::WriteAllText($new,'hello')
    Wait-Layout 1000
    if($files.Count -ne 221){throw "Create event failed"}
    [IO.File]::AppendAllText($new,'123')
    Wait-Layout 1000
    $entry=(Read-Field $w entries) | Where-Object Path -eq $new
    if($entry.Size -ne 8){throw "Change event failed"}
    [IO.File]::Delete($new)
    Wait-Layout 1000
    if($files.Count -ne 220){throw "Delete event failed"}
    $start=$p.TotalProcessorTime
    Wait-Layout 3000
    $p.Refresh()
    "Idle CPU ms in 3s $(($p.TotalProcessorTime-$start).TotalMilliseconds)"
    'PASS views, resize, scrolling, filtering, selection, watcher'
    if($Document) {
        $profile=Join-Path $root.FullName '.rasmo\test-editor'
        $w.GetType().GetField('documentRoot',$flags).SetValue($w,$profile)
        $null=$app.Dispatcher.InvokeAsync([Action]{Invoke-Instance $w ShowDocument @('')})
        $web=Read-Field $w web
        foreach($i in 1..100){ Wait-Layout 100; if(Read-Field $w webReady){break} }
        if(!(Read-Field $w webReady)){throw "Editor unavailable"}
        Wait-Layout 500
        $auto=$web.CoreWebView2.ExecuteScriptAsync("document.getElementById('title').value='Auto save';document.getElementById('title').dispatchEvent(new Event('input'));true")
        Wait-Layout 1300
        if((Get-Content -Raw -LiteralPath (Join-Path $root.FullName '.rasmo\document.json') | ConvertFrom-Json).title -ne 'Auto save'){throw 'Auto save missing'}
        'PASS document autosave'
        $task=$web.CoreWebView2.ExecuteScriptAsync("document.getElementById('title').value='Rasmo check';document.getElementById('title').dispatchEvent(new Event('input'));true")
        while(!$task.IsCompleted){Wait-Layout 10}
        if($task.Result -ne 'true'){throw 'Editor script failed'}
        $w.Close()
        foreach($i in 1..80){Wait-Layout 100; if(!$w.IsLoaded){break}}
        if($w.IsLoaded){throw 'Editor close timed out'}
        $w=$null
        if((Get-Content -Raw -LiteralPath (Join-Path $root.FullName '.rasmo\document.json') | ConvertFrom-Json).title -ne 'Rasmo check'){throw 'Last change missing'}
        'PASS editor saves last keystroke on close'
        Wait-Layout 1500
    }
} finally {
    if($w){$w.Close()}
    $app.Shutdown()
    if($root.Parent.FullName.TrimEnd('\') -eq [IO.Path]::GetTempPath().TrimEnd('\') -and $root.Name -match '^RasmoUI-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $root.FullName -Recurse -Force
    }
}
