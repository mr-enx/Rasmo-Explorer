using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    readonly DispatcherTimer folderTimer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(350)};
    FileSystemWatcher watcher;
    int pendingReads;
    bool refreshRunning,initialRead;
    DateTime nextCheck;

    void InitUpdates() {
        folderTimer.Tick+=(_,_)=>CheckFolder();
        Closed+=(_,_)=>{
            folderTimer.Stop();
            watcher?.Dispose();
            loading?.Cancel();
            binLifetime.Cancel();
        };
        Activated+=(_,_)=>RequestUpdate();
    }
    void RequestUpdate()=>Interlocked.Exchange(ref pendingReads,1);
    void WatchFolder(string path) {
        watcher?.Dispose();
        watcher=null;
        initialRead=true;
        nextCheck=DateTime.UtcNow.AddSeconds(12);
        Interlocked.Exchange(ref pendingReads,0);
        folderTimer.Start();
        if(path==Files.Home || path==Files.PC || path==Files.Bin) return;
        try {
            watcher=new FileSystemWatcher(path) {
                NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|
                    NotifyFilters.Size|NotifyFilters.Attributes
            };
            watcher.Created+=FolderEvent;
            watcher.Deleted+=FolderEvent;
            watcher.Changed+=FolderEvent;
            watcher.Renamed+=FolderEvent;
            watcher.Error+=(_,_)=>RequestUpdate();
            watcher.EnableRaisingEvents=true;
        } catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            watcher?.Dispose();
            watcher=null;
        }
    }
    void FolderEvent(object sender,FileSystemEventArgs change) {
        if(!Files.Same(change.Name,FolderData.Name) || change is RenamedEventArgs) RequestUpdate();
    }
    bool DeferUpdate=>initialRead || copying || !IsEnabled || activeDocument!=null ||
        files.BoardGestureActive || files.TypingNote || files.TypingFrame ||
        Mouse.Captured!=null || menu?.IsOpen==true;
    async void CheckFolder() {
        if(current==null || refreshRunning || DeferUpdate) return;
        if(Interlocked.Exchange(ref pendingReads,0)==0 && DateTime.UtcNow<nextCheck) return;
        var path=current.Path;
        var token=loading.Token;
        refreshRunning=true;
        nextCheck=DateTime.UtcNow.AddSeconds(path==Files.Bin?12:watcher==null?4:30);
        try {
            var result=path==Files.Bin ? await ReadBinAsync() : await Task.Run(()=>Files.Read(path,token),token);
            if(token.IsCancellationRequested) return;
            if(DeferUpdate) {RequestUpdate();return;}
            var emptyMessage=path==Files.Bin?"Recycle Bin is empty.":EmptyFolderMessage;
            if(entries.Length==result.Length && new HashSet<Entry>(entries).SetEquals(result) &&
                (result.Length!=0 || empty==emptyMessage)) return;
            entries=result;
            empty=emptyMessage;
            if(path==Files.PC || path==Files.Home) {
                drives=result.Where(e=>Path.GetDirectoryName(e.Path)==null).ToArray();
                Sidebar();
            }
            boardLayout=null;
            files.RefreshVisible(()=>Display(true));
            UpdateSelection();
        } catch(OperationCanceledException) {}
          catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {
            if(!token.IsCancellationRequested && path==Files.Bin) {status.Text=ex.Message;return;}
            if(!token.IsCancellationRequested && (entries.Length>0 || empty==EmptyFolderMessage)) {
                entries=Array.Empty<Entry>();
                boardLayout=null;
                empty="This location is unavailable.";
                Display();
                UpdateSelection();
            }
        } finally {refreshRunning=false;}
    }

    internal void LeaveDrive(string root) {
        if(current.Path.StartsWith(root,StringComparison.OrdinalIgnoreCase)) Navigate(Files.PC);
    }

    bool driveChangePending;
    internal async void DrivesChanged() {
        if(driveChangePending) return;
        driveChangePending=true;
        try {
            await Task.Delay(450);
            if(!IsLoaded) return;
            var found=await Task.Run(Files.Drives);
            if(!IsLoaded) return;
            drives=found;
            Sidebar();
            RequestUpdate();
        } catch(IOException) {RequestUpdate();}
        finally {driveChangePending=false;}
    }
}

sealed partial class FileView
{
    internal void RefreshVisible(Action display) {
        var camera=CurrentView;
        var offset=scroll.Value;
        var paths=new HashSet<string>(items.Where(IsSelected).Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
        var marks=board?SelectedMarks().ToArray():Array.Empty<BoardMark>();
        display();
        var selected=items.Where(f=>paths.Contains(f.Path)).ToArray();
        if(board && gridLayout!=null) {
            SetBoardSelection(selected,gridLayout.Marks.Where(m=>marks.Contains(m)).ToArray());
            SetCamera(camera);
        } else {
            SetSelection(selected);
            scroll.Value=offset;
        }
        RefreshSelection();
    }
}
