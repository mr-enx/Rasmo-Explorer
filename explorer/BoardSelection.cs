using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    internal const string BoardClipboardFormat="Rasmo.Explorer.BoardSelection";
    static string clipboardId;
    static BoardMark[] clipboardMarks;
    internal static BoardMark[] ReadBoardClipboard(IDataObject data) =>
        clipboardId!=null && Equals(data?.GetData(BoardClipboardFormat,false),clipboardId)?clipboardMarks:null;

    internal bool BoardGestureActive=>surface.IsMouseCaptured;
    internal bool CanCopySelection=>SelectionCount>0 || SelectedMarks().Any();
    internal bool CanDeleteBoardSelection=>SelectionCount>0?CanDeleteSelection:SelectedMarks().Any();
    bool MultipleBoardItems=>SelectionCount+selectedAreas.Count+selectedLinks.Count>1;
    bool IsMarkSelected(BoardMark mark)=>mark==selectedMark ||
        (mark.Width>0?selectedAreas.Contains(mark.End):selectedLinks.Contains(mark));

    IEnumerable<BoardMark> SelectedMarks() {
        if(selectedMark!=null) return new[]{selectedMark};
        if(selectedAreas.Count==0 && selectedLinks.Count==0) return Array.Empty<BoardMark>();
        return gridLayout.Marks.Where(IsMarkSelected);
    }

    void SetBoardSelection(Entry[] files,BoardMark[] marks) {
        SetSelection(files);
        selectedMark=files.Length==0 && marks.Length==1?marks[0]:null;
        if(selectedMark!=null) return;
        foreach(var mark in marks) {
            if(mark.Width>0) selectedAreas.Add(mark.End);
            else selectedLinks.Add(mark);
        }
    }

    void ToggleMark(BoardMark mark) {
        surface.Focus();
        var marks=new HashSet<BoardMark>(SelectedMarks());
        if(!marks.Add(mark)) marks.Remove(mark);
        SetBoardSelection(items.Where(IsSelected).ToArray(),marks.ToArray());
        RefreshSelection();
    }

    bool IntersectsMark(Rect box,BoardMark mark) {
        if(mark.Kind=="Frame") return box.Contains(MarkRect(mark));
        if(mark.Width>0) return box.IntersectsWith(MarkRect(mark));
        if(mark.Kind!="Arrow") return false;
        var points=LinkRoute(mark,out _,out _);
        if(points==null) return false;
        for(int i=1;i<points.Count;i++)
            if(box.IntersectsWith(new Rect(points[i-1],points[i]))) return true;
        return false;
    }

    Rect SelectionBounds(BoardMark mark) {
        if(mark.Width>0) return MarkRect(mark);
        var bounds=Rect.Empty;
        if(mark.Kind=="Arrow" && LinkRoute(mark,out _,out _) is { } points)
            foreach(var point in points) bounds.Union(point);
        return bounds;
    }

    void ChangeSelectedMarks(string kind,Func<BoardMark,BoardMark> change) {
        var marks=SelectedMarks().ToArray();
        if(!marks.Any(m=>m.Kind==kind)) return;
        var selected=new HashSet<BoardMark>(marks);
        BoardMark Edit(BoardMark mark)=>mark.Kind==kind && selected.Contains(mark)?change(mark):mark;
        var state=gridLayout.Snapshot();
        if(!gridLayout.Restore(state with {Marks=state.Marks.Select(Edit).ToArray()})) return;
        SetBoardSelection(items.Where(IsSelected).ToArray(),marks.Select(Edit).ToArray());
        RefreshSelection();
    }

    void ColorBoardSelection(int tint) {
        var state=gridLayout.Snapshot();
        var files=new HashSet<string>(items.Where(IsSelected).Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
        var cards=state.Cards.Select(c=>files.Contains(c.Path)?(c.Path,c.Cell,c.Style with {Tint=tint}):c).ToArray();
        var marks=state.Marks.Select(m=>IsMarkSelected(m)?m.Kind switch {
            "Note"=>m with {NoteColor=tint},
            "Frame"=>m with {FrameTint=tint},
            _=>m
        }:m).ToArray();
        if(!gridLayout.Restore(new LayoutState(cards,marks))) return;
        foreach(var path in files) {
            int index=indices[path];
            if(!visible.TryGetValue(index,out var tile)) continue;
            tile.Background=BackgroundFor(items[index],tile.IsMouseOver);
        }
        RefreshSelection();
    }

    void SetBoardClipboard(DataObject data,BoardMark[] marks) {
        var id=Guid.NewGuid().ToString("N");
        data.SetData(BoardClipboardFormat,id);
        Clipboard.SetDataObject(data,true);
        clipboardId=id;
        clipboardMarks=marks;
    }

    internal void DuplicateBoardSelection() {
        var marks=SelectedMarks().ToArray();
        var paths=items.Where(IsSelected).Select(f=>f.Path).ToArray();
        var areas=marks.Where(m=>m.Width>0).ToArray();
        var origin=areas.Length==0?DropPosition(true):
            new Cell(areas.Min(m=>m.Start.Column)+2,areas.Min(m=>m.Start.Row)+2);
        if(paths.Length==0 && marks.Length>0) PasteBoardMarks(marks,origin);
        else if(Window.GetWindow(this) is Explorer explorer) explorer.Duplicate(paths,marks,origin);
    }

    internal void PasteBoardMarks(BoardMark[] marks,Cell origin,Dictionary<string,string> files=null) {
        if(!board || gridLayout==null || marks.Length==0) return;
        files??=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var areas=marks.Where(m=>m.Width>0).ToArray();
        var added=new List<BoardMark>();
        var ids=areas.ToDictionary(m=>m.End,m=>"#"+Guid.NewGuid().ToString("N"));
        string Map(string id)=>ids.TryGetValue(id,out var area)?area:files.TryGetValue(id,out var path)?path:id;
        if(areas.Length>0) {
            int dx=origin.Column-areas.Min(m=>m.Start.Column),dy=origin.Row-areas.Min(m=>m.Start.Row);
            added.AddRange(areas.Select(m=>m with {Start=m.Start.Shifted(dx,dy),End=ids[m.End]}));
        }
        var targets=new HashSet<string>(indices.Keys,StringComparer.OrdinalIgnoreCase);
        targets.UnionWith(gridLayout.Marks.Concat(added).Where(m=>m.Width>0).Select(m=>m.End));
        int skipped=0;
        foreach(var link in marks.Where(m=>m.Width==0)) {
            var next=link with {Text=Map(link.Text),End=Map(link.End)};
            if(!targets.Contains(next.Text) || !targets.Contains(next.End)) {skipped++;continue;}
            if(next.Kind=="Arrow") {
                var occupied=new HashSet<Cell>(gridLayout.Marks.Concat(added)
                    .Where(m=>m.Kind=="Arrow" && m.Text==next.Text && m.End==next.End).Select(m=>m.Start));
                if(occupied.Contains(next.Start)) {
                    var ports=Enumerable.Range(1,4).SelectMany(a=>Enumerable.Range(1,4).Select(b=>new Cell(a,b)));
                    var free=ports.FirstOrDefault(c=>!occupied.Contains(c));
                    if(free==default) {skipped++;continue;}
                    next=next with {Start=free};
                }
            }
            added.Add(next);
        }
        if(added.Count>0) {
            var state=gridLayout.Snapshot();
            if(!gridLayout.Restore(state with {Marks=state.Marks.Concat(added).ToArray()})) {
                MessageBox.Show(Window.GetWindow(this),"Could not save the pasted board items.","Paste");
                return;
            }
            SetBoardSelection(items.Where(f=>files.ContainsValue(f.Path)).ToArray(),added.ToArray());
            RefreshSelection();
        }
        if(skipped>0) MessageBox.Show(Window.GetWindow(this),
            "Some links could not be pasted because their endpoints were missing or already fully connected.","Paste");
    }
}
