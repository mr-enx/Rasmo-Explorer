using System;
using System.IO;
using System.Security;
using System.Windows;
using Microsoft.Win32;

namespace Rasmo.Explorer;

static class ExplorerPreferences
{
    const string Key=@"HKEY_CURRENT_USER\Software\RasmoExplorer";

    internal static int? Read(string name)=>Registry.GetValue(Key,name,null) as int?;
    internal static string[] PinnedFolders {
        get=>Registry.GetValue(Key,"PinnedFolders",null) as string[];
        set=>Registry.SetValue(Key,"PinnedFolders",value,RegistryValueKind.MultiString);
    }

    internal static void Save(params (string Name,int Value)[] values) {
        try {
            foreach(var value in values) Registry.SetValue(Key,value.Name,value.Value,RegistryValueKind.DWord);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException) {
            MessageBox.Show(ex.Message,"Save Explorer preferences");
        }
    }
}
