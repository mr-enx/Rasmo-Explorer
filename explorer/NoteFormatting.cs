using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed class NoteBox:RichTextBox {
    public static readonly FontFamily Mono=new("Consolas");
    public static readonly Brush Marker=Color("CF912F");
    public override void OnApplyTemplate() {
        base.OnApplyTemplate();
        // RichTextBox adds horizontal page padding when it attaches its template.
        Document.PagePadding=new Thickness(0);
    }
    public NoteBox(BoardMark mark) {
        var p=new Paragraph{Margin=new Thickness(0)};
        Document.Blocks.Clear();
        Document.Blocks.Add(p);
        Fill(p.Inlines,mark);
        SelectionBrush=Color("1247B5");
        SelectionOpacity=0.2;
        IsDocumentEnabled=false;
        AllowDrop=false;
        DataObject.AddPastingHandler(this,(_,e)=>{
            if(e.DataObject.GetDataPresent(DataFormats.UnicodeText)) e.FormatToApply=DataFormats.UnicodeText;
            else e.CancelCommand();
        });
        PreviewKeyDown+=(_,e)=>{
            if(Keyboard.Modifiers==ModifierKeys.Control && !Selection.IsEmpty && (e.Key==Key.B || e.Key==Key.I)){
                if(e.Key==Key.B) ApplyStyle(TextElement.FontWeightProperty,FontWeights.Bold,FontWeights.Normal);
                else ApplyStyle(TextElement.FontStyleProperty,FontStyles.Italic,FontStyles.Normal);
                e.Handled=true;
            }
            if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.None){
                EditingCommands.EnterLineBreak.Execute(null,this);
                e.Handled=true;
            }
        };
    }
    public string Text {
        get {
            var s=new TextRange(Document.ContentStart,Document.ContentEnd).Text;
            return s.EndsWith("\r\n")?s.Substring(0,s.Length-2):s;
        }
        set {Document.Blocks.Clear();Document.Blocks.Add(new Paragraph(new Run(value)){Margin=new Thickness(0)});}
    }
    public TextAlignment TextAlignment {
        get=>Document.TextAlignment;
        set {if(Document.TextAlignment!=value) Document.TextAlignment=value;}
    }
    public Rect GetRectFromCharacterIndex(int index)=>Document.ContentStart.GetInsertionPosition(LogicalDirection.Forward).GetPositionAtOffset(index).GetCharacterRect(LogicalDirection.Forward);

    // WPF shapes different font weights separately. Supply joining context on
    // both sides of a Persian font boundary, without changing the saved word.
    const char Join='\u200d';
    static bool Joins(char a,char b)=>
        "بتثجحخسشصضطظعغفقكلمنهيپچکگھیئـ".Contains(a) &&
        "اآأإبتثجحخدذرزسشصضطظعغفقكلمنهويپچژکگھیئؤةۀـ".Contains(b);
    static IEnumerable<Run> Runs(InlineCollection items){
        foreach(Inline item in items){
            if(item is Run r) yield return r;
            else if(item is Span span) foreach(var child in Runs(span.Inlines)) yield return child;
            else yield return null;
        }
    }
    static void JoinLetters(InlineCollection items){
        Run previous=null;
        foreach(var run in Runs(items).ToArray()){
            if(previous!=null && run!=null && previous.Text.Length>0 && run.Text.Length>0 &&
                (previous.FontWeight!=run.FontWeight || previous.FontStyle!=run.FontStyle || !previous.FontFamily.Equals(run.FontFamily)) &&
                Joins(previous.Text.Last(),run.Text[0])){
                previous.ContentEnd.InsertTextInRun(Join.ToString());
                run.ContentStart.InsertTextInRun(Join.ToString());
            }
            previous=run;
        }
    }
    public void ApplyStyle(DependencyProperty property,object value,object reset){
        using(DeclareChangeBlock()){
            Selection.ApplyPropertyValue(property,Equals(Selection.GetPropertyValue(property),value)?reset:value);
            foreach(var p in Document.Blocks.OfType<Paragraph>().ToArray()) JoinLetters(p.Inlines);
        }
    }
    public static void Fill(InlineCollection target,BoardMark mark) {
        target.Clear();
        int pos=0;
        foreach(var entry in mark.Formatting.Split('\n')) {
            var fields=entry.Split(new[]{','},4);
            if(fields.Length!=4 || !int.TryParse(fields[0],out int start) || !int.TryParse(fields[1],out int len)
                || !int.TryParse(fields[2],out int flags) || start<pos || start>mark.Text.Length || len<=0 || len>mark.Text.Length-start) break;
            if(start>pos) target.Add(new Run(mark.Text.Substring(pos,start-pos)));
            var run=new Run(mark.Text.Substring(start,len));
            if((flags&1)!=0) run.FontWeight=FontWeights.Bold;
            if((flags&2)!=0) run.FontStyle=FontStyles.Italic;
            if((flags&4)!=0) run.FontFamily=Mono;
            if((flags&8)!=0) run.Background=Marker;
            if(Uri.TryCreate(fields[3],UriKind.Absolute,out var url) && (url.Scheme=="https" || url.Scheme=="http")){
                var link=new Hyperlink(run){NavigateUri=url,ToolTip=url.AbsoluteUri};
                link.Click+=(_,_)=>Open(url);
                target.Add(link);
            } else target.Add(run);
            pos=start+len;
        }
        if(pos<mark.Text.Length) target.Add(new Run(mark.Text.Substring(pos)));
        JoinLetters(target);
    }
    public static void Open(Uri url){
        try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});}
        catch(System.ComponentModel.Win32Exception){}
    }
    public BoardMark Save(BoardMark mark){
        var plain=Text;
        var clean=new StringBuilder();
        var positions=new int[plain.Length+1];
        for(int i=0;i<plain.Length;i++){
            if(plain[i]==Join && i+1<plain.Length && plain[i+1]==Join){
                positions[++i]=clean.Length;
            } else clean.Append(plain[i]);
            positions[i+1]=clean.Length;
        }
        var data=new StringBuilder();
        int offset=0;
        for(var p=Document.ContentStart;p!=null;p=p.GetNextContextPosition(LogicalDirection.Forward)){
            if(p.GetPointerContext(LogicalDirection.Forward)!=TextPointerContext.Text || !(p.Parent is Run r)) continue;
            var s=p.GetTextInRun(LogicalDirection.Forward);
            int start=plain.IndexOf(s,offset,StringComparison.Ordinal);
            if(start<0) continue;
            offset=start+s.Length;
            int length=positions[offset]-positions[start];
            if(length==0) continue;
            int flags=(r.FontWeight==FontWeights.Bold?1:0)|(r.FontStyle==FontStyles.Italic?2:0)|
                (r.FontFamily.Equals(Mono)?4:0)|(r.Background==Marker?8:0);
            var url=(r.Parent as Hyperlink)?.NavigateUri;
            if(flags!=0 || url!=null) {
                int index=positions[start];
                data.AppendLine($"{index},{length},{flags},{url?.AbsoluteUri}");
            }
        }
        return mark with {Text=clean.ToString(),Formatting=data.ToString().Replace("\r","")};
    }
}

