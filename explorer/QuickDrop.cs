using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    internal void InitBackgroundMenu(Func<Cell,ContextMenu> create) {
        surface.MouseRightButtonUp+=(_,e)=>{
            if((board && gridLayout==null) || surface.IsMouseCaptured || e.OriginalSource!=surface) return;
            var point=e.GetPosition(surface);
            if(board && Hit(point)>=0) return;
            var menu=create(board ? CursorPosition(point) : default);
            if(menu==null) return;
            e.Handled=true;
            Select(null);
            menu.PlacementTarget=surface;
            menu.Placement=PlacementMode.MousePoint;
            menu.IsOpen=true;
        };
    }
    Cell CursorPosition(Point point)=>Cell.AtPoint((point.X-x)/GridStep,(point.Y-y)/GridStep);
    internal void SelectAdded(string path) {
        if(indices.TryGetValue(path,out var i)) Select(items[i]);
    }
    internal Cell DropPosition(bool paste) {
        var p=paste?new Point(surface.ActualWidth/2,surface.ActualHeight/2):Mouse.GetPosition(surface);
        var center=Snap(p);
        return new Cell(center.Column-BoardLayout.Span/2,center.Row-BoardLayout.Span/2);
    }
    internal void CenterOn(string path) {
        if(gridLayout==null || !indices.TryGetValue(path,out var i)) return;
        var cell=gridLayout[path];
        var half=gridLayout.StyleOf(path).Size/2d;
        Select(items[i]);
        Fly(new Camera(cell.X+half,cell.Y+gridLayout.Rows(path)/2d,Math.Max(Zoom,1)));
    }
}

