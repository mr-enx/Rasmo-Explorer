using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    Entry moveSource;
    internal bool DraggingOut { get; private set; }
    internal string DragSourceFolder { get; private set; }
    Popup dragPreview;
    TextBlock dragCaption;

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo {
        public int size,left,top,right,bottom,workLeft,workTop,workRight,workBottom,flags;
    }
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(System.Drawing.Point point,uint flags);
    [DllImport("user32.dll")]
    static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);

    void ShowDragPreview() {
        if(dragPreview==null) {
            var file=moveSource??items[moving];
            var card=new Border {
                Background=Brushes.White,CornerRadius=new CornerRadius(4),Padding=new Thickness(5),
                Child=Icon(file,90,true)
            };
            var stack=new StackPanel{Width=100,Children={card}};
            dragCaption=new TextBlock {
                Foreground=Brushes.White,Background=Color("224F76"),Padding=new Thickness(4,2,4,2),
                TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis
            };
            stack.Children.Add(dragCaption);
            stack.SizeChanged+=(_,_)=>PositionDragPreview();
            dragPreview=new Popup {
                PlacementTarget=surface,Placement=PlacementMode.MousePoint,Child=stack,
                AllowsTransparency=true,IsHitTestVisible=false,StaysOpen=true,Focusable=false
            };
            dragPreview.Opened+=(_,_)=>{
                if(PresentationSource.FromVisual(stack) is not HwndSource source) return;
                const int extendedStyle=-20,transparent=0x20;
                SetWindowLong(source.Handle,extendedStyle,GetWindowLong(source.Handle,extendedStyle)|transparent);
                PositionDragPreview();
            };
        }
        dragCaption.Text=drop>=0 ? "→ "+items[drop].Name : SelectionCount>1 ? SelectionCount+" items" : "";
        dragCaption.Visibility=dragCaption.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        dragPreview.IsOpen=true;
        PositionDragPreview();
    }

    void PositionDragPreview()=>PositionDragPreview(dragPreview,64);
    internal static void PositionDragPreview(Popup preview,double offset) {
        // OLE owns the mouse outside the view. Keep the transparent popup above the pointer in screen pixels.
        if(preview?.Child is not FrameworkElement content ||
            PresentationSource.FromVisual(content) is not HwndSource source || !GetCursorPos(out var p)) return;
        var scale=source.CompositionTarget.TransformToDevice;
        int x=p.X-(int)(offset*scale.M11),y=p.Y-(int)((content.ActualHeight+8)*scale.M22);
        var screen=new MonitorInfo{size=Marshal.SizeOf<MonitorInfo>()};
        if(GetMonitorInfo(MonitorFromPoint(p,2),ref screen)) {
            x=Math.Max(screen.left,Math.Min(x,screen.right-(int)(content.ActualWidth*scale.M11)));
            if(y<screen.top) y=p.Y+(int)(24*scale.M22);
        }
        const uint noSize=1,noZOrder=4,noActivate=16;
        SetWindowPos(source.Handle,IntPtr.Zero,x,y,0,0,noSize|noZOrder|noActivate);
    }

    void HideDragPreview() {
        if(dragPreview==null) return;
        dragPreview.IsOpen=false;
        dragPreview=null;
        dragCaption=null;
    }

    bool StartExternalDrag(Point pointer) {
        if(new Rect(surface.RenderSize).Contains(pointer)) return false;
        var delta=pointer-pressed;
        if(!dragged && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return false;
        if(!CanCutSelection) return false;

        var paths=items.Where(IsSelected).Select(f=>f.Path).ToArray();
        DragSourceFolder=Path.GetDirectoryName(paths[0]);
        DraggingOut=true;
        try {
            SetMoveFolder(-1);
            ShowDragPreview();
            // Restore the board preview and release mouse capture before entering the OLE drag loop.
            CancelGesture();
            foreach(var pair in visible)
                if(IsSelected(items[pair.Key])) MediaCard.Release(pair.Value);
            var data=new DataObject(DataFormats.FileDrop,paths);
            var effect=DragDrop.DoDragDrop(this,data,DragDropEffects.Copy|DragDropEffects.Move|DragDropEffects.Link);
            if((effect & DragDropEffects.Move)!=0) Transferred?.Invoke();
        } catch(System.Runtime.InteropServices.ExternalException ex) {
            MessageBox.Show(Window.GetWindow(this),ex.Message,"Drag files",MessageBoxButton.OK,MessageBoxImage.Warning);
        } finally {DragSourceFolder=null;DraggingOut=false;HideDragPreview();}
        return true;
    }

    LayoutState fileMoveOrigin;

    void SetMoveFolder(int index) {
        if(drop==index) return;
        int previous=drop;
        drop=index;
        if(board) {RenderBoard();return;}
        if(visible.TryGetValue(previous,out var old))
            old.Background=BackgroundFor(items[previous],old.IsMouseOver);
        if(visible.TryGetValue(index,out var tile)) tile.Background=Color("286747");
    }

    int FolderAt(Point pointer,bool excludeSelection) {
        if(!new Rect(surface.RenderSize).Contains(pointer)) return -1;
        int hit=-1;
        if(board) {
            if(gridLayout==null) return -1;
            hit=Hit(pointer);
        } else foreach(var pair in visible) {
            var tile=pair.Value;
            if(!new Rect(Canvas.GetLeft(tile),Canvas.GetTop(tile),tile.Width,tile.Height).Contains(pointer)) continue;
            hit=pair.Key;
            break;
        }
        return hit>=0 && !items[hit].InBin && items[hit].Folder &&
            (!excludeSelection || !IsSelected(items[hit])) ? hit : -1;
    }

    internal string DropFolder(DragEventArgs e) {
        int hit=FolderAt(e.GetPosition(surface),false);
        SetMoveFolder(hit);
        return hit<0 ? null : items[hit].Path;
    }
    internal void ClearDropFolder()=>SetMoveFolder(-1);

    void PreviewFiles(Point pointer) {
        var delta=pointer-pressed;
        if(!dragged && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
        dragged=true;
        if(fileMoveOrigin!=null) gridLayout.Rollback(fileMoveOrigin);
        bool inside=new Rect(surface.RenderSize).Contains(pointer);
        SetMoveFolder(FolderAt(pointer,true));
        bool canMove=false;
        if(board) {
            fileMoveOrigin??=gridLayout.Snapshot();
            if(inside && drop<0) {
                var paths=new HashSet<string>(groupSelection.Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
                var offset=default(Cell).Offset(delta,GridStep);
                canMove=offset==default || gridLayout.PreviewGroupMove(fileMoveOrigin,paths,new HashSet<string>(),offset);
            }
            mapContent=null;
            RenderBoard();
        }
        surface.Cursor=drop>=0 || canMove?Cursors.SizeAll:Cursors.No;
    }

    void FinishFiles(Point pointer) {
        PreviewFiles(pointer);
        var source=moveSource;
        var folder=drop>=0?items[drop]:null;
        CancelGesture();
        if(!dragged) {Select(source);return;}
        if(!new Rect(surface.RenderSize).Contains(pointer)) return;
        if(folder==null) {
            if(board && gridLayout.MoveGroup(groupSelection,pointer-pressed,GridStep)) {
                RenderBoard();
                Changed?.Invoke();
            }
            return;
        }
        var paths=items.Where(IsSelected).Select(f=>f.Path).ToArray();
        foreach(var pair in visible)
            if(IsSelected(items[pair.Key])) MediaCard.Release(pair.Value);
        if(!FileOwners.Confirm(Window.GetWindow(this),paths,"move")) return;
        try {MoveFiles(paths,folder.Path);RecordMove(paths,paths.Select(p=>Path.Combine(folder.Path,Path.GetFileName(p))).ToArray());}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {
            MessageBox.Show(Window.GetWindow(this),ex.Message,"Move items",MessageBoxButton.OK,MessageBoxImage.Warning);
        } finally {Transferred?.Invoke();}
    }

    static void MoveFiles(string[] sources,string folder) {
        if((File.GetAttributes(folder)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
            throw new IOException("Choose a regular folder.");
        foreach(var source in sources) {
            if(Files.Same(source,folder) || !Files.Same(Path.GetDirectoryName(source),Path.GetDirectoryName(folder)) ||
                (File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Choose items and a destination folder in the same directory.");
            var destination=Path.Combine(folder,Path.GetFileName(source));
            if(File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("An item already exists at "+destination);
        }
        var moved=new Stack<string>();
        try {
            foreach(var source in sources) moved.Push(Explorer.MoveOne(folder,source));
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {
            var remaining=new List<string>();
            foreach(var path in moved) {
                try {Explorer.MoveOne(Path.GetDirectoryName(folder),path);}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException) {
                    remaining.Add(path);
                }
            }
            if(remaining.Count>0) throw new IOException(ex.Message+"\nItems still at destination:\n"+string.Join("\n",remaining),ex);
            throw;
        }
    }
}

sealed partial class BoardLayout
{
    internal bool MoveGroup(IEnumerable<Entry> selection,Vector delta,double pitch) {
        var offset=default(Cell).Offset(delta,pitch);
        if(offset==default) return false;
        var paths=new HashSet<string>(selection.Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
        var state=Snapshot();
        if(!PreviewGroupMove(state,paths,new HashSet<string>(),offset)) return false;
        if(CommitPreview()) return true;
        Rollback(state);
        return false;
    }

    internal void IncludeFrameContents(LayoutState state,HashSet<string> paths,HashSet<string> areas) {
        foreach(var frame in state.Marks.Where(m=>m.Kind is "Frame" or "Group" && areas.Contains(m.End)).ToArray()) {
            bool Inside(Cell cell)=>cell.Column>=frame.Start.Column && cell.Row>=frame.Start.Row &&
                cell.Column<frame.Start.Column+frame.Width && cell.Row<frame.Start.Row+frame.Height;
            foreach(var card in state.Cards)
                if(Inside(card.Cell)) paths.Add(card.Path);
            foreach(var mark in state.Marks)
                if(mark.Width>0 && Inside(mark.Start) && (mark.Kind=="Note" ||
                    mark.Start.Column+mark.Width<=frame.Start.Column+frame.Width &&
                    mark.Start.Row+mark.Height<=frame.Start.Row+frame.Height)) areas.Add(mark.End);
        }
    }

    internal bool PreviewGroupMove(LayoutState state,HashSet<string> paths,HashSet<string> areas,Cell offset) {
        if(Error!=null) return false;
        Cell Shift(Cell cell)=>cell.Shifted(offset.Column,offset.Row);
        foreach(var card in state.Cards) {
            if(paths.Contains(card.Path) && At(Shift(card.Cell)) is string other && !paths.Contains(other)) return false;
        }
        foreach(var path in paths) if(positions.TryGetValue(path,out var at)) RemoveAnchor(at);
        foreach(var card in state.Cards) if(paths.Contains(card.Path)) Place(card.Path,Shift(card.Cell));
        for(int i=0;i<state.Marks.Length;i++) {
            var mark=state.Marks[i];
            if(mark.Width>0 && areas.Contains(mark.End)) Marks[i]=mark with {Start=Shift(mark.Start)};
        }
        return true;
    }
}