sealed partial class FileView {
    readonly Border formatBar=Box(null,"222222",8);
    bool editingLink;
    readonly List<Button> formatButtons=new();
    static readonly Brush activeFormat=new SolidColorBrush(System.Windows.Media.Color.FromArgb(24,255,255,255));
    void BuildFormatBar(){
        var row=Row();
        formatBar.Child=row;
        formatBar.Padding=new Thickness(2);
        formatBar.Visibility=Visibility.Collapsed;
        formatBar.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=12,ShadowDepth=3,Opacity=.65};
        toolbarLayer.Children.Add(formatBar);
        Panel.SetZIndex(formatBar,100);
        void Add(UIElement icon,string hint,Action action){
            var b=NoteButton(icon,()=>{action();UpdateFormatButtons();},hint);
            formatButtons.Add(b);
            b.Width=36;
            row.Children.Add(b);
        }
        UIElement Icon(string path)=>new System.Windows.Shapes.Path{Data=Geometry.Parse(path),Width=16,Height=16,Stroke=Color("D3D3D3"),StrokeThickness=1.1};
        var bold=Text("B",12);bold.FontWeight=FontWeights.Bold;
        var italic=Text("I",12);italic.FontStyle=FontStyles.Italic;italic.FontFamily=new FontFamily("Georgia");
        Add(bold,"Bold",()=>noteInput.ApplyStyle(TextElement.FontWeightProperty,FontWeights.Bold,FontWeights.Normal));
        Add(italic,"Italic",()=>noteInput.ApplyStyle(TextElement.FontStyleProperty,FontStyles.Italic,FontStyles.Normal));
        Add(Icon("M7,5 H5 A3,3 0 0 0 5,11 H7 M9,5 H11 A3,3 0 0 1 11,11 H9 M5,8 H11"),"Link",EditNoteLink);
        Add(Icon("M1,5 H3 M1,8 H3 M1,11 H3 M5,5 H15 M5,8 H15 M5,11 H15"),"Bulleted list",ToggleNoteBullets);
        Add(Icon("M3,10 L11,2 14,5 6,13 Z M4,11 L2,14 H7"),"Highlight",()=>ToggleFormat(TextElement.BackgroundProperty,NoteBox.Marker,Brushes.Transparent));
    }
    void ToggleFormat(DependencyProperty property,object value,object reset){
        var s=noteInput.Selection;
        s.ApplyPropertyValue(property,Equals(s.GetPropertyValue(property),value)?reset:value);
    }
    void OnNoteLayout(object sender,EventArgs e)=>PositionFormatBar();
    void PositionFormatBar(){
        var s=noteInput?.Selection;
        if(s==null || s.IsEmpty){
            if(formatBar.Visibility==Visibility.Visible){formatBar.Visibility=Visibility.Collapsed;PositionCardBar();}
            return;
        }
        cardBar.Visibility=Visibility.Collapsed;
        UpdateFormatButtons();
        if(!s.Start.HasValidLayout || !s.End.HasValidLayout) return;
        var a=s.Start.GetCharacterRect(LogicalDirection.Forward);
        var b=s.End.GetCharacterRect(LogicalDirection.Backward);
        if(a.IsEmpty || b.IsEmpty) return;
        var p=noteInput.TranslatePoint(new Point((a.X+b.X)/2,a.Top),toolbarLayer);
        var bottom=noteInput.TranslatePoint(a.BottomLeft,toolbarLayer).Y;
        double x=Math.Max(0,Math.Min(surface.ActualWidth-184,p.X-92));
        double y=p.Y>=46?p.Y-46:Math.Min(surface.ActualHeight-40,bottom+6);
        Canvas.SetLeft(formatBar,x);Canvas.SetTop(formatBar,Math.Max(0,y));
        formatBar.Visibility=Visibility.Visible;
    }
    static List<TextPointer> SelectedLines(TextSelection s){
        var lines=new List<TextPointer>();
        var p=s.Start.GetLineStartPosition(0);
        while(p!=null && (lines.Count==0 || p.CompareTo(s.End)<0)){
            lines.Add(p.GetInsertionPosition(LogicalDirection.Forward));
            p=p.GetLineStartPosition(1);
        }
        return lines;
    }
    static bool Bullet(TextPointer p)=>p.GetTextInRun(LogicalDirection.Forward).StartsWith("• ");
    void UpdateFormatButtons(){
        var s=noteInput?.Selection;
        if(s==null || s.IsEmpty || !s.Start.HasValidLayout) return;
        var lines=SelectedLines(s);
        var states=new[]{
            Equals(s.GetPropertyValue(TextElement.FontWeightProperty),FontWeights.Bold),
            Equals(s.GetPropertyValue(TextElement.FontStyleProperty),FontStyles.Italic),
            (s.Start.Parent as Run)?.Parent is Hyperlink,
            lines.Count>0 && lines.All(Bullet),
            Equals(s.GetPropertyValue(TextElement.BackgroundProperty),NoteBox.Marker)
        };
        for(int i=0;i<formatButtons.Count;i++)
            formatButtons[i].Background=states[i]?activeFormat:Brushes.Transparent;
    }
    void ToggleNoteBullets(){
        var lines=SelectedLines(noteInput.Selection);
        bool remove=lines.All(Bullet);
        lines.Reverse();
        using(noteInput.DeclareChangeBlock()){
            foreach(var p in lines){
                if(remove) new TextRange(p,p.GetPositionAtOffset(2)).Text="";
                else if(!Bullet(p)) p.InsertTextInRun("• ");
            }
        }
    }
    void EditNoteLink(){
        var input=noteInput;
        var s=input.Selection;
        var old=s.Start.Parent as Run;
        var existing=old?.Parent as Hyperlink;
        var field=new TextBox{Text=existing?.NavigateUri?.AbsoluteUri??"https://",Margin=new Thickness(10),Height=30,
            Background=Brushes.Black,Foreground=Brushes.White,CaretBrush=Brushes.White};
        var ok=new Button{Content="OK",IsDefault=true,Width=80,Height=28,Background=Color("373737")};
        var dialog=new Window{Owner=Window.GetWindow(this),Title="Link",Width=360,Height=135,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Color("222222"),Content=new StackPanel{Children={field,ok}}};
        ok.Click+=(_,_)=>dialog.DialogResult=true;
        dialog.Loaded+=(_,_)=>{field.Focus();field.SelectAll();};
        editingLink=true;
        try {
            if(dialog.ShowDialog()!=true) return;
            if(existing!=null && field.Text.Trim()==""){
                var parent=existing.SiblingInlines;
                while(existing.Inlines.FirstInline is Inline child){existing.Inlines.Remove(child);parent.InsertBefore(existing,child);}
                parent.Remove(existing);
            } else if(Uri.TryCreate(field.Text,UriKind.Absolute,out var url) && (url.Scheme=="https" || url.Scheme=="http")){
                var link=existing??new Hyperlink(s.Start,s.End);
                link.NavigateUri=url;
                link.ToolTip=url.AbsoluteUri;
            }
        } catch(ArgumentException){MessageBox.Show("Select text within one paragraph.");}
        finally {editingLink=false;input.Focus();}
    }
}
