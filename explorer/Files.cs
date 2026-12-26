using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Rasmo.Explorer;

record Entry(string Path, string Name, bool Folder, string Type, long Size = -1,
             DateTime Modified = default, bool Hidden = false, long Free = -1)
{
    public string BinId {get;init;}
    public string OriginalFolder {get;init;}
    public string OriginalName {get;init;}
    public bool InBin=>BinId!=null;
    public string SearchName=>OriginalName??System.IO.Path.GetFileName(Path);
    public string SizeText => Size < 0 ? "" : Free >= 0
        ? $"{Free / 1073741824d:N1} GB free of {Size / 1073741824d:N1} GB"
        : $"{Math.Ceiling(Size / 1024d):N0} KB";
    public string DateText => Modified == default ? "" : Modified.ToString("g");
    public string Tip => string.Join("\n", new[]{ Name, Type, SizeText, DateText, OriginalFolder }.Where(s => !string.IsNullOrEmpty(s)));
}

static class Files
{
    internal const string Home = "Home", PC = "This PC", Bin = "Recycle Bin";
    internal const int ModifiedSort = 1;
    const string Options = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    public static bool ShowHidden = (ExplorerPreferences.Read("ShowHidden") ?? (int)Registry.GetValue(Options, "Hidden", 2)) == 1;
    public static bool Extensions = (ExplorerPreferences.Read("ShowExtensions") ?? ((int)Registry.GetValue(Options, "HideFileExt", 1) == 0 ? 1 : 0)) == 1;
    internal static readonly bool ShowSystem = (int)Registry.GetValue(Options, "ShowSuperHidden", 0) == 1;
    static string Downloads() => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
        "{374DE290-123F-4565-9164-39C4925E467B}", null) as string
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public static readonly Entry[] DefaultFolders = {
        new(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop", true, "File folder"),
        new(Downloads(), "Downloads", true, "File folder"),
        new(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents", true, "File folder"),
        new(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Pictures", true, "File folder"),
        new(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Music", true, "File folder"),
        new(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Videos", true, "File folder")
    };
    internal static Entry[] Pins {get; private set;}=ReadPins();
    static Entry[] ReadPins() {
        var paths=ExplorerPreferences.PinnedFolders ?? DefaultFolders.Select(f=>f.Path).ToArray();
        return paths.Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p=>new Entry(p,Label(p),true,"File folder")).ToArray();
    }
    internal static bool ReloadPins() {
        var next=ReadPins();
        if(Pins.SequenceEqual(next)) return false;
        Pins=next;
        return true;
    }
    internal static bool IsPinned(string path)=>Pins.Any(f=>Same(f.Path,path));
    internal static void SetPinned(string path,bool pinned) {
        var paths=ReadPins().Select(f=>f.Path).Where(p=>!Same(p,path)).ToList();
        if(pinned) paths.Add(path);
        ExplorerPreferences.PinnedFolders=paths.ToArray();
        ReloadPins();
    }
    public static string Label(string path) => DefaultFolders.FirstOrDefault(e => Same(e.Path,path))?.Name
        ?? (path.Length == 3 && path[1]==':' ? "Local Disk (" + path.Substring(0,2) + ")" : Path.GetFileName(path));
    public static bool Same(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    internal static string TransferPath(string path) {
        bool device=path.StartsWith(@"\\.\",StringComparison.Ordinal);
        bool extended=path.StartsWith(@"\\?\",StringComparison.Ordinal) || path.StartsWith(@"\??\",StringComparison.Ordinal);
        if(device || extended) {
            var name=path.Substring(4);
            if(name.StartsWith(@"UNC\",StringComparison.OrdinalIgnoreCase)) path=@"\\"+name.Substring(4);
            else if(name.Length>=3 && char.IsLetter(name[0]) && name[1]==':' && name[2]=='\\') path=name;
            else throw new IOException("Choose a path on a drive or network share.");
            // Extended paths can name entries that DOS path normalization would change.
            if(extended && path.Split('\\').Any(part=>part.EndsWith(".",StringComparison.Ordinal) || part.EndsWith(" ",StringComparison.Ordinal)))
                throw new IOException("This path requires a file name ending in a dot or space, which Quick Drop cannot transfer.");
        }
        return Path.GetFullPath(path);
    }
    // Native file operations require the extended prefix for long absolute paths.
    internal static string Win32Path(string path) {
        if(path.Length<248 || path.StartsWith(@"\\?\",StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\",StringComparison.Ordinal) ? @"\\?\UNC\"+path.Substring(2) : @"\\?\"+path;
    }
    public static string Parent(string path) => path == Home || path == PC || path == Bin ? null : Directory.GetParent(path)?.FullName ?? PC;
    public static string Resolve(string source, string current)
    {
        string input = Environment.ExpandEnvironmentVariables(source.Trim().Trim('"'));
        if (Same(input,Home)) return Home;
        if (Same(input,PC)) return PC;
        if (Same(input,Bin) || Same(input,"shell:RecycleBinFolder")) return Bin;
        if (input.Length==2 && input[1]==':') input += "\\";
        if (input.Length==0) throw new ArgumentException();
        if (!Path.IsPathRooted(input))
            input = Path.Combine(current == Home || current == PC || current == Bin ? DefaultFolders[0].Path : current, input);
        string full = Path.GetFullPath(input);
        return full.Length <= Path.GetPathRoot(full).Length ? full : full.TrimEnd('\\');
    }
    public static Entry[] Drives() => DriveInfo.GetDrives().Select(d => {
        var entry = new Entry(d.Name,Label(d.Name),true,d.DriveType+" drive");
        try {
            if (d.DriveType != DriveType.Network && d.IsReady)
                return entry with { Name = d.VolumeLabel.Length>0 ? $"{d.VolumeLabel} ({d.Name.Substring(0,2)})" : entry.Name,
                                    Size=d.TotalSize, Free=d.AvailableFreeSpace };
        } catch (IOException) {} catch (UnauthorizedAccessException) {}
        return entry;
    }).ToArray();

    internal static Entry[] Filter(Entry[] source,string query) {
        var result=new List<Entry>();
        var match=new NameQuery(query);
        foreach(var f in source)
            if(match.Accept(f.OriginalName??f.Name)) result.Add(f);
        return result.ToArray();
    }
    public static void Sort(Entry[] entries,int field,bool descending) {
        Array.Sort(entries,(a,b)=>{
            if(field!=ModifiedSort && a.Folder!=b.Folder) return a.Folder ? -1 : 1;
            int order=field switch {
                ModifiedSort=>a.Modified.CompareTo(b.Modified),2=>Shell.StrCmpLogicalW(a.Type,b.Type),
                3=>a.Size.CompareTo(b.Size),_=>0};
            if(order==0) order=Shell.StrCmpLogicalW(a.Name,b.Name);
            return descending ? -order : order;
        });
    }

    internal static Entry FromInfo(FileSystemInfo f,Dictionary<string,string> types,bool showHidden,bool extensions) {
        bool folder=f is DirectoryInfo;
        if(folder && Same(f.Name,FolderData.Name)) return null;
        var flags=f.Attributes;
        bool hidden=(flags&FileAttributes.Hidden)!=0;
        if(hidden && (!showHidden || (!ShowSystem && (flags&FileAttributes.System)!=0))) return null;
        string type="File folder",name=f.Name;
        if(!folder) {
            var ext=f.Extension;
            if(!types.TryGetValue(ext,out type)) types[ext]=type=Shell.TypeName(ext);
            if(!extensions && name.Length>ext.Length) name=name.Substring(0,name.Length-ext.Length);
        }
        return new(f.FullName,name,folder,type,folder?-1:((FileInfo)f).Length,f.LastWriteTime,hidden);
    }
    public static Entry[] Read(string path, CancellationToken token)=>ReadFolder(path,token,null);
    internal static Entry[] ReadFolder(string path,CancellationToken token,Action<Entry[]> preview)
    {
        bool showHidden=ShowHidden,extensions=Extensions;
        var started=System.Diagnostics.Stopwatch.StartNew();
        if (path == Home) return Pins.Where(p=>p.Path.Length>0).Concat(Drives()).ToArray();
        if (path == PC) return Drives();
        if (path == Bin) return ShellCommands.BinEntries(token);
        if(path.Split(Path.DirectorySeparatorChar).Any(part=>Same(part,FolderData.Name))) return Array.Empty<Entry>();
        var result = new List<Entry>();
        var types = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new DirectoryInfo(path).EnumerateFileSystemInfos()) {
            token.ThrowIfCancellationRequested();
            try {
                var entry=FromInfo(f,types,showHidden,extensions);
                if(entry==null) continue;
                result.Add(entry);
                if(preview!=null && result.Count>=128 && (result.Count>=4096 || started.ElapsedMilliseconds>=80)) {
                    preview(result.Take(512).ToArray());
                    preview=null;
                }
            } catch (FileNotFoundException) {} catch (DirectoryNotFoundException) {}
              catch (UnauthorizedAccessException) {}
        }
        return result.ToArray();
    }
}

static class Shell
{
    [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    public static extern int StrCmpLogicalW(string a,string b);

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct FileInfo {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string Type;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path,uint attributes,out FileInfo info,uint size,uint flags);
    static readonly Dictionary<string,(DateTime Until,string Type)> typeNames=new(StringComparer.OrdinalIgnoreCase);
    public static string TypeName(string ext) {
        var now=DateTime.UtcNow;
        lock(typeNames) if(typeNames.TryGetValue(ext,out var hit) && hit.Until>now) return hit.Type;
        SHGetFileInfo("file"+ext,0x80,out var info,(uint)Marshal.SizeOf(typeof(FileInfo)),0x410);
        if(string.IsNullOrEmpty(info.Type)) return "File";
        lock(typeNames) {
            if(typeNames.Count>=512) typeNames.Clear();
            typeNames[ext]=(now.AddMinutes(2),info.Type);
        }
        return info.Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PixelSize { public int Width,Height; }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageFactory {
        [PreserveSig] int GetImage(PixelSize size,uint flags,out IntPtr bitmap);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IImageFactory item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr bitmap);

    // Keep thumbnail handlers off the UI thread, including slow video codecs.
    static readonly Lazy<Task<Dispatcher>> icons=new(StartWorker),thumbnails=new(StartWorker);
    static Task<Dispatcher> StartWorker() {
        var worker=new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => {
            worker.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return worker.Task;
    }
    public static async Task<BitmapSource> Image(Entry file,int size,CancellationToken token) {
        if(size>32 && !file.Folder && ModelPreview.Supports(Path.GetExtension(file.Path).ToLowerInvariant())) {
            try {return (await MediaCard.Thumbnail(file,0,token)).image;}
            catch(Exception ex) when(ex is not OperationCanceledException) {System.Diagnostics.Debug.WriteLine(ex.Message);}
        }
        var dispatcher = await (size<=32?icons:thumbnails).Value;
        return await dispatcher.InvokeAsync(()=>Load(file.Path,size),DispatcherPriority.Background,token);
    }
    static BitmapSource Load(string path,int size) {
        var iid = typeof(IImageFactory).GUID;
        if (SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out var item)<0) return null;
        IntPtr bitmap = IntPtr.Zero;
        try {
            if (item.GetImage(new PixelSize{Width=size,Height=size},size<=32 ? 4u : 0u,out bitmap)<0) return null;
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        } finally {
            if (bitmap!=IntPtr.Zero) DeleteObject(bitmap);
            Marshal.ReleaseComObject(item);
        }
    }
}
