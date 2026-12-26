using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    // Keep a single snapshot in memory across navigation and tab changes.
    readonly CancellationTokenSource binLifetime=new();
    Entry[] binSnapshot,binPreview;
    Task<Entry[]> binScan;
    bool binExtensions;
    bool BinLoading=>current?.Path==Files.Bin && (initialRead || binScan!=null);

    static FrameworkElement BinSpinner() {
        var rotation=new RotateTransform();
        var ring=new System.Windows.Shapes.Ellipse {
            Width=15,Height=15,Stroke=Color("60CDFF"),StrokeThickness=2,
            StrokeDashArray=new DoubleCollection{14,8},StrokeDashCap=PenLineCap.Round,
            RenderTransform=rotation,RenderTransformOrigin=new Point(.5,.5),
            ToolTip="Updating Recycle Bin…"
        };
        ring.Loaded+=(_,_)=>rotation.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(850)){RepeatBehavior=RepeatBehavior.Forever});
        ring.Unloaded+=(_,_)=>rotation.BeginAnimation(RotateTransform.AngleProperty,null);
        return ring;
    }

    async void WarmBin() {
        if(binSnapshot!=null || binScan!=null || binLifetime.IsCancellationRequested) return;
        try {await ReadBinAsync();}
        catch(OperationCanceledException) {}
        catch(IOException) {} // Retry with visible error handling when the bin opens.
    }

    async Task<Entry[]> ReadBinAsync() {
        if(binScan!=null) return await binScan;
        bool extensions=Files.Extensions;
        var previous=binExtensions==extensions?binSnapshot:null;
        var token=binLifetime.Token;
        void FirstPage(Entry[] page) {
            Dispatcher.InvokeAsync(()=>{
                if(token.IsCancellationRequested || binScan==null || binSnapshot!=null || extensions!=Files.Extensions) return;
                binPreview=page;
                if(current?.Path!=Files.Bin || !initialRead || entries.Length!=0 || current.Mode==Mode.Board) return;
                entries=page;
                Display();
                UpdateSelection();
            });
        }
        binScan=ShellCommands.ReadBinOnSta(token,previous,previous==null?FirstPage:null);
        if(current?.Path==Files.Bin && !initialRead) Tabs();
        try {
            var result=await binScan;
            binSnapshot=result;
            binExtensions=extensions;
            return result;
        } finally {
            binScan=null;
            binPreview=null;
            if(current?.Path==Files.Bin && !initialRead && !token.IsCancellationRequested) Tabs();
        }
    }

    async Task LoadBinAsync(CancellationToken token,bool preserveView) {
        bool joining=binScan!=null;
        var snapshot=binExtensions==Files.Extensions?binSnapshot:null;
        if(!preserveView) {
            entries=snapshot??(current.Mode==Mode.Board?null:binPreview)??Array.Empty<Entry>();
            empty=snapshot==null?"Working on it…":"Recycle Bin is empty.";
            Display();
        }
        RenderPages();
        UpdateSelection();
        try {
            var result=await ReadBinAsync();
            if(token.IsCancellationRequested) return;
            if(joining && binExtensions!=Files.Extensions) result=await ReadBinAsync();
            if(token.IsCancellationRequested) return;
            initialRead=false;
            if(joining) RequestUpdate();
            if(DeferUpdate) {RequestUpdate();return;}
            if(snapshot!=null && entries.Length==result.Length && new HashSet<Entry>(entries).SetEquals(result)) return;
            bool preserve=preserveView || entries.Length>0;
            entries=result;
            empty="Recycle Bin is empty.";
            boardLayout=null;
            if(preserve) files.RefreshVisible(()=>Display(true));
            else Display();
            UpdateSelection();
        } catch(OperationCanceledException) {}
          catch(IOException ex) {
            if(token.IsCancellationRequested) return;
            if(entries.Length==0) {empty=ex.Message;Display();}
            status.Text=ex.Message;
        } finally {
            if(!token.IsCancellationRequested) {initialRead=false;Tabs();}
        }
    }

    readonly StackPanel binCommands=Row();
    Button restoreItems,removeItems,emptyBin;

    void InitBinCommands() {
        restoreItems=Btn(Row(Glyph("\uE7A7"),Text("Restore").Space(6)),()=>files.BinAction("undelete"),"Restore selected items");
        removeItems=Btn(Glyph("\uE74D"),files.DeleteSelection,"Delete permanently…",40);
        emptyBin=Btn(Row(Glyph("\uE74D"),Text("Empty Recycle Bin…").Space(6)),EmptyBin);
        binCommands.Children.Add(restoreItems);
        binCommands.Children.Add(removeItems);
        binCommands.Children.Add(emptyBin);
        binCommands.Visibility=Visibility.Collapsed;
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr owner,string root,uint flags);
    void EmptyBin() {
        if(current.Path!=Files.Bin || entries.Length==0) return;
        int hr=SHEmptyRecycleBin(new WindowInteropHelper(this).Handle,null,0);
        if(hr<0 && hr!=unchecked((int)0x800704C7))
            MessageBox.Show(this,Marshal.GetExceptionForHR(hr).Message,Files.Bin);
        RequestUpdate();
    }
}

