using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    readonly Canvas overlays=new(){ClipToBounds=true};
    readonly Canvas frameLayer=new(){IsHitTestVisible=false};
    readonly Border map=Box(null,"292929",12);
    readonly Border draft=Box(null,"245CC8FF",5);
    readonly Border boardTools=Box(null,"292929",12).Space(0,0,0,14);
    const double MapWidth=156,MapHeight=100;
    readonly Image mapImage=new(){Width=MapWidth,Height=MapHeight,Visibility=Visibility.Collapsed,Cursor=Cursors.Hand,ToolTip="Click to center the board"};
    readonly TextBlock mapZoom=Text("",13,"F3F3F3");
    readonly Dictionary<string,Button> actions=new();
    string tool="",first;
    Cell? frameStart;
    Point mapOrigin;
    double mapScale;
    Entry[] mappedItems;
    int mappedRevision;
    Rect contentBounds;
    DrawingGroup mapContent;
    Point World(Cell cell)=>new(x+cell.X*GridStep,y+cell.Y*GridStep);
    Cell Snap(Point p)=>new Cell(0,0).Offset(p-new Point(x,y),GridStep);

    void InitBoardTools() {
        Panel.SetZIndex(frameLayer,-1);
        draft.BorderThickness=new Thickness(2);
        draft.BorderBrush=Color("69CDFF");
        draft.IsHitTestVisible=false;
        foreach(var panel in new[]{map,boardTools}) {
            panel.Visibility=Visibility.Collapsed;
            panel.VerticalAlignment=VerticalAlignment.Bottom;
            panel.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=10,ShadowDepth=2,Direction=270,Opacity=.18};
        }
        map.HorizontalAlignment=HorizontalAlignment.Right;
        mapImage.MouseLeftButtonDown+=(_,e)=>{
            CenterMap(e.GetPosition(mapImage));
            e.Handled=true;
        };
        Button ControlButton(object content,Action click,string hint,double width) {
            var button=Btn(content,click,hint,width);
            button.Height=32;
            button.Padding=new Thickness(0);
            button.Cursor=Cursors.Hand;
            button.MouseEnter+=(_,_)=>button.Background=Color("393939");
            button.MouseLeave+=(_,_)=>button.Background=Brushes.Transparent;
            return button;
        }
        mapZoom.FontWeight=FontWeights.SemiBold;
        var chevron=Glyph("\uE70E",14,"F3F3F3");
        void ToggleMap() {
            bool collapse=mapImage.Visibility==Visibility.Visible;
            mapImage.Visibility=collapse?Visibility.Collapsed:Visibility.Visible;
            chevron.Text=collapse?"\uE70E":"\uE70D";
            if(!collapse) DrawMap();
        }
        var controls=Row(
            ControlButton(Glyph("\uE738",16,"F3F3F3"),()=>Scale(1/1.12),"Zoom out",30),
            ControlButton(mapZoom,Reset,"Reset board view (0)",54),
            ControlButton(Glyph("\uE710",16,"F3F3F3"),()=>Scale(1.12),"Zoom in",30),
            ControlButton(chevron,ToggleMap,"Show or hide the mini-map",30));
        map.Child=new StackPanel{Children={mapImage,controls.Space(6,2,6,2)}};
        boardTools.HorizontalAlignment=HorizontalAlignment.Center;
        var tools=Row().Space(6,6,6,6);
        boardTools.Child=tools;
        void Add(string name,string code,string hint) {
            var b=ControlButton(Row(Glyph(code,17,"92D5FF"),Text(name,14,"F3F3F3").Space(7)),
                ()=>SetTool(tool==name?"":name),hint,86);
            b.Height=36;
            b.MouseLeave+=(_,_)=>{if(tool==name) b.Background=Color("304F63");};
            actions[name]=b;
            tools.Children.Add(b);
        }
        Add("Note","\uE70B","Click for an 8 x 8 note or drag to choose the size");
        Add("Frame","\uE739","Drag around items to create a named frame");
        Button options=null;
        options=ControlButton(Glyph("\uE712",16),()=>((Explorer)Window.GetWindow(this)).BoardOptions(options),"Board options",34);
        tools.Children.Add(options);
    }

    void SetTool(string name) {
        first=null;
        tool=name;
        foreach(var pair in actions)
            pair.Value.Background=pair.Key==name?Color("304F63"):Brushes.Transparent;
        surface.Cursor=tool==""?null:Cursors.Cross;
        surface.ForceCursor=name=="Note";
        overlays.IsHitTestVisible=name!="Note";
        if(name!="") {surface.Focus();Select(null);}
    }
    void ToolClick(int index,Point p) {
        if(tool is "Frame" or "Note") {StartFrame(p);return;}
        ArrowClick(items[index].Path,items[index],null);
    }
    void ArrowClick(string path,Entry entry,BoardMark mark) {
        if(first==null) {
            first=path;
            if(entry!=null) Select(entry); else SelectMark(mark);
            return;
        }
        if(first==path) return;
        gridLayout.Change(null,new BoardMark(tool,default,0,0,first,path));
        SetTool("");
        Select(null);
    }
    void StartFrame(Point p) {
        if(!surface.CaptureMouse()) return;
        draft.Background=Color(tool=="Note"?"AAFFE18A":"245CC8FF");
        frameStart=Snap(p);
        overlays.Children.Add(draft);
        DrawFrame(p);
    }
    Cell CenteredNoteStart(Point point,int size)=>Snap(point).Shifted(-size/2,-size/2);
    Rect FrameArea(Point p) {
        var start=frameStart.Value;
        var end=Snap(p);
        if(tool=="Note" && end==start) {
            start=CenteredNoteStart(p,8);
            end=start.Shifted(8,8);
        }
        else if(tool=="Note") end=end.Shifted(end.Column==start.Column?1:0,end.Row==start.Row?1:0);
        return new Rect(World(start),World(end));
    }
    static void Bounds(FrameworkElement element,Rect rect) {
        Canvas.SetLeft(element,rect.X); Canvas.SetTop(element,rect.Y);
        element.Width=rect.Width; element.Height=rect.Height;
    }
    void DrawFrame(Point p)=>Bounds(draft,FrameArea(p));
    void FinishFrame(Point p) {
        var rect=FrameArea(p);
        var origin=tool=="Note" && Snap(p)==frameStart.Value?CenteredNoteStart(p,8):Snap(rect.TopLeft);
        var mark=new BoardMark(tool,origin,(int)Math.Round(rect.Width/GridStep),
            (int)Math.Round(rect.Height/GridStep),"");
        CancelGesture();
        if(mark.Kind=="Frame" && (mark.Width<2 || mark.Height<2)) return;
        SetTool("");
        EditMark(mark,true);
    }
    void NewNote(Point point) {
        SetTool("");
        EditMark(new BoardMark("Note",CenteredNoteStart(point,2),2,2,""){
            Style=NoteStyle.TextOnly,Horizontal=TextAlignment.Right,Vertical=VerticalAlignment.Top},true);
    }
    void EditMark(BoardMark mark,bool create) {
        if(mark.Kind=="Note") {EditNote(mark,create);return;}
        if(create) {
            if(gridLayout.Change(null,mark with {Text="Frame"})) {
                message.Text="";
                Select(null);
            }
            return;
        }
        var layout=gridLayout;
        var input=new TextBox{Style=null,Text=mark.Text,MaxLength=100,FontSize=12,
            Background=Brushes.Transparent,Foreground=Color("EEEEEE"),CaretBrush=Color("EEEEEE"),
            BorderThickness=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Center};
        var editor=Box(input,"232323",4);
        editor.BorderBrush=Color("E1DADA");
        editor.BorderThickness=new Thickness(1.5);
        editor.Padding=new Thickness(4,0,4,0);
        frameEditor=editor;
        editingFrame=mark;
        toolbarLayer.Children.Add(editor);
        void SizeTitle() {
            input.FlowDirection=System.Text.RegularExpressions.Regex.IsMatch(input.Text,@"^[\s\d\u2022]*[\u0600-\u06ff]")?
                FlowDirection.RightToLeft:FlowDirection.LeftToRight;
            var measure=Text(input.Text,12);
            measure.Measure(new Size(double.PositiveInfinity,24));
            editor.Width=Math.Min(Math.Max(32,measure.DesiredSize.Width+18),Math.Max(32,surface.ActualWidth-Canvas.GetLeft(editor)));
        }
        void Finish(bool save) {
            if(frameEditor!=editor) return;
            frameEditor=null;
            editingFrame=null;
            toolbarLayer.Children.Remove(editor);
            string name=input.Text.Trim();
            if(save && name.Length>0 && name!=mark.Text && layout.Marks.Contains(mark)) {
                var renamed=mark with {Text=name};
                if(layout.Change(mark,renamed) && selectedMark==mark) selectedMark=renamed;
            }
            if(gridLayout==layout) RenderBoard();
        }
        input.TextChanged+=(_,_)=>SizeTitle();
        input.PreviewKeyDown+=(_,e)=>{
            if(e.Key is Key.Enter or Key.Escape) {
                e.Handled=true;
                Finish(e.Key==Key.Enter);
                surface.Focus();
            }
        };
        input.LostKeyboardFocus+=(_,_)=>Finish(true);
        SelectMark(mark);
        SizeTitle();
        input.Focus();
        input.SelectAll();
    }
    Border frameEditor;
    BoardMark editingFrame;
    public bool TypingFrame=>frameEditor?.IsKeyboardFocusWithin==true;

    void MarkMenu(FrameworkElement element,BoardMark mark) {
        var menu=new AppMenu();
        menu.AddCommand("Remove "+mark.Kind.ToLowerInvariant(),"\uE74D",
            ()=>{gridLayout.Change(mark,null);Select(null);});
        if(mark.Kind=="Arrow") element.MouseLeftButtonDown+=(_,e)=>{
            if(Keyboard.IsKeyDown(Key.Space)) return;
            e.Handled=true;
            if((Keyboard.Modifiers & ModifierKeys.Control)!=0) ToggleMark(mark);
            else if(MultipleBoardItems && IsMarkSelected(mark)) BeginTransform(null,mark,e.GetPosition(surface),0,0);
            else SelectMark(mark);
        };

        element.ContextMenu=menu;
    }
    readonly List<Rect> labels=new();
    void DrawMark(BoardMark mark) {
        bool note=mark.Kind=="Note", frame=mark.Kind=="Frame";
        var start=World(mark.Start);
        var area=new Rect(start,new Size(mark.Width*GridStep,mark.Height*GridStep));
        if(!area.IntersectsWith(new Rect(surface.RenderSize))) return;
        if(note && DetailLevel<2) {
            var preview=new NoteLines(mark,Zoom,mark==foundNote || IsMarkSelected(mark));
            preview.Cursor=Cursors.SizeAll;
            preview.ToolTip=mark.Text;
            AddMarkVisual(preview,mark,area);
            return;
        }
        var text=Text(mark.Text,note?NoteFontSize(mark):frame?12:14,note?NoteInk(mark):"DDF5FF");
        text.VerticalAlignment=note?mark.Vertical:VerticalAlignment.Top;
        text.TextWrapping=note?TextWrapping.Wrap:TextWrapping.NoWrap;
        if(rightToLeftNote.IsMatch(mark.Text)) text.FlowDirection=FlowDirection.RightToLeft;
        if(note && mark.Formatting.Length>0) NoteBox.Fill(text.Inlines,mark);
        if(note) text.TextAlignment=PhysicalAlignment(mark.Horizontal,text.FlowDirection);
        var handle=Box(text,note?"FFE18A":"255574",5);
        FrameworkElement visual=handle;
        if(note) {
            ApplyNoteStyle(handle,mark,false);
            PositionNoteContent(handle,mark);
            var host=new Canvas{Background=Brushes.Transparent};
            host.Children.Add(handle);
            visual=host;
            if(mark==foundNote || IsMarkSelected(mark)) {
                var outline=new Border{BorderBrush=Color("69DAFF"),BorderThickness=new Thickness(4),
                    CornerRadius=handle.CornerRadius,Width=area.Width,Height=area.Height,IsHitTestVisible=false};
                host.Children.Add(outline);
            }
            bool held=MovingNote && (mark==selectedMark || (MovingGroup && groupAreas.Contains(mark.End))) && validPreview;
            if(mark.Style==NoteStyle.Solid) {
                var shadow=new Border {
                    Background=Color("546F89"),Opacity=.14,IsHitTestVisible=false,
                    CornerRadius=handle.CornerRadius,
                    Effect=new System.Windows.Media.Effects.BlurEffect{Radius=GridStep*.22}
                };
                var bounds=area;
                bounds.Offset(0,GridStep*.34);
                if(held) shadow.RenderTransform=noteLift;
                else if(!MovingNote && mark==animatedNote) shadow.RenderTransform=noteLift;
                Bounds(shadow,bounds);
                overlays.Children.Add(shadow);
            }
        }
        visual.Cursor=Cursors.SizeAll;
        if(!note) handle.Padding=new Thickness(8,5,8,5);
        visual.ToolTip=mark.Text+"\nDrag to move · Double-click to edit · Right-click to remove";
        if(!note) {
            Brush accent=frame?FrameShade(mark,0x68):Color(mark.FrameColor);
            if(frame) {
                handle.Background=FrameShade(mark,0x30);
                handle.BorderBrush=accent;
                handle.BorderThickness=new Thickness(1);
                handle.CornerRadius=new CornerRadius(4);
                handle.Padding=new Thickness(5,0,5,0);
                text.VerticalAlignment=VerticalAlignment.Center;
                text.Foreground=Color("EEEEEE");
                text.FontWeight=FontWeights.SemiBold;
            } else if(mark.FrameTint!=0) {
                handle.Background=accent;
                var c=((SolidColorBrush)handle.Background).Color;
                text.Foreground=Color(299*c.R+587*c.G+114*c.B>140000?"171717":"FFFFFF");
            }
            var shade=Box(null,"195EBDFD",6);
            if(frame) {shade.Background=NoteFill(mark);shade.CornerRadius=new CornerRadius(0);}
            Bounds(shade,area);
            frameLayer.Children.Add(shade);
            var outline=new Border{BorderBrush=IsMarkSelected(mark) && mark.FrameTint==0?Color("A1E0FF"):accent,BorderThickness=new Thickness(IsMarkSelected(mark)?2.5:mark.Kind=="Frame" && mark.Style==NoteStyle.Solid?0:1.5),
                CornerRadius=new CornerRadius(6),IsHitTestVisible=false};
            if(frame) {
                outline.CornerRadius=new CornerRadius(0);
                outline.BorderBrush=IsMarkSelected(mark)?Color("A1E0FF","005F99"):accent;
                outline.BorderThickness=new Thickness(IsMarkSelected(mark)?2.5:mark.Style==NoteStyle.Solid?0:1);
            }
            Bounds(outline,area);
            overlays.Children.Add(outline);
            if(mark.Kind=="Frame" && tool=="") {
                // A transparent stroke leaves the frame interior available to its contents.
                var frameArea=area;
                double band=FrameBand(frameArea);
                var edge=new Rectangle{Stroke=Brushes.Transparent,StrokeThickness=2*band};
                var hit=frameArea;
                hit.Inflate(band,band);
                Bounds(edge,hit);
                edge.Cursor=Cursors.SizeAll;
                void UpdateCursor(MouseEventArgs e) {
                    var (dx,dy)=FrameEdgeDirection(frameArea,e.GetPosition(surface));
                    edge.Cursor=dx==0 && dy==0?Cursors.SizeAll:EdgeCursor(dx,dy);
                }
                edge.MouseEnter+=(_,e)=>UpdateCursor(e);
                edge.MouseMove+=(_,e)=>UpdateCursor(e);
                if(!IsMarkSelected(mark)) {
                    var restingThickness=outline.BorderThickness;
                    edge.MouseEnter+=(_,_)=>{
                        outline.BorderBrush=Color("78A8C6","5683A1");
                        outline.BorderThickness=new Thickness(1.5);
                    };
                    edge.MouseLeave+=(_,_)=>{
                        outline.BorderBrush=accent;
                        outline.BorderThickness=restingThickness;
                    };
                }
                edge.MouseLeftButtonDown+=(_,e)=>{
                    if(Keyboard.IsKeyDown(Key.Space)) return;
                    if((Keyboard.Modifiers & ModifierKeys.Control)!=0) {
                        e.Handled=true;
                        ToggleMark(mark);
                    } else {
                        e.Handled=true;
                        BeginFrameEdgeDrag(mark,frameArea,e.GetPosition(surface));
                    }
                };
                Panel.SetZIndex(edge,-1);
                overlays.Children.Add(edge);
            }
            double height=frame?24:29;
            text.Measure(new Size(double.PositiveInfinity,height));
            double labelW=Math.Min(surface.ActualWidth,text.DesiredSize.Width+(frame?13:18));
            double anchor=Math.Max(0,Math.Min(surface.ActualWidth-labelW,area.X));
            var title=new Rect(anchor,Math.Max(0,area.Y-height-(frame?3:0)),labelW,height);
            if(Zoom<1) {
                var home=title;
                for(int attempt=0;attempt<=labels.Count;attempt++) {
                    var hit=labels.FirstOrDefault(r=>r.IntersectsWith(title));
                    if(hit.Width==0) break;
                    title.X=hit.Right+3;
                    if(title.Right>surface.ActualWidth) {
                        title.X=anchor;
                        title.Y=title.Y>height+4 ? title.Y-height-4 : hit.Bottom+4;
                    }
                }
                if(home!=title) overlays.Children.Add(new Line{X1=area.X+area.Width/2,Y1=area.Top,
                    X2=title.X+title.Width/2,Y2=title.Bottom,Stroke=accent,IsHitTestVisible=false});
                var reserved=title;
                reserved.Inflate(2,1);
                labels.Add(reserved);
            }
            if(mark==editingFrame) {
                Canvas.SetLeft(frameEditor,title.Left);
                Canvas.SetTop(frameEditor,title.Top);
                frameEditor.Height=height;
                return;
            }
            area=title;
        }
        handle.ClipToBounds=true;
        AddMarkVisual(visual,mark,area);
    }

    void AddMarkVisual(FrameworkElement visual,BoardMark mark,Rect area) {
        bool note=mark.Kind=="Note",frame=mark.Kind=="Frame";
        Bounds(visual,area);
        overlays.Children.Add(visual);
        MarkMenu(visual,mark);
        if(note) WireEdges(visual,null,mark);
        visual.MouseLeftButtonDown+=(_,e)=>{
            e.Handled=true;
            if(frame && tool=="" && !IsMarkSelected(mark) && e.ClickCount!=2) return;
            if((Keyboard.Modifiers & ModifierKeys.Control)!=0 && tool=="") {ToggleMark(mark);return;}
            if(tool=="Arrow") {ArrowClick(mark.End,null,mark);return;}
            if(e.ClickCount==2) {EditMark(mark,false);return;}
            BeginTransform(null,mark,e.GetPosition(surface),0,0);
        };
    }

    void RenderExtras() {
        if(!surface.Children.Contains(frameLayer)) surface.Children.Add(frameLayer);
        // Share the tile canvas so selected files can rise above annotations.
        if(!surface.Children.Contains(overlays)) {
            Panel.SetZIndex(overlays,int.MaxValue-2);
            surface.Children.Add(overlays);
        }
        overlays.Width=surface.ActualWidth;
        overlays.Height=surface.ActualHeight;
        frameLayer.Children.Clear();
        overlays.Children.Clear();
        labels.Clear();
        if(noteInput!=null) PositionNoteEditor();
        if(frameStart!=null) overlays.Children.Add(draft);
        linkTargets.Clear();
        foreach(var area in gridLayout.Marks) if(area.Width>0) linkTargets[area.End]=area;
        renderingLinks=true;
        foreach(var mark in gridLayout.Marks) {
            if(mark==editingOriginal || mark==reconnecting) continue;
            int first=overlays.Children.Count;
            if(mark.Kind is "Frame" or "Group" or "Note") DrawMark(mark);
            else if(mark.Kind=="Arrow") DrawLink(mark);
            if(IsMarkSelected(mark)) {
                for(int i=first;i<overlays.Children.Count;i++)
                    Panel.SetZIndex(overlays.Children[i],1);
            }
        }
        renderingLinks=false;
        linkTargets.Clear();
        Guides();
        if(drop>=0) {
            var tip=Box(Text("Move to "+items[drop].Name,13,"C2FFDB").Space(10,6,10,6),"194332",5);
            tip.IsHitTestVisible=false;
            tip.MaxWidth=240;
            var p=World(gridLayout[items[drop].Path]);
            Canvas.SetLeft(tip,Math.Max(0,Math.Min(p.X,surface.ActualWidth-240)));
            Canvas.SetTop(tip,Math.Max(0,p.Y-32));
            overlays.Children.Add(tip);
        }
        if(arrowSource!=null) overlays.Children.Add(arrowPreview);
        DrawMap();
    }

    void CenterMap(Point p) {
        if(mapScale<=0) return;
        fitBoard=false;
        x=surface.ActualWidth/2-(p.X-mapOrigin.X)*GridStep/mapScale;
        y=surface.ActualHeight/2-(p.Y-mapOrigin.Y)*GridStep/mapScale;
        RenderBoard();
    }
    void DrawMap() {
        if(surface.ActualWidth<=0 || surface.ActualHeight<=0) return;
        boardTools.Visibility=map.Visibility=Visibility.Visible;
        map.Margin=new Thickness(0,0,0,surface.ActualWidth<540?60:0);
        mapZoom.Text=Math.Round(Zoom*100)+"%";
        if(mapImage.Visibility==Visibility.Collapsed) return;
        var view=new Rect(-x/GridStep,-y/GridStep,surface.ActualWidth/GridStep,surface.ActualHeight/GridStep);
        var bounds=view;
        Rect Area(Cell c,int w,int h)=>new(c.X,c.Y,w,h);
        Rect Item(Entry f)=>gridLayout.CardBounds(f.Path);
        if(mappedItems!=items || mappedRevision!=gridLayout.Revision || mapContent==null) {
            mappedItems=items;
            mappedRevision=gridLayout.Revision;
            contentBounds=Rect.Empty;
            mapContent=new DrawingGroup();
            var shapes=new StreamGeometry{FillRule=FillRule.Nonzero};
            using(var dc=shapes.Open()) {
                foreach(var f in items) {
                    var rect=Item(f);
                    contentBounds.Union(rect);
                    dc.BeginFigure(rect.TopLeft,true,true);
                    dc.LineTo(rect.TopRight,false,false);
                    dc.LineTo(rect.BottomRight,false,false);
                    dc.LineTo(rect.BottomLeft,false,false);
                }
            }
            shapes.Freeze();
            using(var dc=mapContent.Open()) dc.DrawGeometry(Color("A2C4FF").CloneCurrentValue(),null,shapes);
            mapContent.Freeze();
            foreach(var m in gridLayout.Marks) if(m.Width>0) contentBounds.Union(Area(m.Start,m.Width,m.Height));
        }
        bounds.Union(contentBounds);
        if(moving>=0) bounds.Union(Area(target,1,1));
        mapScale=Math.Min((MapWidth-12)/bounds.Width,(MapHeight-12)/bounds.Height);
        mapOrigin=new Point(MapWidth/2-(bounds.X+bounds.Width/2)*mapScale,MapHeight/2-(bounds.Y+bounds.Height/2)*mapScale);
        Rect Fit(Rect r)=>new(mapOrigin.X+r.X*mapScale,mapOrigin.Y+r.Y*mapScale,Math.Max(1,r.Width*mapScale),Math.Max(1,r.Height*mapScale));
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open()) {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,MapWidth,MapHeight));
            dc.PushTransform(new MatrixTransform(mapScale,0,0,mapScale,mapOrigin.X,mapOrigin.Y));
            dc.DrawDrawing(mapContent);
            dc.Pop();
            if(Selected!=null) {
                var r=Item(Selected);
                if(moving>=0) r.Location=new Point(target.X,target.Y);
                dc.DrawRectangle(Color("709FF0"),null,Fit(r));
            }
            foreach(var m in gridLayout.Marks) if(m.Width>0)
                dc.DrawRectangle(m.Kind=="Note"?Color("A2C4FF"):null,new Pen(Color("91B7FA"),1),Fit(Area(m.Start,m.Width,m.Height)));
            if(!view.Contains(contentBounds) && !contentBounds.IsEmpty)
                dc.DrawRectangle(null,new Pen(Color("AABBD4"),1),Fit(view));
        }
        mapImage.Source=new DrawingImage((DrawingGroup)drawing.GetCurrentValueAsFrozen());
    }
}
