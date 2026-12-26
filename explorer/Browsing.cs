using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using Microsoft.Win32;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer {
    const string Prefs=@"HKEY_CURRENT_USER\Software\RasmoExplorer";
    bool restoreTabs=ExplorerPreferences.Read("RestoreTabs")==1;
    string revealPath;
    readonly Dictionary<string,double> offsets=new(StringComparer.OrdinalIgnoreCase);
    void CaptureTab() {
        if(current==null || initialRead || activeDocument!=null) return;
        current.Offset=files.Offset;
        current.Page=boardPage;
        if(current.Filter=="") offsets[current.Path]=current.Offset;
        current.Picks=files.Picks();
        if(current.Picks.Length!=0)
            foreach(var tab in tabs) if(tab!=current) tab.Picks=Array.Empty<string>();
    }
    void RestorePosition() {
        if(revealPath!=null) {files.RevealPath(revealPath);revealPath=null;return;}
        if(files.SelectionCount==0) files.Restore(current.Offset,current.Picks);
    }
    internal void ShowLocation(string file) {
        string parent=Path.GetDirectoryName(file);
        if(string.IsNullOrEmpty(parent)) return;
        Navigate(parent);
        revealPath=file;
        if(!initialRead) RestorePosition();
        Activate();
    }
    void TabMenu(Button button,Tab tab) {
        var menu=new AppMenu();
        menu.AddCommand("Duplicate tab","\uE8C8",()=>{
            if(tab==current) CaptureTab();
            var copy=new Tab {Path=tab.Path,ChosenMode=tab.ChosenMode,HomeMode=tab.HomeMode,
                Filter=tab.Filter,Sort=tab.Sort,Desc=tab.Desc,Offset=tab.Offset,Page=tab.Page,
                Back=new(tab.Back.Reverse()),Forward=new(tab.Forward.Reverse())};
            tabs.Insert(tabs.IndexOf(tab)+1,copy);
            Switch(copy);
        });
        menu.AddCommand("Close other tabs","\uE8BB",()=>{
            if(current!=tab) Switch(tab);
            tabs.RemoveAll(t=>t!=tab);
            Tabs();
        },tabs.Count>1);
        button.ContextMenu=menu;
    }
    void SaveSession() {
        if(!restoreTabs || tabs.Count==0) return;
        try {
            var values=tabs.Select(t=>Convert.ToBase64String(PackTab(new Tab{
                Path=t.Path,ChosenMode=t.Path==Files.Home?t.HomeMode:t.ChosenMode,Sort=t.Sort,Desc=t.Desc
            }).ToArray())).ToArray();
            Registry.SetValue(Prefs,"LastTabs",values,RegistryValueKind.MultiString);
            ExplorerPreferences.Save(("LastActive",Math.Max(0,tabs.IndexOf(current))));
        } catch(Exception ex){Diagnostics.Record("session",ex);}
    }
    void StartTabs(string start) {
        if(start!=null || !restoreTabs) {NewTab(start??Files.Home);return;}
        try {
            if(Registry.GetValue(Prefs,"LastTabs",null) is string[] saved)
                foreach(var value in saved.Take(100)) {
                    var tab=ReadTab(new DataObject(TabFormat,new MemoryStream(Convert.FromBase64String(value))));
                    if(tab==null || !(tab.Path is Files.Home or Files.PC or Files.Bin || Path.IsPathRooted(tab.Path))) continue;
                    if(tab.Path==Files.Home) {tab.HomeMode=tab.ChosenMode;tab.ChosenMode=null;}
                    tabs.Add(tab);
                }
        } catch(Exception ex) {Diagnostics.Record("restore",ex);}
        if(tabs.Count==0) NewTab(Files.Home);
        else Switch(tabs[Math.Max(0,Math.Min(tabs.Count-1,ExplorerPreferences.Read("LastActive")??0))]);
    }

    const string PinDrag="Rasmo.Pin";
    void OrderPin(Button b,string target) {
        Point down=default;
        b.PreviewMouseLeftButtonDown+=(_,e)=>down=e.GetPosition(b);
        b.PreviewMouseMove+=(_,e)=>{
            if(b.IsMouseCaptured && e.LeftButton==MouseButtonState.Pressed && (e.GetPosition(b)-down).Length>6) {
                b.ReleaseMouseCapture();
                DragDrop.DoDragDrop(b,new DataObject(PinDrag,target),DragDropEffects.Move);
            }
        };
        b.DragOver+=(_,e)=>{if(e.Data.GetDataPresent(PinDrag)){e.Effects=DragDropEffects.Move;e.Handled=true;}};
        b.Drop+=(_,e)=>{
            if(e.Data.GetData(PinDrag) is not string source) return;
            e.Handled=true;
            var order=Files.Pins.Select(p=>p.Path).ToList();
            int index=order.IndexOf(target);
            if(source==target || index<0 || !order.Remove(source)) return;
            order.Insert(index,source);
            try {ExplorerPreferences.PinnedFolders=order.ToArray();Files.ReloadPins();RefreshPins();}
            catch(Exception ex) {MessageBox.Show(this,ex.Message,"Pinned folders");}
        };
    }
}

