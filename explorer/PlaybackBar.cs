using System;
using System.Windows;
using System.Windows.Controls;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView {
    internal readonly PlaybackBar Playback=new();
}

sealed class PlaybackBar {
    static PlaybackBar active;
    MediaCard.VideoControls Current {get;set;}
    internal readonly Border View;
    readonly TextBlock name=Text("",11);
    readonly Slider timeline=new(){Minimum=0,Maximum=1,IsMoveToPointEnabled=true,Width=136,Height=19,SmallChange=.01,LargeChange=.1};
    readonly Button toggle;
    bool updating;

    internal PlaybackBar() {
        Button Control(string icon,Action action,string tip)=>Btn(Glyph(icon,12),action,tip,28);
        toggle=Control("\uE769",()=>Current?.Toggle(),"Play / Pause");
        name.TextTrimming=TextTrimming.CharacterEllipsis;
        name.Width=132;
        name.Height=15;
        var display=new StackPanel{Children={name,timeline},VerticalAlignment=VerticalAlignment.Center};
        View=Box(Row(toggle,display.Space(5,0,5),
            Control("\uE8BB",()=>Current?.Close(),"Close player")),"303030",6);
        View.Visibility=Visibility.Collapsed;
        View.HorizontalAlignment=HorizontalAlignment.Right;
        View.Margin=new Thickness(0,0,0,8);
        timeline.ValueChanged+=(_,_)=>{if(!updating) Current?.Seek(timeline.Value);};
    }
    internal void Start(Entry entry,MediaCard.VideoControls controls) {
        if(active?.Current!=controls) active?.Current?.Close();
        active=this;
        Current=controls;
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
        View.Visibility=Visibility.Collapsed;
    }
}
