using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    ContextMenu ItemMenu(Entry file) {
        if(file.InBin) return BinMenu();
        var menu=new AppMenu();
        var owner=Window.GetWindow(this);
        var hwnd=new WindowInteropHelper(owner).Handle;
        if(file.Path.Length==3 && file.Path[1]==':' && file.Path[2]=='\\' && !groupSelection.Contains(file))
            return DriveTools.Menu((Explorer)owner,file.Path,()=>OpenEntry(file));
        bool editable=CanCut(file);
        if(!file.Folder) menu.AddCommand("What's using this file?", "\uE72E",()=>FileOwners.Confirm(owner,new[]{file.Path},"",true));
        void Add(string name,string icon,Action action,bool enabled=true) {
            menu.AddCommand(name,icon,()=>{

                try {action();}
                catch(Exception ex) {MessageBox.Show(owner,ex.Message,name,MessageBoxButton.OK,MessageBoxImage.Warning);}
            },enabled);
        }
        void AddActions(bool group) {
            var explorer=owner as Explorer;
            Add("Copy","\uE8C8",()=>CopySelection(false));
            Add("Cut","\uE8C6",()=>CopySelection(true),group?CanCutSelection:editable);
            Add("Paste","\uE77F",()=>explorer.PasteFiles(),explorer?.CanPasteHere==true);
            Add("Duplicate","\uE8A5",()=>explorer.Duplicate(items.Where(IsSelected).Select(f=>f.Path).ToArray()),explorer?.CanAddItems==true);
            var paths=group?items.Where(IsSelected).Select(f=>f.Path).ToArray():new[]{file.Path};
            if(paths.Length>0 && paths.All(p=>Path.GetDirectoryName(p)!=null)) {
                var compress=new MenuItem{Header="Compress to ...",Icon=Glyph("\uE8B7"),ItemContainerStyle=menu.ItemContainerStyle};
                foreach(var format in new[]{"ZIP","RAR"}) {
                    var option=new MenuItem{Header=format+" file",Icon=Glyph("\uE7B8")};
                    option.Click+=(_,_)=>ArchiveDialog(paths,format);
                    compress.Items.Add(option);
                }
                menu.Items.Add(compress);
                if(paths.Length==1 && !file.Folder && Archives.Supported(file.Path))
                    Add("Extract...","\uE8B7",()=>ArchiveDialog(paths,null));
            }
            Add("Delete","\uE74D",DeleteSelection,group?CanDeleteSelection:CanRecycle(file));
        }
        void WindowsMenu(string[] paths) {
            Add("Windows Shell…","\uE712",()=>ShellCommands.WithMenu(owner,paths));
        }
        if(groupSelection.Contains(file)) {
            AddActions(true);
            Add("Rename","\uE8AC",()=>RenameItem(file),CanCutSelection);
            WindowsMenu(items.Where(IsSelected).Select(f=>f.Path).ToArray());
            return menu;
        }
        if(file.OriginalFolder!=null && owner is Explorer host)
            Add("Open containing folder","\uE838",()=>host.ShowLocation(file.Path));
        if(file.Folder && Path.GetDirectoryName(file.Path)!=null && owner is Explorer explorer)
            explorer.AddPinCommand(menu,file.Path);
        if(!file.Folder && Files.Same(Path.GetExtension(file.Path),".iso"))
            Add("Mount ISO","\uE958",()=>DriveTools.Mount((Explorer)owner,file.Path));
        Add("Open with","\uE8E5",()=>ItemShell.OpenWith(hwnd,file.Path),!file.Folder);
        if(!file.Folder && Files.Same(Path.GetExtension(file.Path),".lnk"))
            Add("Open file location","\uE838",()=>ItemShell.OpenFileLocation(file.Path));
        Add("Unlock with File Locksmith","\uE785",()=>ItemShell.Unlock(file.Path));
        menu.AddDivider();
        AddActions(false);
        Add("Rename","\uE8AC",()=>RenameItem(file),editable);
        menu.AddDivider();
        Add("Properties","\uE946",()=>ItemShell.Properties(hwnd,file.Path));
        WindowsMenu(new[]{file.Path});
        return menu;
    }

    static bool CanCut(Entry file)=>!file.InBin && Path.GetDirectoryName(file.Path)!=null &&
        !Array.Exists(Files.DefaultFolders,p=>Files.Same(p.Path,file.Path));

    bool? cutAllowed,deleteAllowed;
    internal bool CanCutSelection=>Selected!=null?CanCut(Selected):(cutAllowed??=groupSelection.Count>0 && groupSelection.All(CanCut));
    internal bool CanDeleteSelection=>Selected!=null?CanRecycle(Selected):(deleteAllowed??=MayRecycleGroup());
    bool MayRecycleGroup() {
        if(groupSelection.Count==0) return false;
        var roots=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in groupSelection) {
            if(!CanCut(item)) return false;
            if(roots.Add(Path.GetPathRoot(item.Path)) && !CanRecycle(item)) return false;
        }
        return true;
    }
    internal void RenameSelection() {
        if(!CanCutSelection) return;
        RenameItem(Selected??items.First(IsSelected));
    }
    internal void CopySelection(bool cut) {
        if(items.Any(f=>f.InBin && IsSelected(f))) return;
        var selected=items.Where(IsSelected).ToArray();
        var marks=board && !cut?SelectedMarks().ToArray():Array.Empty<BoardMark>();
        if((selected.Length==0 && marks.Length==0) || (cut && !selected.All(CanCut))) return;
        try {
            var data=selected.Length==0?new DataObject():FileData(selected.Select(f=>f.Path).ToArray(),cut);
            if(marks.Length>0) SetBoardClipboard(data,marks);
            else Clipboard.SetDataObject(data,true);
        } catch(ExternalException ex) {
            MessageBox.Show(Window.GetWindow(this),ex.Message,"Clipboard");
        }
    }

    static DataObject FileData(string path,bool cut)=>FileData(new[]{path},cut);
    static DataObject FileData(string[] paths,bool cut) {
        var data=new DataObject();
        var list=new System.Collections.Specialized.StringCollection();
        list.AddRange(paths);
        data.SetFileDropList(list);
        data.SetData("Preferred DropEffect",new MemoryStream(BitConverter.GetBytes((int)(cut?DragDropEffects.Move:DragDropEffects.Copy))));
        return data;
    }

    sealed class FileTile : Border {
        internal Grid Caption {get;private set;}
        internal TextBlock NameLabel {get;private set;}

        internal Grid NameSlot(FrameworkElement caption,TextBlock label) {
            NameLabel=label;
            return Caption=new Grid{Children={caption}};
        }
    }

    TextBox renameInput;
    Action removeRenameInput;
    internal bool Renaming=>renameInput!=null;

    bool IsRenameInput(object source)=>renameInput!=null && source is DependencyObject element &&
        (element==renameInput || renameInput.IsAncestorOf(element));

    internal void RenameAdded(string path) {
        var file=Array.Find(items,item=>Files.Same(item.Path,path));
        if(file==null) return;
        Select(file);
        RenameItem(file);
    }

    void RenameItem(Entry file) {
        Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
            if(!IsVisible || Array.IndexOf(items,file)<0) return;
            try {BeginRename(file);}
            catch(Exception ex) {
                EndRename();
                MessageBox.Show(Window.GetWindow(this),ex.Message,"Rename",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        }));
    }

    void BeginRename(Entry file) {
        EndRename();
        HideFolderPreview();
        CancelGesture();
        if(board) {
            StopMotion();
            SetTool("");
            if(DetailLevel<2) Scale(.6/Zoom);
            Reveal(file);
        } else {
            int index=Array.IndexOf(items,file);
            var top=Mode==Mode.Masonry?masonryCells[index].Top:ItemTop(index);
            var bottom=Mode==Mode.Masonry?masonryCells[index].Bottom:top+cellHeight;
            if(top<scroll.Value) scroll.Value=top;
            else if(bottom>scroll.Value+surface.ActualHeight)
                scroll.Value=Math.Min(top,bottom-surface.ActualHeight);
        }
        if(!visible.TryGetValue(Array.IndexOf(items,file),out var border) || border is not FileTile tile) return;
        var batch=items.Where(IsSelected).OrderBy(f=>f==file?0:1).ToArray();
        if(batch.Length<2) batch=new[]{file};
        var name=batch.Length>1 && !file.Folder?Path.GetFileNameWithoutExtension(file.Path):Path.GetFileName(file.Path);
        var label=tile.NameLabel;
        var slot=tile.Caption??(tile.Child is StackPanel stack?(Grid)stack.Children[0]:(Grid)tile.Child);
        var caption=tile.Caption==null?null:slot.Children[0];
        var input=new TextBox {
            Text=name,FontSize=label?.FontSize??15,Background=Color("363636"),MaxLength=255,
            FlowDirection=label?.FlowDirection??FlowDirection.LeftToRight,
            TextAlignment=label?.TextAlignment??TextAlignment.Center,
            VerticalAlignment=label?.VerticalAlignment??VerticalAlignment.Bottom,
            Margin=caption==null?new Thickness(5):new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetName(input,"Rename");
        renameInput=input;
        removeRenameInput=()=>{
            slot.Children.Remove(input);
            if(caption!=null) caption.Visibility=Visibility.Visible;
        };
        if(caption!=null) caption.Visibility=Visibility.Hidden;
        slot.Children.Add(input);
        void Commit(bool focusSurface) {
            if(renameInput!=input) return;
            string value=input.Text;
            EndRename(focusSurface);
            if(name==value && (batch.Length==1 || !focusSurface)) return;
            if((file.Folder && Files.Same(value,FolderData.Name)) || string.IsNullOrWhiteSpace(value) || value.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
               value.EndsWith(".") || value.EndsWith(" ")) {
                MessageBox.Show(Window.GetWindow(this),"Enter a valid file name.","Rename");
                return;
            }
            try {CommitRename(file,batch,value);}
            catch(Exception ex) {MessageBox.Show(Window.GetWindow(this),ex.Message,"Rename",MessageBoxButton.OK,MessageBoxImage.Warning);}
        }
        input.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter) Commit(true);
            else if(e.Key==Key.Escape) EndRename(true);
            else return;
            e.Handled=true;
        };
        input.LostKeyboardFocus+=(_,e)=>{
            if(e.NewFocus is not DependencyObject next || Window.GetWindow(next)!=Window.GetWindow(this)) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                if(input.IsLoaded && !input.IsKeyboardFocusWithin) Commit(false);
            }));
        };
        input.Unloaded+=(_,_)=>{if(renameInput==input) EndRename();};
        slot.UpdateLayout();
        input.Focus();
        int dot=name.LastIndexOf('.');
        input.Select(0,batch.Length==1 && !file.Folder && dot>0?dot:name.Length);
    }

    void EndRename(bool focusSurface=false) {
        if(renameInput==null) return;
        renameInput=null;
        var remove=removeRenameInput;
        removeRenameInput=null;
        remove();
        if(focusSurface) surface.Focus();
    }

    void CommitRename(Entry file,Entry[] batch,string value) {
        var paths=batch.Select(f=>f.Path).ToArray();
        var targets=batch.Length==1?new[]{Path.Combine(Path.GetDirectoryName(file.Path),value)}:
            BatchNames(paths,value);
        foreach(var entry in batch)
            if(visible.TryGetValue(Array.IndexOf(items,entry),out var tile)) MediaCard.Release(tile);
        if(!FileOwners.Confirm(Window.GetWindow(this),paths,"rename")) return;
        RenamePaths(paths,targets);
        Transferred?.Invoke();
    }
}

