using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    const double Step=15;
    const double TileSize=Step*BoardLayout.Span;
    const double Spacing=Step*BoardLayout.Stride;
    double GridStep=>Step*Zoom;
    int DetailLevel=>Zoom<.25?0:Zoom<.55?1:Zoom<.95?2:3;
    int lastDetail=-1;
    public int BoardColumns=>Math.Max(1,(int)((surface.ActualWidth-16+Step)/Spacing));
    public string LayoutError=>gridLayout?.Error??gridLayout?.CameraError;
    BoardLayout gridLayout;
    readonly Dictionary<string,int> indices=new(StringComparer.OrdinalIgnoreCase);
    int moving=-1;
    Point pressed;
    bool dragged;
    Cell target;
    public Action Transferred;
    int drop=-1;
    int Hit(Point p,int ignore=-1) {
        int best=-1,layer=-1;
        foreach(var pair in visible) {
            var t=pair.Value;
            if(pair.Key==ignore || Panel.GetZIndex(t)<=layer) continue;
            // A swap preview can temporarily move a folder. Always hit-test its saved position.
            if(new Rect(World(gridLayout[items[pair.Key].Path]),new Size(t.Width*Zoom,t.Height*Zoom)).Contains(p)) {
                best=pair.Key;
                layer=Panel.GetZIndex(t);
            }
        }
        return best;
    }
    internal static void Transfer(string source,string folder) {
        if(!Files.Same(Path.GetDirectoryName(source),Path.GetDirectoryName(folder)) ||
           (File.GetAttributes(source)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0 ||
           (File.GetAttributes(folder)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
            throw new IOException("Choose a regular folder in the same directory.");
        File.Move(source,Path.Combine(folder,Path.GetFileName(source)));
    }

    void BeginMove(int index,Point pointer) {
        if(!surface.CaptureMouse()) return;
        moving=index;
        pressed=pointer;
        dragged=false;
        target=gridLayout[items[index].Path];
    }
    void PreviewMove(Point pointer) {
        if((pointer-pressed).Length>=SystemParameters.MinimumHorizontalDragDistance) dragged=true;
        var from=gridLayout[items[moving].Path];
        Cell cell=from.Offset(pointer-pressed,GridStep);
        int hit=!items[moving].Folder && (pointer-pressed).Length>=8 ? Hit(pointer,moving) : -1;
        int nextDrop=hit>=0 && !items[hit].InBin && items[hit].Folder ? hit : -1;
        // Filtering must never swap a visible file with an invisible result.
        string occupant=gridLayout.At(cell);
        bool blocked=occupant!=null && !indices.ContainsKey(occupant);
        if(blocked) cell=from;
        surface.Cursor=blocked?Cursors.No:Cursors.SizeAll;
        if(cell==target && nextDrop==drop) return;
        drop=nextDrop;
        target=cell;
        RenderBoard();
    }
    void CommitMove() {
        var path=items[moving].Path;
        if(drop>=0) {
            string folder=items[drop].Path;
            if(visible.TryGetValue(moving,out var tile)) MediaCard.Release(tile);
            CancelGesture();
            try {
                if(!FileOwners.Confirm(Window.GetWindow(this),new[]{path},"move")) return;
                Transfer(path,folder);
                RecordMove(new[]{path},new[]{Path.Combine(folder,Path.GetFileName(path))});
                Transferred?.Invoke();
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {
                MessageBox.Show(Window.GetWindow(this),ex.Message,"File not moved",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            return;
        }
        if(target!=gridLayout[path]) {
            gridLayout.Move(path,target);
            Changed?.Invoke();
        }
    }
    void ClearGesture() {
        if(!DraggingOut) HideDragPreview();
        if(moveSource!=null) {
            if(fileMoveOrigin!=null) {
                gridLayout.Rollback(fileMoveOrigin);
                fileMoveOrigin=null;
                mapContent=null;
            }
            moveSource=null;
            SetMoveFolder(-1);
            if(board) RenderBoard();
        }
        selectionScroll.Stop();
        selectionStart=null;
        selectionBox.Visibility=Visibility.Collapsed;
        if(transforming) EndTransform(false);
        frameStart=null;
        ClearArrow();
        overlays.Children.Remove(draft);
        drop=-1;
        drag=null;
        surface.Cursor=tool==""?null:Cursors.Cross;
        if(moving<0) return;
        moving=-1;
        RenderBoard();
    }
    void CancelGesture() {
        if(surface.IsMouseCaptured) surface.ReleaseMouseCapture();
        ClearGesture();
    }

    readonly HashSet<string> measured=new(StringComparer.OrdinalIgnoreCase);
    bool pendingLayout;
    readonly HashSet<int> visibleBoardIndices=new();
    System.Threading.CancellationTokenSource measureRequest;
    async void MeasureCards(BoardLayout layout,Entry[] files) {
        measured.Clear();
        measureRequest=new();
        var token=measureRequest.Token;
        var first=new HashSet<int>(visible.Keys);
        var order=first.Concat(Enumerable.Range(0,files.Length).Where(i=>!first.Contains(i)));
        try {
            using var pending=order.GetEnumerator();
            bool more=true;
            while(more) {
                while(!token.IsCancellationRequested && (!IsVisible || Window.GetWindow(this)?.WindowState==WindowState.Minimized))
                    await System.Threading.Tasks.Task.Delay(300,token);
                var batch=await System.Threading.Tasks.Task.Run(async ()=>{
                    var found=new List<(string Path,double Ratio)>();
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    for(int i=0;i<256 && clock.ElapsedMilliseconds<80;i++) {
                        token.ThrowIfCancellationRequested();
                        if(!pending.MoveNext()) {more=false;break;}
                        var f=files[pending.Current];
                        if(f.Folder || f.Size==0 || !MediaCard.Renders(f)) continue;
                        var ratio=await MediaCard.Aspect(f);
                        if(ratio>0) found.Add((f.Path,ratio));
                    }
                    return found;
                },token);
                if(token.IsCancellationRequested || gridLayout!=layout || items!=files) return;
                bool changed=false;
                foreach(var result in batch) {
                    measured.Add(result.Path);
                    changed|=layout.SetRatio(result.Path,result.Ratio);
                }
                if(changed) QueueLayout();
            }
        } catch(OperationCanceledException) {}
          catch(Exception ex) {Diagnostics.Record("card-size",ex);}
    }
    void PreviewRatio(BoardLayout layout,Entry f,double ratio) {
        if(layout==gridLayout && !measured.Contains(f.Path) && layout.SetRatio(f.Path,ratio)) QueueLayout();
    }
    async void QueueLayout() {
        if(pendingLayout) return;
        pendingLayout=true;
        // Batch metadata updates and keep positions stable throughout a drag.
        do { await System.Threading.Tasks.Task.Delay(items.Length>5000?220:60); } while(transforming || moving>=0);
        pendingLayout=false;
        if(!board || gridLayout==null) return;
        if(!gridLayout.Saved) {
            gridLayout.Reflow();
            if(history!=null) {
                var state=gridLayout.Snapshot();
                for(int i=0;i<history.Steps.Count;i++)
                    history.Steps[i]=history.Steps[i] with {Content=state};
            }
        }
        mapContent=null;
        RenderBoard();
    }

    SolidColorBrush fadingDots;
    double dotLevel;

    void RenderBoard() {
        var brush=(DrawingBrush)surface.Background;
        double step=GridStep;
        // One snap cell is the finest visible spacing.
        double level=1;
        while(step*level<7) level*=4;
        double pitch=step*level;
        double period=4*pitch;
        if(brush.Drawing==null || brush.Viewbox.Width!=period || level!=dotLevel) {
            var tile=new DrawingGroup();
            var bounds=new Rect(0,0,period,period);
            // At the level boundary the old minor dots become the new major dots.
            double t=Math.Min(1,Math.Log(pitch/7,4));
            double opacity=t*t*(3-2*t);
            var major=Color("575757");
            var minor=new SolidColorBrush {Opacity=opacity};
            BindingOperations.SetBinding(minor,SolidColorBrush.ColorProperty,
                new Binding(nameof(SolidColorBrush.Color)) {Source=major});
            if(brush.Drawing!=null && fadingDots!=null) {
                double from=level==dotLevel
                    ? fadingDots.Opacity : (level<dotLevel?0:1);
                minor.BeginAnimation(Brush.OpacityProperty,new DoubleAnimation(
                    from,opacity,TimeSpan.FromMilliseconds(110)) {FillBehavior=FillBehavior.Stop});
            }
            fadingDots=minor;
            dotLevel=level;
            using(var dc=tile.Open()) {
                dc.DrawRectangle(Color("191919"),null,bounds);
                for(int row=0;row<4;row++)
                    for(int col=0;col<4;col++) {
                        bool primary=row==0 && col==0;
                        double radius=primary?1.25:1+.25*opacity;
                        dc.DrawEllipse(primary?major:minor,null,
                            new Point((col+.5)*pitch,(row+.5)*pitch),radius,radius);
                    }
            }
            brush.Drawing=tile;
            brush.Viewbox=bounds;
        }
        brush.Viewport=new Rect(x%period-pitch/2,y%period-pitch/2,period,period);
        if(gridLayout==null) return;
        QueueCamera();
        int detail=DetailLevel;
        if(detail!=lastDetail) {
            if(lastDetail==0 || detail==0) {
                surface.Children.Clear();visible.Clear();
            } else if(lastDetail<2 || detail<2) {
                foreach(var pair in visible.ToArray()) {
                    if(pair.Value.Tag is MediaCard.VideoControls) continue;
                    surface.Children.Remove(pair.Value);
                    visible.Remove(pair.Key);
                }
            } else {
                foreach(var tile in visible.Values) MediaCard.Controls(tile,detail==3);
            }
            lastDetail=detail;
        }
        int left=(int)Math.Floor(-x/step)-CardStyle.Max;
        int top=(int)Math.Floor(-y/step)-gridLayout.MaxRows;
        int right=(int)Math.Ceiling((surface.ActualWidth-x)/step)-1;
        int bottom=(int)Math.Ceiling((surface.ActualHeight-y)/step)-1;
        if(detail==0) {
            surface.Children.Clear();
            var drawing=new DrawingGroup();
            var foreground=new DrawingGroup();
            using(var front=foreground.Open())
            using(var dc=drawing.Open()) {
                dc.PushClip(new RectangleGeometry(new Rect(surface.RenderSize)));
                dc.DrawRectangle(Brushes.Transparent,null,new Rect(surface.RenderSize));
                foreach(var a in gridLayout.Anchors(left,top,right,bottom)) {
                    var path=gridLayout.At(a);
                    if(!indices.TryGetValue(path,out var i)) continue;
                    double size=gridLayout.StyleOf(path).Size*step;
                    var bounds=new Rect(World(a),new Size(size,gridLayout.Rows(path)*step));
                    var file=items[i];
                    bool selected=IsSelected(file),cut=IsCut(file);
                    var layer=selected?front:dc;
                    if(cut) layer.PushOpacity(CutOpacity);
                    DrawOverviewCard(layer,file,bounds,2);
                    if(selected) front.DrawRectangle(Color("55459FFF"),new Pen(Color("60CDFF"),1),bounds);
                    if(cut) layer.Pop();
                }
                dc.Pop();
            }
            if(foreground.Children.Count>0) {
                foreground=foreground.CloneCurrentValue(); foreground.Freeze();
                var bounds=foreground.Bounds;
                var image=new Image{Source=new DrawingImage(foreground),IsHitTestVisible=false,Stretch=Stretch.Fill};
                Bounds(image,bounds);
                Panel.SetZIndex(image,int.MaxValue-1);
                surface.Children.Add(image);
            }
            drawing=drawing.CloneCurrentValue(); drawing.Freeze();
            surface.Children.Add(new Image{Source=new DrawingImage(drawing),IsHitTestVisible=false,
                Width=surface.ActualWidth,Height=surface.ActualHeight,Stretch=Stretch.Fill});
            PositionCardBar();
            RenderExtras();
            return;
        }
        var needed=visibleBoardIndices;
        needed.Clear();
        Cell source=moving<0 ? default : gridLayout[items[moving].Path];
        void Draw(Cell cell,string path) {
            if(path==null || !indices.TryGetValue(path,out int i)) return;
            int size=gridLayout.StyleOf(path).Size;
            int rows=gridLayout.Rows(path);
            if(x+(cell.X+size)*step<=0 || y+(cell.Y+rows)*step<=0) return;
            needed.Add(i);
            if(!visible.TryGetValue(i,out var tile)) {
                tile=MakeTile(i);
                if(detail<3) MediaCard.Controls(tile,false);
                visible.Add(i,tile);
                surface.Children.Add(tile);
            }
            bool active=moving==i && source!=target;
            if(tile.Width!=size*Step || tile.Height!=rows*Step) {
                tile.Width=size*Step;
                tile.Height=rows*Step;
                if(!items[i].Folder && MediaCard.Renders(items[i])) {
                    var host=tile.Child is StackPanel stack?(Grid)stack.Children[0]:(Grid)tile.Child;
                    host.Width=tile.Width;host.Height=tile.Height;
                }
            }
            double scale=Zoom;
            if(tile.RenderTransform.Value.M11!=scale) {
                if(tile.RenderTransform is ScaleTransform transform && !transform.IsFrozen)
                    transform.ScaleX=transform.ScaleY=scale;
                else tile.RenderTransform=new ScaleTransform(scale,scale);
                if(tile.Tag is MediaCard.VideoControls video) video.SetZoom(scale);
            }
            bool highlight=active || IsSelected(items[i]);
            tile.BorderBrush=Color(drop==i?"68E7AC":highlight?"60CDFF":tile.IsMouseOver?"888888":"383838");
            tile.BorderThickness=new Thickness(drop==i?3:highlight?2:.6);
            if(!items[i].Folder && MediaCard.Renders(items[i]))
                ((FrameworkElement)tile.Child).Margin=new Thickness(-tile.BorderThickness.Left);
            tile.Opacity=active && drop>=0 ? .42 : TileOpacity(items[i]);
            Panel.SetZIndex(tile,active || tile==previewTile ? int.MaxValue : IsSelected(items[i]) ? int.MaxValue-1 : gridLayout.Layer(path));
            Canvas.SetLeft(tile,x+cell.X*step);
            Canvas.SetTop(tile,y+cell.Y*step);
        }
        foreach(var cell in gridLayout.Anchors(left,top,right,bottom)) {
            if(moving>=0 && (cell==source || (drop<0 && cell==target))) continue;
            Draw(cell,gridLayout.At(cell));
        }
        if(moving>=0) {
            if(drop<0 && source!=target) Draw(source,gridLayout.At(target));
            Draw(target,items[moving].Path);
        }
        foreach(int i in visible.Keys.ToArray()) {
            if(needed.Contains(i)) continue;
            MediaCard.Release(visible[i]);
            surface.Children.Remove(visible[i]);
            visible.Remove(i);
        }
        PositionCardBar();
        RenderExtras();
        ClipPreviewOverlays();
    }

    void Reveal(Entry entry) {
        var cell=gridLayout[entry.Path];
        double left=x+cell.X*GridStep,top=y+cell.Y*GridStep;
        double side=gridLayout.StyleOf(entry.Path).Size*GridStep;
        x-=Math.Min(0,left)+Math.Max(0,left+side-surface.ActualWidth);
        y-=Math.Min(0,top)+Math.Max(0,top+gridLayout.Rows(entry.Path)*GridStep-surface.ActualHeight);
        fitBoard=false;
        Render();
    }
    int BoardNeighbor(int index,Key key,int fallback) {
        if(index<0 || key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return fallback;
        var cell=gridLayout[items[index].Path];
        bool vertical=key==Key.Up || key==Key.Down;
        int direction=key==Key.Left || key==Key.Up ? -1 : 1;
        double best=double.MaxValue;
        int next=index;
        for(int i=0;i<items.Length;i++) {
            var candidate=gridLayout[items[i].Path];
            double dx=candidate.X-cell.X,dy=candidate.Y-cell.Y;
            if((vertical?dy:dx)*direction<=0) continue;
            double distance=dx*dx+dy*dy+Math.Abs(vertical?dx:dy)*3;
            if(distance<best) {best=distance;next=i;}
        }
        return next;
    }
}
