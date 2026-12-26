using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Runtime.InteropServices;

namespace System.Runtime.CompilerServices { internal class IsExternalInit {} }

namespace Rasmo.Explorer {
sealed class AppMenu : ContextMenu
{
    internal AppMenu() {
        Style=(Style)FindResource("AppMenu");
        Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint;
    }
    internal void AddCommand(string label,string icon,Action run,bool enabled=true) {
        var item=new MenuItem{Header=label,Icon=Ui.Glyph(icon,16,"E6E6E6"),IsEnabled=enabled};
        item.Click+=(_,_)=>run();
        Items.Add(item);
    }
    internal void AddDivider()=>Items.Add(new Separator{Style=(Style)FindResource("AppMenuDivider")});
}

static class Ui
{
    static readonly Dictionary<string,Brush> brushes = new();
    internal static void RefreshColors() {
        foreach(var pair in brushes)
            ((SolidColorBrush)pair.Value).Color=Appearance.Resolve(pair.Key);
    }
    public static Brush Color(string dark,string light)=>Color(dark+"|"+light);
    public static Brush Color(string hex) {
        if (!brushes.TryGetValue(hex,out var brush)) {
            brush = new SolidColorBrush(Appearance.Resolve(hex));
            brushes.Add(hex,brush);
        }
        return brush;
    }
    public static TextBlock Text(string value,double? size=null,string color="F3F3F3") =>
        new(){Text=value,FontSize=size ?? SystemFonts.IconFontSize,Foreground=Color(color),VerticalAlignment=VerticalAlignment.Center,
              TextTrimming=TextTrimming.CharacterEllipsis};
    public static TextBlock Glyph(string code,double size=16,string color="EEEEEE") {
        var t=Text(code,size,color);
        t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        t.TextAlignment=TextAlignment.Center;
        return t;
    }
    public static Button Btn(object content,Action click,string tip=null,double width=double.NaN) {
        var b=new Button{Content=content,Width=width,ToolTip=tip,IsEnabled=click!=null};
        if(click!=null) b.Click+=(_,_)=>click();
        return b;
    }
    public static T Space<T>(this T element,double l,double t=0,double r=0,double b=0) where T:FrameworkElement {
        element.Margin=new Thickness(l,t,r,b); return element;
    }
    public static StackPanel Row(params UIElement[] children) {
        var s=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var c in children) s.Children.Add(c);
        return s;
    }
    public static Border Box(UIElement child,string color,double radius=0) =>
        new(){Child=child,Background=Color(color),CornerRadius=new CornerRadius(radius)};
    public static void Put(DockPanel panel,UIElement child,Dock side=Dock.Left) {
        DockPanel.SetDock(child,side);
        panel.Children.Add(child);
    }
    public static Border Line(bool vertical=false) =>
        vertical ? new Border{Width=1,Height=20,Background=Color("484848")}.Space(8,0,8)
                 : new Border{Height=1,Background=Color("404040")}.Space(0,5,0,5);

    static readonly PreviewCache cache=new(32,640);
    internal static void TrimIcons()=>cache.Trim(8*1024*1024);
    public static Grid Icon(Entry file,double size,bool preview=false,bool placeholder=false) {
        var holder = new Grid{Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center};
        var fallback=Glyph(file.Folder?"\uE8B7":"\uE8A5",size*.72,file.Folder?"FFCA50":"D0D0D0");
        holder.Children.Add(fallback);
        var image=new Image{Stretch=Stretch.Uniform};
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
        holder.Children.Add(image);
        if(placeholder) return holder;
        double dpi=Application.Current?.MainWindow is Window window ? VisualTreeHelper.GetDpi(window).DpiScaleX : 1;
        double pixels=size*dpi;
        int px = preview ? pixels<=64?96:pixels<=112?128:256 : size<=20 ? 16 : size<=32 ? 32 : 96;
        var key=(file.Path,px,file.Modified,file.Size);
        CancellationTokenSource request=null;
        if(cache.TryGet(key,out var existing) && existing!=null) {
            image.Source=existing;
            fallback.Visibility=Visibility.Hidden;
        } else {
            holder.Loaded+=async (_,_)=>{
                if(image.Source!=null || request!=null) return;
                request=new();
                var token=request.Token;
                try {
                    if(px>32) await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    var source=(await cache.Get(key,async stop=>(await Shell.Image(file,px,stop),1),token)).image;
                    if(source==null || token.IsCancellationRequested) return;
                    image.Source=source;
                    if(file.InBin && px>32) {
                        var duration=TimeSpan.FromMilliseconds(160);
                        image.BeginAnimation(UIElement.OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(0,1,duration));
                        fallback.BeginAnimation(UIElement.OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(1,0,duration));
                    } else fallback.Visibility=Visibility.Hidden;
                } catch(OperationCanceledException) {} catch(COMException) {} catch(ArgumentException) {}
                  catch(Exception ex) when(ex is System.IO.IOException or NotSupportedException or UnauthorizedAccessException) {Diagnostics.Record("thumbnail",ex);}
            };
            holder.Unloaded+=(_,_)=>{request?.Cancel();request?.Dispose();request=null;};
        }
        return holder;
    }
}
}
