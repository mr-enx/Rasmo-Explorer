using System;
using System.IO;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    FrameworkElement InstallationOption() {
        try {
            var panel=new StackPanel();
            bool registered=FolderIntegration.Registered(Registry.CurrentUser);
            if(!registered || !string.Equals(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),ProgramInstallation.Target,StringComparison.OrdinalIgnoreCase))
                panel.Children.Add(Option("Install",()=>ChangeInstallation(true),glyph:"\uE896"));
            if(registered) panel.Children.Add(Option("Uninstall integration",()=>ChangeInstallation(false),glyph:"\uE74D"));
            return panel;
        } catch(Exception error) {
            return Option("Install",()=>MessageBox.Show(this,error.Message,"Rasmo Explorer"));
        }
    }

    void ChangeInstallation(bool install) {
        string title=install?"Install Rasmo Explorer":"Uninstall integration";
        string prompt=install?
            "Install or update Rasmo Explorer for this account in:\n"+ProgramInstallation.Target+
            "\n\nUse it by default for folders and drives? Win+E, file dialogs and apps that launch Explorer directly may still use Windows Explorer.":
            "Restore the previous folder and drive settings where Rasmo is still the default? Your application files will be kept.";
        if(MessageBox.Show(this,prompt,title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try {
            using var gate=new Mutex(false,@"Local\RasmoExplorer.FolderIntegration");
            try {
                if(!gate.WaitOne(0)) throw new InvalidOperationException("Another window is updating these settings.");
            } catch(AbandonedMutexException) {}
            try {
                if(install) ProgramInstallation.Install(Registry.CurrentUser,AppDomain.CurrentDomain.BaseDirectory,ProgramInstallation.Target);
                else FolderIntegration.Change(Registry.CurrentUser,false);
            } finally {
                gate.ReleaseMutex();
                SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
            }
            MessageBox.Show(this,install?"Rasmo Explorer installed in:\n"+ProgramInstallation.Target:"Rasmo integration removed.",title);
        } catch(Exception error) {
            MessageBox.Show(this,error.Message,title,MessageBoxButton.OK,MessageBoxImage.Error);
        }
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int change,uint flags,IntPtr item1,IntPtr item2);
}

static class FolderIntegration
{
    internal const string Verb="RasmoExplorer.Open";
    static readonly string[] Paths={@"Software\Classes\Directory\shell",@"Software\Classes\Drive\shell"};
    static bool IsRasmo(object value)=>string.Equals(value as string,Verb,StringComparison.OrdinalIgnoreCase);
    internal static bool Registered(RegistryKey root) {
        foreach(string path in Paths) {
            using var entry=root.OpenSubKey(path+"\\"+Verb);
            if(entry!=null) return true;
        }
        return false;
    }

    internal static void Change(RegistryKey root,bool install,string exe=null) {
        if(!install) {
            foreach(string path in Paths) Restore(root,path);
            return;
        }
        if(string.IsNullOrEmpty(exe)) throw new ArgumentNullException(nameof(exe));
        // A final backslash before a closing quote would escape it for drive roots.
        string command="\""+exe+"\" --folder \"%1\\.\"";
        var rollback=new Stack<Action>();
        try {
            foreach(string path in Paths) {
                using var shell=root.CreateSubKey(path);
                object previous=shell.GetValue("",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(previous!=null && shell.GetValueKind("")!=RegistryValueKind.String)
                    throw new InvalidOperationException("Unsupported default command in "+path);
                using var existing=shell.OpenSubKey(Verb);
                if(existing!=null && existing.GetValue("Owner") as string!="RasmoExplorer")
                    throw new InvalidOperationException("Unrecognized registration in "+path);
                using var entry=shell.CreateSubKey(Verb);
                if(existing==null) rollback.Push(()=>Restore(root,path,true));
                else {
                    if(!IsRasmo(previous)) throw new InvalidOperationException("Remove the old integration before changing another default.");
                    using var oldCommand=entry.OpenSubKey("command");
                    string icon=(string)entry.GetValue("Icon"),value=(string)oldCommand?.GetValue("");
                    if(icon==null || value==null) throw new InvalidOperationException("Remove the incomplete integration first.");
                    rollback.Push(()=>{
                        using var old=root.OpenSubKey(path+"\\"+Verb,true);
                        old.SetValue("Icon",icon);
                        using var action=old.OpenSubKey("command",true);
                        action.SetValue("",value);
                    });
                }
                if(previous!=null && !IsRasmo(previous)) entry.SetValue("Previous",previous);
                entry.SetValue("Owner","RasmoExplorer");
                entry.SetValue("","Open in Rasmo Explorer");
                entry.SetValue("Icon","\""+exe+"\",0");
                using var action=entry.CreateSubKey("command");
                action.SetValue("",command);
                shell.SetValue("",Verb);
            }
        } catch {
            while(rollback.Count>0) rollback.Pop()();
            throw;
        }
    }

    static void Restore(RegistryKey root,string path,bool rollback=false) {
        using var shell=root.OpenSubKey(path,true);
        if(shell==null) return;
        using(var entry=shell.OpenSubKey(Verb)) {
            if(entry==null) return;
            if(!rollback && entry.GetValue("Owner") as string!="RasmoExplorer")
                throw new InvalidOperationException("Unrecognized registration in "+path);
            if(IsRasmo(shell.GetValue(""))) {
                if(entry.GetValue("Previous") is string previous) shell.SetValue("",previous);
                else shell.DeleteValue("",false);
            }
        }
        shell.DeleteSubKeyTree(Verb);
    }
}
