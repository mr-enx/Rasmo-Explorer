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
        StateChanged+=(_,_)=>{
            if(WindowState==System.Windows.WindowState.Minimized) folderTimer.Stop();
            else if(current!=null) folderTimer.Start();
        };
        Activated+=(_,_)=>{if(watcher==null || DateTime.UtcNow>=nextCheck) RequestUpdate();};
    }
    readonly object updateLock=new();
    readonly HashSet<string> changedPaths=new(StringComparer.OrdinalIgnoreCase);
    bool rescan;
    void RequestUpdate() {
        lock(updateLock) {rescan=true;pendingReads=1;}
    }
    static Entry[] PatchChanges(string path,Entry[] previous,string[] paths,CancellationToken token) {
        var pending=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
        var types=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var next=(Entry[])previous.Clone();
        for(int i=0;i<next.Length && pending.Count!=0;i++) {
            var old=next[i];
            if(!pending.Remove(old.Path)) continue;
            token.ThrowIfCancellationRequested();
            FileSystemInfo info=old.Folder?new DirectoryInfo(old.Path):new FileInfo(old.Path);
            if(!info.Exists) return Files.Read(path,token);
            var entry=Files.FromInfo(info,types,Files.ShowHidden,Files.Extensions);
            if(entry==null) return Files.Read(path,token);
            next[i]=entry;
        }
        return pending.Count==0?next:Files.Read(path,token);
    }
    void WatchFolder(string path) {
        watcher?.Dispose();
        watcher=null;
        initialRead=true;
        nextCheck=DateTime.UtcNow.AddSeconds(12);
        lock(updateLock) {pendingReads=0;changedPaths.Clear();rescan=false;}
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
            Diagnostics.Record("folder-watch",ex);
        }
    }
    void FolderEvent(object sender,FileSystemEventArgs change) {
        if(sender!=watcher || (Files.Same(change.Name,FolderData.Name) && change is not RenamedEventArgs)) return;
        lock(updateLock) {
            if(change.ChangeType!=WatcherChangeTypes.Changed || changedPaths.Count>=64) rescan=true;
            else changedPaths.Add(change.FullPath);
            pendingReads=1;
        }
    }
    bool DeferUpdate=>initialRead || copying || !IsEnabled || activeDocument!=null ||
        files.BoardGestureActive || files.TypingNote || files.TypingFrame || files.Renaming ||
        Mouse.Captured!=null || menu?.IsOpen==true;
    async void CheckFolder() {
        if(current==null || refreshRunning || DeferUpdate) return;
        if(WindowState==System.Windows.WindowState.Minimized) return;
        string[] changes;
        lock(updateLock) {
            if(pendingReads==0 && DateTime.UtcNow<nextCheck) return;
            changes=rescan || DateTime.UtcNow>=nextCheck ? Array.Empty<string>() : changedPaths.ToArray();
            changedPaths.Clear();pendingReads=0;rescan=false;
        }
        var path=current.Path;
        var token=loading.Token;
        refreshRunning=true;
        nextCheck=DateTime.UtcNow.AddSeconds(path==Files.Bin?12:watcher==null?4:30);
        try {
            var previous=entries;
            var field=current.Sort;
            var desc=current.Desc;
            var bin=path==Files.Bin ? await ReadBinAsync() : null;
            var data=await Task.Run(()=>{
                var list=bin??(changes.Length==0?Files.Read(path,token):PatchChanges(path,previous,changes,token));
                token.ThrowIfCancellationRequested();
                bool same=previous.Length==list.Length && (previous.SequenceEqual(list) ||
                    new HashSet<Entry>(previous).SetEquals(list));
                return (list,same,order:same?null:Order(list,field,desc,path));
            },token);
            var result=data.list;
            if(token.IsCancellationRequested) return;
            if(DeferUpdate || previous!=entries) {RequestUpdate();return;}
            var emptyMessage=path==Files.Bin?"Recycle Bin is empty.":EmptyFolderMessage;
            if(data.same && (result.Length!=0 || empty==emptyMessage)) return;
            RememberOrder(result,data.order??result,field,desc);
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
            if(!token.IsCancellationRequested && changes.Length>0) {RequestUpdate();return;}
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
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(Selected!=null) paths.Add(Selected.Path);
        else foreach(var f in groupSelection) paths.Add(f.Path);
        var marks=board?SelectedMarks().ToArray():Array.Empty<BoardMark>();
        display();
        var selected=paths.Count==0?Array.Empty<Entry>():items.Where(f=>paths.Contains(f.Path)).ToArray();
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
