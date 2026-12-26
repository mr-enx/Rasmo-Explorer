using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    record StepState(Camera View,LayoutState Content) { public long Stamp=++sequence; public long Undone; }
    sealed class Journal {
        public readonly List<StepState> Steps=new();
        public int Index=-1;
    }
    readonly Dictionary<string,Journal> histories=new();
    Journal history;
    int recordedRevision;
    bool restoring;
    readonly DispatcherTimer idle=new(){Interval=TimeSpan.FromMilliseconds(380)};
    readonly DispatcherTimer motion=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(16)};
    readonly Stopwatch clock=new();
    Camera from,to;
    Button previous,next,arrange;
    public readonly StackPanel NavigationTools=Row();
    Camera CurrentView=>new((surface.ActualWidth/2-x)/GridStep,(surface.ActualHeight/2-y)/GridStep,Zoom);
    public string ResultStatus=>query.Length==0?"":matches.Count==0?"No matches":$"{matchIndex+1} of {matches.Count}";

    void InitNavigation() {
        previous=Btn(Glyph("\uE7A7"),()=>NavigateHistory(-1),"Undo (Ctrl+Z)",36);
        next=Btn(Glyph("\uE7A6"),()=>NavigateHistory(1),"Redo (Ctrl+Y)",36);
        arrange=Btn(Row(Glyph("\uECA5",16,"77CFFF"),Text("Smart arrange").Space(7)),Arrange,
            "Group by file type and fit the board. Manual frames stay in place.");
        NavigationTools.Children.Add(previous);
        NavigationTools.Children.Add(next);
        NavigationTools.Children.Add(Line(true));
        NavigationTools.Children.Add(arrange);
        idle.Tick+=(_,_)=>Checkpoint();
        motion.Tick+=(_,_)=>{
            double t=Math.Min(1,clock.Elapsed.TotalMilliseconds/420);
            t=t*t*(3-2*t);
            if(t>=1) motion.Stop();
            SetCamera(new(from.X+(to.X-from.X)*t,from.Y+(to.Y-from.Y)*t,from.Zoom+(to.Zoom-from.Zoom)*t));
            if(!motion.IsEnabled) {Changed?.Invoke();QueueCamera();}
        };
        surface.PreviewMouseDown+=(_,_)=>StopMotion();
    }

    void SetCamera(Camera view) {
        HideFolderPreview();
        Zoom=view.Zoom;fitBoard=false;
        x=surface.ActualWidth/2-view.X*GridStep;
        y=surface.ActualHeight/2-view.Y*GridStep;
        Layout();
    }
    void StopMotion() {
        if(!motion.IsEnabled) return;
        motion.Stop();QueueCamera();
    }
    void Fly(Camera view) {
        motion.Stop();
        idle.Stop();
        from=CurrentView;to=view;
        clock.Restart();
        motion.Start();
    }
    void UpdateTravel() {
        NavigationTools.Visibility=Visibility.Visible;
        NavigationTools.Children[2].Visibility=arrange.Visibility=board?Visibility.Visible:Visibility.Collapsed;
        previous.IsEnabled=undo.Count>0 || history!=null && (history.Index>0 || idle.IsEnabled || motion.IsEnabled);
        next.IsEnabled=redo.Count>0 || history!=null && history.Index<history.Steps.Count-1;
        arrange.IsEnabled=history!=null && items.Length>0;
    }
    void StartHistory() {
        if(gridLayout==null) {UpdateTravel();return;}
        restoring=true;
        var view=gridLayout.ReadCamera();
        if(view.HasValue) SetCamera(view.Value);
        var key=gridLayout.Key;
        if(!histories.TryGetValue(key,out history)) {
            if(histories.Count>=8) histories.Remove(histories.Keys.First());
            histories[key]=history=new Journal();
        }
        var state=gridLayout.Snapshot();
        if(history.Index>=0) {
            var prior=history.Steps[history.Index].Content;
            if(!prior.Cards.SequenceEqual(state.Cards) || !prior.Marks.SequenceEqual(state.Marks)) {
                history.Steps.Clear();history.Index=-1;
            } else state=prior;
        }
        if(history.Index<0) {history.Steps.Add(new(CurrentView,state));history.Index=0;}
        recordedRevision=gridLayout.Revision;
        restoring=false;
        UpdateTravel();
        Changed?.Invoke();
    }
    public void FinishHistory() {
        FinishNote(true);
        motion.Stop();
        Checkpoint();
        history=null;
        query="";matches.Clear();foundNote=null;
    }
    void QueueCamera() {
        if(history==null || restoring || motion.IsEnabled) return;
        if(recordedRevision!=gridLayout.Revision) {Checkpoint();return;}
        if(CurrentView==history.Steps[history.Index].View && !idle.IsEnabled) return;
        idle.Stop();idle.Start();UpdateTravel();
    }
    void Checkpoint() {
        idle.Stop();
        if(history==null || restoring) return;
        var last=history.Steps[history.Index];
        var view=CurrentView;
        if(view!=last.View || recordedRevision!=gridLayout.Revision) {
            redo.Clear();
            history.Steps.RemoveRange(history.Index+1,history.Steps.Count-history.Index-1);
            var state=recordedRevision==gridLayout.Revision?last.Content:gridLayout.Snapshot();
            if(state.Cards.Length!=last.Content.Cards.Length) history.Steps.Clear();
            history.Steps.Add(new(view,state));
            recordedRevision=gridLayout.Revision;
            int limit=Math.Max(2,Math.Min(32,100000/Math.Max(1,state.Cards.Length)));
            if(history.Steps.Count>limit) history.Steps.RemoveAt(0);
            history.Index=history.Steps.Count-1;
            gridLayout.WriteCamera(view);
        }
        UpdateTravel();
    }
    public void Travel(int direction) {
        if(history==null) return;
        CancelGesture();
        motion.Stop();Checkpoint();
        int dest=history.Index+direction;
        if(dest<0 || dest>=history.Steps.Count) return;
        var step=history.Steps[dest];
        if(step.Content!=history.Steps[history.Index].Content && !gridLayout.Restore(step.Content)) {Changed?.Invoke();return;}
        if(direction<0) history.Steps[history.Index].Undone=++sequence;
        else step.Stamp=++sequence;
        history.Index=dest;
        recordedRevision=gridLayout.Revision;
        restoring=true;
        Selected=null;foundNote=null;selectedMark=null;
        surface.Children.Clear();visible.Clear();
        SetCamera(step.View);
        gridLayout.WriteCamera(step.View);
        restoring=false;
        UpdateTravel();
        Changed?.Invoke();
    }

    void Arrange() {
        if(gridLayout==null) return;
        CancelGesture(); motion.Stop();Checkpoint();
        double aspect=surface.ActualWidth/Math.Max(1,surface.ActualHeight);
        int across=(int)Math.Ceiling(Math.Sqrt(items.Length*aspect)*1.5);
        if(!gridLayout.Arrange(items,Math.Max(across,BoardColumns)*BoardLayout.Stride)) {Changed?.Invoke();return;}
        Selected=null;foundNote=null;selectedMark=null;
        Rect bounds=Rect.Empty;
        foreach(var f in items) bounds.Union(gridLayout.CardBounds(f.Path));
        foreach(var m in gridLayout.Marks.Where(m=>m.Width>0))
            bounds.Union(new Rect(m.Start.Column,m.Start.Row-3,m.Width,m.Height+3));
        if(bounds.IsEmpty) return;
        double zoom=Math.Max(Camera.MinZoom,Math.Min(1,Math.Min((surface.ActualWidth-50)/(bounds.Width*Step),
            (surface.ActualHeight-50)/(bounds.Height*Step))));
        SetCamera(new(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2,zoom));
        Checkpoint();Changed?.Invoke();
    }

    string query="";
    readonly List<(Entry Item,BoardMark Note)> matches=new();
    BoardMark foundNote;
    int matchIndex;
    static string Normal(string text)=>text.Replace('ي','ی').Replace('ك','ک').Replace("\u200c","").Trim();
    public void Find(string value,int direction=0) {
        if(!board || gridLayout==null) return;
        motion.Stop();
        string needle=Normal(value);
        bool repeat=query==needle && direction!=0;
        query=needle;
        matches.Clear();
        foundNote=null;
        bool Match(string text)=>Normal(text).IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0;
        if(query.Length>0) {
            foreach(var item in items) if(Match(item.SearchName)) matches.Add((item,null));
            foreach(var note in gridLayout.Marks) if(note.Kind=="Note" && Match(note.Text)) matches.Add((null,note));
        }
        if(matches.Count==0) {Select(null);return;}
        matchIndex=repeat?(matchIndex+direction+matches.Count)%matches.Count:0;
        var hit=matches[matchIndex];
        foundNote=hit.Note;
        Select(hit.Item);
        var pos=hit.Note?.Start??gridLayout[hit.Item.Path];
        int w=hit.Note?.Width??gridLayout.StyleOf(hit.Item.Path).Size;
        int h=hit.Note?.Height??gridLayout.Rows(hit.Item.Path);
        Fly(new(pos.X+w/2d,pos.Y+h/2d,Math.Max(1,Math.Min(Zoom,1.35))));
    }
}
