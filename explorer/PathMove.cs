using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.6.2")]

namespace Rasmo.Explorer;

static class PathMove
{
    const int DifferentVolume=17;
    sealed record Original(string Path,FileAttributes Attributes,string Identity,DateTime Modified);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool MoveFileEx(string source,string target,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateDirectory(string path,IntPtr security);

    // Report whether the move created a new filesystem identity.
    internal static bool Move(string source,string target) {
        source=Files.TransferPath(source).TrimEnd('\\');
        target=Files.TransferPath(target);
        if(Path.GetDirectoryName(source)==null) throw new IOException("Choose an item inside the drive.");
        if(Path.GetDirectoryName(target.TrimEnd('\\'))==null) throw new IOException("Choose a destination inside the drive.");
        target=target.TrimEnd('\\');
        if(source==target || target.StartsWith(source+"\\",StringComparison.OrdinalIgnoreCase))
            throw new IOException("An item cannot be moved into itself.");
        if(MoveFileEx(Files.Win32Path(source),Files.Win32Path(target),0)) return false;
        int error=Marshal.GetLastWin32Error();
        if(error!=DifferentVolume) throw new IOException(new Win32Exception(error).Message);

        if(File.Exists(target) || Directory.Exists(target)) throw new IOException("Name already in use:\n"+target);
        var staging=Path.Combine(Path.GetDirectoryName(target),".rasmo-move-"+Guid.NewGuid().ToString("N"));
        if(!CreateDirectory(Files.Win32Path(staging),IntPtr.Zero)) throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        var copy=Path.Combine(staging,Path.GetFileName(target));
        var originals=new List<Original>();
        try {
            CopyItem(source,copy,originals);
            if(!MoveFileEx(Files.Win32Path(copy),Files.Win32Path(target),0)) throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        } finally {DeleteStaging(staging);}

        try {
            // Delete only the entries that were copied. A new child keeps its parent in place.
            foreach(var item in originals) {
                var attributes=File.GetAttributes(item.Path);
                if(attributes!=item.Attributes || item.Identity!=null && FileView.Identity(item.Path)!=item.Identity ||
                    (attributes&FileAttributes.Directory)==0 && File.GetLastWriteTimeUtc(item.Path)!=item.Modified)
                    throw new IOException("The original changed during the move:\n"+item.Path);
                DeleteItem(item.Path,attributes);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
            throw new IOException("The copy is complete at "+target+", but the original could not be fully removed.\n"+ex.Message,ex);
        }
        return true;
    }

    static void CopyItem(string source,string target,List<Original> originals) {
        var attributes=File.GetAttributes(source);
        if((attributes&FileAttributes.ReparsePoint)!=0)
            throw new IOException("This item cannot be moved across drives because it is a link or reparse point:\n"+source);
        var modified=File.GetLastWriteTimeUtc(source);
        var original=new Original(source,attributes,FileView.Identity(source),modified);
        if((attributes&FileAttributes.Directory)==0) {
            File.Copy(source,target,false);
        } else {
            Directory.CreateDirectory(target);
            foreach(var child in Directory.EnumerateFileSystemEntries(source))
                CopyItem(child,Path.Combine(target,Path.GetFileName(child)),originals);
            Directory.SetCreationTimeUtc(target,Directory.GetCreationTimeUtc(source));
            Directory.SetLastWriteTimeUtc(target,modified);
            const FileAttributes saved=FileAttributes.ReadOnly|FileAttributes.Hidden|FileAttributes.System|FileAttributes.Archive;
            File.SetAttributes(target,(attributes&saved)|FileAttributes.Directory);
        }
        originals.Add(original);
    }

    static void DeleteStaging(string path) {
        var attributes=File.GetAttributes(path);
        if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))==FileAttributes.Directory)
            foreach(var child in Directory.EnumerateFileSystemEntries(path)) DeleteStaging(child);
        DeleteItem(path,attributes);
    }

    static void DeleteItem(string path,FileAttributes attributes) {
        // A directory's read-only flag does not prevent deletion on Windows.
        if((attributes&FileAttributes.Directory)!=0) Directory.Delete(path);
        else if((attributes&FileAttributes.ReadOnly)!=0) {
            File.SetAttributes(path,attributes&~FileAttributes.ReadOnly);
            try {File.Delete(path);}
            catch {File.SetAttributes(path,attributes);throw;}
        }
        else File.Delete(path);
    }
}
