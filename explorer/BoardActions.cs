using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer {
    readonly Dictionary<UIElement,Visibility> hiddenChrome=new();
    WindowState beforeFull;
    ResizeMode beforeResize;
    WindowStyle beforeStyle;
    bool FullBoard=>hiddenChrome.Count!=0;
    void FullScreen() {
        var chrome=WindowChrome.GetWindowChrome(this);
        if(FullBoard) {
            foreach(var pair in hiddenChrome) pair.Key.Visibility=pair.Value;
            hiddenChrome.Clear();
            WindowState=WindowState.Normal;WindowStyle=beforeStyle;ResizeMode=beforeResize;
            chrome.CaptionHeight=36;
            WindowState=beforeFull;
        } else {
            if(files.Mode!=Mode.Board || activeDocument!=null) return;
            beforeFull=WindowState;beforeResize=ResizeMode;beforeStyle=WindowStyle;
            void Hide(UIElement item){hiddenChrome[item]=item.Visibility;item.Visibility=Visibility.Collapsed;}
            Hide(((DockPanel)Content).Children[0]);
            foreach(UIElement item in root.Children) if(item!=files.Parent) Hide(item);
            chrome.CaptionHeight=0;
            WindowState=WindowState.Normal;WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.NoResize;WindowState=WindowState.Maximized;
        }
        files.Focus();
    }
    internal void BoardOptions(Button button) {
        var menu=new AppMenu{PlacementTarget=button,Placement=System.Windows.Controls.Primitives.PlacementMode.Top};
        menu.AddCommand(FullBoard?"Exit full screen (F11)":"Full screen (F11)","\uE740",FullScreen);
        menu.AddCommand("Export board as PNG…","\uE91B",()=>files.ExportBoard(this,true),boardLayout!=null);
        menu.AddCommand("Export visible area…","\uE722",()=>files.ExportBoard(this,false),boardLayout!=null);
        foreach(var page in pages.Where(p=>!p.Doc && p.Id!=boardPage)) {
            var target=page;
            void Send(bool move) {
                try {
                    var dest=new BoardLayout(current.Path,SortedEntries(),files.BoardColumns,page:target.Id);
                    if(dest.Error!=null) throw new IOException(dest.Error);
                    if(files.SendSelection(dest,move)) {boardPageContents.Clear();RenderPages();UpdateSelection();}
                } catch(Exception ex){MessageBox.Show(this,ex.Message,"Board pages");}
            }
            menu.AddDivider();
            menu.AddCommand("Copy selection to "+target.Name,"\uE8C8",()=>Send(false),files.CanCopySelection);
            menu.AddCommand("Move selection to "+target.Name,"\uE8DE",()=>Send(true),files.CanCopySelection);
        }
        menu.IsOpen=true;
    }
}

