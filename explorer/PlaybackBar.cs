using System;
using System.Windows;
using System.Windows.Controls;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView {
    internal readonly PlaybackBar Playback=new();

    internal void StepMedia(Entry current,int direction) {
        int start=Array.IndexOf(items,current);
        if(start<0) return;
        for(int n=1;n<=items.Length;n++) {
            int i=(start+direction*n+items.Length)%items.Length;
            var file=items[i];
            if(!MediaCard.Playable(file)) continue;
            if(board) Reveal(file);
            else if(Mode==Mode.Masonry) {
                var r=masonryCells[i];
                scroll.Value=Math.Min(r.Top,Math.Max(scroll.Value,r.Bottom-surface.ActualHeight));
                RenderMasonry();
            }
            if(visible.TryGetValue(i,out var tile) && tile.Tag is MediaCard.VideoControls next) {
                Playback.Current?.Close();
                next.Click(0);
            }
            return;
        }
    }
}

sealed class PlaybackBar {
    static PlaybackBar active;
    internal MediaCard.VideoControls Current {get;private set;}
    internal readonly Border View;
    readonly TextBlock name=Text("",11);
    readonly Slider timeline=new(){Minimum=0,Maximum=1,IsMoveToPointEnabled=true,Width=136,Height=19,SmallChange=.01,LargeChange=.1};
    readonly Button toggle;
    bool updating;
    Entry file;
    internal Action<Entry,int> Step;

    internal PlaybackBar() {
        Button Control(string icon,Action action,string tip)=>Btn(Glyph(icon,12),action,tip,28);
        toggle=Control("\uE769",()=>Current?.Toggle(),"Play / Pause");
        name.TextTrimming=TextTrimming.CharacterEllipsis;
        name.Width=132;
        name.Height=15;
        var display=new StackPanel{Children={name,timeline},VerticalAlignment=VerticalAlignment.Center};
        View=Box(Row(Control("\uE892",()=>Step(file,-1),"Previous"),toggle,
            Control("\uE71A",()=>Current?.Stop(),"Stop"),Control("\uE893",()=>Step(file,1),"Next"),
            display.Space(5,0,5),Control("\uE8BB",()=>Current?.Close(),"Close player")),"303030",6);
        View.Visibility=Visibility.Collapsed;
        View.Margin=new Thickness(3,2,8,2);
        timeline.ValueChanged+=(_,_)=>{if(!updating) Current?.Seek(timeline.Value);};
    }
    internal void Start(Entry entry,MediaCard.VideoControls controls) {
        if(active?.Current!=controls) active?.Current?.Close();
        active=this;
        Current=controls;
        file=entry;
        name.Text=entry.Name;
        name.ToolTip=entry.Path;
        View.Visibility=Visibility.Visible;
        State(controls,true);
    }
    internal void State(MediaCard.VideoControls controls,bool playing) {
        if(Current==controls) toggle.Content=Glyph(playing?"\uE769":"\uE768",12);
    }
    internal void Position(MediaCard.VideoControls controls,double fraction) {
        if(Current!=controls || timeline.IsMouseCaptureWithin) return;
        updating=true;
        try {timeline.Value=fraction;} finally {updating=false;}
    }
    internal void Remove(MediaCard.VideoControls controls) {
        if(Current!=controls) return;
        active=null;
        Current=null;
        file=null;
        View.Visibility=Visibility.Collapsed;
    }
}
