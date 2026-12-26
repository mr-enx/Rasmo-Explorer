using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32.SafeHandles;
using Microsoft.VisualBasic.FileIO;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    static long sequence;
    sealed record Edit(Action Back,Action Forward,bool ShellWork) { public long Stamp=++sequence; }
    readonly Stack<Edit> undo=new(),redo=new();

    void Remember(Action back,Action forward,bool shellWork=false) {
        undo.Push(new(back,forward,shellWork));
        redo.Clear();
        foreach(var journal in histories.Values)
            journal.Steps.RemoveRange(journal.Index+1,journal.Steps.Count-journal.Index-1);
        UpdateTravel();
    }
    bool historyBusy;
    internal async void NavigateHistory(int direction) {
        if(BoardGestureActive || historyBusy) return;
        bool back=direction<0;
        var source=back?undo:redo;
        if(history!=null) {
            motion.Stop();
            Checkpoint();
            int i=history.Index;
            long stamp=back ? (i>0?history.Steps[i].Stamp:0) :
                (i+1<history.Steps.Count?history.Steps[i+1].Undone:0);
            if(stamp>0 && (source.Count==0 || stamp>source.Peek().Stamp)) {Travel(direction);return;}
        }
        if(source.Count==0) return;
        var edit=source.Peek();
        try {
            foreach(var tile in visible.Values) MediaCard.Release(tile);
            var run=back?edit.Back:edit.Forward;
            if(edit.ShellWork) {
                historyBusy=true;
                var owner=Window.GetWindow(this);
                owner.IsEnabled=false;
                try {
                    var done=new System.Threading.Tasks.TaskCompletionSource<bool>();
                    var worker=new System.Threading.Thread(()=>{
                        try {run();done.SetResult(true);}
                        catch(Exception ex) {done.SetException(ex);}
                    });
                    worker.SetApartmentState(System.Threading.ApartmentState.STA);
                    worker.Start();
                    await done.Task;
                } finally {historyBusy=false;owner.IsEnabled=true;}
            } else run();
            source.Pop();
            edit.Stamp=++sequence;
            (back?redo:undo).Push(edit);
        } catch(Exception ex) {
            MessageBox.Show(Window.GetWindow(this),ex.Message,back?"Undo":"Redo");
        } finally {UpdateTravel();Transferred?.Invoke();}
    }

    internal static string[] BatchNames(string[] paths,string name)=>paths.Select((p,i)=>
        Path.Combine(Path.GetDirectoryName(p),name+(i==0?"":"_"+i)+(Directory.Exists(p)?"":Path.GetExtension(p)))).ToArray();

    // A path alone is insufficient if another program replaces an item.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint sharing,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,[Out] uint[] info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle handle,StringBuilder buffer,uint size,uint flags);
    internal static string Identity(string path) {
        using var handle=CreateFile(Files.Win32Path(path),0,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        var data=new uint[13];
        return !handle.IsInvalid && GetFileInformationByHandle(handle,data)?$"{data[7]}:{data[11]}:{data[12]}":null;
    }
    static void CheckItem(string path,string id) {
        if(id==null || Identity(path)!=id) throw new IOException("Item missing or replaced:\n"+path);
    }
    static void RequireFree(string path) {
        if(File.Exists(path) || Directory.Exists(path)) throw new IOException("Name already in use:\n"+path);
    }
    void MoveBatch(string[] from,string[] to,string[] ids,bool rename) {
        var originals=new HashSet<string>(from,StringComparer.OrdinalIgnoreCase);
        var targets=new HashSet<string>(to,StringComparer.OrdinalIgnoreCase);
        if(targets.Count!=to.Length) throw new IOException("Duplicate names.");
        for(int i=0;i<from.Length;i++) {
            CheckItem(from[i],ids[i]);
            if(!rename || !originals.Contains(to[i])) RequireFree(to[i]);
            if(Files.Same(Path.GetFileName(to[i]),FolderData.Name)) throw new IOException("Reserved folder name.");
        }
        var changes=new Stack<(int index,string from,string to)>();
        void Move(int index,string a,string b) {
            bool copied=PathMove.Move(a,b);
            changes.Push((index,a,b));
            if(copied) ids[index]=Identity(b);
        }
        try {
            var pending=(string[])from.Clone();
            // Stage overlapping names, including case-only changes.
            if(rename) for(int i=0;i<from.Length;i++) {
                if(from[i]==to[i] || !targets.Contains(from[i])) continue;
                pending[i]=Path.Combine(Path.GetDirectoryName(from[i]),Guid.NewGuid().ToString("N"));
                Move(i,from[i],pending[i]);
            }
            for(int i=0;i<from.Length;i++) if(pending[i]!=to[i]) Move(i,pending[i],to[i]);
            if(rename && board && gridLayout!=null && items.Any(e=>originals.Contains(e.Path)) &&
               !gridLayout.SaveNames(from.Zip(to,(a,b)=>(a,b)).ToDictionary(x=>x.a,x=>x.b,StringComparer.OrdinalIgnoreCase)))
                throw new IOException(gridLayout.Error??"Cannot save the renamed board items.");
        } catch(Exception ex) {
            var errors=new List<string>{ex.Message};
            foreach(var change in changes) {
                try {
                    if(PathMove.Move(change.to,change.from)) ids[change.index]=Identity(change.from);
                }
                catch(Exception error) {errors.Add(change.to+": "+error.Message);}
            }
            throw new IOException(string.Join("\n",errors),ex);
        }
    }
    internal void RenamePaths(string[] from,string[] to) {
        var ids=from.Select(Identity).ToArray();
        MoveBatch(from,to,ids,true);
        Remember(()=>MoveBatch(to,from,ids,true),()=>MoveBatch(from,to,ids,true));
    }
    internal void RecordMove(string[] from,string[] to) {
        var ids=to.Select(Identity).ToArray();
        Remember(()=>MoveBatch(to,from,ids,false),()=>MoveBatch(from,to,ids,false));
    }

    sealed class Recycled {
        readonly string path,id;
        readonly bool folder;
        string location;
        public Recycled(string path) {this.path=path;id=Identity(path);folder=Directory.Exists(path);}
        public void Delete() {
            CheckItem(path,id);
            if(!CanRestore(path)) throw new IOException("Recycle Bin unavailable for "+path);
            using var handle=CreateFile(path,0,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
            if(folder) FileSystem.DeleteDirectory(path,UIOption.OnlyErrorDialogs,RecycleOption.SendToRecycleBin,UICancelOption.ThrowException);
            else FileSystem.DeleteFile(path,UIOption.OnlyErrorDialogs,RecycleOption.SendToRecycleBin,UICancelOption.ThrowException);
            // The Windows shell moves an item to a new name on the same volume.
            // Keep the handle only through that move so we can resolve it directly.
            location=null;
            var buffer=new StringBuilder(32768);
            if(!handle.IsInvalid && GetFinalPathNameByHandle(handle,buffer,(uint)buffer.Capacity,0)>0) {
                var final=buffer.ToString();
                if(final.StartsWith(@"\\?\")) location=final.Substring(4);
            }
        }
        static bool CanRestore(string path)=>!path.StartsWith(@"\\") && new DriveInfo(path).DriveType==DriveType.Fixed;
        public void Restore() {
            RequireFree(path);
            if(!Directory.Exists(Path.GetDirectoryName(path))) throw new IOException("Original folder is missing: "+path);
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true));
            dynamic bin=shell.NameSpace(10);
            if(location!=null && Identity(location)==id) {
                dynamic direct=bin.ParseName(location);
                if(direct!=null && Identity((string)direct.Path)==id) {RestoreItem(direct);return;}
            }
            foreach(dynamic item in bin.Items()) {
                string recycled=item.Path;
                if(string.IsNullOrEmpty(recycled) || Identity(recycled)!=id) continue;
                RestoreItem(item);
                return;
            }
            throw new IOException("This item is no longer available in the Recycle Bin:\n"+path);
        }
        void RestoreItem(dynamic item) {
                item.InvokeVerb("undelete");
                for(int i=0;i<100 && Identity(path)!=id;i++) System.Threading.Thread.Sleep(20);
                CheckItem(path,id);
        }
    }
    static void RecycleBatch(Recycled[] batch,bool remove) {
        int done=0;
        try {
            foreach(var item in batch) {
                if(remove) item.Delete();else item.Restore();
                done++;
            }
        } catch {
            while(done>0) {var item=batch[--done];if(remove) item.Restore();else item.Delete();}
            throw;
        }
    }
    internal void RecordCreation(string[] paths) {
        var batch=paths.Select(p=>new Recycled(p)).ToArray();
        Remember(()=>RecycleBatch(batch,true),()=>RecycleBatch(batch,false),true);
    }
    internal void RecyclePaths(string[] paths) {
        var batch=paths.Select(p=>new Recycled(p)).ToArray();
        RecycleBatch(batch,true);
        Remember(()=>RecycleBatch(batch,false),()=>RecycleBatch(batch,true),true);
    }
}
