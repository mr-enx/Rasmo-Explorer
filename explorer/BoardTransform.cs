using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    static readonly Lazy<Cursor> Grabbing=new(()=>{
        using var stream=typeof(FileView).Assembly.GetManifestResourceStream("Grabbing.cur");
        return new Cursor(stream,true);
    });
    // The board rebuilds its visuals on each grid crossing. Keep the animation alive across redraws.
    BoardMark animatedNote;
    readonly TranslateTransform noteLift=new();
    readonly TranslateTransform noteMotion=new();

    void AnimateLift(bool raised) {
        var animation=new DoubleAnimation(raised?.81*GridStep:0,
            TimeSpan.FromMilliseconds(raised?430:340)) {
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}
        };
        noteLift.BeginAnimation(TranslateTransform.YProperty,animation);
    }

    bool NoteGroup=>selectedAreas.Count>1 && SelectionCount==0 && selectedLinks.Count==0 && GroupNotes().Count()==selectedAreas.Count;
    bool MovingGroup=>groupPaths!=null;
    HashSet<string> groupPaths,groupAreas;
    bool MovingNote=>originalMark?.Kind=="Note" && edgeX==0 && edgeY==0;
    Cursor TransformCursor=>MovingNote?Grabbing.Value:edgeX==0 && edgeY==0?Cursors.SizeAll:EdgeCursor(edgeX,edgeY);

    readonly Canvas handles=new();
    BoardMark selectedMark,originalMark;
    LayoutState originalLayout;
    Cell anchor,lastOffset;
    Point pointerStart;
    int edgeX,edgeY,initialSize;
    bool validPreview;
    bool transforming=>originalLayout!=null;

    Rect MarkRect(BoardMark m)=>new(World(m.Start),new Size(m.Width*GridStep,m.Height*GridStep));
    void SelectMark(BoardMark mark) {
        StopMotion();
        surface.Focus();
        Selected=null;
        selectedMark=mark;
        RenderBoard();
        Changed?.Invoke();
    }

    bool BeginAreaMoveAt(Point p) {
        var frame=gridLayout.Marks.Where(m=>m.Kind=="Group" || (m.Kind=="Frame" && IsMarkSelected(m)))
            .Where(m=>MarkRect(m).Contains(p)).OrderBy(m=>m.Width*m.Height).FirstOrDefault();
        if(frame==null) return false;
        BeginTransform(null,frame,p,0,0);
        return true;
    }

    static Cursor EdgeCursor(int dx,int dy)=>dx==0?Cursors.SizeNS:dy==0?Cursors.SizeWE:
        dx==dy?Cursors.SizeNWSE:Cursors.SizeNESW;

    const double NoteEdgeBand=11;

    static double FrameBand(Rect r)=>Math.Min(NoteEdgeBand,Math.Min(r.Width,r.Height)/4);

    static (int dx,int dy) FrameEdgeDirection(Rect area,Point point) {
        double band=FrameBand(area);
        return (point.X<=area.Left+band?-1:point.X>=area.Right-band?1:0,
                point.Y<=area.Top+band?-1:point.Y>=area.Bottom-band?1:0);
    }

    void BeginFrameEdgeDrag(BoardMark frame,Rect area,Point point) {
        var (dx,dy)=FrameEdgeDirection(area,point);
        if(dx==0 && dy==0) return;
        BeginTransform(null,frame,point,dx,dy);
    }

    // Unselected items can also be grabbed directly at the edge.
    void WireEdges(FrameworkElement block,Entry item,BoardMark mark) {
        (int dx,int dy) Edges(MouseEventArgs e) {
            if(NoteGroup && mark!=null && selectedAreas.Contains(mark.End)) return (0,0);
            var p=e.GetPosition(block);
            double band=mark?.Kind=="Note"
                ?Math.Min(NoteEdgeBand,Math.Min(block.Width,block.Height)/4)
                :Math.Min(7/Zoom,Math.Min(block.Width,block.Height)/5);
            return (p.X<=band?-1:p.X>=block.Width-band?1:0,
                    p.Y<=band?-1:p.Y>=block.Height-band?1:0);
        }
        block.MouseMove+=(_,e)=>{
            var (dx,dy)=Edges(e);
            block.Cursor=dx!=0 || dy!=0?EdgeCursor(dx,dy):mark!=null?Cursors.SizeAll:null;
        };
        block.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(MultipleBoardItems && (item!=null && IsSelected(item) || mark!=null && IsMarkSelected(mark))) return;
            if(tool!="" || Keyboard.IsKeyDown(Key.Space) || (Keyboard.Modifiers & ModifierKeys.Control)!=0) return;
            var (dx,dy)=Edges(e);
            if(dx==0 && dy==0) return;
            e.Handled=true;
            BeginTransform(item,mark,e.GetPosition(surface),dx,dy);
        };
    }

    void ShowHandles(Rect rect) {
        if(transforming || moving>=0 || (tool!="" && tool!="Arrow") || !rect.IntersectsWith(new Rect(surface.RenderSize))) return;
        var outline=new Border{BorderBrush=Color("78D6FF"),BorderThickness=new Thickness(1),IsHitTestVisible=false};
        Bounds(outline,rect);
        handles.Children.Add(outline);
        if(tool=="Arrow") {ShowPorts(rect);return;}
        for(int i=-1;i<=1;i++) for(int j=-1;j<=1;j++) {
            if(i==0 || j==0) continue;
            int dx=i,dy=j;
            double size=Math.Min(9,Math.Max(4,Math.Min(rect.Width,rect.Height)/4));
            var knob=Box(null,"F8FDFF",2);
            knob.Width=knob.Height=size;
            knob.BorderBrush=Color("299ACC");
            knob.BorderThickness=new Thickness(1);
            var grip=new Border{Child=knob,Background=Brushes.Transparent,Cursor=EdgeCursor(dx,dy)};
            var cx=rect.X+(dx+1)*rect.Width/2;
            var cy=rect.Y+(dy+1)*rect.Height/2;
            double hit=selectedMark?.Kind is "Note" or "Frame"
                ?Math.Min(2*NoteEdgeBand,Math.Min(rect.Width,rect.Height)/2)
                :size+3;
            double inset=selectedMark?.Kind is "Note" or "Frame"?hit:12;
            var width=dx==0?Math.Max(size,rect.Width-inset):hit;
            var height=dy==0?Math.Max(size,rect.Height-inset):hit;
            if(selectedMark?.Kind=="Frame") width=height=size+3;
            Bounds(grip,new Rect(cx-width/2,cy-height/2,width,height));
            grip.MouseLeftButtonDown+=(_,e)=>{
                if(Keyboard.IsKeyDown(Key.Space)) return;
                e.Handled=true;
                if((Keyboard.Modifiers & ModifierKeys.Control)!=0 && selectedMark!=null) ToggleMark(selectedMark);
                else BeginTransform(Selected,selectedMark,e.GetPosition(surface),dx,dy);
            };
            handles.Children.Add(grip);
        }
        ShowPorts(rect);
    }

    void BeginTransform(Entry file,BoardMark mark,Point point,int dx,int dy) {
        if(transforming || gridLayout==null || gridLayout.Error!=null) return;
        StopMotion();
        surface.Focus();
        if(!surface.CaptureMouse()) return;
        originalMark=mark;
        originalLayout=gridLayout.Snapshot();
        if(dx==0 && dy==0 && MultipleBoardItems &&
            (file!=null && IsSelected(file) || mark!=null && IsMarkSelected(mark))) {
            var marks=SelectedMarks().ToArray();
            groupPaths=new HashSet<string>(items.Where(IsSelected).Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
            groupAreas=new HashSet<string>(marks.Where(m=>m.Width>0).Select(m=>m.End));
            if(groupPaths.Count==0 && groupAreas.Count==0) {
                foreach(var link in marks) {
                    AddEndpoint(link.Text);
                    AddEndpoint(link.End);
                }
            }
            gridLayout.IncludeFrameContents(originalLayout,groupPaths,groupAreas);
        }
        void AddEndpoint(string id) {
            if(originalLayout.Cards.Any(c=>Files.Same(c.Path,id))) groupPaths.Add(id);
            else if(originalLayout.Marks.Any(m=>m.Width>0 && m.End==id)) groupAreas.Add(id);
        }
        dragged=false;
        pointerStart=point;edgeX=dx;edgeY=dy;
        lastOffset=default;validPreview=true;
        anchor=mark?.Start??gridLayout[file.Path];
        initialSize=file!=null?gridLayout.StyleOf(file.Path).Size:0;
        if(MovingNote) {
            surface.ForceCursor=true;
            if(animatedNote!=mark) noteLift.BeginAnimation(TranslateTransform.YProperty,null);
            animatedNote=mark;
            AnimateLift(true);
        }
        if(mark?.Kind=="Frame") surface.ForceCursor=true;
        surface.Cursor=TransformCursor;
        if(MovingGroup) RenderBoard();
        else if(file!=null) Select(file);
        else SelectMark(mark);
    }

    void PreviewTransform(Point point) {
        if((point-pointerStart).Length>=SystemParameters.MinimumHorizontalDragDistance) dragged=true;
        var delta=default(Cell).Offset(point-pointerStart,GridStep);
        if(MovingNote) {
            var offset=point-pointerStart;
            noteMotion.X=offset.X-delta.Column*GridStep;
            noteMotion.Y=offset.Y-delta.Row*GridStep;
        }
        if(delta==lastOffset) return;
        if(lastOffset!=default) gridLayout.Rollback(originalLayout);
        lastOffset=delta;
        int dw=delta.Column*edgeX,dh=delta.Row*edgeY;
        validPreview=true;
        if(MovingGroup) {
            validPreview=gridLayout.PreviewGroupMove(originalLayout,groupPaths,groupAreas,delta);
        } else if(originalMark==null) {
            int rows=gridLayout.Rows(Selected.Path,initialSize);
            int change=Math.Abs(dw)>=Math.Abs(dh)?dw:(int)Math.Round(dh*initialSize/(double)rows);
            int size=Math.Max(CardStyle.Min,Math.Min(CardStyle.Max,initialSize+change));
            var start=anchor.Shifted(edgeX<0?initialSize-size:0,edgeY<0?rows-gridLayout.Rows(Selected.Path,size):0);
            validPreview=gridLayout.PreviewResize(Selected.Path,start,size);
        } else if(edgeX==0 && edgeY==0) {
            var start=new Cell(anchor.Column+delta.Column,anchor.Row+delta.Row);
            validPreview=gridLayout.Shift(originalMark,start,true);
            selectedMark=validPreview?originalMark with {Start=start}:originalMark;
        } else {
            int min=originalMark.Kind=="Note"?1:2;
            int w=Math.Max(min,originalMark.Width+dw),h=Math.Max(min,originalMark.Height+dh);
            var start=anchor.Shifted(edgeX<0?originalMark.Width-w:0,edgeY<0?originalMark.Height-h:0);
            selectedMark=originalMark with {Start=start,Width=w,Height=h};
            gridLayout.Marks[gridLayout.Marks.IndexOf(originalMark)]=selectedMark;
        }
        surface.Cursor=!validPreview?Cursors.No:TransformCursor;
        mapContent=null;
        RenderBoard();
    }

    void EndTransform(bool commit) {
        if(!transforming) return;
        if(lastOffset!=default && (!commit || !validPreview || !gridLayout.CommitPreview())) {
            gridLayout.Rollback(originalLayout);
            if(!MovingGroup) selectedMark=originalMark;
        }
        if(MovingNote) {
            animatedNote=selectedMark;
            AnimateLift(false);
            noteMotion.X=noteMotion.Y=0;
            surface.ForceCursor=tool=="Note";
            surface.Cursor=tool==""?null:Cursors.Cross;
        }
        if(originalMark?.Kind=="Frame") {
            surface.ForceCursor=tool=="Note";
            surface.Cursor=tool==""?null:Cursors.Cross;
        }
        originalLayout=null;
        originalMark=null;
        groupPaths=null;
        groupAreas=null;
        mapContent=null;
        if(Selected!=null && lastOffset!=default && visible.TryGetValue(indices[Selected.Path],out var old)) {
            surface.Children.Remove(old);
            visible.Remove(indices[Selected.Path]);
        }
        RenderBoard();
        Changed?.Invoke();
    }
}
