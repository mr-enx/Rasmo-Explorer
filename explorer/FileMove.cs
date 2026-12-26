using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    Entry moveSource;
    LayoutState fileMoveOrigin;
    readonly TextBlock moveHint=new() {
        Background=Color("224F76"),Foreground=Color("FFFFFF"),Padding=new Thickness(9,5,9,5),
        HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
        Visibility=Visibility.Collapsed,IsHitTestVisible=false
    };

    void SetMoveFolder(int index) {
        if(drop==index) return;
        int previous=drop;
        drop=index;
        if(board) {RenderBoard();return;}
        if(visible.TryGetValue(previous,out var old))
            old.Background=BackgroundFor(items[previous],old.IsMouseOver);
        if(visible.TryGetValue(index,out var tile)) tile.Background=Color("286747");
    }

    void PreviewFiles(Point pointer) {
        var delta=pointer-pressed;
        if(!dragged && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
        dragged=true;
        if(fileMoveOrigin!=null) gridLayout.Rollback(fileMoveOrigin);
        int hit=-1;
        bool inside=new Rect(surface.RenderSize).Contains(pointer);
        if(inside) {
            if(board) hit=Hit(pointer);
            else foreach(var pair in visible) {
                var tile=pair.Value;
                if(!new Rect(Canvas.GetLeft(tile),Canvas.GetTop(tile),tile.Width,tile.Height).Contains(pointer)) continue;
                hit=pair.Key;
                break;
            }
        }
        SetMoveFolder(hit>=0 && !items[hit].InBin && items[hit].Folder && !IsSelected(items[hit]) ? hit : -1);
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
        moveHint.Text=SelectionCount+(SelectionCount==1?" item":" items")+(drop>=0?" → "+items[drop].Name:"");
        moveHint.Margin=new Thickness(Math.Max(0,Math.Min(pointer.X+14,surface.ActualWidth-170)),
            Math.Max(0,Math.Min(pointer.Y+14,surface.ActualHeight-36)),0,0);
        moveHint.Visibility=Visibility.Visible;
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
        var cards=state.Cards.Select(c=>paths.Contains(c.Path)?(c.Path,Shift(c.Cell),c.Style):c).ToArray();
        var marks=state.Marks.Select(m=>m.Width>0 && areas.Contains(m.End)?m with {Start=Shift(m.Start)}:m).ToArray();
        Apply(new LayoutState(cards,marks));
        return true;
    }
}
