using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Rasmo.Explorer;

static class ProgramInstallation
{
    internal static readonly string Target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Rasmo Explorer");
    internal const string App="RasmoExplorer.exe";
    static readonly string[] Package={
        "Assimp64.dll","Assimp-LICENSE.txt","ModelRenderer.exe","resvg.exe",
        "Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.Wpf.dll","WebView2Loader.dll",
        @"editor\index.html",@"editor\main.css",@"editor\main.js",@"editor\main.js.LEGAL.txt",App
    };
    const string CleanupMarker="cleanup.pending";

    internal static void Install(RegistryKey root,string source,string target) {
        string exe=Path.Combine(target,App);
        foreach(string name in Package)
            if(!File.Exists(Path.Combine(source,name))) throw new FileNotFoundException("Missing installation file: "+name);
        if(string.Equals(Path.GetFullPath(Path.Combine(source,App)),exe,StringComparison.OrdinalIgnoreCase)) {
            FolderIntegration.Change(root,true,exe);
            return;
        }

        Directory.CreateDirectory(target);
        string editor=Path.Combine(target,"editor");
        Directory.CreateDirectory(editor);
        foreach(string dir in new[]{target,editor})
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Cannot install into a redirected directory: "+dir);
        foreach(string previous in Directory.EnumerateDirectories(target,".install-*")) {
            if((File.GetAttributes(previous)&FileAttributes.ReparsePoint)==0 &&
                File.Exists(Path.Combine(previous,CleanupMarker))) TryCleanup(previous);
        }
        string staging=Path.Combine(target,".install-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var undo=new Stack<Action>();
        bool canClean=false;
        try {
            using var hash=SHA256.Create();
            var changed=Package.Where(name=>!SameContents(hash,Path.Combine(source,name),Path.Combine(target,name))).ToArray();
            foreach(string name in changed)
                File.Copy(Path.Combine(source,name),Path.Combine(staging,Path.GetFileName(name)));
            foreach(string name in changed) {
                string staged=Path.Combine(staging,Path.GetFileName(name));
                string dest=Path.Combine(target,name);
                if(File.Exists(dest)) {
                    string previous=staged+".previous";
                    File.Replace(staged,dest,previous);
                    undo.Push(()=>File.Replace(previous,dest,null));
                } else {
                    File.Move(staged,dest);
                    undo.Push(()=>File.Delete(dest));
                }
            }
            foreach(string name in Package)
                if(!SameContents(hash,Path.Combine(source,name),Path.Combine(target,name)))
                    throw new IOException("Installed file failed verification: "+name);
            FolderIntegration.Change(root,true,exe);
            canClean=true;
        } catch(Exception error) {
            var failures=new List<Exception>{error};
            while(undo.Count>0) {
                try {undo.Pop()();}
                catch(Exception rollbackError) {failures.Add(rollbackError);}
            }
            if(failures.Count>1)
                throw new IOException("Installation failed and some files could not be restored. Backups are in "+staging,
                    new AggregateException(failures));
            canClean=true;
            throw;
        } finally {
            if(canClean) TryCleanup(staging);
        }
    }

    static bool SameContents(HashAlgorithm hash,string source,string target) {
        if(!File.Exists(target)) return false;
        using var candidate=File.OpenRead(source);
        using var installed=File.OpenRead(target);
        return candidate.Length==installed.Length &&
            hash.ComputeHash(candidate).SequenceEqual(hash.ComputeHash(installed));
    }

    static void TryCleanup(string staging) {
        try {
            // A running copy of Rasmo can keep the replaced executable and DLLs locked.
            foreach(string name in Directory.EnumerateFiles(staging)) {
                if(Path.GetFileName(name)!=CleanupMarker) File.Delete(name);
            }
            File.Delete(Path.Combine(staging,CleanupMarker));
            Directory.Delete(staging);
        } catch(IOException) {MarkForCleanup(staging);}
          catch(UnauthorizedAccessException) {MarkForCleanup(staging);}
    }

    static void MarkForCleanup(string staging) {
        try {File.WriteAllText(Path.Combine(staging,CleanupMarker),"");}
        catch(IOException) {}
        catch(UnauthorizedAccessException) {}
    }
}
