using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    const string TabFormat="Rasmo.Explorer.Tab.v1";
    bool draggingTab;
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point p);

    // Streams keep the OLE payload usable between separate Explorer processes.
    static MemoryStream PackTab(Tab tab) {
        var stream=new MemoryStream();
        using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true)) {
            writer.Write(tab.Path);
            writer.Write(tab.Filter);
            writer.Write((int?)tab.ChosenMode??-1);
            writer.Write(tab.Sort);
            writer.Write(tab.Desc);
            foreach(var history in new[]{tab.Back,tab.Forward}) {
                writer.Write(history.Count);
                foreach(var path in history.Reverse()) writer.Write(path);
            }
        }
        stream.Position=0;
        return stream;
    }

    static Tab ReadTab(IDataObject data) {
        try {
            if(data.GetData(TabFormat,false) is not MemoryStream stream || stream.Length>8388608) return null;
            stream.Position=0;
            using var reader=new BinaryReader(stream,System.Text.Encoding.UTF8,true);
            var tab=new Tab{Path=reader.ReadString(),Filter=reader.ReadString()};
            int mode=reader.ReadInt32();
            if(mode!=-1) {
                if(!Enum.IsDefined(typeof(Mode),mode)) return null;
                tab.ChosenMode=(Mode)mode;
            }
            tab.Sort=reader.ReadInt32();
            if(tab.Sort<0 || tab.Sort>=FileView.Fields.Length) return null;
            tab.Desc=reader.ReadBoolean();
            foreach(var history in new[]{tab.Back,tab.Forward}) {
                int count=reader.ReadInt32();
                if(count<0 || count>stream.Length) return null;
                for(int i=0;i<count;i++) history.Push(reader.ReadString());
            }
            return string.IsNullOrWhiteSpace(tab.Path)?null:tab;
        } catch(Exception ex) when(ex is IOException || ex is ArgumentException || ex is FormatException || ex is COMException) {
            return null;
        }
    }

    void EnableTabDrop(DockPanel title,FrameworkElement controls) {
        title.AllowDrop=true;
        void Handle(object sender,DragEventArgs e) {
            if(!e.Data.GetDataPresent(TabFormat,false)) return;
            e.Handled=true;
            e.Effects=DragDropEffects.None;
            if(draggingTab || e.GetPosition(controls).X>=0 || (e.AllowedEffects&DragDropEffects.Move)==0) return;
            if(e.RoutedEvent==DragDrop.PreviewDropEvent) {
                var tab=ReadTab(e.Data);
                if(tab==null) return;
                tabs.Add(tab);
                Switch(tab);
                Activate();
            }
            e.Effects=DragDropEffects.Move;
        }
        title.PreviewDragEnter+=Handle;
        title.PreviewDragOver+=Handle;
        title.PreviewDrop+=Handle;
    }

    void EnableTabDrag(Button button,Tab tab) {
        Point? origin=null;
        button.PreviewMouseLeftButtonDown+=(_,e)=>origin=e.GetPosition(this);
        button.LostMouseCapture+=(_,_)=>origin=null;
        button.PreviewMouseMove+=(_,e)=>{
            if(!button.IsMouseCaptured || origin==null || e.LeftButton!=MouseButtonState.Pressed) return;
            var delta=e.GetPosition(this)-origin.Value;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
               Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            e.Handled=true;
            button.ReleaseMouseCapture();
            DragTab(tab,(FrameworkElement)button.Parent);
        };
    }

    void DragTab(Tab tab,FrameworkElement bar) {
        var card=new Border{Width=bar.ActualWidth,Height=bar.ActualHeight,CornerRadius=new CornerRadius(7),
            Background=Ui.Color("383838"),Child=new Border{Background=new VisualBrush(bar)}};
        var preview=new Popup{PlacementTarget=this,Placement=PlacementMode.MousePoint,Child=card,
            AllowsTransparency=true,IsHitTestVisible=false,StaysOpen=true,Focusable=false};
        bool released=false;
        void Feedback(object sender,GiveFeedbackEventArgs e) {
            FileView.PositionDragPreview(preview,card.Width/2);
            Mouse.SetCursor(e.Effects==DragDropEffects.Move?Cursors.Arrow:Cursors.SizeAll);
            e.UseDefaultCursors=false;
            e.Handled=true;
        }
        void Query(object sender,QueryContinueDragEventArgs e) {
            released=!e.EscapePressed && (e.KeyStates & (DragDropKeyStates.LeftMouseButton |
                DragDropKeyStates.RightMouseButton | DragDropKeyStates.MiddleMouseButton))==0;
        }
        using var stream=PackTab(tab);
        var data=new DataObject();
        data.SetData(TabFormat,stream,false);
        DragDropEffects result;
        draggingTab=true;
        GiveFeedback+=Feedback;
        QueryContinueDrag+=Query;
        try {
            preview.IsOpen=true;
            FileView.PositionDragPreview(preview,card.Width/2);
            result=DragDrop.DoDragDrop(this,data,DragDropEffects.Move);
        } finally {
            preview.IsOpen=false;
            GiveFeedback-=Feedback;
            QueryContinueDrag-=Query;
            draggingTab=false;
        }
        if(!tabs.Contains(tab) || !IsVisible) return;
        if(result==DragDropEffects.Move) {
            CloseTab(tab);
            return;
        }
        if(!released || !GetCursorPos(out var cursor)) return;
        var pixels=new Point(cursor.X,cursor.Y);
        var point=PointFromScreen(pixels);
        if(point.X>=0 && point.X<=ActualWidth && point.Y>=0 && point.Y<=41) return;
        var screen=PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(pixels);
        var target=tabs.Count==1?this:new Explorer(null,initialTab:tab);
        if(target==this) WindowState=WindowState.Normal;
        else target.WindowStartupLocation=WindowStartupLocation.Manual;
        target.Left=screen.X-90;
        target.Top=screen.Y-20;
        if(target!=this) {
            target.Show();
            CloseTab(tab);
        }
    }
}
