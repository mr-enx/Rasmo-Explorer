using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    readonly StackPanel noteTools=Row();
    readonly Border noteMenu=Box(null,"242424",9);
    readonly Border colorIcon=Box(null,"FFE18A",9);
    readonly UniformGrid alignOptions=new(){Columns=3};
    readonly UniformGrid colorOptions=new(){Columns=9};
    readonly UniformGrid styleOptions=new(){Columns=4};
    readonly Canvas noteEditorHost=new();
    readonly Border noteEditor=Box(null,"FFE18A",5);
    BoardMark editingOriginal;
    NoteBox noteInput;
    public bool TypingNote=>noteInput?.IsKeyboardFocusWithin==true;

    static Button NoteButton(UIElement icon,Action click,string hint) {
        var b=Btn(icon,click,hint,38);
        b.Height=36;
        b.Focusable=false;
        b.Padding=new Thickness(0);
        return b;
    }

    static UIElement AlignmentIcon(int i) {
        string[] paths={
            "M3,2 V16 M15,9 H6 M10,5 L6,9 10,13",
            "M9,2 V16 M1,6 L5,9 1,12 M17,6 L13,9 17,12",
            "M15,2 V16 M3,9 H12 M8,5 L12,9 8,13"
        };
        var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(paths[i%3]),Stroke=Color("E6E6E6"),
            StrokeThickness=1.5,Width=18,Height=18};
        if(i>=3) icon.LayoutTransform=new RotateTransform(90);
        return icon;
    }

    void BuildNoteTools() {
        toolbarLayer.Children.Insert(0,noteEditorHost);
        noteEditorHost.Children.Add(noteEditor);
        noteEditorHost.Visibility=Visibility.Collapsed;
        noteEditor.ClipToBounds=true;
        noteEditor.MouseLeftButtonDown+=(_,e)=>{noteInput?.Focus();e.Handled=true;};
        BuildFormatBar();
        toolbarLayer.Children.Add(noteMenu);
        noteMenu.Visibility=Visibility.Collapsed;

        noteMenu.BorderBrush=Color("464646");
        noteMenu.BorderThickness=new Thickness(1);
        noteMenu.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=12,ShadowDepth=3,Opacity=.48};
        PreviewMouseDown+=(_,_)=>{
            if(!noteMenu.IsMouseOver && !noteTools.IsMouseOver && !arrowTools.IsMouseOver) CloseNoteMenu();
        };
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape && noteMenu.IsVisible) {CloseNoteMenu();e.Handled=true;}
        };
        void Add(UIElement icon,UniformGrid options,string hint) {
            Button button=null;
            button=NoteButton(icon,()=>ToggleNoteMenu(button,options),hint);
            noteTools.Children.Add(button);
        }
        colorIcon.Width=colorIcon.Height=16;
        Add(colorIcon,colorOptions,"Color");
        Add(Glyph("\uE739",16),styleOptions,"Background and border");
        Add(AlignmentIcon(1),alignOptions,"Text alignment");

        string[] names={"Align left","Center horizontally","Align right","Align top","Center vertically","Align bottom"};
        for(int i=0;i<6;i++) {
            int index=i;
            alignOptions.Children.Add(NoteButton(AlignmentIcon(i),()=>AlignNote(index),names[i]));
        }
        for(int i=0;i<CardStyle.Palette.Length;i++) {
            int index=i+8; // Both persisted color tables start with eight legacy entries.
            string hex=CardStyle.Palette[i];
            var dot=Box(null,hex,12);
            dot.Width=dot.Height=24;
            dot.BorderThickness=new Thickness(1);
            dot.BorderBrush=Color("40FFFFFF");
            var choice=NoteButton(dot,()=>{
                if(menuButton==arrowTools.Children[0]) StyleArrow(Array.IndexOf(BoardMark.ArrowColors,hex),null);
                else if(MultipleBoardItems) ColorBoardSelection(index);
                else if(Selected!=null) ApplyStyle(CurrentStyle with {Tint=index});
                else if(selectedMark?.Kind=="Frame") ChangeNote(m=>m with {FrameTint=index});
                else if(selectedMark?.Kind=="Note") ChangeNote(m=>m with {NoteColor=index});
            },"#"+hex);
            choice.Width=choice.Height=32;
            colorOptions.Children.Add(choice);
        }
        string[] styles={"Solid background","Tinted background with border","Border only","Text only"};
        for(int i=0;i<styles.Length;i++) {
            var style=(NoteStyle)i;
            var sample=new Border{Width=19,Height=17,CornerRadius=new CornerRadius(3)};
            if(style==NoteStyle.TextOnly)
                sample.Child=new TextBlock{Text="T",FontWeight=FontWeights.Bold,FontSize=14,
                    Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center};
            styleOptions.Children.Add(NoteButton(sample,()=>ChangeNote(m=>m with {Style=style}),styles[i]));
        }
    }

    Button menuButton;
    void CloseNoteMenu() {
        menuButton=null;
        noteMenu.Visibility=Visibility.Collapsed;
        noteMenu.Child=null;
        foreach(Button button in noteTools.Children) button.Background=Brushes.Transparent;
        foreach(Button button in arrowTools.Children) button.Background=Brushes.Transparent;
    }

    void ToggleNoteMenu(Button button,UniformGrid options) {
        bool close=menuButton==button;
        CloseNoteMenu();
        if(close) return;
        menuButton=button;
        button.Background=Color("474747");
        if(options==colorOptions) {
            var accent=button==arrowTools.Children[0]?arrowSwatch.Background:colorIcon.Background;
            for(int i=0;i<colorOptions.Children.Count;i++)
                ((Button)colorOptions.Children[i]).Background=accent.ToString()==Color(CardStyle.Palette[i]).ToString()?Color("365D76"):Brushes.Transparent;
        }
        noteMenu.Padding=new Thickness(options==colorOptions?1:5);
        noteMenu.Child=options;
        noteMenu.Visibility=Visibility.Visible;
        noteMenu.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var size=noteMenu.DesiredSize;
        double center=button.TranslatePoint(new Point(button.ActualWidth/2,0),toolbarLayer).X;
        double top=Canvas.GetTop(cardBar)-size.Height-6;
        if(top<4) top=Canvas.GetTop(cardBar)+cardBar.ActualHeight+6;
        Canvas.SetLeft(noteMenu,Math.Max(4,Math.Min(surface.ActualWidth-size.Width-4,center-size.Width/2)));
        Canvas.SetTop(noteMenu,Math.Max(4,Math.Min(surface.ActualHeight-size.Height-4,top)));
    }

    static readonly TextAlignment[] horizontalChoices={TextAlignment.Left,TextAlignment.Center,TextAlignment.Right};
    System.Collections.Generic.IEnumerable<BoardMark> GroupNotes()=>
        gridLayout.Marks.Where(m=>m.Kind=="Note" && selectedAreas.Contains(m.End));

    void UpdateNoteTools() {
        var note=SelectedMarks().FirstOrDefault(m=>m.Kind=="Note");
        var mark=note??SelectedMarks().FirstOrDefault(m=>m.Kind=="Frame");
        var file=items.FirstOrDefault(IsSelected);
        bool show=file!=null || mark!=null;
        noteTools.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show) return;
        noteTools.Children[1].Visibility=mark?.Kind=="Note"?Visibility.Visible:Visibility.Collapsed;
        noteTools.Children[2].Visibility=mark?.Kind=="Note"?Visibility.Visible:Visibility.Collapsed;
        string accent=file!=null?CardStyle.Colors[gridLayout.StyleOf(file.Path).Tint]:mark.Accent;
        colorIcon.Background=Color(accent);
        for(int i=0;i<colorOptions.Children.Count;i++)
            ((Button)colorOptions.Children[i]).Background=Highlight(accent==CardStyle.Palette[i]);
        if(note==null) return;
        Brush Highlight(bool active)=>active?Color("365D76"):Brushes.Transparent;
        for(int i=0;i<6;i++)
            ((Button)alignOptions.Children[i]).Background=Highlight(i<3?mark.Horizontal==horizontalChoices[i]:(int)mark.Vertical==i-3);

        for(int i=0;i<styleOptions.Children.Count;i++) {
            var b=(Button)styleOptions.Children[i];
            b.Background=Highlight((int)mark.Style==i);
            var sample=(Border)b.Content;
            if((NoteStyle)i==NoteStyle.TextOnly) continue;
            sample.Background=NoteFill(mark with {Style=(NoteStyle)i});
            sample.BorderBrush=colorIcon.Background;
            sample.BorderThickness=new Thickness(1.5);
        }
    }

    void AlignNote(int index) {
        ChangeNote(mark=>index<3?mark with {Horizontal=horizontalChoices[index]}:
            mark with {Vertical=(VerticalAlignment)(index-3)});
    }

    void ChangeNote(Func<BoardMark,BoardMark> change) {
        if(MultipleBoardItems) {
            ChangeSelectedMarks("Note",change);
            return;
        }
        var mark=selectedMark;
        var next=change(mark);
        if(mark==next) return;
        if(noteInput!=null) {
            selectedMark=next;
            PositionNoteEditor();
            UpdateNoteTools();
            noteInput.Focus();
        } else if(gridLayout.Change(mark,next)) {
            var options=noteMenu.Child as UniformGrid;
            SelectMark(next);
            if(options!=null) {
                cardBar.UpdateLayout();
                ToggleNoteMenu((Button)noteTools.Children[options==colorOptions?0:options==styleOptions?1:2],options);
            }
        }
    }

    static Brush FrameShade(BoardMark mark,int intensity) {
        var accent=(System.Windows.Media.Color)ColorConverter.ConvertFromString("#"+mark.FrameColor);
        string Mix(int background,int amount) {
            int Channel(int value)=>(background*(255-amount)+value*amount)/255;
            return $"{Channel(accent.R):X2}{Channel(accent.G):X2}{Channel(accent.B):X2}";
        }
        string dark=mark.FrameColor=="F24822"?intensity switch {
            255=>mark.FrameColor,
            10=>"1C1414", 0x30=>"321717", _=>"702323"
        }:Mix(0x12,intensity);
        string light=intensity switch {
            10=>Mix(0xFF,20),
            0x30=>Mix(0xFF,68),
            255=>Mix(0xFF,140),
            _=>Mix(0x52,140)
        };
        return Color(dark,light);
    }
    static Brush NoteFill(BoardMark mark) {
        if(mark.Kind=="Frame") {
            if(mark.Style==NoteStyle.Tinted) return FrameShade(mark,10);
            if(mark.Style==NoteStyle.Solid) return FrameShade(mark,255);
        }
        string color=mark.Accent;
        return mark.Style is NoteStyle.Outline or NoteStyle.TextOnly?Brushes.Transparent:Color(mark.Style==NoteStyle.Tinted?"38"+color:color);
    }
    static string NoteInk(BoardMark mark)=>mark.Style==NoteStyle.Solid?"302410":"F7F7F7";
    static double NoteFontSize(BoardMark mark)=>Math.Min(mark.Width,mark.Height)==1?9:14;

    // Approximate wrapping without constructing text runs or measuring glyphs during zoom.
    sealed class NoteLines : FrameworkElement {
        readonly BoardMark mark;
        readonly double zoom;
        readonly bool highlight;
        public NoteLines(BoardMark mark,double zoom,bool highlight) {
            this.mark=mark;this.zoom=zoom;this.highlight=highlight;
            UseLayoutRounding=false;
        }
        protected override void OnRender(DrawingContext dc) {
            double w=Math.Max(1,ActualWidth),h=Math.Max(1,ActualHeight);
            var ink=Color(NoteInk(mark));
            var edge=highlight?new Pen(Color("69DAFF"),2):
                NoteBorderWidth(mark,false)>0?new Pen(Color(mark.Accent),1):null;
            if(w<4 || h<3) {
                dc.DrawRectangle(mark.Style==NoteStyle.Solid?NoteFill(mark):ink,edge,new Rect(0,0,w,h));
                return;
            }
            dc.DrawRoundedRectangle(NoteFill(mark),edge,new Rect(0,0,w,h),5*zoom,5*zoom);
            double px=mark.Width==1?0:8*zoom,py=mark.Height==1?0:5*zoom;
            double width=w-2*px,height=h-2*py,font=NoteFontSize(mark)*zoom;
            double pitch=Math.Min(height,Math.Max(2,font*1.3));
            int columns=Math.Max(1,(int)(width/(font*.52)));
            int limit=Math.Max(1,(int)(height/pitch));
            var rows=new System.Collections.Generic.List<int>();
            using(var reader=new System.IO.StringReader(mark.Text)) {
                while(rows.Count<limit && reader.ReadLine() is string line) {
                    int remaining=line.Length;
                    do {
                        rows.Add(Math.Min(columns,remaining));
                        remaining-=columns;
                    } while(remaining>0 && rows.Count<limit);
                }
            }
            double spare=height-rows.Count*pitch;
            double y=py+(mark.Vertical==VerticalAlignment.Top?0:mark.Vertical==VerticalAlignment.Bottom?spare:spare/2);
            double thickness=Math.Min(pitch,Math.Max(1,font*.25));
            foreach(int count in rows) {
                double length=Math.Min(width,Math.Max(1,count*font*.52));
                double x=px+(mark.Horizontal==TextAlignment.Left?0:mark.Horizontal==TextAlignment.Right?width-length:(width-length)/2);
                if(count>0) dc.DrawRectangle(ink,null,new Rect(x,y+(pitch-thickness)/2,length,thickness));
                y+=pitch;
            }
        }
    }
    static double NoteBorderWidth(BoardMark mark,bool editing)=>
        mark.Style==NoteStyle.TextOnly?0:mark.Style==NoteStyle.Solid?(editing?1:0):Step/10;

    void PositionNoteContent(Border box,BoardMark mark) {
        // Keep text measurement in board coordinates and scale only the visual.
        box.Width=mark.Width*Step;
        box.Height=mark.Height*Step;
        box.UseLayoutRounding=false;
        box.SnapsToDevicePixels=false;
        TextOptions.SetTextFormattingMode(box,TextFormattingMode.Ideal);
        if(box.RenderTransform is ScaleTransform scale) scale.ScaleX=scale.ScaleY=Zoom;
        else box.RenderTransform=new ScaleTransform(Zoom,Zoom);
    }

    void ApplyNoteStyle(Border box,BoardMark mark,bool editing) {
        box.Background=NoteFill(mark);
        bool solid=mark.Style==NoteStyle.Solid;
        box.BorderBrush=Color(solid?"69CDFF":BoardMark.NoteColors[mark.NoteColor]);
        double edge=NoteBorderWidth(mark,editing);
        box.BorderThickness=new Thickness(edge);
        double px=Math.Max(0,(mark.Width==1?0:8)-edge);
        double py=Math.Max(0,(mark.Height==1?0:5)-edge);
        box.Padding=new Thickness(px,py,px,py);
        // A single cell has no padding to absorb the solid note's edit border.
        if(editing) {
            double x=solid && mark.Width==1?-edge:0;
            double y=solid && mark.Height==1?-edge:0;
            noteInput.Margin=new Thickness(x,y,x,y);
        }
    }

    void EditNote(BoardMark mark,bool create) {
        if(gridLayout.Error!=null) return;
        FinishNote(true);
        StopMotion();
        Selected=null;
        selectedMark=mark;
        editingOriginal=create?null:mark;
        var input=new NoteBox(mark){Style=null,AcceptsReturn=true,Padding=new Thickness(0),
            Background=Brushes.Transparent,BorderThickness=new Thickness(0),
            Foreground=Color("302410"),CaretBrush=Color("302410"),VerticalScrollBarVisibility=ScrollBarVisibility.Hidden};
        noteEditor.Child=noteInput=input;
        noteEditorHost.Visibility=Visibility.Visible;
        input.TextChanged+=(_,_)=>{
            if(input!=noteInput) return;
            SetNoteDirection(input);
            GrowNote(input);
        };
        input.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape || (e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control)) {
                e.Handled=true;
                FinishNote(e.Key!=Key.Escape);
                surface.Focus();
            }
        };
        input.LostKeyboardFocus+=(_,_)=>{if(noteInput==input && !editingLink) FinishNote(true);};
        RenderBoard();
        input.Focus();
        input.CaretPosition=input.Document.ContentEnd;
        input.SelectionChanged+=(_,_)=>PositionFormatBar();
        input.LayoutUpdated+=OnNoteLayout;
    }

    // WPF mirrors the horizontal axis when a paragraph flows right to left.
    static TextAlignment PhysicalAlignment(TextAlignment alignment,FlowDirection flow) =>
        flow==FlowDirection.LeftToRight || alignment==TextAlignment.Center?alignment:
        alignment==TextAlignment.Left?TextAlignment.Right:TextAlignment.Left;

    static readonly System.Text.RegularExpressions.Regex rightToLeftNote=new(@"^[\s\d•]*[\u0600-\u06ff]",System.Text.RegularExpressions.RegexOptions.Compiled);
    void SetNoteDirection(NoteBox input) {
        input.FlowDirection=rightToLeftNote.IsMatch(input.Text)?
            FlowDirection.RightToLeft:FlowDirection.LeftToRight;
        input.TextAlignment=PhysicalAlignment(selectedMark.Horizontal,input.FlowDirection);
    }

    void GrowNote(NoteBox input) {
        var mark=selectedMark;
        var content=input.Save(mark);
        if(content.Text.Length==0) return;
        var measure=new TextBlock{FontFamily=input.FontFamily,FlowDirection=input.FlowDirection,
            TextWrapping=TextWrapping.NoWrap};
        TextOptions.SetTextFormattingMode(measure,TextFormattingMode.Ideal);
        NoteBox.Fill(measure.Inlines,content);
        var next=mark;
        double edge=NoteBorderWidth(mark,true);
        // Leaving a single row or column also changes the font and padding.
        while(true) {
            measure.FontSize=NoteFontSize(next);
            measure.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            var size=measure.DesiredSize;
            double horizontalInset=2*Math.Max(edge,next.Width==1?0:8);
            // Reserve a grid cell before the editor needs to wrap.
            int width=Math.Max(next.Width,(int)Math.Ceiling((size.Width+horizontalInset+4+Step)/Step));
            int height=Math.Max(next.Height,(int)Math.Ceiling((size.Height+(next.Height==1?0:10))/Step));
            if(width==next.Width && height==next.Height) break;
            next=next with {Width=width,Height=height};
        }
        if(next==mark) return;
        if(mark.Horizontal is TextAlignment.Right or TextAlignment.Center)
            next=next with {Start=mark.Start.Shifted(mark.Width-next.Width,0)};
        selectedMark=next;
        PositionNoteEditor();
    }

    void PositionNoteEditor() {
        Bounds(noteEditorHost,MarkRect(selectedMark));
        PositionNoteContent(noteEditor,selectedMark);
        ApplyNoteStyle(noteEditor,selectedMark,true);
        noteInput.Foreground=noteInput.CaretBrush=Color(NoteInk(selectedMark));
        noteInput.FontSize=NoteFontSize(selectedMark);
        noteInput.VerticalAlignment=noteInput.VerticalContentAlignment=selectedMark.Vertical;
        SetNoteDirection(noteInput);
    }

    void FinishNote(bool save) {
        if(noteInput==null) return;
        var next=noteInput.Save(selectedMark);
        if(string.IsNullOrWhiteSpace(next.Text)) next=null;
        noteInput.LayoutUpdated-=OnNoteLayout;
        formatBar.Visibility=Visibility.Collapsed;
        var original=editingOriginal;
        noteInput=null;
        editingOriginal=null;
        noteEditor.Child=null;
        noteEditorHost.Visibility=Visibility.Collapsed;
        selectedMark=original;
        if(save && next!=original) {
            if(gridLayout.Change(original,next)) {
                selectedMark=next;
                message.Text="";
            } else if(next!=null) {
                // A conflicting save must not silently discard the text in the editor.
                var text=new TextBox{Text=next.Text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                    AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(10)};
                var dialog=new Window{Owner=Window.GetWindow(this),Title="Note not saved — copy your changes before closing",
                    Content=text,Width=520,Height=300,WindowStartupLocation=WindowStartupLocation.CenterOwner};
                dialog.Loaded+=(_,_)=>{text.Focus();text.SelectAll();};
                dialog.ShowDialog();
            }
        }
        RenderBoard();
        Changed?.Invoke();
    }
}
