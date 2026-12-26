using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace Rasmo.Explorer;

static class DriveTools
{
    [DllImport("shell32.dll")] static extern uint SHFormatDrive(IntPtr owner,uint drive,uint format,uint options);

    static bool IsRoot(string path)=>path.Length==3 && path[1]==':' && path[2]=='\\' &&
        char.ToUpperInvariant(path[0]) is >= 'A' and <= 'Z';
    internal static bool CanFormat(string path) {
        if(!IsRoot(path) || Files.Same(path,Path.GetPathRoot(Environment.SystemDirectory))) return false;
        return new DriveInfo(path).DriveType is DriveType.Fixed or DriveType.Removable;
    }
    static void Format(Window owner,string root) {
        if(!CanFormat(root)) throw new IOException("Windows cannot format this drive.");
        uint result=SHFormatDrive(new WindowInteropHelper(owner).Handle,(uint)(char.ToUpperInvariant(root[0])-'A'),0xFFFF,0);
        if(result==0xFFFFFFFF || result==0xFFFFFFFD) throw new IOException("Windows could not format "+root);
    }
    static void Launch(string program,string arguments="") {
        using var process=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,program),arguments){UseShellExecute=true});
    }
    static bool OffersEject(Window owner,DriveInfo drive) {
        if(drive.DriveType is DriveType.Removable or DriveType.CDRom) return true;
        if(!CanFormat(drive.Name)) return false;
        // External SSDs can report DriveType.Fixed.
        try {return ShellCommands.WithMenu(owner,new[]{drive.Name},findVerb:"eject")!=0;}
        catch(COMException) {return false;}
    }
    static void Eject(string root) {
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true));
        try {
            dynamic disk=shell.NameSpace(17).ParseName(root);
            if(disk==null) throw new IOException("Drive unavailable.");
            disk.InvokeVerb("Eject");
        } finally {Marshal.ReleaseComObject(shell);}
    }
    internal static AppMenu Menu(Explorer owner,string path,Action open) {
        var menu=new AppMenu();
        var hwnd=new WindowInteropHelper(owner).Handle;
        void Add(string name,string icon,Action run,bool available=true) {
            menu.AddCommand(name,icon,()=>{
                try {run();}
                catch(Exception ex) {MessageBox.Show(owner,ex.Message,name);}
                finally {owner.DrivesChanged();}
            },available);
        }
        var disk=new DriveInfo(path);
        bool local=disk.DriveType is DriveType.Fixed or DriveType.Removable;
        Add("Open","\uE8B7",open);
        if(OffersEject(owner,disk))
            Add("Eject","\uE7F5",()=>{owner.LeaveDrive(path);Eject(path);});
        if(local) {
            Add("Format…","\uE74D",()=>{owner.LeaveDrive(path);Format(owner,path);},CanFormat(path));
            menu.AddDivider();
            Add("Error checking and tools…","\uE9D9",()=>ItemShell.Properties(hwnd,path,"Tools"));
            Add("Optimize Drives…","\uE9F5",()=>Launch("dfrgui.exe"));
            Add("Disk Cleanup…","\uE74D",()=>Launch("cleanmgr.exe","/d "+path.Substring(0,2)));
        }
        Add("Disk Management…","\uE7F8",()=>Launch("diskmgmt.msc"));
        menu.AddDivider();
        Add("Properties","\uE946",()=>ItemShell.Properties(hwnd,path));
        Add("Windows Shell…","\uE712",()=>ShellCommands.WithMenu(owner,new[]{path}));
        return menu;
    }
    internal static async void Mount(Explorer owner,string path) {
        try {
            if(!Files.Same(Path.GetExtension(path),".iso") || !File.Exists(path)) throw new IOException("ISO file unavailable.");
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")) {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                Arguments="-NoProfile -NonInteractive -Command \"try { Mount-DiskImage -ImagePath $env:RASMO_ISO_PATH -StorageType ISO -ErrorAction Stop | Out-Null } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }\""
            };
            info.EnvironmentVariables["RASMO_ISO_PATH"]=path;
            using var process=Process.Start(info);
            var error=await process.StandardError.ReadToEndAsync();
            await Task.Run(()=>process.WaitForExit());
            if(process.ExitCode!=0) throw new IOException(string.IsNullOrWhiteSpace(error)?"Windows could not mount this image.":error);
            owner.DrivesChanged();
        } catch(Exception ex) {if(owner.IsLoaded) MessageBox.Show(owner,ex.Message,"Mount ISO");}
    }
}