static class ItemShell
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct OpenAsInfo {public string path,category; public int flags;}
    [DllImport("shell32.dll",ExactSpelling=true)]
    static extern int SHOpenWithDialog(IntPtr owner,ref OpenAsInfo info);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool SHObjectProperties(IntPtr owner,int type,string path,string page);
    internal static void OpenWith(IntPtr owner,string path) {
        var info=new OpenAsInfo{path=path,flags=4};
        int result=SHOpenWithDialog(owner,ref info);
        if(result!=unchecked((int)0x800704C7)) Marshal.ThrowExceptionForHR(result);
    }
    internal static void Properties(IntPtr owner,string path,string page=null) {
        if(!SHObjectProperties(owner,2,path,page)) throw new IOException("Windows could not display properties.");
    }

    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW {
        [PreserveSig]
        int GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int length,IntPtr findData,uint flags);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void SHParseDisplayName(string path,IntPtr context,out IntPtr item,uint attributes,IntPtr resultAttributes);
    [DllImport("shell32.dll",ExactSpelling=true,PreserveSig=false)]
    static extern void SHOpenFolderAndSelectItems(IntPtr item,uint count,IntPtr children,uint flags);

    internal static void OpenFileLocation(string shortcutPath) {
        var shellLink=new Guid("00021401-0000-0000-C000-000000000046");
        var shortcut=(IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(shellLink));
        IntPtr item=IntPtr.Zero;
        try {
            ((IPersistFile)shortcut).Load(shortcutPath,0);
            var target=new StringBuilder(260);
            Marshal.ThrowExceptionForHR(shortcut.GetPath(target,target.Capacity,IntPtr.Zero,0));
            var path=target.ToString();
            if(!File.Exists(path) && !Directory.Exists(path))
                throw new FileNotFoundException("The shortcut target could not be found.");
            SHParseDisplayName(path,IntPtr.Zero,out item,0,IntPtr.Zero);
            SHOpenFolderAndSelectItems(item,0,IntPtr.Zero,0);
        } finally {
            if(item!=IntPtr.Zero) Marshal.FreeCoTaskMem(item);
            Marshal.ReleaseComObject(shortcut);
        }
    }

    // Invoke the same PowerToys shell extension used by Explorer.
    [ComImport,Guid("A08CE4D0-FA25-44AB-B57C-C7B1C323E0B9"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IExplorerCommand {
        void GetTitle(IntPtr items,out IntPtr title);
        void GetIcon(IntPtr items,out IntPtr icon);
        void GetToolTip(IntPtr items,out IntPtr tip);
        void GetCanonicalName(out Guid name);
        void GetState(IntPtr items,bool slow,out int state);
        void Invoke(IntPtr items,IntPtr context);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IntPtr item);
    [DllImport("shell32.dll",ExactSpelling=true,PreserveSig=false)]
    static extern void SHCreateShellItemArrayFromShellItem(IntPtr item,ref Guid iid,out IntPtr array);
    internal static void Unlock(string path) {
        var clsid=new Guid("AAF1E27D-4976-49C2-8895-AAFA743C0A7E");
        var itemId=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        var arrayId=new Guid("B63EA76D-1F85-456F-A19C-48159EFA858B");
        IntPtr item=IntPtr.Zero,array=IntPtr.Zero;
        IExplorerCommand command=null;
        try {
            command=(IExplorerCommand)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid));
            SHCreateItemFromParsingName(path,IntPtr.Zero,ref itemId,out item);
            SHCreateShellItemArrayFromShellItem(item,ref arrayId,out array);
            command.Invoke(array,IntPtr.Zero);
        } catch(COMException ex) when(ex.ErrorCode==unchecked((int)0x80040154)) {
            throw new InvalidOperationException("Install PowerToys and enable File Locksmith.");
        } finally {
            if(array!=IntPtr.Zero) Marshal.Release(array);
            if(item!=IntPtr.Zero) Marshal.Release(item);
            if(command!=null) Marshal.ReleaseComObject(command);
        }
    }
}