sealed partial class FileView
{
    internal void BinAction(string action) {
        var selection=items.Where(IsSelected).ToArray();
        if(selection.Length==0 || selection.Any(f=>!f.InBin)) return;
        var owner=Window.GetWindow(this);
        if(action=="delete" && MessageBox.Show(owner,
            "Permanently delete "+(selection.Length==1?selection[0].Name:selection.Length+" items")+"? This cannot be undone.",
            Files.Bin,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try {
            if(action=="delete" || action=="undelete")
                foreach(var tile in visible.Where(pair=>IsSelected(items[pair.Key]))) MediaCard.Release(tile.Value);
            ShellCommands.BinCommand(owner,selection,action);
        } catch(Exception ex) {MessageBox.Show(owner,ex.Message,Files.Bin);}
        if(action!="properties") Transferred?.Invoke();
    }

    AppMenu BinMenu() {
        var menu=new AppMenu();
        menu.AddCommand("Restore","\uE7A7",()=>BinAction("undelete"));
        menu.AddCommand("Delete permanently…","\uE74D",DeleteSelection);
        menu.AddDivider();
        menu.AddCommand("Properties","\uE946",()=>BinAction("properties"));
        menu.AddCommand("Windows Shell…","\uE712",()=>BinAction(null));
        return menu;
    }
}

static partial class ShellCommands
{
    // Keep the relative Shell ID with each entry. Equal original names can refer to
    // different deleted versions, even when they came from the same directory.
    [ComImport,Guid("000214F2-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumIDList {
        [PreserveSig] int Next(uint count,out IntPtr child,out uint fetched);
    }
    [ComImport,Guid("93F2F68C-1D1B-11D3-A30E-00C04F79ABD1"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder2 {
        void ParseDisplayName();
        void EnumObjects(IntPtr owner,uint flags,out IEnumIDList items);
        void BindToObject();void BindToStorage();void CompareIDs();void CreateViewObject();void GetAttributesOf();
        void GetUIObjectOf(IntPtr owner,uint count,[In,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=1)] IntPtr[] children,
            ref Guid iid,IntPtr reserved,out IContextMenu commands);
        void GetDisplayNameOf();void SetNameOf();void GetDefaultSearchGUID();void EnumSearches();
        void GetDefaultColumn();void GetDefaultColumnState();
        [PreserveSig] int GetDetailsEx(IntPtr child,ref PropertyKey key,[MarshalAs(UnmanagedType.Struct)] out object value);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey {
        public Guid group;
        public uint property;
        public PropertyKey(string id,uint number) {group=new Guid(id);property=number;}
    }
    static readonly PropertyKey originalFolder=new("9B174B33-40FF-11D2-A27E-00C04FC30871",2);
    static readonly PropertyKey displayName=new("B725F130-47EF-101A-A5F1-02608C9EEBAC",10);
    static readonly PropertyKey fileName=new("41CF5AE0-F75A-4806-BD87-59C7D9248EB9",100);

    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHGetSpecialFolderLocation(IntPtr owner,int folder,out IntPtr pidl);
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHBindToObject(IntPtr parent,IntPtr pidl,IntPtr context,ref Guid iid,out IShellFolder2 folder);
    [DllImport("shell32.dll")] static extern IntPtr ILCombine(IntPtr parent,IntPtr child);
    [DllImport("shell32.dll")] static extern int ILGetSize(IntPtr pidl);
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHGetNameFromIDList(IntPtr item,uint name,[MarshalAs(UnmanagedType.LPWStr)] out string text);

    static void WithBin(Action<IntPtr,IShellFolder2> run) {
        SHGetSpecialFolderLocation(IntPtr.Zero,10,out var parent);
        try {
            var id=typeof(IShellFolder2).GUID;
            SHBindToObject(IntPtr.Zero,parent,IntPtr.Zero,ref id,out var folder);
            try {run(parent,folder);}
            finally {Marshal.ReleaseComObject(folder);}
        } finally {Marshal.FreeCoTaskMem(parent);}
    }

    static string Property(IShellFolder2 folder,IntPtr child,PropertyKey key)=>
        folder.GetDetailsEx(child,ref key,out var value)>=0?value as string:null;

    // The Recycle Bin shell folder is apartment-threaded. Enumerate on an STA
    // separate from both the UI and the thumbnail queue to avoid cross-apartment calls per item.
    internal static Task<Entry[]> ReadBinOnSta(CancellationToken token,Entry[] previous,Action<Entry[]> firstPage=null) {
        var result=new TaskCompletionSource<Entry[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker=new Thread(()=>{
            try {
                token.ThrowIfCancellationRequested();
                result.SetResult(BinEntries(token,previous,firstPage));
            } catch(OperationCanceledException) {result.SetCanceled();}
              catch(Exception ex) {result.SetException(ex);}
        }) {IsBackground=true,Name="Rasmo Recycle Bin"};
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    internal static Entry[] BinEntries(CancellationToken token,Entry[] previous=null,Action<Entry[]> firstPage=null) {
        // A Shell ID distinguishes deleted versions with identical original names.
        bool extensions=Files.Extensions;
        var known=previous?.ToDictionary(f=>f.BinId,StringComparer.Ordinal);
        var entries=new List<Entry>();
        var types=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try {
            WithBin((parent,folder)=>{
                folder.EnumObjects(IntPtr.Zero,0x20|0x40|0x80,out var list);
                if(list==null) return;
                try {
                    while(true) {
                        token.ThrowIfCancellationRequested();
                        int hr=list.Next(1,out var child,out var fetched);
                        Marshal.ThrowExceptionForHR(hr);
                        if(fetched==0) break;
                        var absolute=IntPtr.Zero;
                        try {
                            var bytes=new byte[ILGetSize(child)];
                            Marshal.Copy(child,bytes,0,bytes.Length);
                            var id=Convert.ToBase64String(bytes);
                            if(known!=null && known.TryGetValue(id,out var cached)) {
                                entries.Add(cached);
                                continue;
                            }
                            absolute=ILCombine(parent,child);
                            SHGetNameFromIDList(absolute,0x80058000,out var path); // SIGDN_FILESYSPATH
                            var attrs=File.GetAttributes(path);
                            bool directory=(attrs&FileAttributes.Directory)!=0;
                            var file=directory?(FileSystemInfo)new DirectoryInfo(path):new FileInfo(path);
                            string original=Property(folder,child,fileName);
                            if(string.IsNullOrEmpty(original) || Files.Same(original,file.Name))
                                original=Property(folder,child,displayName);
                            if(string.IsNullOrEmpty(original)) SHGetNameFromIDList(absolute,0,out original);
                            string ext=directory?"":file.Extension;
                            if(ext.Length>0 && !original.EndsWith(ext,StringComparison.OrdinalIgnoreCase)) original+=ext;
                            string name=extensions || ext.Length==0 || original.Length<=ext.Length?
                                original:Path.GetFileNameWithoutExtension(original);
                            string type="File folder";
                            if(!directory && !types.TryGetValue(ext,out type)) types[ext]=type=Shell.TypeName(ext);
                            string from=Property(folder,child,originalFolder);
                            entries.Add(new Entry(path,name,directory,type,directory?-1:((FileInfo)file).Length,file.LastWriteTime) {
                                BinId=id,OriginalName=original,OriginalFolder=from
                            });
                            if(entries.Count==64) firstPage?.Invoke(entries.ToArray());
                        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or COMException) {
                            // Entries can disappear during enumeration in another window.
                        } finally {
                            Marshal.FreeCoTaskMem(absolute);
                            Marshal.FreeCoTaskMem(child);
                        }
                    }
                } finally {Marshal.ReleaseComObject(list);}
            });
        } catch(COMException ex) {throw new IOException(ex.Message,ex);}
        return entries.ToArray();
    }

    internal static void BinCommand(Window owner,Entry[] selection,string verb) {
        var hwnd=new WindowInteropHelper(owner).Handle;
        WithBin((parent,folder)=>{
            var ids=new IntPtr[selection.Length];
            try {
                for(int i=0;i<ids.Length;i++) {
                    var bytes=Convert.FromBase64String(selection[i].BinId);
                    ids[i]=Marshal.AllocCoTaskMem(bytes.Length);
                    Marshal.Copy(bytes,0,ids[i],bytes.Length);
                }
                var iid=typeof(IContextMenu).GUID;
                folder.GetUIObjectOf(hwnd,(uint)ids.Length,ids,ref iid,IntPtr.Zero,out var menu);
                try {
                    if(verb==null) {Show(hwnd,menu,false,null);return;}
                    var name=Marshal.StringToCoTaskMemAnsi(verb);
                    try {Invoke(menu,hwnd,name);}
                    finally {Marshal.FreeCoTaskMem(name);}
                } finally {Marshal.ReleaseComObject(menu);}
            } finally {foreach(var id in ids) if(id!=IntPtr.Zero) Marshal.FreeCoTaskMem(id);}
        });
    }
}
