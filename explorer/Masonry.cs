using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    const double MasonryGap=10, CaptionSpace=34;
    Rect[] masonryCells=Array.Empty<Rect>();
    readonly Dictionary<int,double> masonryRatios=new();
    bool masonryPending;

    void UpdateMasonryRatios(Entry[] files,bool preserve) {
        if(!preserve) {masonryRatios.Clear();return;}
        var previous=new Dictionary<Entry,double>();
        foreach(var pair in masonryRatios) previous[items[pair.Key]]=pair.Value;
        masonryRatios.Clear();
        for(int i=0;i<files.Length;i++)
            if(previous.TryGetValue(files[i],out double ratio)) masonryRatios[i]=ratio;
    }

    void LayoutMasonry() {
        double width=Math.Max(100,surface.ActualWidth-MasonryGap);
        columns=Math.Max(1,(int)Math.Round(width/224));
        cellWidth=Math.Floor(width/columns)-MasonryGap;
        cellHeight=cellWidth+CaptionSpace;
        double inset=(surface.ActualWidth-columns*(cellWidth+MasonryGap)+MasonryGap)/2;
        var bottoms=Enumerable.Repeat(MasonryGap,columns).ToArray();
        if(masonryCells.Length!=items.Length) masonryCells=new Rect[items.Length];
        bool atEnd=scroll.Maximum>0 && scroll.Value==scroll.Maximum;
        for(int i=0;i<items.Length;i++) {
            int col=0;
            for(int j=1;j<columns;j++) if(bottoms[j]<bottoms[col]) col=j;
            if(!masonryRatios.TryGetValue(i,out double ratio))
                ratio=items[i].Folder?.55:MediaCard.Renders(items[i])?.8:.52;
            double height=Math.Round(Math.Max(60,Math.Min(3,ratio)*(cellWidth-10)))+CaptionSpace;
            masonryCells[i]=new Rect(inset+col*(cellWidth+MasonryGap),bottoms[col],cellWidth,height);
            bottoms[col]+=height+MasonryGap;
        }
        scroll.ViewportSize=surface.ActualHeight;
        scroll.Maximum=Math.Max(0,bottoms.Max()-surface.ActualHeight);
        scroll.IsEnabled=scroll.Maximum>0;
        if(atEnd) scroll.Value=scroll.Maximum;
        y=-scroll.Value;
        RenderMasonry();
    }

    void RenderMasonry() {
        if(masonryCells.Length!=items.Length || surface.ActualWidth<=0) return;
        double top=-y-180,bottom=-y+surface.ActualHeight+180;
        foreach(int i in visible.Keys.ToArray()) {
            if(masonryCells[i].Bottom>=top && masonryCells[i].Top<=bottom) continue;
            MediaCard.Release(visible[i]);
            surface.Children.Remove(visible[i]);
            visible.Remove(i);
        }
        // Shortest-column placement guarantees nondecreasing tops, even for mixed heights.
        int lo=0,hi=items.Length;
        while(lo<hi) {
            int mid=(lo+hi)/2;
            if(masonryCells[mid].Top<top-3*cellWidth-CaptionSpace) lo=mid+1;
            else hi=mid;
        }
        for(int i=lo;i<items.Length && masonryCells[i].Top<=bottom;i++) {
            var r=masonryCells[i];
            if(r.Bottom<top) continue;
            if(!visible.TryGetValue(i,out var tile)) {
                tile=MakeTile(i);
                visible.Add(i,tile);
                surface.Children.Add(tile);
            }
            tile.Width=r.Width;
            tile.Height=r.Height;
            var preview=(Grid)((StackPanel)tile.Child).Children[0];
            preview.Width=r.Width-10;
            preview.Height=r.Height-CaptionSpace;
            Canvas.SetLeft(tile,r.X);
            Canvas.SetTop(tile,r.Y+y);
        }
    }

    void BuildMasonryCard(int index,FileTile tile) {
        var file=items[index];
        var stack=new StackPanel{Margin=new Thickness(5)};
        tile.Child=stack;
        bool media=!file.Folder && MediaCard.Renders(file);
        var preview=media ? Icon(file,66,true,true) : new Grid();
        preview.Width=cellWidth-10;
        preview.Height=masonryCells[index].Height-CaptionSpace;
        preview.Background=Color("272727");
        preview.SizeChanged+=(_,e)=>preview.Clip=new RectangleGeometry(new Rect(e.NewSize),6,6);
        stack.Children.Add(preview);
        var caption=Text(file.Name,12,"D6D6D6");
        caption.TextAlignment=TextAlignment.Center;
        stack.Children.Add(tile.NameSlot(caption,caption).Space(2,5,2));
        void SetRatio(double ratio) {
            if(!visible.TryGetValue(index,out var current) || current!=tile) return;
            if(masonryRatios.TryGetValue(index,out double old) && Math.Abs(old-ratio)<.001) return;
            masonryRatios[index]=ratio;
            if(masonryPending) return;
            masonryPending=true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{
                masonryPending=false;
                if(Mode==Mode.Masonry) LayoutMasonry();
            }));
        }
        if(media) {
            MediaCard.Attach(preview,file,tile,Playback,SetRatio);
            if(tile.Tag is MediaCard.VideoControls video)
                preview.MouseLeftButtonUp+=(_,e)=>video.Click(e.GetPosition(preview).X/preview.ActualWidth);
            return;
        }
        preview.Children.Add(Icon(file,72,true));
        if(file.Folder || file.Size<=0 || Path.GetExtension(file.Path).ToLowerInvariant() is not (".txt" or ".md")) return;
        preview.Loaded+=async (_,_)=>{
            await Task.Delay(45);
            if(!preview.IsLoaded || preview.Children.Count==0 || preview.Children[0] is TextBlock) return;
            string snippet=await Task.Run(()=>ReadSnippet(file.Path));
            if(string.IsNullOrWhiteSpace(snippet) || !preview.IsLoaded) return;
            var body=Text(snippet,14,"292824");
            body.TextWrapping=TextWrapping.Wrap;
            body.LineHeight=21;
            body.MaxHeight=252;
            body.Margin=new Thickness(16);
            body.FlowDirection=snippet.FirstOrDefault(char.IsLetter) is >= '\u0590' and <= '\u08ff'
                ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            preview.Background=Color("F2EBD9");
            preview.Children.Clear();
            preview.Children.Add(body);
            void Measure() {
                body.Measure(new Size(preview.Width,double.PositiveInfinity));
                SetRatio(body.DesiredSize.Height/preview.Width);
            }
            preview.SizeChanged+=(_,e)=>{if(e.WidthChanged) Measure();};
            Measure();
        };
    }

    static string ReadSnippet(string path) {
        try {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader=new StreamReader(stream);
            var buffer=new char[512];
            return new string(buffer,0,reader.ReadBlock(buffer,0,buffer.Length)).Trim();
        } catch(IOException) {return null;}
          catch(UnauthorizedAccessException) {return null;}
    }

    bool NavigateMasonry(int index,Key key) {
        if(key is not (Key.Home or Key.End or Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown)) return false;
        int next=Math.Max(0,index);
        if(key==Key.End) next=items.Length-1;
        else if(key==Key.Home || index<0) next=0;
        else {
            var from=masonryCells[index];
            double targetX=from.X+(key==Key.Left?-1:key==Key.Right?1:0)*(cellWidth+MasonryGap);
            double targetY=from.Top+(key==Key.PageUp?-1:key==Key.PageDown?1:0)*surface.ActualHeight;
            double best=double.MaxValue;
            for(int i=0;i<items.Length;i++) {
                var rect=masonryCells[i];
                if(i==index || rect.X!=targetX) continue;
                if((key is Key.Up or Key.PageUp) && i>index || (key is Key.Down or Key.PageDown) && i<index) continue;
                double distance=Math.Abs(rect.Y-targetY);
                if(distance<best) {next=i;best=distance;}
            }
        }
        Select(items[next]);
        var r=masonryCells[next];
        scroll.Value=Math.Min(r.Top,Math.Max(scroll.Value,r.Bottom-surface.ActualHeight));
        return true;
    }
}
