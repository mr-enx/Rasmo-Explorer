using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

static class MediaCard
{
    static readonly SemaphoreSlim workers=new(Math.Max(1,Math.Min(4,Environment.ProcessorCount/2)));
    static readonly PreviewCache cache=new(48,96);
    internal static void Trim()=>cache.Trim(8*1024*1024);
    static readonly string ffmpeg=(Environment.GetEnvironmentVariable("PATH")??"").Split(';')
        .Where(Path.IsPathRooted).Select(p=>Path.Combine(p.Trim('"'),"ffmpeg.exe")).FirstOrDefault(File.Exists);
    static BitmapSource Decode(Stream stream) {
        var image=new BitmapImage();
        image.BeginInit();
        image.StreamSource=stream;
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.DecodePixelWidth=512;
        image.EndInit();
        image.Freeze();
        return image;
    }
    static BitmapSource Convert(string executable,string args,CancellationToken cancel,Stream input=null) {
        if(executable==null) throw new IOException("Media decoder not found");
        using var proc=new Process{StartInfo=new ProcessStartInfo(executable,args){
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardInput=input!=null,
            WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory}};
        proc.Start();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(30000);
        using var stop=timeout.Token.Register(()=>{try{proc.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
        if(input!=null) {
            using(var target=proc.StandardInput.BaseStream) input.CopyTo(target);
        }
        using var buffer=new MemoryStream();
        proc.StandardOutput.BaseStream.CopyTo(buffer);
        proc.WaitForExit();
        if(proc.ExitCode!=0 || buffer.Length==0) throw new IOException("Preview unavailable");
        buffer.Position=0;
        return Decode(buffer);
    }
    internal static async Task<(BitmapSource image,int count)> Read(Entry file,int page,CancellationToken cancel) {
        string path=file.Path;
        string ext=Path.GetExtension(path).ToLowerInvariant();
        if(ext==".pdf") {
            var source=await StorageFile.GetFileFromPathAsync(path);
            using var stream=await source.OpenReadAsync();
            var doc=await PdfDocument.LoadFromStreamAsync(stream);
            cancel.ThrowIfCancellationRequested();
            using var pdfPage=doc.GetPage((uint)page);
            using var buffer=new InMemoryRandomAccessStream();
            await pdfPage.RenderToStreamAsync(buffer,new PdfPageRenderOptions{DestinationWidth=512});
            cancel.ThrowIfCancellationRequested();
            buffer.Seek(0);
            using var data=buffer.AsStreamForRead();
            return (Decode(data),(int)doc.PageCount);
        }
        if(ext==".svg") {
            using var svg=File.OpenRead(path);
            return (Convert(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"resvg.exe"),"--resources-dir . -w 512 -h 512 - -c",cancel,svg),1);
        }
        if(Audio(ext)) {
            if(page==CoverPage) {
                var cover=$"-nostdin -v quiet -protocol_whitelist file,pipe -i \"{path}\" -map 0:v:0 -frames:v 1 -vf scale=512:-1 -c:v png -f image2pipe pipe:1";
                try {return (Convert(ffmpeg,cover,cancel),1);}
                catch(IOException) {return (null,1);}
            }
            string args=$"-nostdin -v quiet -protocol_whitelist file,pipe -i \"{path}\" -filter_complex \"[0:a:0]aformat=channel_layouts=mono,showwavespic=s=512x146:colors=white:scale=sqrt[wave]\" -map \"[wave]\" -frames:v 1 -c:v png -f image2pipe pipe:1";
            return (Convert(ffmpeg,args,cancel),1);
        }
        if(Video(ext)) return (Convert(ffmpeg,$"-nostdin -v quiet -protocol_whitelist file,pipe -i \"{path}\" -frames:v 1 -vf scale=512:-1 -c:v png -f image2pipe pipe:1",cancel),1);
        try {
            using var input=File.OpenRead(path);
            return (Decode(input),1);
        } catch(Exception ex) when(ex is NotSupportedException or FileFormatException) {
            return (Convert(ffmpeg,$"-nostdin -v quiet -protocol_whitelist file,pipe -i \"{path}\" -vf scale=512:-1 -frames:v 1 -c:v png -f image2pipe pipe:1",cancel),1);
        }
    }

    static bool Audio(string ext)=>ext is ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".aac" or ".wma" or ".opus";
    internal static bool Video(string ext)=>ext is ".mp4" or ".m4v" or ".mkv" or ".mov" or ".webm" or ".avi" or ".wmv";
    static readonly Dictionary<(string,DateTime,long),double> aspects=new();
    internal static async Task<double> Aspect(Entry file) {
        var key=(file.Path,file.Modified,file.Size);
        lock(aspects) if(aspects.TryGetValue(key,out var ratio)) return ratio;
        double value=await ReadAspect(file);
        if(value>0) lock(aspects) {
            if(aspects.Count>=16384) foreach(var stale in aspects.Keys.Take(2048).ToArray()) aspects.Remove(stale);
            aspects[key]=value;
        }
        return value;
    }
    static async Task<double> ReadAspect(Entry file) {
        string ext=Path.GetExtension(file.Path).ToLowerInvariant();
        if(Audio(ext)) return .45;
        if(ModelPreview.Supports(ext)) return 1;
        try {
            var source=await StorageFile.GetFileFromPathAsync(file.Path);
            if(Video(ext)) {
                var v=await source.Properties.GetVideoPropertiesAsync();
                if(v.Width>0 && v.Height>0)
                    return (int)v.Orientation is 1 or 3?(double)v.Width/v.Height:(double)v.Height/v.Width;
            } else if(ext==".pdf") {
                using var stream=await source.OpenReadAsync();
                var doc=await PdfDocument.LoadFromStreamAsync(stream);
                using var page=doc.GetPage(0);
                return page.Size.Height/page.Size.Width;
            } else {
                var p=await source.Properties.GetImagePropertiesAsync();
                if(p.Width>0) return (double)p.Height/p.Width;
            }
        } catch(Exception ex) {Debug.WriteLine(ex.Message);}
        return 0;
    }
    internal static bool Renders(Entry file) {
        var ext=Path.GetExtension(file.Path).ToLowerInvariant();
        return ModelPreview.Supports(ext) || Audio(ext) || Video(ext) || ext is ".pdf" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".svg" or ".bmp" or ".tiff" or ".tif" or ".avif" or ".heic";
    }
    static readonly Dictionary<(string,int,DateTime,long),DateTime> unavailable=new();
    internal static async Task<(BitmapSource image,int count)> Thumbnail(Entry file,int page,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var key=(file.Path,page,file.Modified,file.Size);
        if(unavailable.TryGetValue(key,out var retry) && retry>DateTime.UtcNow)
            throw new IOException("Preview unavailable");
        try {
            var result=await cache.Get(key,stop=>DecodePage(file,page,stop),token);
            unavailable.Remove(key);
            return result;
        } catch(Exception ex) when(!token.IsCancellationRequested && ex is IOException or NotSupportedException or FileFormatException) {
            if(unavailable.Count>=128) unavailable.Clear();
            unavailable[key]=DateTime.UtcNow.AddSeconds(15);
            throw;
        }
    }
    static async Task<(BitmapSource image,int count)> DecodePage(Entry file,int page,CancellationToken token) {
        (BitmapSource image,int count) result;
        if(ModelPreview.Supports(Path.GetExtension(file.Path).ToLowerInvariant())) {
            result=(await ModelPreview.Load(file,token),1);
        } else {
            await workers.WaitAsync(token);
            try {
                result=await Task.Run(()=>Read(file,page,token),token);
            } finally {workers.Release();}
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    const int CoverPage=-1;
    sealed class AudioWave : FrameworkElement {
        readonly LinearGradientBrush fill=new() {StartPoint=new Point(0,0),EndPoint=new Point(1,0)};
        readonly GradientStop played=new(Colors.OrangeRed,0),remaining=new(Colors.White,0);
        readonly double[] levels=new double[512];
        public AudioWave() {
            IsHitTestVisible=false;
            played.Color=System.Windows.Media.Color.FromRgb(255,100,0);
            fill.GradientStops.Add(played);
            fill.GradientStops.Add(remaining);
        }
        public void Progress(double value) => played.Offset=remaining.Offset=value;
        public void LoadWave(BitmapSource wave) {
            var bitmap=new FormatConvertedBitmap(wave,PixelFormats.Bgra32,null,0);
            int stride=bitmap.PixelWidth*4;
            var pixels=new byte[stride*bitmap.PixelHeight];
            bitmap.CopyPixels(pixels,stride,0);
            double peak=1;
            for(int x=0;x<levels.Length;x++) {
                double height=0;
                for(int i=x*4+3;i<pixels.Length;i+=stride)
                    if(pixels[i]>0) height++;
                levels[x]=height;
                peak=Math.Max(peak,height);
            }
            for(int x=0;x<levels.Length;x++) levels[x]/=peak;
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc) {
            double w=ActualWidth,h=ActualHeight;
            if(w<=0 || h<=0) return;
            int bars=Math.Max(1,Math.Min(levels.Length,(int)(w/3)));
            double step=w/bars;
            var mask=new StreamGeometry();
            using(var g=mask.Open()) {
                for(int i=0;i<bars;i++) {
                    double level=0;
                    for(int j=i*levels.Length/bars;j<(i+1)*levels.Length/bars;j++)
                        level=Math.Max(level,levels[j]);
                    double left=(i+.16)*step,right=(i+.84)*step;
                    g.BeginFigure(new Point(left,1),true,true);
                    g.LineTo(new Point(left,.94-.94*level),false,false);
                    g.LineTo(new Point(right,.94-.94*level),false,false);
                    g.LineTo(new Point(right,1),false,false);
                }
            }
            mask.Freeze();
            void Draw(double height,double y) {
                dc.PushTransform(new MatrixTransform(1,0,0,height,0,y));
                dc.PushClip(mask);
                dc.DrawRectangle(fill,null,new Rect(0,0,w,1));
                dc.Pop();
                dc.Pop();
            }
            Draw(.36*h,.33*h);
            dc.PushOpacity(.48);
            Draw(-.15*h,.85*h);
            dc.Pop();
        }
    }

    internal static void Attach(Grid host,Entry file,Border tile,PlaybackBar bar,Action<double> aspectReady=null) {
        string ext=Path.GetExtension(file.Path).ToLowerInvariant();
        bool video=Video(ext);
        bool audio=Audio(ext);
        bool pdf=ext==".pdf";

        if(!Renders(file) || file.Size==0) return;
        var picture=new Image{Stretch=Stretch.Uniform,IsHitTestVisible=false};
        AudioWave wave=audio?new AudioWave():null;
        if(video || audio) Player(host,file,tile,aspectReady,wave,bar);
        host.Children.Insert(2,picture);
        if(audio) {
            host.Background=Color("171719");
            picture.Stretch=Stretch.UniformToFill;
            picture.Opacity=.55;
            host.Children.Insert(3,wave);
        }
        var label=Text("",11);
        int page=0,count=1;
        CancellationTokenSource request=null;
        async void Load(int requested) {
            if(requested<0 || requested>=count) return;
            request?.Cancel();
            request?.Dispose();
            request=new();
            var token=request.Token;
            try {
                if(audio) {
                    var art=await Thumbnail(file,CoverPage,token);
                    token.ThrowIfCancellationRequested();
                    picture.Source=art.image;
                    if(art.image!=null) host.Children[0].Opacity=host.Children[1].Opacity=0;
                }
                var result=await Thumbnail(file,requested,token);
                if(token.IsCancellationRequested) return;
                page=requested;count=result.count;
                if(audio) wave.LoadWave(result.image);
                else {
                    bool fade=file.InBin && picture.Source==null;
                    picture.Source=result.image;
                    if(fade) picture.BeginAnimation(UIElement.OpacityProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(0,1,TimeSpan.FromMilliseconds(160)));
                }
                aspectReady?.Invoke(audio?.45:(double)result.image.PixelHeight/result.image.PixelWidth);
                host.Children[0].Opacity=host.Children[1].Opacity=0;
                label.Text=$"{page+1} / {count}";
            } catch(OperationCanceledException) {}
              catch(Exception ex) {if(!token.IsCancellationRequested) label.Text="—";Debug.WriteLine(ex.Message);}
        }
        host.Loaded+=(_,_)=>Load(page);
        host.Unloaded+=(_,_)=>{request?.Cancel();request?.Dispose();request=null;};
        if(pdf) {
            var prev=Btn(Glyph("\uE76B",11),()=>Load(page-1),"Previous page",26);
            var next=Btn(Glyph("\uE76C",11),()=>Load(page+1),"Next page",26);
            prev.Height=next.Height=23;
            var strip=Box(Row(prev,label,next),"EB262626",4);
            strip.VerticalAlignment=VerticalAlignment.Bottom;
            strip.HorizontalAlignment=HorizontalAlignment.Center;
            host.Children.Add(strip);
        }
    }

    internal static void Release(Border tile) {
        if(tile.Tag is VideoControls video) video.Close();
        else if(tile.Tag is Action close) close();
    }
    internal static void Controls(Border tile,bool show) {
        if(tile.Tag is VideoControls) return;
        var grid=tile.Child is StackPanel stack?stack.Children[0] as Grid:tile.Child as Grid;
        if(grid!=null) {
            foreach(var bar in grid.Children.OfType<Border>()) bar.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        }
    }

    internal sealed record VideoControls(Action<double> Hover,Action<double> Click,Action<double> SetZoom,Action Close,Action Toggle,Action<double> Seek);
    internal static void ClickVideo(Border tile,double x) {
        if(tile.Tag is VideoControls video && tile.ActualWidth>0) video.Click(x/tile.ActualWidth);
    }

    static void Player(Grid host,Entry file,Border tile,Action<double> aspectReady,AudioWave wave,PlaybackBar bar) {
        VideoControls controls=null;
        bool audio=wave!=null;
        var media=new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,
            Opacity=audio?0:1,ScrubbingEnabled=!audio,IsMuted=true,Volume=0,Stretch=Stretch.Uniform,IsHitTestVisible=false};
        host.Background=Brushes.Transparent;
        // Fractional offsets keep the controls centered even on odd-height videos.
        host.UseLayoutRounding=false;
        tile.ToolTip=null;
        host.Children.Add(media);
        var triangle=new System.Windows.Shapes.Path{Data=Geometry.Parse("M 0,0 L 12,7 L 0,14 Z"),
            Fill=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,0,0)};
        var center=Box(triangle,"B8101010",18);
        center.Width=center.Height=34;
        center.RenderTransformOrigin=new Point(.5,.5);
        center.HorizontalAlignment=HorizontalAlignment.Center;
        center.VerticalAlignment=VerticalAlignment.Center;
        center.IsHitTestVisible=false;
        host.Children.Add(center);
        var progress=new Border{Background=Color(audio?"FF6400":"69CDFF"),HorizontalAlignment=HorizontalAlignment.Left,Width=0};
        var track=Box(progress,"C0383838");
        track.Height=4;
        track.VerticalAlignment=VerticalAlignment.Bottom;
        track.RenderTransformOrigin=new Point(0,1);
        track.IsHitTestVisible=false;
        host.Children.Add(track);
        var label=Text("",12);
        var bubble=Box(label.Space(5,2,5,2),"E6101010",4);
        bubble.HorizontalAlignment=HorizontalAlignment.Left;
        bubble.VerticalAlignment=VerticalAlignment.Bottom;
        bubble.RenderTransformOrigin=new Point(0,1);
        bubble.Margin=new Thickness(0,0,0,8);
        bubble.Visibility=Visibility.Hidden;
        bubble.IsHitTestVisible=false;
        host.Children.Add(bubble);

        bool opened=false,playing=false,hovering=false;
        double cursor=0,requestedPosition=0,controlScale=1,playbackVolume=.5;
        void Silence() {
            if(!media.IsMuted) playbackVolume=media.Volume;
            media.IsMuted=true;
            media.Volume=0;
        }
        // Keep the label responsive but decode only the latest requested preview frame.
        var scrub=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(33)};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
        bool Ready()=>media.NaturalDuration.HasTimeSpan && media.NaturalDuration.TimeSpan.Ticks>0;
        void Progress(double fraction) {
            fraction=Math.Max(0,Math.Min(1,fraction));
            progress.Width=fraction*track.ActualWidth;
            wave?.Progress(fraction);
            bar.Position(controls,fraction);
        }
        void Update() {
            if(Ready()) Progress(media.Position.TotalSeconds/media.NaturalDuration.TimeSpan.TotalSeconds);
        }
        TimeSpan TimeAt(double fraction)=>TimeSpan.FromTicks((long)Math.Round(media.NaturalDuration.TimeSpan.Ticks*fraction));
        void SeekPreview() {
            scrub.Stop();
            if(!opened || playing || !Ready()) return;
            Silence();
            media.Position=TimeAt(cursor);
        }
        scrub.Tick+=(_,_)=>SeekPreview();
        void Preview(bool seek) {
            if(!Ready()) return;
            var time=TimeAt(cursor);
            if(seek) {
                Progress(cursor);
                if(!scrub.IsEnabled) scrub.Start();
            }
            if(!hovering) return;
            label.Text=$"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
            bubble.Visibility=Visibility.Visible;
            bubble.Measure(new Size(host.ActualWidth,double.PositiveInfinity));
            double width=bubble.DesiredSize.Width*controlScale;
            double left=Math.Max(0,Math.Min(host.ActualWidth-width,cursor*host.ActualWidth-width/2));
            bubble.RenderTransform=new MatrixTransform(controlScale,0,0,controlScale,left,0);
        }
        void SetZoom(double zoom) {
            // Keep the track full-width so horizontal pointer positions still map to time.
            controlScale=zoom<=1?1:Math.Max(10d/12,1/Math.Sqrt(zoom))/zoom;
            center.RenderTransform=new ScaleTransform(controlScale,controlScale);
            track.RenderTransform=new ScaleTransform(1,controlScale);
            bubble.Margin=new Thickness(0,0,0,8*controlScale);
            if(hovering) Preview(false);
        }
        void Hover(double fraction) {
            hovering=true;
            cursor=Math.Max(0,Math.Min(1,fraction));
            if(!opened) {
                Silence();
                opened=true;
                media.Source=new Uri(file.Path);
                media.Pause();
            }
            Preview(!playing);
        }
        void Pause() {
            bar.State(controls,false);
            Silence();
            scrub.Stop();
            playing=false;
            timer.Stop();
            media.Pause();
            center.Visibility=Visibility.Visible;
        }
        void Click(double fraction) {
            if(playing) {Pause();return;}
            bar.Start(file,controls);
            Hover(fraction);
            Progress(cursor);
            requestedPosition=cursor;
            SeekPreview();
            playing=true;
            center.Visibility=Visibility.Hidden;
            if(Ready()) StartPlayback();
        }
        void StartPlayback() {
            media.Volume=playbackVolume;
            media.IsMuted=false;
            media.Play();
            timer.Start();
        }
        void Seek(double fraction) {
            scrub.Stop();
            requestedPosition=cursor=fraction;
            if(Ready()) media.Position=TimeAt(fraction);
            Progress(fraction);
        }
        void Stop() {
            Pause();
            Seek(0);
        }
        void Toggle() {
            if(playing) Pause();
            else Click(Ready()?media.Position.TotalSeconds/media.NaturalDuration.TimeSpan.TotalSeconds:requestedPosition);
        }
        void Close() {
            bar.Remove(controls);
            Silence();
            scrub.Stop();
            timer.Stop();
            if(opened) media.Close();
            opened=playing=hovering=false;
            center.Visibility=Visibility.Visible;
            bubble.Visibility=Visibility.Hidden;
            if(!audio) host.Children[2].Opacity=1;
            Progress(0);
        }
        timer.Tick+=(_,_)=>Update();
        track.SizeChanged+=(_,_)=>{Update();Preview(false);};
        media.MediaOpened+=(_,_)=>{
            if(!opened) return;
            if(!audio && media.NaturalVideoWidth>0) aspectReady?.Invoke((double)media.NaturalVideoHeight/media.NaturalVideoWidth);
            if(!audio) host.Children[0].Opacity=host.Children[1].Opacity=host.Children[2].Opacity=0;
            Silence();
            if(playing) {
                if(Ready()) media.Position=TimeAt(requestedPosition);
                StartPlayback();
            } else {
                media.Pause();
                Preview(true);
            }
        };
        media.MediaEnded+=(_,_)=>Stop();
        media.MediaFailed+=(_,_)=>{
            Close();
            center.Child=Glyph("\uE7BA",14);
            tile.ToolTip="Cannot play this file with the installed codecs";
        };
        host.MouseMove+=(_,e)=>{
            if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed || host.ActualWidth<=0) return;
            Hover(e.GetPosition(host).X/host.ActualWidth);
        };
        host.MouseLeave+=(_,_)=>{hovering=false;bubble.Visibility=Visibility.Hidden;};
        tile.Tag=controls=new VideoControls(Hover,Click,SetZoom,Close,Toggle,Seek);
        tile.Unloaded+=(_,_)=>Close();
    }
}