sealed partial class FileView {
    internal double Offset=>board?0:scroll.Value;
    internal string[] Picks()=>Selected!=null?new[]{Selected.Path}:groupSelection.Select(f=>f.Path).ToArray();
    internal void Restore(double offset,string[] picks) {
        if(picks.Length>0) {
            var keep=new HashSet<string>(picks,StringComparer.OrdinalIgnoreCase);
            SetSelection(items.Where(f=>keep.Contains(f.Path)).ToArray());
            RefreshSelection();
        }
        if(!board) scroll.Value=offset;
    }
    internal void RevealPath(string path) {
        int i=Array.FindIndex(items,f=>Files.Same(path,f.Path));
        if(i<0) return;
        Select(items[i]);
        if(board) Reveal(items[i]);
        else scroll.Value=Mode==Mode.Masonry?masonryCells[i].Top:ItemTop(i);
    }
    DateTime typedAt;
    string typed="";
    void JumpByName(object sender,TextCompositionEventArgs e) {
        if(TypingFrame || TypingNote || !surface.IsKeyboardFocused || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ||
            string.IsNullOrWhiteSpace(e.Text) || char.IsControl(e.Text[0])) return;
        bool repeat=(DateTime.UtcNow-typedAt).TotalMilliseconds<900;
        typedAt=DateTime.UtcNow;
        typed=repeat?typed+e.Text:e.Text;
        int start=Math.Max(0,Array.IndexOf(items,Selected));
        for(int pass=0;pass<2;pass++) {
            string prefix=NameQuery.Fold(typed);
            for(int j=0;j<items.Length;j++) {
                int index=(start+j+(typed.Length==1 && Selected!=null?1:0))%items.Length;
                if(NameQuery.Fold(items[index].Name).StartsWith(prefix,StringComparison.CurrentCultureIgnoreCase)) {
                    RevealPath(items[index].Path);e.Handled=true;return;
                }
            }
            typed=e.Text;
        }
    }
    internal bool Compact=ExplorerPreferences.Read("Compact")==1;
    internal void ToggleCompact() {Compact=!Compact;ExplorerPreferences.Save(("Compact",Compact?1:0));Layout();}
    internal static string Bytes(long bytes) {
        string[] units={"B","KB","MB","GB","TB","PB","EB"};
        double amount=bytes;int unit=0;
        while(amount>=1024 && unit<units.Length-1){amount/=1024;unit++;}
        return $"{amount:N2} {units[unit]}";
    }
    internal string SelectedSize()=>Bytes(groupSelection.Where(x=>!x.Folder && x.Size>0).Sum(x=>x.Size));
    readonly double[] widths={.43,.235,.2,.135},binWidths={.31,.19,.15,.1,.25};
    bool BinColumns=>items.Length>0 && (items[0].InBin || items[0].OriginalFolder!=null);
    double[] Weights=>BinColumns?binWidths:widths;
    void ResizeColumns(int i,double dx) {
        var w=Weights;
        double total=w[i]+w[i+1], min=Math.Min(total*.38,55/Math.Max(1,header.ActualWidth));
        w[i]=Math.Max(min,Math.Min(total-min,w[i]+dx/Math.Max(1,header.ActualWidth)));
        w[i+1]=total-w[i];
        void Apply(Grid grid) {
            for(int j=i;j<=i+1;j++) grid.ColumnDefinitions[j].Width=new GridLength(w[j],GridUnitType.Star);
        }
        Apply(header);
        foreach(var tile in visible.Values) if(tile.Child is Grid g) Apply(g);
    }
}
