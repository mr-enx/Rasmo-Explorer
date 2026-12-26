using System;
using System.Collections.Generic;
using System.IO;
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
        string staging=Path.Combine(target,".install-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var undo=new Stack<Action>();
        try {
            foreach(string name in Package)
                File.Copy(Path.Combine(source,name),Path.Combine(staging,Path.GetFileName(name)));
            foreach(string name in Package) {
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
            FolderIntegration.Change(root,true,exe);
        } catch {
            while(undo.Count>0) undo.Pop()();
            throw;
        } finally {
            Directory.Delete(staging,true);
        }
    }
}