sealed partial class FileView {
    internal bool SendSelection(BoardLayout dest,bool move) {
        if(gridLayout==null || gridLayout.Error!=null || gridLayout.Key==dest.Key) return false;
        var state=gridLayout.Snapshot();
        var paths=new HashSet<string>(Picks(),StringComparer.OrdinalIgnoreCase);
        var selected=SelectedMarks().ToArray();
        var ids=new HashSet<string>(selected.Where(m=>m.Width>0).Select(m=>m.End));
        gridLayout.IncludeFrameContents(state,paths,ids);
        var marks=state.Marks.Where(m=>m.Width>0 && ids.Contains(m.End)).ToArray();
        var remap=marks.ToDictionary(m=>m.End,m=>"#"+Guid.NewGuid().ToString("N"));
        bool Chosen(string id)=>paths.Contains(id) || ids.Contains(id);
        string Map(string id)=>remap.TryGetValue(id,out var mapped)?mapped:id;
        var links=state.Marks.Where(m=>m.Kind=="Arrow" && (selected.Contains(m) || Chosen(m.Text) && Chosen(m.End) ||
            move && (ids.Contains(m.Text)||ids.Contains(m.End)))).ToArray();
        if(links.Any(m=>m.Text.StartsWith("#") && !ids.Contains(m.Text) || m.End.StartsWith("#") && !ids.Contains(m.End)))
            throw new IOException("Include both connected notes or frames in the selection.");
        if(paths.Count+marks.Length+links.Length==0) return false;
        var target=dest.Snapshot();
        var cards=state.Cards.Where(c=>paths.Contains(c.Path)).ToArray();
        var existing=target.Cards.Where(c=>!paths.Contains(c.Path)).ToArray();
        var taken=new HashSet<Cell>(existing.Select(c=>c.Cell));
        var dx=0;
        while(cards.Any(c=>taken.Contains(c.Cell.Shifted(dx,0))) ||
              marks.Any(m=>target.Marks.Any(t=>t.Width>0 && t.Start==m.Start.Shifted(dx,0)))) dx+=2;
        var result=existing.Concat(cards.Select(c=>(c.Path,c.Cell.Shifted(dx,0),c.Style))).ToArray();
        var additions=marks.Select(m=>m with {Start=m.Start.Shifted(dx,0),End=Map(m.End)})
            .Concat(links.Select(m=>m with {Text=Map(m.Text),End=Map(m.End)}));
        if(paths.Count>0 && MessageBox.Show(Window.GetWindow(this),
            "Pages share the same files. Apply their layout and colors on the destination page?"+
            (move?" The source cards will return to the default style and selected annotations will move.":""),
            "Board pages",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes) return false;
        if(!dest.Restore(new(result,target.Marks.Concat(additions.Where(m=>!target.Marks.Contains(m))).ToArray())))
            throw new IOException(dest.Error??"Cannot save the destination page.");
        if(move) {
            var source=state.Cards.Select(c=>paths.Contains(c.Path)?(c.Path,c.Cell,CardStyle.Default):c).ToArray();
            if(!gridLayout.Restore(new(source,state.Marks.Where(m=>!marks.Contains(m) && !links.Contains(m)).ToArray())))
                throw new IOException("Copied to the destination. Source changes could not be saved.");
            Selected=null;selectedMark=null;
            foreach(var tile in visible.Values) MediaCard.Release(tile);
            surface.Children.Clear();visible.Clear();
            RenderBoard();Changed?.Invoke();
        }
        return true;
    }

    void Guides() {
        if(moving<0 && !transforming || drop>=0 || GridStep<2) return;
        Rect r;
        if(moving>=0) {
            string path=items[moving].Path;
            r=new Rect(World(target),new Size(gridLayout.StyleOf(path).Size*GridStep,gridLayout.Rows(path)*GridStep));
        } else if(selectedMark?.Width>0) r=MarkRect(selectedMark);
        else if(Selected!=null) {
            var b=gridLayout.CardBounds(Selected.Path);
            r=new Rect(x+b.X*GridStep,y+b.Y*GridStep,b.Width*GridStep,b.Height*GridStep);
        } else return;
        double? vx=null,hy=null;
        void Compare(Rect other) {
            foreach(double a in new[]{r.Left,r.Right,r.Left+r.Width/2})
                if(Math.Min(Math.Abs(a-other.Left),Math.Min(Math.Abs(a-other.Right),Math.Abs(a-other.Left-other.Width/2)))<.5) vx=a;
            foreach(double a in new[]{r.Top,r.Bottom,r.Top+r.Height/2})
                if(Math.Min(Math.Abs(a-other.Top),Math.Min(Math.Abs(a-other.Bottom),Math.Abs(a-other.Top-other.Height/2)))<.5) hy=a;
        }
        foreach(var i in visible.Keys) if(i!=moving && !IsSelected(items[i])) {
            var b=gridLayout.CardBounds(items[i].Path);
            Compare(new Rect(x+b.X*GridStep,y+b.Y*GridStep,b.Width*GridStep,b.Height*GridStep));
        }
        foreach(var m in gridLayout.Marks) if(m.Width>0 && !IsMarkSelected(m)) Compare(MarkRect(m));
        void LineAt(double x1,double y1,double x2,double y2) {
            var guide=new System.Windows.Shapes.Line{X1=x1,Y1=y1,X2=x2,Y2=y2,Stroke=Color("60CDFF"),StrokeThickness=1,
                StrokeDashArray=new DoubleCollection{5,3},IsHitTestVisible=false};
            Panel.SetZIndex(guide,100);overlays.Children.Add(guide);
        }
        if(vx.HasValue) LineAt(vx.Value,0,vx.Value,surface.ActualHeight);
        if(hy.HasValue) LineAt(0,hy.Value,surface.ActualWidth,hy.Value);
    }

    internal async void ExportBoard(Window owner,bool whole) {
        if(gridLayout==null || !board) return;
        var dialog=new SaveFileDialog{Filter="PNG image|*.png",FileName="Board.png",OverwritePrompt=true};
        if(dialog.ShowDialog(owner)!=true) return;
        var temp=dialog.FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            var images=new Dictionary<string,BitmapSource>(StringComparer.OrdinalIgnoreCase);
            var original=gridLayout;
            var revision=original.Revision;
            if(whole) {
                using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                var source=items;
                int next=0;
                async System.Threading.Tasks.Task Load() {
                    while(next<Math.Min(512,source.Length) && gridLayout==original && !timeout.IsCancellationRequested) {
                        var f=source[next++];
                        try {
                            var preview=await Shell.Image(f,source.Length>180?96:192,timeout.Token);
                            if(preview!=null) images[f.Path]=preview;
                        } catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.Message);}
                    }
                }
                owner.Cursor=Cursors.Wait;
                try {await System.Threading.Tasks.Task.WhenAll(Load(),Load(),Load());}
                finally {owner.ClearValue(CursorProperty);}
                if(!owner.IsLoaded) return;
                if(original!=gridLayout || gridLayout.Revision!=revision || BoardGestureActive)
                    throw new IOException("The board changed during export. Try again.");
            }
            var bitmap=DrawBoardImage(whole,images);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) encoder.Save(output);
            if(File.Exists(dialog.FileName)) File.Replace(temp,dialog.FileName,null);
            else File.Move(temp,dialog.FileName);
        } catch(Exception ex){MessageBox.Show(owner,ex.Message,"Export board");}
        finally {try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal BitmapSource BoardImage(bool whole)=>DrawBoardImage(whole,new Dictionary<string,BitmapSource>());
    BitmapSource DrawBoardImage(bool whole,Dictionary<string,BitmapSource> images) {
        double capture=VisualTreeHelper.GetDpi(surface).DpiScaleX;
        if(!whole) {
            var snapshot=new RenderTargetBitmap(Math.Max(1,(int)(surface.ActualWidth*capture)),Math.Max(1,(int)(surface.ActualHeight*capture)),
                96*capture,96*capture,PixelFormats.Pbgra32);
            snapshot.Render(surface);return snapshot;
        }
        // Render board content without changing the live camera, selection or history.
        Rect bounds=Rect.Empty;
        foreach(var item in items) bounds.Union(gridLayout.CardBounds(item.Path));
        foreach(var m in gridLayout.Marks) if(m.Width>0) bounds.Union(new Rect(m.Start.X,m.Start.Y,m.Width,m.Height));
        if(bounds.IsEmpty) throw new InvalidOperationException("The board is empty.");
        bounds.Inflate(4,4);
        double scale=Math.Min(24,Math.Min(6144/bounds.Width,6144/bounds.Height));
        int width=(int)Math.Ceiling(bounds.Width*scale),height=(int)Math.Ceiling(bounds.Height*scale);
        Rect BoxAt(Rect b)=>new((b.Left-bounds.Left)*scale,(b.Top-bounds.Top)*scale,b.Width*scale,b.Height*scale);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()) {
            dc.DrawRectangle(Color("191919"),null,new Rect(0,0,width,height));
            void Label(Rect rect,string text,Brush brush,double size,BoardMark note=null) {
                if(rect.Width<5 || rect.Height<5 || size<2 || string.IsNullOrEmpty(text)) return;
                var label=Text(text,Math.Max(1,size));label.Foreground=brush;label.TextWrapping=TextWrapping.Wrap;
                if(note!=null) {
                    if(note.Formatting.Length>0) NoteBox.Fill(label.Inlines,note);
                    label.TextAlignment=note.Horizontal;
                    label.VerticalAlignment=note.Vertical;
                }
                if(rightToLeftNote.IsMatch(text)) label.FlowDirection=FlowDirection.RightToLeft;
                label.Measure(rect.Size);label.Arrange(new Rect(rect.Size));
                dc.DrawRectangle(new VisualBrush(label){Stretch=Stretch.None,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top},null,rect);
            }
            foreach(var m in gridLayout.Marks.Where(m=>m.Kind is "Frame" or "Group")) {
                var rect=BoxAt(new Rect(m.Start.X,m.Start.Y,m.Width,m.Height));
                dc.DrawRectangle(NoteFill(m),new Pen(Color(m.FrameColor),2),rect);
                Label(new Rect(rect.X,Math.Max(0,rect.Y-2*scale),rect.Width,2*scale),m.Text,Color("EEEEEE"),scale);
            }
            foreach(var f in items.OrderBy(f=>gridLayout.Layer(f.Path))) {
                var rect=BoxAt(gridLayout.CardBounds(f.Path));
                dc.DrawRoundedRectangle(Color(CardStyle.Colors[gridLayout.StyleOf(f.Path).Tint]),new Pen(Color("505050"),1),rect,4,4);
                if(rect.Width<8) continue;
                double caption=Math.Min(rect.Height*.3,scale*2.7);
                if(images.TryGetValue(f.Path,out var image)) {
                    var factor=Math.Min(rect.Width*.92/image.PixelWidth,(rect.Height-caption)*.95/image.PixelHeight);
                    var w=image.PixelWidth*factor;var h=image.PixelHeight*factor;
                    dc.DrawImage(image,new Rect(rect.X+(rect.Width-w)/2,rect.Y+(rect.Height-caption-h)/2,w,h));
                }
                Label(new Rect(rect.X+3,rect.Bottom-caption,Math.Max(1,rect.Width-6),caption),f.Name,Color("F3F3F3"),Math.Min(scale,rect.Height/3));
            }
            foreach(var m in gridLayout.Marks.Where(m=>m.Kind=="Note")) {
                var rect=BoxAt(new Rect(m.Start.X,m.Start.Y,m.Width,m.Height));
                dc.DrawRectangle(NoteFill(m),null,rect);
                Label(rect,m.Text,Color(NoteInk(m)),NoteFontSize(m)*scale/Step,m);
            }
            foreach(var m in gridLayout.Marks.Where(m=>m.Kind=="Arrow")) {
                var points=LinkRoute(m,out _,out _);
                if(points==null) continue;
                Point Map(Point p)=>new(((p.X-x)/GridStep-bounds.Left)*scale,((p.Y-y)/GridStep-bounds.Top)*scale);
                var pen=new Pen(Color(BoardMark.ArrowColors[m.ArrowTint]),Math.Max(1,BoardMark.ArrowWidths[m.ArrowWeight]*scale/Step));
                for(int i=1;i<points.Count;i++) dc.DrawLine(pen,Map(points[i-1]),Map(points[i]));
                var end=Map(points.Last());var d=end-Map(points[points.Count-2]);
                if(d.Length>0){d.Normalize();d*=Math.Max(4,scale*.65);var side=new Vector(-d.Y,d.X)*.5;dc.DrawLine(pen,end,end-d+side);dc.DrawLine(pen,end,end-d-side);}
            }
        }
        var result=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);result.Render(visual);return result;
    }
}
