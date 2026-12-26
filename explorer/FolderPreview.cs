using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    const double PreviewZoom=1.5;
    Border previewTile;
    Image previewImage;
    UIElement priorContent;
    int priorLayer;
    CancellationTokenSource previewRequest;
    Task previewReady;
    bool enteringFolder;
    DateTime lastEntry;

    void HideFolderPreview() {
        if(previewTile==null) return;
        previewRequest.Cancel();
        previewRequest.Dispose();
        previewTile.Child=priorContent;
        Panel.SetZIndex(previewTile,priorLayer);
        overlays.Clip=toolbarLayer.Clip=null;
        map.Opacity=1;
        previewTile=null;
        previewImage=null;
        priorContent=null;
        previewReady=null;
        enteringFolder=false;
    }

    void ClipPreviewOverlays() {
        if(previewTile==null) return;
        var area=new Rect(Canvas.GetLeft(previewTile),Canvas.GetTop(previewTile),
            previewTile.Width*Zoom,previewTile.Height*Zoom);
        var outside=new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(surface.RenderSize)),new RectangleGeometry(area));
        outside.Freeze();
        overlays.Clip=toolbarLayer.Clip=outside;
        map.Opacity=CoversBoard(previewTile)?0:1;
    }

    bool CoversBoard(Border tile) {
        double left=Canvas.GetLeft(tile),top=Canvas.GetTop(tile);
        return left<=.01 && top<=.01 && left+tile.Width*Zoom>=surface.ActualWidth-.01 &&
            top+tile.Height*Zoom>=surface.ActualHeight-.01;
    }

    void ZoomAt(double factor,Point point) {
        int index=tool=="" && !surface.IsMouseCaptured?Hit(point):-1;
        if(index<0 || items[index].InBin || !items[index].Folder || factor<=1 || (DateTime.UtcNow-lastEntry).TotalMilliseconds<800) {
            HideFolderPreview();
            Scale(factor,point);
            return;
        }
        var tile=visible[index];
        if(previewTile!=null && previewTile!=tile) HideFolderPreview();
        double fill=Math.Max(surface.ActualWidth/tile.Width,surface.ActualHeight/tile.Height);
        if(Zoom*factor<Math.Min(PreviewZoom,fill)) {Scale(factor,point);return;}
        if(previewTile==null) {
            previewTile=tile;
            priorContent=tile.Child;
            priorLayer=Panel.GetZIndex(tile);
            previewRequest=new();
            previewImage=new Image{Stretch=Stretch.Uniform,IsHitTestVisible=false};
            tile.Child=new Grid{Background=Color("191919"),IsHitTestVisible=false,Children={previewImage}};
            previewReady=ShowFolderPreview(previewImage,items[index],previewRequest.Token);
        }

        // Interpolate both edges towards a centered, covering rectangle. The cursor
        // stays inside even when the zoom starts near a corner of the folder.
        StopMotion();
        var cell=gridLayout[items[index].Path];
        fill=Math.Max(fill,Zoom);
        double next=Math.Min(Zoom*factor,fill);
        double t=Zoom>=fill?1:(next-Zoom)/(fill-Zoom);
        var start=World(cell);
        double left=start.X+((surface.ActualWidth-tile.Width*fill)/2-start.X)*t;
        double top=start.Y+((surface.ActualHeight-tile.Height*fill)/2-start.Y)*t;
        Zoom=next;
        fitBoard=false;
        x=left-cell.X*GridStep;
        y=top-cell.Y*GridStep;
        previewImage.MaxWidth=surface.ActualWidth/Zoom;
        previewImage.MaxHeight=surface.ActualHeight/Zoom;
        Layout();
        Changed?.Invoke();
        if(CoversBoard(tile) && !enteringFolder) EnterFolder(index,point,previewRequest.Token);
    }

    async void EnterFolder(int index,Point point,CancellationToken cancel) {
        enteringFolder=true;
        try {
            await previewReady;
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Background,cancel);
            if(cancel.IsCancellationRequested) return;
            if(!board || tool!="" || surface.IsMouseCaptured || Hit(point)!=index ||
                !visible.TryGetValue(index,out var tile) || tile!=previewTile || !CoversBoard(tile)) {
                HideFolderPreview();
                return;
            }
            HideFolderPreview();
            lastEntry=DateTime.UtcNow;
            Open(items[index].Path);
        } catch(OperationCanceledException) {}
    }

    static readonly SolidColorBrush overviewFolder=FrozenBrush(0x63,0x56,0x39);
    static readonly SolidColorBrush overviewFile=FrozenBrush(0x39,0x40,0x48);
    static SolidColorBrush FrozenBrush(byte r,byte g,byte b) {
        var brush=new SolidColorBrush(System.Windows.Media.Color.FromRgb(r,g,b));
        brush.Freeze();
        return brush;
    }
    static readonly DrawingImage folderIcon=OverviewIcon(true),videoIcon=OverviewIcon(false);
    static DrawingImage OverviewIcon(bool folder) {
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open()) {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,24,24));
            if(folder) {
                dc.DrawGeometry(Brushes.Goldenrod,null,Geometry.Parse("M1,6 Q1,3 4,3 H10 L13,6 H21 Q23,6 23,8 V18 H1 Z"));
                dc.DrawRoundedRectangle(Brushes.Gold,null,new Rect(1,8,22,13),2,2);
            } else {
                dc.DrawRoundedRectangle(Brushes.SteelBlue,null,new Rect(1,4,22,16),3,3);
                dc.DrawGeometry(Brushes.White,null,Geometry.Parse("M9,7 L18,12 9,17 Z"));
            }
        }
        var image=new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
    static void DrawOverviewCard(DrawingContext dc,Entry file,Rect rect,double radius) {
        bool video=!file.Folder && MediaCard.Video(Path.GetExtension(file.Path).ToLowerInvariant());
        double side=Math.Min(rect.Width,rect.Height);
        if(side<4) {
            var center=rect.Location+new Vector(rect.Width/2,rect.Height/2);
            rect=new Rect(center.X-Math.Max(1,rect.Width)/2,center.Y-Math.Max(1,rect.Height)/2,
                Math.Max(1,rect.Width),Math.Max(1,rect.Height));
            dc.DrawRectangle(file.Folder?Brushes.Gold:video?Brushes.SteelBlue:Brushes.SlateGray,null,rect);
            return;
        }
        dc.DrawRoundedRectangle(file.Folder?overviewFolder:overviewFile,null,rect,radius,radius);
        if(file.Folder || video)
            dc.DrawImage(file.Folder?folderIcon:videoIcon,new Rect(rect.X+(rect.Width-side)/2,
                rect.Y+(rect.Height-side)/2,side,side));
    }

    internal static DrawingImage Overview(BoardLayout layout,Entry[] files,CancellationToken cancel) {
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open()) {
            var frame=new Pen(FrozenBrush(0x70,0xbd,0xe8),.35);
            foreach(var m in layout.Marks) {
                if(m.Kind=="Note") {
                    dc.DrawRectangle((System.Windows.Media.Brush)new BrushConverter().ConvertFromString("#"+m.Accent),null,
                        new Rect(m.Start.X,m.Start.Y,m.Width,m.Height));
                    continue;
                }
                if(m.Kind is not ("Frame" or "Group") || m.Width<=0 || m.Height<=0) continue;
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(25,94,189,253)),frame,
                    new Rect(m.Start.Column,m.Start.Row,m.Width,m.Height));
            }
            foreach(var f in files) {
                cancel.ThrowIfCancellationRequested();
                dc.DrawRoundedRectangle(f.Folder?overviewFolder:overviewFile,null,layout.CardBounds(f.Path),.65,.65);
            }
        }
        var bounds=drawing.Bounds;
        if(bounds.IsEmpty) bounds=new Rect(0,0,1,1);
        bounds.Inflate(2,2);
        drawing.Children.Insert(0,new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(bounds)));
        var image=new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    async Task ShowFolderPreview(Image image,Entry folder,CancellationToken cancel) {
        int columns=BoardColumns,sort=sortColumn;
        bool desc=descending;
        string storage=Path.GetDirectoryName(gridLayout.Key);
        try {
            var result=await Task.Run(()=>{
                var files=Files.Read(folder.Path,cancel);
                Files.Sort(files,sort,desc);
                cancel.ThrowIfCancellationRequested();
                var layout=new BoardLayout(folder.Path,files,columns,storage);
                return (files,layout,drawing:Overview(layout,files,cancel));
            },cancel);
            cancel.ThrowIfCancellationRequested();
            image.Source=result.drawing;
            RefinePreview(image,result.layout,result.files,cancel);
            await Task.Delay(180,cancel);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) {
            if(!cancel.IsCancellationRequested) previewTile.Child=Text("Preview unavailable",10);
        }
    }

    static async void RefinePreview(Image image,BoardLayout layout,Entry[] files,CancellationToken cancel) {
        try {
            var drawing=await Task.Run(async ()=>{
                bool changed=false;
                foreach(var f in files) {
                    cancel.ThrowIfCancellationRequested();
                    if(f.Folder || f.Size==0 || !MediaCard.Renders(f)) continue;
                    changed|=layout.SetRatio(f.Path,await MediaCard.Aspect(f));
                }
                if(!changed) return null;
                layout.Reflow();
                return Overview(layout,files,cancel);
            },cancel);
            if(!cancel.IsCancellationRequested && drawing!=null) image.Source=drawing;
        } catch(OperationCanceledException) {}
    }
}