sealed partial class Explorer
{
    bool copying;
    bool clipboardReady;
    bool HasPasteData() {
        try {return Clipboard.ContainsFileDropList() || Clipboard.ContainsImage() ||
            (current?.Mode==Mode.Board && FileView.ReadBoardClipboard(Clipboard.GetDataObject())!=null);}
        catch(ExternalException) {return false;}
    }
    void UpdatePaste() {
        clipboardReady=HasPasteData();
        UpdateCommands();
    }
    [DllImport("user32.dll")]
    static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    IntPtr ClipboardMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled) {
        if(message==0x0219 && (wParam.ToInt32() is 0x8000 or 0x8004 or 7)) DrivesChanged();
        if(message==0x031D) Dispatcher.InvokeAsync(UpdatePaste);
        return IntPtr.Zero;
    }
    bool AcceptsDrop=>CanAddItems && !files.DraggingOut;
    internal bool CanAddItems=>activeDocument==null && !copying && current!=null && (current.Mode!=Mode.Board || boardLayout!=null) &&
        current.Path!=Files.Home && current.Path!=Files.PC && current.Path!=Files.Bin;
    void InitDrop() {
        files.InitBackgroundMenu(BackgroundMenu);
        files.AllowDrop=true;
        files.PreviewDragOver+=(_,e)=>{
            e.Effects=AcceptsDrop && e.AllowedEffects.HasFlag(DragDropEffects.Copy) && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
        };
        files.PreviewDrop+=(_,e)=>{
            e.Handled=true;
            e.Effects=DragDropEffects.None;
            if(!AcceptsDrop || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return;
            if(e.Data.GetData(DataFormats.FileDrop) is string[] sources) {
                e.Effects=DragDropEffects.Copy;
                CopyToBoard(sources,null,current.Mode==Mode.Board ? files.DropPosition(false) : default);
            }
        };
        SourceInitialized+=(_,_)=>{
            var hwnd=new System.Windows.Interop.WindowInteropHelper(this).Handle;
            System.Windows.Interop.HwndSource.FromHwnd(hwnd).AddHook(ClipboardMessage);
            AddClipboardFormatListener(hwnd);
            Closed+=(_,_)=>RemoveClipboardFormatListener(hwnd);
            UpdatePaste();
        };
        Activated+=(_,_)=>UpdatePaste();
    }
    ContextMenu BackgroundMenu(Cell origin) {
        if(current.Path==Files.Bin) {
            var bin=new AppMenu();
            bin.AddCommand("Refresh","\uE72C",Refresh);
            bin.AddCommand("Empty Recycle Bin…","\uE74D",EmptyBin,entries.Length>0);
            return bin;
        }
        if(!CanAddItems) return null;
        var mode=current.Mode;
        var folder=current.Path;
        var menu=new AppMenu();
        void Add(string name,string icon,Action run,bool enabled=true) {
            menu.AddCommand(name,icon,()=>{
                if(CanAddItems && current.Mode==mode && Files.Same(folder,current.Path)) run();
            },enabled);
        }
        Add("Paste","\uE77F",()=>PasteFiles(origin),HasPasteData());
        Add("New Folder","\uE8B7",()=>CreateAt(origin,true));
        Add("New txt","\uE8A5",()=>CreateAt(origin,false));
        menu.AddDivider();
        Add("Open in Terminal","\uE756",()=>{
            try {
                var wt=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","wt.exe");
                bool available=File.Exists(wt);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                    FileName=available?wt:Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe"),
                    Arguments=available?"-d .":"-NoLogo",WorkingDirectory=folder,UseShellExecute=false
                });
            } catch(Exception ex) {MessageBox.Show(this,ex.Message,"Open in Terminal");}
        });
        Add("Windows Shell…","\uE712",()=>{
            try {ShellCommands.WithMenu(this,new[]{folder},background:true);}
            catch(Exception ex) {MessageBox.Show(this,ex.Message,"Windows Shell");}
        });
        return menu;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateDirectory(string path,IntPtr security);
    static string CreateEmpty(string folder,bool directory) {
        for(int i=1;i<=10000;i++) {
            var suffix=i==1?"":$" ({i})";
            var path=Path.Combine(folder,directory?"New Folder"+suffix:"New Text Document"+suffix+".txt");
            if(directory) {
                if(CreateDirectory(path,IntPtr.Zero)) return path;
                int error=Marshal.GetLastWin32Error();
                if(error!=183 && error!=80) throw new IOException(new System.ComponentModel.Win32Exception(error).Message);
            } else {
                try {
                    if(Directory.Exists(path)) continue;
                    using(File.Open(path,FileMode.CreateNew,FileAccess.Write)) {}
                    return path;
                } catch(IOException ex) when((ex.HResult&65535) is 80 or 183) {}
            }
        }
        throw new IOException("No available name.");
    }
    async void CreateAt(Cell origin,bool directory) {
        var folder=current.Path;
        bool onBoard=current.Mode==Mode.Board;
        copying=true;
        UpdateCommands();
        try {
            var path=await Task.Run(()=>CreateEmpty(folder,directory));
            files.RecordCreation(new[]{path});
            await ShowAdded(folder,new[]{path},onBoard ? origin : null,true);
        } catch(OperationCanceledException) {}
          catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            MessageBox.Show(this,ex.Message,directory?"New Folder":"New txt");
        } finally {copying=false;UpdateCommands();}
    }

    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();
    internal bool CanPasteHere=>CanAddItems && HasPasteData();
    internal void Duplicate(string[] paths) {
        if(CanAddItems && paths.Length>0)
            CopyToBoard(paths,null,current.Mode==Mode.Board ? files.DropPosition(true) : default);
    }
    internal void Duplicate(string[] paths,BoardMark[] marks,Cell origin) {
        if(CanAddItems && paths.Length>0) CopyToBoard(paths,null,origin,boardMarks:marks);
    }
    internal void PasteFiles()=>PasteFiles(null);
    void PasteFiles(Cell? at) {
        if(!CanAddItems) {
            if(!copying) MessageBox.Show(this,"Open a folder to paste files.","Quick Drop");
            return;
        }
        try {
            var clipboard=Clipboard.GetDataObject();
            var marks=current.Mode==Mode.Board?FileView.ReadBoardClipboard(clipboard):null;
            var origin=at??(current.Mode==Mode.Board?files.DropPosition(true):default);
            var sources=clipboard?.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
            BitmapSource picture=null;
            if(sources.Length==0 && Clipboard.ContainsImage()) {
                picture=Clipboard.GetImage();
                if(picture!=null) picture.Freeze();
            }
            var effect=clipboard?.GetData("Preferred DropEffect") as MemoryStream;
            bool move=sources.Length>0 && effect?.Length>=4 && BitConverter.ToInt32(effect.ToArray(),0)==(int)DragDropEffects.Move;
            if(sources.Length>0 || picture!=null) CopyToBoard(sources,picture,origin,move,at.HasValue,marks);
            else if(marks!=null) files.PasteBoardMarks(marks,origin);
        } catch(Exception ex) when(ex is ExternalException or InvalidOperationException) {
            MessageBox.Show(this,"Clipboard unavailable. Try again.","Quick Drop");
        }
    }

    internal static string CopyOne(string folder,string source,BitmapSource image=null) {
        bool directory=source!=null && (File.GetAttributes(source)&FileAttributes.Directory)!=0;
        if(directory) {
            source=Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
            var destination=Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)+"\\";
            if(destination.StartsWith(source+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("A folder cannot be copied into itself.");
            if(source.Length<=2) throw new IOException("Choose a folder inside the drive.");
        }
        string name=source==null?"Clipboard.png":Path.GetFileName(source);
        for(int i=1;i<=10000;i++) {
            var target=Path.Combine(folder,i==1?name:directory?$"{name} ({i})":$"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
            if(File.Exists(target) || Directory.Exists(target)) continue;
            if(directory) {
                Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source,target,false);
                return target;
            }
            try {
                if(source!=null) File.Copy(source,target,false);
                else {
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write);
                    encoder.Save(output);
                }
                return target;
            } catch(IOException ex) when((ex.HResult&65535) is 80 or 183) {}
        }
        throw new IOException("No available file name.");
    }

    internal static string MoveOne(string folder,string source) {
        var target=Path.Combine(folder,Path.GetFileName(source));
        if(Directory.Exists(source)) Directory.Move(source,target);
        else File.Move(source,target);
        return target;
    }

    async void CopyToBoard(string[] sources,BitmapSource picture,Cell origin,bool move=false,bool atCursor=false,BoardMark[] boardMarks=null) {
        var tab=current;
        var folder=current.Path;
        uint sequence=move?GetClipboardSequenceNumber():0;
        var completed=new List<string>();
        var movedFrom=new List<string>();
        var failures=new List<string>();
        bool onBoard=current.Mode==Mode.Board;
        copying=true;
        UpdateCommands();
        status.Text=(move?"Moving to ":"Copying to ")+Files.Label(folder)+"…";
        try {
            await Task.Run(()=>{
                foreach(string source in picture==null?sources:new string[]{null}) {
                    try {completed.Add(move?MoveOne(folder,source):CopyOne(folder,source,picture));if(move) movedFrom.Add(source);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or ExternalException) {
                        failures.Add(Path.GetFileName(source)+"  "+ex.Message);
                    }
                }
            });
            if(completed.Count>0) {
                if(move) files.RecordMove(movedFrom.ToArray(),completed.ToArray());
                else files.RecordCreation(completed.ToArray());
            }
            if(move && completed.Count==sources.Length && sequence!=0 && sequence==GetClipboardSequenceNumber()) {
                try {Clipboard.Clear();} catch(ExternalException) {}
            }
            if(failures.Count>0 && Files.Same(current.Path,folder)) Refresh();
            else if(completed.Count>0) {
                bool pasteMarks=onBoard && boardMarks?.Length>0 && current==tab;
                await ShowAdded(folder,completed,onBoard ? origin : null,atCursor || pasteMarks);
                if(pasteMarks && current==tab && Files.Same(current.Path,folder)) {
                    var mapping=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    for(int i=0;i<sources.Length;i++) mapping[sources[i]]=completed[i];
                    files.PasteBoardMarks(boardMarks,origin,mapping);
                }
            }
            else UpdateSelection();
        } catch(OperationCanceledException) {}
          catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {failures.Add(ex.Message);}
        finally {copying=false;UpdatePaste();}
        if(failures.Count>0) MessageBox.Show(this,string.Join("\n",failures.Take(5)),"Quick Drop");
    }

    async Task ShowAdded(string folder,IEnumerable<string> completed,Cell? origin,bool atCursor) {
        if(!Files.Same(current.Path,folder)) {UpdateSelection();return;}
        if(!origin.HasValue || current.Mode!=Mode.Board) {Refresh();return;}
        current.Filter="";
        updating=true;search.Clear();updating=false;
        var token=loading.Token;
        var refreshed=await Task.Run(()=>Files.Read(folder,token),token);
        if(token.IsCancellationRequested || !Files.Same(current.Path,folder)) return;
        if(current.Mode!=Mode.Board || boardLayout==null) {Refresh();return;}
        var added=new HashSet<string>(completed,StringComparer.OrdinalIgnoreCase);
        var previous=new HashSet<string>(entries.Select(e=>e.Path),StringComparer.OrdinalIgnoreCase);
        entries=refreshed;
        if(!previous.SetEquals(entries.Where(e=>!added.Contains(e.Path)).Select(e=>e.Path)))
            boardLayout=new BoardLayout(folder,entries,files.BoardColumns,page:boardPage);
        var paths=new HashSet<string>(entries.Select(e=>e.Path),StringComparer.OrdinalIgnoreCase);
        var shown=completed.Where(paths.Contains).ToArray();
        if(!boardLayout.PlaceCopies(shown,origin.Value,files.BoardColumns,atCursor)) {
            boardLayout=new BoardLayout(folder,entries,files.BoardColumns,page:boardPage);
            Display();
            throw new IOException("Could not save the new board positions.");
        }
        Display();
        if(shown.Length==0) return;
        if(atCursor) files.SelectAdded(shown[0]);
        else files.CenterOn(shown[0]);
    }
}
