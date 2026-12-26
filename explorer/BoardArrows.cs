using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    readonly StackPanel arrowTools=Row();
    readonly UniformGrid arrowWeights=new(){Columns=1};
    readonly Border arrowSwatch=new(){Width=18,Height=18,CornerRadius=new CornerRadius(9),
        BorderThickness=new Thickness(1),BorderBrush=Color("55FFFFFF")};
    readonly Border weightSample=new(){Width=22,Background=Brushes.White,CornerRadius=new CornerRadius(4)};

    void BuildArrowTools() {
        void Add(FrameworkElement icon,UniformGrid options,string hint) {
            var down=new Path{Data=Geometry.Parse("M0,1 L3,4 6,1"),Stroke=Brushes.White,StrokeThickness=1.2,
                Width=7,Height=5,VerticalAlignment=VerticalAlignment.Center};
            Button button=null;
            button=NoteButton(Row(icon,down.Space(8)),()=>ToggleNoteMenu(button,options),hint);
            button.Width=56;
            arrowTools.Children.Add(button);
        }
        Add(arrowSwatch,colorOptions,"Arrow color");
        Add(weightSample,arrowWeights,"Arrow thickness");
        foreach(int i in Enumerable.Range(0,BoardMark.ArrowWidths.Length).OrderBy(n=>BoardMark.ArrowWidths[n])) {
            double width=BoardMark.ArrowWidths[i];
            var sample=new Border{Width=64,Height=width,Background=Brushes.White,CornerRadius=new CornerRadius(4)};
            var choice=NoteButton(Row(sample,Text($"{width}",12,"EEEEEE").Space(12)),()=>StyleArrow(null,i),$"{width} px");
            choice.Width=118;
            choice.Height=30;
            choice.Tag=i;
            arrowWeights.Children.Add(choice);
        }
    }

    void StyleArrow(int? tint,int? weight) {
        ChangeSelectedMarks("Arrow",mark=>mark with {
            ArrowTint=tint??mark.ArrowTint,ArrowWeight=weight??mark.ArrowWeight
        });
    }

    void UpdateArrowTools() {
        var arrow=SelectedMarks().FirstOrDefault(m=>m.Kind=="Arrow");
        arrowTools.Visibility=arrow!=null?Visibility.Visible:Visibility.Collapsed;
        if(arrow==null) return;
        arrowSwatch.Background=Color(BoardMark.ArrowColors[arrow.ArrowTint]);
        weightSample.Height=BoardMark.ArrowWidths[arrow.ArrowWeight];
        var active=Color("365D76");
        for(int i=0;i<colorOptions.Children.Count;i++)
            ((Button)colorOptions.Children[i]).Background=CardStyle.Palette[i]==BoardMark.ArrowColors[arrow.ArrowTint]?active:Brushes.Transparent;
        foreach(Button b in arrowWeights.Children)
            b.Background=(int)b.Tag==arrow.ArrowWeight?active:Brushes.Transparent;
    }

    static readonly Vector[] normals={default,new(-1,0),new(0,-1),new(1,0),new(0,1)};
    double GridX(double value)=>x+Math.Floor((value-x)/GridStep+.500000001)*GridStep;
    double GridY(double value)=>y+Math.Floor((value-y)/GridStep+.500000001)*GridStep;
    Point Port(Rect r,int side) {
        var n=normals[side];
        double px=r.X+r.Width*(1+n.X)/2,py=r.Y+r.Height*(1+n.Y)/2;
        // Keep the tip on the object edge even for fractional card positions.
        return new Point(n.Y==0?px:GridX(px),n.X==0?py:GridY(py));
    }
    int Nearest(Rect r,Point p)=>Enumerable.Range(1,4).OrderBy(i=>(Port(r,i)-p).LengthSquared).First();
    string arrowSource;
    BoardMark reconnecting;
    bool movingStart;
    Point arrowPress;
    int arrowSide;
    Rect arrowBounds;
    readonly Canvas arrowPreview=new(){IsHitTestVisible=false};

    bool LinkBounds(string id,out Rect r) {
        if(indices.TryGetValue(id,out int index)) {
            var cell=moving==index?target:gridLayout[id];
            r=new Rect(World(cell),new Size(gridLayout.StyleOf(id).Size*GridStep,gridLayout.Rows(id)*GridStep));
            return true;
        }
        BoardMark mark;
        if(renderingLinks) mark=linkTargets.TryGetValue(id,out var targetMark)?targetMark:null;
        else mark=gridLayout.Marks.FirstOrDefault(m=>m.Width>0 && m.End==id);
        r=mark==null?Rect.Empty:MarkRect(mark);
        return mark!=null;
    }

    void ShowPorts(Rect rect) {
        for(int i=1;i<=4;i++) {
            int side=i;
            var center=Port(rect,side)+normals[side]*18;
            var dot=new Ellipse{Width=10,Height=10,Fill=Color("385BFF"),Stroke=Brushes.White,StrokeThickness=2};
            var icon=new Path{
                Data=Geometry.Parse("M 5.5,12 H 18 M 13,7 L 18,12 L 13,17"),
                Stroke=Brushes.White,StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,
                RenderTransform=new RotateTransform((side-3)*90,12,12),Visibility=Visibility.Hidden
            };
            var hit=new Grid{Background=Brushes.Transparent,Cursor=Cursors.Cross,ToolTip="Drag to connect"};
            hit.Children.Add(dot);
            hit.Children.Add(icon);
            Bounds(hit,new Rect(center.X-12,center.Y-12,24,24));
            void SetHover(bool active) {
                dot.Width=dot.Height=active?24:10;
                dot.StrokeThickness=active?0:2;
                icon.Visibility=active?Visibility.Visible:Visibility.Hidden;
            }
            hit.MouseEnter+=(_,_)=>SetHover(true);
            hit.MouseLeave+=(_,_)=>SetHover(false);
            hit.MouseLeftButtonDown+=(_,e)=>{
                if(Keyboard.IsKeyDown(Key.Space)) return;
                e.Handled=true;
                StartArrow(rect,side);
            };
            handles.Children.Add(hit);
        }
    }

    void ShowArrowEnd(BoardMark link,Point center,bool start,int fixedSide) {
        var handle=new Grid{Background=Brushes.Transparent,Cursor=Cursors.Hand};
        handle.Children.Add(new Ellipse{Width=16,Height=16,Fill=Brushes.White,Stroke=Color("168AFF"),StrokeThickness=2});
        Bounds(handle,new Rect(center.X-12,center.Y-12,24,24));
        handle.MouseLeftButtonDown+=(_,e)=>{
            if(Keyboard.IsKeyDown(Key.Space)) return;
            e.Handled=true;
            Reconnect(link,start,fixedSide,e.GetPosition(surface));
        };
        handles.Children.Add(handle);
    }
    void Reconnect(BoardMark link,bool start,int fixedSide,Point press) {
        if(!LinkBounds(start?link.End:link.Text,out var rect)) return;
        StartArrow(rect,fixedSide,link,start,press);
    }
    void StartArrow(Rect rect,int side,BoardMark link=null,bool start=false,Point press=default) {
        if(gridLayout.Error!=null) return;
        StopMotion();
        surface.Focus();
        if(!surface.CaptureMouse()) return;
        if(tool=="Arrow") SetTool("");
        reconnecting=link;
        movingStart=start;
        arrowPress=press;
        arrowSource=link==null?(Selected?.Path ?? selectedMark.End):(start?link.End:link.Text);
        arrowSide=side;
        arrowBounds=rect;
        surface.Cursor=Cursors.Cross;
        if(link!=null) {
            RenderBoard();
            var points=LinkRoute(link,out _,out int to);
            if(points!=null) PaintArrow(arrowPreview,points,to,null);
        }
        else overlays.Children.Add(arrowPreview);
    }
    void ClearArrow() {
        bool restore=reconnecting!=null;
        reconnecting=null;
        movingStart=false;
        arrowSource=null;
        arrowPreview.Children.Clear();
        overlays.Children.Remove(arrowPreview);
        if(restore && board && gridLayout!=null) RenderBoard();
    }
    string ArrowTarget(Point p) {
        if(!new Rect(surface.RenderSize).Contains(p)) return null;
        var note=gridLayout.Marks.LastOrDefault(m=>m.Kind=="Note" && MarkRect(m).Contains(p));
        if(note!=null) return note.End;
        int index=Hit(p);
        if(index>=0) return items[index].Path;
        return gridLayout.Marks.Where(m=>m.Kind is "Frame" or "Group" && MarkRect(m).Contains(p))
            .OrderBy(m=>m.Width*m.Height).FirstOrDefault()?.End;
    }
    BoardMark PreviewArrow(Point p) {
        arrowPreview.Children.Clear();
        void Draw(Rect rect,int side) {
            if(movingStart) PaintArrow(arrowPreview,rect,side,arrowBounds,arrowSide,null);
            else PaintArrow(arrowPreview,arrowBounds,arrowSide,rect,side,null);
        }
        var id=ArrowTarget(p);
        if(id!=null && id!=arrowSource && LinkBounds(id,out var r)) {
            int side=Nearest(r,p);
            var outline=new Border{BorderBrush=Color("75D7FF"),BorderThickness=new Thickness(2),Background=Color("1875D7FF")};
            Bounds(outline,r);
            arrowPreview.Children.Add(outline);
            Draw(r,side);
            if(movingStart) return reconnecting with {Text=id,Start=new Cell(side,arrowSide)};
            if(reconnecting!=null) return reconnecting with {End=id,Start=new Cell(arrowSide,side)};
            return new BoardMark("Arrow",new Cell(arrowSide,side),0,0,arrowSource,id);
        }
        p=new Point(GridX(p.X),GridY(p.Y));
        var delta=Port(arrowBounds,arrowSide)-p;
        int approach=Math.Abs(delta.X)>Math.Abs(delta.Y)?(delta.X<0?1:3):(delta.Y<0?2:4);
        Draw(new Rect(p,new Size()),approach);
        return null;
    }
    void FinishArrow(Point p) {
        var old=reconnecting;
        if(old!=null && ((p-arrowPress).Length<5 || !new Rect(surface.RenderSize).Contains(p) || ArrowTarget(p)==arrowSource)) {
            CancelGesture();
            return;
        }
        var link=PreviewArrow(p);
        CancelGesture();
        if(link==old || (link!=null && gridLayout.Marks.Any(m=>m.Kind=="Arrow" && m.Text==link.Text && m.End==link.End && m.Start==link.Start))) return;
        if(!gridLayout.Change(old,link)) return;
        if(old!=null && link!=null) SelectMark(link);
        else Select(null);
    }
    List<Point> LinkRoute(BoardMark mark,out int from,out int to) {
        from=to=0;
        if(!LinkBounds(mark.Text,out var a) || !LinkBounds(mark.End,out var b)) return null;
        from=mark.SourceSide is >=1 and <=4?mark.SourceSide:Nearest(a,Port(b,0));
        to=mark.TargetSide is >=1 and <=4?mark.TargetSide:Nearest(b,Port(a,0));
        if(DetailLevel<2) return new List<Point>{Port(a,from),Port(b,to)};
        return Route(a,from,b,to);
    }
    readonly Dictionary<string,BoardMark> linkTargets=new();
    bool renderingLinks;
    void DrawLink(BoardMark mark) {
        if(!LinkBounds(mark.Text,out var source) || !LinkBounds(mark.End,out var dest)) return;
        var bounds=Rect.Union(source,dest);
        bounds.Inflate(4*GridStep+24,4*GridStep+24);
        if(!bounds.IntersectsWith(new Rect(surface.RenderSize))) return;
        var points=LinkRoute(mark,out _,out int to);
        if(points==null) return;
        if(DetailLevel>=2) {PaintArrow(overlays,points,to,mark);return;}
        var a=points[0];var b=points[1];
        if(!new Rect(a,b).IntersectsWith(new Rect(surface.RenderSize))) return;
        bool selected=IsMarkSelected(mark);
        var line=new Line{X1=a.X,Y1=a.Y,X2=b.X,Y2=b.Y,
            Stroke=Color(selected?"A1E0FF":BoardMark.ArrowColors[mark.ArrowTint]),
            StrokeThickness=Math.Max(selected?2:1,BoardMark.ArrowWidths[mark.ArrowWeight]*Zoom),
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        MarkMenu(line,mark);
        overlays.Children.Add(line);
    }

    // Try both elbows and lanes between or outside the two rectangles.
    List<Point> Route(Rect a,int from,Rect b,int to) {
        var start=Port(a,from);
        var end=Port(b,to);
        double gap=Math.Max(Math.Max(a.Left-b.Right,b.Left-a.Right),Math.Max(a.Top-b.Bottom,b.Top-a.Bottom));
        double pad=gap>0?Math.Min(2*GridStep,gap/2):2*GridStep;
        Point Exit(Point port,Vector normal) {
            var p=port+normal*pad;
            var bend=new Point(GridX(p.X),GridY(p.Y));
            if((bend-port)*normal<=0) bend+=normal*GridStep;
            return bend;
        }
        var s=Exit(start,normals[from]);
        var t=Exit(end,normals[to]);
        if(gap>0 && normals[from]*normals[to]==-1 && (end-start)*normals[from]>0 &&
           (t-s)*normals[from]<0 && Vector.CrossProduct(end-start,normals[from])==0)
            return new List<Point>{start,end};
        List<Point> best=null;
        double score=double.PositiveInfinity;
        bool Crosses(Point u,Point v,Rect r)=>r.Width>0 && (u.X==v.X?
            u.X>r.Left && u.X<r.Right && Math.Max(u.Y,v.Y)>r.Top && Math.Min(u.Y,v.Y)<r.Bottom:
            u.Y>r.Top && u.Y<r.Bottom && Math.Max(u.X,v.X)>r.Left && Math.Min(u.X,v.X)<r.Right);
        void Try(params Point[] bends) {
            var path=new List<Point>{start,s};
            path.AddRange(bends);
            path.Add(t);path.Add(end);
            double cost=0;
            Vector last=default;
            for(int i=1;i<path.Count;i++) {
                var u=path[i-1];var v=path[i];
                var d=v-u;
                if(d.LengthSquared==0) continue;
                if(Crosses(u,v,a)||Crosses(u,v,b)) cost+=1e10;
                if(d*last<0) cost+=1e9;
                else if(d*last==0) cost+=15;
                cost+=d.Length;
                last=d;
            }
            if(cost<score) {best=path;score=cost;}
        }
        Try(new Point(s.X,t.Y));Try(new Point(t.X,s.Y));
        foreach(double lane in new[]{GridX((s.X+t.X)/2),GridX(Math.Min(a.Left,b.Left)-2*GridStep),GridX(Math.Max(a.Right,b.Right)+2*GridStep)})
            Try(new Point(lane,s.Y),new Point(lane,t.Y));
        foreach(double lane in new[]{GridY((s.Y+t.Y)/2),GridY(Math.Min(a.Top,b.Top)-2*GridStep),GridY(Math.Max(a.Bottom,b.Bottom)+2*GridStep)})
            Try(new Point(s.X,lane),new Point(t.X,lane));
        for(int i=best.Count-2;i>0;i--)
            if(Vector.CrossProduct(best[i]-best[i-1],best[i+1]-best[i])==0 && (best[i]-best[i-1])*(best[i+1]-best[i])>=0)
                best.RemoveAt(i);
        return best;
    }
    void PaintArrow(Canvas layer,Rect a,int from,Rect b,int to,BoardMark mark) =>
        PaintArrow(layer,Route(a,from,b,to),to,mark);
    void PaintArrow(Canvas layer,List<Point> points,int to,BoardMark mark) {
        var end=points.Last();
        var dir=normals[to];
        var style=mark??reconnecting;
        double width=BoardMark.ArrowWidths[style?.ArrowWeight??0];
        double length=Math.Min(8+width*1.2,(end-points[points.Count-2]).Length*.8);
        var wing=new Vector(-dir.Y,dir.X)*length*.5;
        var color=Color(BoardMark.ArrowColors[style?.ArrowTint??0]);
        var geometry=new StreamGeometry();
        using(var g=geometry.Open()) {
            g.BeginFigure(points[0],false,false);
            for(int i=1;i<points.Count;i++) g.LineTo(points[i],true,false);
        }
        geometry.Freeze();
        var line=new Path{Data=geometry,Stroke=color,StrokeThickness=width,StrokeLineJoin=PenLineJoin.Round};
        var head=new Polyline{Points=new PointCollection{end+dir*length+wing,end,end+dir*length-wing},
            Stroke=color,StrokeThickness=width+.3,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        if(mark!=null) {
            if(IsMarkSelected(mark))
                layer.Children.Add(new Path{Data=geometry,Stroke=Color("A1E0FF"),StrokeThickness=width+4,
                    StrokeLineJoin=PenLineJoin.Round,IsHitTestVisible=false});
            var hit=new Path{Data=geometry,Stroke=Brushes.Transparent,StrokeThickness=14,StrokeLineJoin=PenLineJoin.Round};
            MarkMenu(hit,mark);
            layer.Children.Add(hit);
        }
        layer.Children.Add(line);layer.Children.Add(head);
        if(mark!=null) {MarkMenu(line,mark);MarkMenu(head,mark);}
    }
}
