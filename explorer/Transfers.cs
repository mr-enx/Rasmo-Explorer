using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

static class FileOwners {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Owner {
        public uint pid;
        public System.Runtime.InteropServices.ComTypes.FILETIME start;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string app;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string service;
        public uint kind,status,session;
        public int restartable;
    }
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)] static extern int RmStartSession(out uint handle,uint flags,StringBuilder key);
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)] static extern int RmRegisterResources(uint handle,uint count,string[] names,uint p,IntPtr processes,uint n,IntPtr services);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint handle,out uint needed,ref uint count,[In,Out] Owner[] owners,out uint reasons);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint handle);
    internal static string[] Lookup(string[] paths) {
        if(paths.Length==0) return Array.Empty<string>();
        if(RmStartSession(out var handle,0,new StringBuilder(33))!=0) throw new IOException("Windows could not start a lock check.");
        try {
            if(RmRegisterResources(handle,(uint)paths.Length,paths,0,IntPtr.Zero,0,IntPtr.Zero)!=0)
                throw new IOException("Windows could not inspect the selected files.");
            uint count=0;
            Owner[] entries=null;
            for(int i=0;i<4;i++) {
                int code=RmGetList(handle,out var required,ref count,entries,out _);
                if(code==0) return (entries??Array.Empty<Owner>()).Take((int)count).Select(item=>{
                    string name=item.app;
                    if(string.IsNullOrEmpty(name)) try{using var p=Process.GetProcessById((int)item.pid);name=p.ProcessName;}catch(Exception){}
                    return $"{name} (PID {item.pid})";
                }).Distinct().ToArray();
                if(code!=234) break;
                count=required;entries=new Owner[count];
            }
            throw new IOException("Windows could not list the processes using this file.");
        } finally {RmEndSession(handle);}
    }
    internal static bool Confirm(Window owner,IEnumerable<string> paths,string action,bool inspect=false) {
        try {
            var names=paths.Where(File.Exists).ToArray();
            if(names.Length==0) return true;
            var apps=Lookup(names);
            if(inspect || apps.Length!=0) {
                var message=string.Join("\n",names.Take(4))+(names.Length>4?"\n…":"")+"\n\n"+
                    (apps.Length==0?"No application reported by Windows.":"In use by\n"+string.Join("\n",apps));
                if(inspect) {MessageBox.Show(owner,message,"File in use");return false;}
                return MessageBox.Show(owner,message+"\n\nTry to "+action+" anyway? No programs will be closed.",
                    "File in use",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
            }
        } catch(Exception ex) {
            if(inspect){MessageBox.Show(owner,ex.Message,"File in use");return false;}
            return MessageBox.Show(owner,ex.Message+"\nTry to "+action+" anyway?","File in use",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        }
        return true;
    }
}

sealed partial class Explorer {
    readonly SemaphoreSlim transferLine=new(1,1);
    readonly TextBlock transferLabel=Text("",12,"77CFFF");
    sealed class Job {
        internal readonly CancellationTokenSource Cancel=new();
        internal readonly string Name;
        internal Job(string name) {Name=name;}
    }
    readonly List<Job> jobs=new();
    void ShowQueue() {
        var menu=new AppMenu{PlacementTarget=transferLabel};
        foreach(var job in jobs) {
            var active=job==jobs[0];
            menu.AddCommand((active?"Active   ":"Remove from queue   ")+job.Name,active?"\uE768":"\uE711",()=>{
                if(jobs.Contains(job) && jobs[0]!=job) job.Cancel.Cancel();
            },!active);
        }
        if(menu.Items.Count>0) menu.IsOpen=true;
    }
    string transferStatus;
    void DisplayJobs() {
        transferLabel.Text=jobs.Count==0?"":transferStatus+(jobs.Count>1?$" · {jobs.Count-1} queued":"");
        transferLabel.ToolTip=string.Join("\n",jobs.Select(j=>j.Name));
    }
    async Task RunTransfer(string folder,string[] sources,bool move,List<string> completed,List<string> movedFrom,List<string> failures) {
        if(!FileOwners.Confirm(this,sources,move?"move":"copy")) return;
        long bytes=0;
        using var cancel=new CancellationTokenSource();
        var token=cancel.Token;
        _=Task.Run(()=>{
            try {
                long sum=0;
                foreach(var path in sources) {
                    token.ThrowIfCancellationRequested();
                    sum+=Scan.Size(path,token,()=>{});
                }
                Interlocked.Exchange(ref bytes,sum);
            } catch(Exception ex) when(ex is IOException or OperationCanceledException or UnauthorizedAccessException) {}
        });
        var watch=Stopwatch.StartNew();
        var progress=new Progress<double>(p=>{
            if(token.IsCancellationRequested || p<=0 || p>1) return;
            double seconds=Math.Max(.01,watch.Elapsed.TotalSeconds);
            long total=Interlocked.Read(ref bytes);
            var eta=TimeSpan.FromSeconds(Math.Min(864000,seconds*(1-p)/p));
            transferStatus=$"{(move?"Moving":"Copying")} {p:P0}"+
                (total>0?$" · ~{FileView.Bytes((long)(total*p/seconds))}/s":"")+$" · ~{Math.Ceiling(eta.TotalSeconds):N0}s left";
            DisplayJobs();
        });
        try {
            await ShellTransfer.Track(new System.Windows.Interop.WindowInteropHelper(this).Handle,folder,sources,move,completed,movedFrom,failures,progress);
        } finally {cancel.Cancel();}
    }
}
