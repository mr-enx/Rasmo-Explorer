using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Rasmo.Explorer;

static class ShellTransfer
{
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IntPtr item);

    static IntPtr Item(string path) {
        var iid=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out var item);
        return item;
    }

    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation {
        void Advise(IProgressSink sink,out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(IntPtr message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item,IntPtr name,IntPtr sink);
        void RenameItems(IntPtr items,IntPtr name);
        void MoveItem(IntPtr item,IntPtr folder,[MarshalAs(UnmanagedType.LPWStr)] string name,IProgressSink sink);
        void MoveItems(IntPtr items,IntPtr folder);
        void CopyItem(IntPtr item,IntPtr folder,[MarshalAs(UnmanagedType.LPWStr)] string name,IProgressSink sink);
        void CopyItems(IntPtr items,IntPtr folder);
        void DeleteItem(IntPtr item,IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr folder,uint attributes,IntPtr name,IntPtr template,IntPtr sink);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressSink {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags,IntPtr item,IntPtr name);
        void PostRenameItem(uint flags,IntPtr item,IntPtr name,int result,IntPtr created);
        void PreMoveItem(uint flags,IntPtr item,IntPtr folder,IntPtr name);
        void PostMoveItem(uint flags,IntPtr item,IntPtr folder,IntPtr name,int result,IntPtr created);
        void PreCopyItem(uint flags,IntPtr item,IntPtr folder,IntPtr name);
        void PostCopyItem(uint flags,IntPtr item,IntPtr folder,IntPtr name,int result,IntPtr created);
        void PreDeleteItem(uint flags,IntPtr item);
        void PostDeleteItem(uint flags,IntPtr item,int result,IntPtr created);
        void PreNewItem(uint flags,IntPtr folder,IntPtr name);
        void PostNewItem(uint flags,IntPtr folder,IntPtr name,IntPtr template,uint attributes,int result,IntPtr created);
        void UpdateProgress(uint total,uint done);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    // One callback per queued root keeps undo and board positions in selection order.
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    sealed class Transfer : IProgressSink {
        internal string Source,Target;
        internal bool Done;
        public void PostMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr created) {
            Done=hr>=0 && created!=IntPtr.Zero;
        }
        public void PostCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr created) {
            Done=hr>=0 && created!=IntPtr.Zero;
        }
        public void StartOperations() {}
        public void FinishOperations(int hr) {}
        public void PreRenameItem(uint f,IntPtr i,IntPtr n) {}
        public void PostRenameItem(uint f,IntPtr i,IntPtr n,int hr,IntPtr c) {}
        public void PreMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n) {}
        public void PreCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n) {}
        public void PreDeleteItem(uint f,IntPtr i) {}
        public void PostDeleteItem(uint f,IntPtr i,int hr,IntPtr c) {}
        public void PreNewItem(uint f,IntPtr d,IntPtr n) {}
        public void PostNewItem(uint f,IntPtr d,IntPtr n,IntPtr t,uint a,int hr,IntPtr c) {}
        internal IProgress<double> Progress;
        int previous=-1;
        public void UpdateProgress(uint total,uint done) {
            if(total==0 || Progress==null) return;
            int part=(int)(1000d*done/total);
            if(part==previous) return;
            previous=part;
            Progress.Report((double)done/total);
        }
        public void ResetTimer() {}
        public void PauseTimer() {}
        public void ResumeTimer() {}
    }

    internal static Task Run(IntPtr owner,string folder,string[] sources,bool move,List<string> completed,List<string> movedFrom,List<string> failures) {
        return Track(owner,folder,sources,move,completed,movedFrom,failures,null);
    }
    internal static Task Track(IntPtr owner,string folder,string[] sources,bool move,List<string> completed,List<string> movedFrom,List<string> failures,IProgress<double> progress) {
        var finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker=new Thread(()=>{
            try {
                Execute(owner,folder,sources,move,completed,movedFrom,failures,progress);
                finished.SetResult(true);
            } catch(Exception ex) {finished.SetException(new IOException(ex.Message,ex));}
        });
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return finished.Task;
    }

    static void Execute(IntPtr owner,string folder,string[] sources,bool move,List<string> completed,List<string> movedFrom,List<string> failures,IProgress<double> progress) {
        var operation=(IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
        var queued=new List<Transfer>();
        var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr destination=IntPtr.Zero;
        try {
            folder=Files.TransferPath(folder);
            destination=Item(folder);
            operation.SetOwnerWindow(owner);
            operation.SetOperationFlags(0);
            foreach(var path in sources) {
                try {
                    var source=Files.TransferPath(path).TrimEnd('\\');
                    var name=Path.GetFileName(source);
                    if(string.IsNullOrEmpty(name) || Path.GetDirectoryName(source)==null)
                        throw new IOException("Choose an item inside the drive.");
                    var target=Path.Combine(folder,name);
                    if(target.StartsWith(source+"\\",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("A folder cannot be transferred into itself.");
                    bool directory=(File.GetAttributes(source)&FileAttributes.Directory)!=0;
                    for(int i=2;File.Exists(target) || Directory.Exists(target) || !reserved.Add(target);i++) {
                        if(move) throw new IOException("Name already in use: "+target);
                        if(i>10000) throw new IOException("No available file name.");
                        target=Path.Combine(folder,directory?$"{name} ({i})":$"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
                    }
                    var transfer=new Transfer{Source=source,Target=target};
                    var item=Item(source);
                    try {
                        if(move) operation.MoveItem(item,destination,null,transfer);
                        else operation.CopyItem(item,destination,Path.GetFileName(target),transfer);
                        queued.Add(transfer);
                    } finally {Marshal.Release(item);}
                } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or ExternalException) {
                    failures.Add(path+"  "+ex.Message);
                }
            }
            if(queued.Count==0) return;
            uint cookie=0;
            if(progress!=null) operation.Advise(new Transfer{Progress=progress},out cookie);
            int result=operation.PerformOperations();
            if(cookie!=0) operation.Unadvise(cookie);
            operation.GetAnyOperationsAborted(out bool aborted);
            foreach(var transfer in queued) {
                if(!transfer.Done || (move && (File.Exists(transfer.Source) || Directory.Exists(transfer.Source)))) continue;
                completed.Add(transfer.Target);
                if(move) movedFrom.Add(transfer.Source);
            }
            if(result<0 && !aborted) failures.Add(Marshal.GetExceptionForHR(result).Message);
        } finally {
            if(destination!=IntPtr.Zero) Marshal.Release(destination);
            Marshal.ReleaseComObject(operation);
        }
    }
}
