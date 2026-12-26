using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

enum Mode { ExtraLarge, Large, Medium, Small, List, Details, Tiles, Content, Board, Masonry }

sealed partial class FileView : DockPanel
{
    const double ItemGap=8;
    readonly Canvas surface = new(){ClipToBounds=true,Focusable=true};
    readonly ScrollBar scroll = new(){Minimum=0,SmallChange=40};
    readonly Grid header = new(){ Height=33 };
    readonly TextBlock message=Text("",SystemFonts.IconFontSize,"CCCCCC");
    readonly Dictionary<int,Border> visible = new();
    const double CutOpacity=.42;
    HashSet<string> cutPaths=new(StringComparer.OrdinalIgnoreCase);
    internal NameQuery HighlightNames;
    public Action<string> Open;
    public Action<string> OpenInTab;
    public Action<int> Sort;
    public Action<Mode> ViewChanged;
    public Action Changed;
    public Mode Mode { get; private set; }
    public double Zoom { get; private set; } = 1;
    readonly HashSet<string> selectedAreas=new();
    readonly HashSet<BoardMark> selectedLinks=new();
    readonly HashSet<Entry> groupSelection=new();
    Entry singleSelection,selectionAnchor;
    public Entry Selected {
        get=>singleSelection;
        private set {cutAllowed=null;deleteAllowed=null;selectedAreas.Clear();selectedLinks.Clear();groupSelection.Clear();singleSelection=value;selectionAnchor=value;}
    }
    public int SelectionCount=>Selected!=null?1:groupSelection.Count;
    bool IsSelected(Entry file)=>Selected==file || groupSelection.Contains(file);
    Point? selectionStart;
    readonly DispatcherTimer selectionScroll=new(){Interval=TimeSpan.FromMilliseconds(25)};
    readonly Border selectionBox=new() {
        Background=Color("40268BFF"),BorderBrush=Color("459FFF"),BorderThickness=new Thickness(1),
        HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
        Visibility=Visibility.Collapsed,IsHitTestVisible=false
    };
    public int Count => items.Length;
    Entry[] items=Array.Empty<Entry>();
    double x,y,cellWidth,cellHeight,iconSize;
    int columns=1;
    bool home;
    int driveStart;
    TextBlock pinHeading,driveHeading;
    bool HomeTiles => home && Mode==Mode.Tiles;
    int Slot(int i) => HomeTiles && i>=driveStart ? i+(columns-driveStart%columns)%columns : i;
    double ItemTop(int i) => Slot(i)/columns*cellHeight+(HomeTiles ? (driveStart>0?34:0)+(i>=driveStart?34:0) : 0);
    static readonly Mode[] wheelViews={Mode.Content,Mode.Tiles,Mode.Details,Mode.List,
        Mode.Small,Mode.Medium,Mode.Large,Mode.ExtraLarge};
    int wheelRemainder;
    bool board => Mode==Mode.Board;
    bool fitBoard;
    Point? drag;
    MouseButton panButton;
    Point origin;
    int sortColumn;
    bool descending;
    public static readonly string[] Fields={"Name","Date modified","Type","Size"};
    public FileView() {
        Background=Color("191919");
        Put(this,header,Dock.Top);
        Put(this,scroll,Dock.Right);
        var host=new Grid();
        host.Children.Add(surface);
        surface.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(IsRenameInput(e.OriginalSource)) return;
            if(board && gridLayout!=null && tool=="Note" && !Keyboard.IsKeyDown(Key.Space)) {
                surface.Focus();
                StartFrame(e.GetPosition(surface));
                e.Handled=true;
            }
        };
        host.Children.Add(new StackPanel {
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(0,0,14,14),Children={Playback.View,map}
        });
        host.Children.Add(boardTools);
        host.Children.Add(toolbarLayer);
        host.Children.Add(selectionBox);
        GiveFeedback+=(_,_)=>{if(DraggingOut) PositionDragPreview();};
        BuildCardBar();
        InitBoardTools();
        InitNavigation();
        message.HorizontalAlignment=HorizontalAlignment.Center;
        message.VerticalAlignment=VerticalAlignment.Top;
        message.IsHitTestVisible=false;
        host.Children.Add(message.Space(10,20,10));
        Children.Add(host);
        surface.SizeChanged+=(_,_)=>{
            CancelGesture();
            Layout(reuse:!board && Mode!=Mode.Masonry && !HomeTiles);
        };
        scroll.ValueChanged+=(_,_)=>{if(!board){ y=-scroll.Value; Render(); }};
        PreviewMouseWheel+=(_,e)=>{
            if(Keyboard.Modifiers==ModifierKeys.Control && ScrollView(e.Delta)) e.Handled=true;
            else wheelRemainder=0;
        };
        surface.PreviewMouseWheel+=(_,e)=>{
            if(surface.IsMouseCaptured) {e.Handled=true;return;}
            if(board) {
                var p=e.GetPosition(surface);
                ZoomAt(e.Delta>0?1.12:1/1.12,p);
            }
            else scroll.Value -= e.Delta;
            e.Handled=true;
        };
        PreviewMouseDown+=(_,_)=>HideFolderPreview();
        PreviewMouseMove+=(_,e)=>{
            if(previewTile!=null && !new Rect(previewTile.RenderSize).Contains(e.GetPosition(previewTile)))
                HideFolderPreview();
        };
        MouseLeave+=(_,_)=>HideFolderPreview();
        Unloaded+=(_,_)=>{
            HideFolderPreview();
            if(selectionStart!=null) CancelGesture();
        };
        selectionScroll.Tick+=(_,_)=>ScrollSelection();
        Point? rightStart=null;
        surface.PreviewMouseRightButtonDown+=(_,e)=>{
            rightStart=board && !surface.IsMouseCaptured && !IsRenameInput(e.OriginalSource) ? e.GetPosition(surface) : null;
        };
        surface.PreviewMouseMove+=(_,e)=>{
            if(rightStart is not Point start) return;
            if(e.RightButton!=MouseButtonState.Pressed || !board || surface.IsMouseCaptured) {
                rightStart=null;
                return;
            }
            var delta=e.GetPosition(surface)-start;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
               Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            rightStart=null;
            StartPan(MouseButton.Right,start);
        };
        surface.PreviewMouseRightButtonUp+=(_,e)=>{
            rightStart=null;
            if(drag==null || panButton!=MouseButton.Right) return;
            e.Handled=true;
            CancelGesture();
        };
        void StartPan(MouseButton button,Point start) {
            if(!surface.CaptureMouse()) return;
            panButton=button;
            drag=start;
            origin=new(x,y);
            surface.Cursor=Cursors.SizeAll;
        }
        surface.MouseDown+=(_,e)=>{
            if(surface.IsMouseCaptured || IsRenameInput(e.OriginalSource)) return;
            surface.Focus();
            if(board && gridLayout!=null && e.ChangedButton==MouseButton.Left && !Keyboard.IsKeyDown(Key.Space)) {
                if(tool is "Frame" or "Note") {StartFrame(e.GetPosition(surface));return;}
                if(e.ClickCount==2) {NewNote(e.GetPosition(surface));return;}
                SetTool("");
                if(BeginAreaMoveAt(e.GetPosition(surface))) return;
            }
            if(e.ChangedButton==MouseButton.Left && !(board && Keyboard.IsKeyDown(Key.Space))) {
                Select(null);
                if(surface.CaptureMouse()) {
                    var start=e.GetPosition(surface);
                    if(!board) start.Y-=y;
                    selectionStart=start;
                }
                e.Handled=true;
            }
            else if(board && (e.ChangedButton==MouseButton.Middle || e.ChangedButton==MouseButton.Left)) {
                StartPan(e.ChangedButton,e.GetPosition(surface));
                e.Handled=true;
            }
        };
        surface.MouseMove+=(_,e)=>{
            if((moveSource!=null || moving>=0) && e.LeftButton==MouseButtonState.Pressed &&
                StartExternalDrag(e.GetPosition(surface))) return;
            if(moveSource!=null) PreviewFiles(e.GetPosition(surface));
            else if(selectionStart!=null) {
                var pointer=e.GetPosition(surface);
                UpdateBox(pointer);
                if(SelectionScrollStep(pointer)!=0) selectionScroll.Start();
                else selectionScroll.Stop();
            }
            else if(arrowSource!=null) PreviewArrow(e.GetPosition(surface));
            else if(transforming) PreviewTransform(e.GetPosition(surface));
            else if(frameStart!=null) DrawFrame(e.GetPosition(surface));
            else if(moving>=0) PreviewMove(e.GetPosition(surface));
            else if(drag is Point start) {
                var delta=e.GetPosition(surface)-start;
                fitBoard=false;
                x=origin.X+delta.X;
                y=origin.Y+delta.Y;
                Render();
            }
            if(dragged && (moveSource!=null || moving>=0)) ShowDragPreview();
        };
        surface.LostMouseCapture+=(_,_)=>ClearGesture();
        surface.MouseUp+=(_,e)=>{
            if(moveSource!=null && e.ChangedButton==MouseButton.Left) FinishFiles(e.GetPosition(surface));
            else if(selectionStart!=null && e.ChangedButton==MouseButton.Left) {
                UpdateBox(e.GetPosition(surface));
                CancelGesture();
            }
            else if(arrowSource!=null && e.ChangedButton==MouseButton.Left) FinishArrow(e.GetPosition(surface));
            else if(transforming && e.ChangedButton==MouseButton.Left) {
                PreviewTransform(e.GetPosition(surface));
                if(!dragged && lastOffset==default && Selected!=null && visible.TryGetValue(indices[Selected.Path],out var edgeTile)) {
                    var local=e.GetPosition(edgeTile);
                    if(new Rect(edgeTile.RenderSize).Contains(local)) MediaCard.ClickVideo(edgeTile,local.X);
                }
                EndTransform(!MovingGroup || new Rect(surface.RenderSize).Contains(e.GetPosition(surface)));
                surface.ReleaseMouseCapture();
            }
            else if(frameStart!=null && e.ChangedButton==MouseButton.Left) FinishFrame(e.GetPosition(surface));
            else if(moving>=0 && e.ChangedButton==MouseButton.Left) {
                var p=e.GetPosition(surface);
                if(new Rect(surface.RenderSize).Contains(p)) {
                    PreviewMove(p);
                    if(!dragged && target==gridLayout[items[moving].Path] && visible.TryGetValue(moving,out var tile))
                        MediaCard.ClickVideo(tile,e.GetPosition(tile).X);
                    CommitMove();
                }
                CancelGesture();
            } else if(drag!=null && e.ChangedButton==panButton) {
                CancelGesture();
            }
        };
        surface.TextInput+=JumpByName;
        GotKeyboardFocus+=(_,e)=>{if(e.NewFocus==this) surface.Focus();};
        surface.KeyDown+=(_,e)=>{
            if(Renaming) return;
            HideFolderPreview();
            if(surface.IsMouseCaptured) {
                if(e.Key==Key.Escape) {
                    if(selectionStart!=null) Select(null);
                    CancelGesture();
                }
                e.Handled=true;
                return;
            }
            int index=Array.IndexOf(items,Selected);
            if(Keyboard.Modifiers==ModifierKeys.Control && (e.Key is Key.C or Key.X) && SelectionCount>0)
                CopySelection(e.Key==Key.X);
            else if(e.Key==Key.Enter && Selected!=null) OpenEntry(Selected);
            else if(e.Key==Key.Escape) {SetTool("");Select(null);}
            else if(board && (e.Key==Key.D0 || e.Key==Key.NumPad0)) Reset();
            else if(Mode==Mode.Masonry && items.Length>0) {
                e.Handled=NavigateMasonry(index,e.Key);
                return;
            }
            else if(items.Length>0) {
                int next=e.Key switch {
                    Key.Left=>index-1,Key.Right=>index+1,Key.Up=>index-columns,Key.Down=>index+columns,
                    Key.Home=>0,Key.End=>items.Length-1,
                    Key.PageDown=>index+columns*(int)(surface.ActualHeight/cellHeight),
                    Key.PageUp=>index-columns*(int)(surface.ActualHeight/cellHeight),_=>int.MinValue};
                if(next==int.MinValue) return;
                next=Math.Max(0,Math.Min(items.Length-1,next));
                if(board) {
                    next=BoardNeighbor(index,e.Key,next);
                    Select(items[next]);
                    Reveal(items[next]);
                    e.Handled=true;
                    return;
                }
                Select(items[next]);
                double top=y+ItemTop(next);
                y-=Math.Min(0,top)+Math.Max(0,top+cellHeight-surface.ActualHeight);
                scroll.Value=-y;
            }
            e.Handled=true;
        };
    }

    bool ScrollView(int delta) {
        int index=Array.IndexOf(wheelViews,Mode);
        if(index<0) return false;
        if(surface.IsMouseCaptured) return true;

        wheelRemainder+=delta;
        int steps=wheelRemainder/Mouse.MouseWheelDeltaForOneLine;
        wheelRemainder%=Mouse.MouseWheelDeltaForOneLine;
        int next=Math.Max(0,Math.Min(wheelViews.Length-1,index+steps));
        if(next==index) return true;

        int first=cellHeight>0 ? (int)(scroll.Value/cellHeight)*columns : 0;
        Mode=wheelViews[next];
        header.Visibility=Mode==Mode.Details ? Visibility.Visible : Visibility.Collapsed;
        Layout();
        scroll.Value=first/columns*cellHeight;
        ViewChanged?.Invoke(Mode);
        return true;
    }

    internal void OpenEntry(Entry file) {
        if(file.InBin) {BinAction("properties");return;}
        if(file.Folder) {
            Open(file.Path);
            return;
        }
        var start=new ProcessStartInfo(file.Path){UseShellExecute=true};
        if(Files.Same(Path.GetExtension(file.Path),".exe"))
            start.WorkingDirectory=Path.GetDirectoryName(file.Path);
        try {
            using var process=Process.Start(start);
        } catch(Win32Exception ex) {
            MessageBox.Show(Window.GetWindow(this),ex.Message,"Rasmo Explorer",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    public void Show(Entry[] files,Mode mode,int sort,bool desc,string emptyMessage,bool preserve,BoardLayout layout,bool isHome=false) {
        EndRename();
        StopMeasurements();
        typed="";typedAt=default;
        home=isHome;
        driveStart=home ? files.TakeWhile(f=>Files.Pins.Contains(f)).Count() : files.Length;
        HideFolderPreview();
        FinishHistory();
        CancelGesture();
        selectedMark=null;
        handles.Children.Clear();
        SetTool("");
        overlays.Children.Clear();
        boardTools.Visibility=map.Visibility=Visibility.Collapsed;
        mapContent=null;
        mappedItems=null;
        surface.Children.Clear();
        visible.Clear();
        wheelRemainder=0;
        UpdateMasonryRatios(files,preserve && Mode==Mode.Masonry && mode==Mode.Masonry);
        Mode=mode;
        items=files;
        masonryCells=Array.Empty<Rect>();
        gridLayout=layout;
        indices.Clear();
        if(board) for(int i=0;i<items.Length;i++) indices[items[i].Path]=i;
        sortColumn=sort;
        descending=desc;
        var previousAnchor=selectionAnchor;
        SetSelection(preserve && SelectionCount>0 ? files.Where(IsSelected).ToArray() : Array.Empty<Entry>());
        if(preserve && previousAnchor!=null && Array.IndexOf(files,previousAnchor)>=0)
            selectionAnchor=previousAnchor;
        message.Text=items.Length==0 && !(board && gridLayout!=null && layout.Marks.Count>0) ? emptyMessage : "";
        header.Visibility=Mode==Mode.Details ? Visibility.Visible : Visibility.Collapsed;
        scroll.Visibility=board?Visibility.Collapsed:Visibility.Visible;
        surface.Background=board ? ((DrawingBrush)FindResource("BoardGrid")).Clone() : Brushes.Transparent;
        Reset();
        StartHistory();
        if(board && layout!=null) MeasureCards(layout,files);

    }
    internal void StopMeasurements() {
        measureRequest?.Cancel();
        measureRequest?.Dispose();
        measureRequest=null;
        measured.Clear();
        visibleBoardIndices.Clear();
    }
    public void Reset() {
        HideFolderPreview();
        StopMotion();
        CancelGesture();
        Zoom=1;
        fitBoard=board;
        x=board ? 26 : 8;
        y=board ? 24 : 0;
        scroll.Value=0;
        Layout();
        if(board && Zoom>=.25 && items.Length>0 && visible.Count==0) Reveal(items[0]);
        Changed?.Invoke();
    }
    public void Scale(double factor,Point? point=null) {
        if(!board) return;
        if(point==null) HideFolderPreview();
        var p=point??new Point(surface.ActualWidth/2,surface.ActualHeight/2);
        StopMotion();
        double next=Math.Max(Camera.MinZoom,Math.Min(Camera.MaxZoom,Zoom*factor));
        if(next==Zoom) return;
        fitBoard=false;
        x=p.X+(x-p.X)*next/Zoom;
        y=p.Y+(y-p.Y)*next/Zoom;
        Zoom=next;
        Layout();
        Changed?.Invoke();
    }

    void SetSelection(Entry[] matches) {
        Selected=matches.Length==1?matches[0]:null;
        if(matches.Length>1) {
            groupSelection.UnionWith(matches);
            selectionAnchor=matches[0];
        }
    }

    internal void SelectAllItems() {
        if(surface.IsMouseCaptured) return;
        surface.Focus();
        selectedMark=null;
        if(board && gridLayout!=null) SetBoardSelection(items,gridLayout.Marks.ToArray());
        else SetSelection(items);
        RefreshSelection();
    }

    void ExtendSelection(int index,ModifierKeys modifiers) {
        var clicked=items[index];
        if(board && modifiers==ModifierKeys.Control) {
            var files=new HashSet<Entry>(groupSelection);
            if(Selected!=null) files.Add(Selected);
            if(!files.Add(clicked)) files.Remove(clicked);
            SetBoardSelection(files.ToArray(),SelectedMarks().ToArray());
            RefreshSelection();
            return;
        }
        selectedMark=null;
        selectedAreas.Clear();
        selectedLinks.Clear();
        if((modifiers & ModifierKeys.Shift)!=0) {
            int anchor=Math.Max(0,Array.IndexOf(items,selectionAnchor));
            int first=Math.Min(anchor,index);
            int length=Math.Abs(index-anchor)+1;
            var range=items.Skip(first).Take(length);
            if((modifiers & ModifierKeys.Control)!=0)
                range=range.Union(items.Where(IsSelected));
            SetSelection(range.ToArray());
            selectionAnchor=items[anchor];
        } else {
            if(Selected!=null) {
                groupSelection.Add(Selected);
                singleSelection=null;
            }
            cutAllowed=null;deleteAllowed=null;
            if(!groupSelection.Add(clicked)) groupSelection.Remove(clicked);
            if(groupSelection.Count==1) Selected=groupSelection.First();
            selectionAnchor=clicked;
        }
        RefreshSelection();
    }

    double SelectionScrollStep(Point pointer) {
        if(board || scroll.Maximum<=0 || selectionBox.Visibility!=Visibility.Visible) return 0;
        double edge=Math.Min(16,surface.ActualHeight/2);
        if(pointer.Y<=edge && scroll.Value>0) return -24;
        if(pointer.Y>=surface.ActualHeight-edge && scroll.Value<scroll.Maximum) return 24;
        return 0;
    }

    void ScrollSelection() {
        if(selectionStart==null || !surface.IsMouseCaptured || Mouse.LeftButton!=MouseButtonState.Pressed) {
            selectionScroll.Stop();
            return;
        }
        var pointer=Mouse.GetPosition(surface);
        double step=SelectionScrollStep(pointer);
        if(step==0) {selectionScroll.Stop();return;}
        scroll.Value+=step;
        UpdateBox(pointer);
    }

    void UpdateBox(Point pointer) {
        var start=selectionStart.Value;
        var end=new Point(Math.Max(0,Math.Min(surface.ActualWidth,pointer.X)),
            Math.Max(0,Math.Min(surface.ActualHeight,pointer.Y)));
        if(!board) end.Y-=y;
        var box=new Rect(start,end);
        if(selectionBox.Visibility!=Visibility.Visible && box.Width<SystemParameters.MinimumHorizontalDragDistance &&
            box.Height<SystemParameters.MinimumVerticalDragDistance) return;
        var viewportBox=box;
        if(!board) viewportBox.Offset(0,y);
        viewportBox.Intersect(new Rect(surface.RenderSize));
        selectionBox.Margin=new Thickness(viewportBox.Left,viewportBox.Top,0,0);
        selectionBox.Width=viewportBox.Width;
        selectionBox.Height=viewportBox.Height;
        selectionBox.Visibility=Visibility.Visible;
        Entry[] matches;
        BoardMark[] marks=Array.Empty<BoardMark>();
        if(board && gridLayout!=null) {
            var area=new Rect((box.Left-x)/GridStep,(box.Top-y)/GridStep,box.Width/GridStep,box.Height/GridStep);
            marks=gridLayout.Marks.Where(m=>IntersectsMark(box,m)).ToArray();
            matches=gridLayout.Anchors((int)Math.Floor(area.Left)-CardStyle.Max,
                    (int)Math.Floor(area.Top)-gridLayout.MaxRows,(int)Math.Ceiling(area.Right),(int)Math.Ceiling(area.Bottom))
                .Select(gridLayout.At).Where(p=>indices.ContainsKey(p) && area.IntersectsWith(gridLayout.CardBounds(p)))
                .Select(p=>indices[p]).OrderBy(i=>i).Select(i=>items[i]).ToArray();
        } else if(board) {
            matches=visible.Where(pair=>{
                var tile=pair.Value;
                return box.IntersectsWith(new Rect(Canvas.GetLeft(tile),Canvas.GetTop(tile),tile.Width,tile.Height));
            }).Select(pair=>items[pair.Key]).ToArray();
        } else matches=ItemsInSelectionBox(box).ToArray();
        if(matches.Length==SelectionCount && matches.All(IsSelected) && new HashSet<BoardMark>(marks).SetEquals(SelectedMarks())) return;
        SetBoardSelection(matches,marks);
        RefreshSelection();
    }

    IEnumerable<Entry> ItemsInSelectionBox(Rect box) {
        if(Mode==Mode.Masonry) {
            for(int i=0;i<masonryCells.Length && masonryCells[i].Top<=box.Bottom;i++)
                if(box.IntersectsWith(masonryCells[i])) yield return items[i];
            yield break;
        }
        if(cellHeight<=0) yield break;
        int first=HomeTiles?0:Math.Max(0,(int)Math.Floor(box.Top/cellHeight))*columns;
        for(int i=first;i<items.Length;i++) {
            double top=ItemTop(i);
            if(top>box.Bottom) yield break;
            var bounds=new Rect(x+Slot(i)%columns*cellWidth,top,cellWidth-ItemGap,cellHeight-ItemGap);
            if(box.IntersectsWith(bounds)) yield return items[i];
        }
    }

    void Select(Entry entry) {
        selectedMark=null;
        Selected=entry;
        RefreshSelection();
    }
    void RefreshSelection() {
        foreach(var pair in visible)
            pair.Value.Background=BackgroundFor(items[pair.Key],pair.Value.IsMouseOver);
        if(board) RenderBoard();
        Changed?.Invoke();
    }
    Brush BackgroundFor(Entry f,bool hover) {
        if(board && gridLayout!=null) return Color(CardStyle.Colors[gridLayout.StyleOf(f.Path).Tint]);
        return Color(IsSelected(f) ? (hover?"315D83":"264D70") : hover?"303030":"00191919");
    }

    void Layout(bool reuse=false) {
        CloseNoteMenu();
        cardBar.Visibility=Visibility.Collapsed;
        if(Mode==Mode.Masonry) {LayoutMasonry();return;}
        double width=Math.Max(100,surface.ActualWidth-16);
        (cellWidth,cellHeight,iconSize)=Mode switch {
            Mode.ExtraLarge=>(252d,268d,214d),Mode.Large=>(120d,136d,84d),Mode.Medium=>(92d,100d,48d),
            Mode.Small=>(176d,28d,16d),Mode.List=>(228d,26d,16d),Mode.Tiles=>(280d,68d,48d),
            Mode.Content=>(width,66d,44d),Mode.Board=>(TileSize*Zoom,TileSize*Zoom,122*Zoom),
            _=>(width,30d,16d)
        };
        if(Compact && Mode is Mode.Details or Mode.List or Mode.Small) cellHeight-=6;
        if(HomeTiles) {
            columns=width>=448 ? 2 : 1;
            cellWidth=Math.Min(380,width/columns);
            cellHeight=74;
            iconSize=40;
        }
        else if(!board) columns=Math.Max(1,(int)(width/cellWidth));
        else if(fitBoard) {
            columns=BoardColumns;
            x=Math.Max(8,(surface.ActualWidth-columns*Spacing+Step)/2);
        }
        if(!board) {
            cellHeight+=ItemGap-2;
            if(reuse) {
                foreach(var tile in visible.Values) tile.Width=cellWidth-ItemGap;
            } else {
                surface.Children.Clear();
                visible.Clear();
            }
            scroll.ViewportSize=surface.ActualHeight;
            if(HomeTiles && driveStart>0) {
                pinHeading=Text("Pinned",14,"DFDFDF");
                surface.Children.Add(pinHeading);
            }
            if(HomeTiles && driveStart<items.Length) {
                driveHeading=Text("Devices and drives",14,"DFDFDF");
                surface.Children.Add(driveHeading);
            }
            double height=items.Length==0 ? 0 : ItemTop(items.Length-1)+cellHeight;
            scroll.Maximum=Math.Max(0,height-surface.ActualHeight);
            scroll.IsEnabled=scroll.Maximum>0;
            y=-scroll.Value;
        }
        if(Mode==Mode.Details && !reuse) MakeHeader();
        Render();
    }
    internal void RefreshDpi(){if(!board && Mode!=Mode.Masonry) Layout();else InvalidateMeasure();}
    void AddColumns(Grid grid) {
        foreach(double weight in Weights)
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(weight,GridUnitType.Star)});
    }
    void MakeHeader() {
        header.Children.Clear();
        header.ColumnDefinitions.Clear();
        header.Margin=new Thickness(8,0,20,0);
        AddColumns(header);
        for(int i=0;i<Weights.Length;i++) {
            int index=i;
            if(i==Fields.Length) {
                var location=Text(items[0].InBin?"Original location":"Folder path",SystemFonts.IconFontSize,"CCCCCC").Space(7);
                Grid.SetColumn(location,i);header.Children.Add(location);continue;
            }
            var label=Text(Fields[i],SystemFonts.IconFontSize,"CCCCCC");
            var b=Btn(Row(label,Glyph(sortColumn==i ? descending?"\uE70D":"\uE70E":"",10).Space(10)),()=>Sort(index));
            b.HorizontalContentAlignment=HorizontalAlignment.Left;
            Grid.SetColumn(b,i);
            header.Children.Add(b);
            var sep=Line(true).Space(0);
            sep.HorizontalAlignment=HorizontalAlignment.Right;
            Grid.SetColumn(sep,i);
            header.Children.Add(sep);
            if(i+1<Weights.Length) {
                var grip=new Thumb{Width=9,Opacity=0,Cursor=Cursors.SizeWE,HorizontalAlignment=HorizontalAlignment.Right};
                grip.DragDelta+=(_,e)=>ResizeColumns(index,e.HorizontalChange);
                Grid.SetColumn(grip,i);header.Children.Add(grip);
            }
        }
    }

    // Only keep the rows and columns intersecting the viewport.
    void Render() {
        if(cellWidth<=0 || surface.ActualWidth<=0) return;
        if(board) {RenderBoard();return;}
        if(Mode==Mode.Masonry) {RenderMasonry();return;}
        if(HomeTiles) {
            if(driveStart>0) {
                Canvas.SetLeft(pinHeading,x+7);
                Canvas.SetTop(pinHeading,y+7);
            }
            if(driveStart<items.Length) {
                Canvas.SetLeft(driveHeading,x+7);
                Canvas.SetTop(driveHeading,y+ItemTop(driveStart)-27);
            }
            for(int i=0;i<items.Length;i++) {
                if(!visible.TryGetValue(i,out var card)) {
                    visible.Add(i,card=MakeTile(i));
                    surface.Children.Add(card);
                }
                Canvas.SetLeft(card,x+Slot(i)%columns*cellWidth);
                Canvas.SetTop(card,y+ItemTop(i));
            }
            return;
        }
        int firstCol=Math.Max(0,(int)Math.Floor(-x/cellWidth));
        int endCol=Math.Min(columns,(int)Math.Ceiling((surface.ActualWidth-x)/cellWidth));
        int firstRow=Math.Max(0,(int)Math.Floor(-y/cellHeight));
        int rowCount=(items.Length+columns-1)/columns;
        int endRow=Math.Min(rowCount,(int)Math.Ceiling((surface.ActualHeight-y)/cellHeight));
        // A single clipped row on each side avoids rebuilding tiles for tiny scrolls.
        // Leave text-only views and wide grids alone.
        if(iconSize>=44 && columns<=10) {
            firstRow=Math.Max(0,firstRow-1);
            endRow=Math.Min(rowCount,endRow+1);
        }
        foreach(var i in visible.Keys.ToArray()) {
            if(i%columns>=firstCol && i%columns<endCol && i/columns>=firstRow && i/columns<endRow) continue;
            surface.Children.Remove(visible[i]);
            visible.Remove(i);
        }
        for(int r=firstRow;r<endRow;r++) for(int c=firstCol;c<endCol;c++) {
            int i=r*columns+c;
            if(i>=items.Length) break;
            if(!visible.TryGetValue(i,out var tile)) {
                tile=MakeTile(i);
                visible.Add(i,tile);
                surface.Children.Add(tile);
            }
            Canvas.SetLeft(tile,x+c*cellWidth);
            Canvas.SetTop(tile,y+r*cellHeight);
        }
    }
    internal void UpdateCutPaths(string[] paths) {
        paths??=Array.Empty<string>();
        if(cutPaths.SetEquals(paths)) return;
        cutPaths=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
        if(board) Render();
        else foreach(var pair in visible)
            pair.Value.Opacity=TileOpacity(items[pair.Key]);
    }

    bool IsCut(Entry file)=>!file.InBin && cutPaths.Contains(file.Path);
    double TileOpacity(Entry file)=>IsCut(file)?CutOpacity:file.Hidden?.65:1;

    Border MakeTile(int index) {
        var f=items[index];
        double side=board?gridLayout.StyleOf(f.Path).Size*Step:0;
        var tile=new FileTile {
            Width=board?side:cellWidth-ItemGap,Height=board?gridLayout.Rows(f.Path)*Step:cellHeight-ItemGap,
            Background=BackgroundFor(f,false),CornerRadius=new CornerRadius(board?3:4),
            ToolTip=f.Tip,ClipToBounds=true,Opacity=TileOpacity(f)
        };
        if(board) { tile.BorderBrush=Color("383838");tile.BorderThickness=new Thickness(.6); }
        if(f.Folder && !f.InBin) tile.PreviewMouseDown+=(_,e)=>{
            if(e.ChangedButton!=MouseButton.Middle || surface.IsMouseCaptured) return;
            e.Handled=true;
            OpenInTab?.Invoke(f.Path);
        };
        tile.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(IsRenameInput(e.OriginalSource)) return;
            var modifiers=Keyboard.Modifiers;
            if((modifiers & (ModifierKeys.Control|ModifierKeys.Shift))==0) return;
            if(board && (tool!="" || Keyboard.IsKeyDown(Key.Space))) return;
            e.Handled=true;
            surface.Focus();
            ExtendSelection(index,modifiers);
        };
        if(board) WireEdges(tile,f,null);
        tile.PreviewMouseRightButtonUp+=(_,e)=>{
            if(surface.IsMouseCaptured || IsRenameInput(e.OriginalSource)) return;
            e.Handled=true;
            surface.Focus();
            if(!IsSelected(f)) Select(f);
            var menu=ItemMenu(f);
            menu.PlacementTarget=surface;
            menu.IsOpen=true;
        };
        tile.MouseEnter+=(_,_)=>{if(board) tile.BorderBrush=Color(IsSelected(f)?"60CDFF":"888888"); else tile.Background=BackgroundFor(f,true);};
        tile.MouseLeave+=(_,_)=>{if(board) tile.BorderBrush=Color(IsSelected(f)?"60CDFF":"383838"); else tile.Background=BackgroundFor(f,false);};
        tile.MouseLeftButtonDown+=(_,e)=>{
            if(IsRenameInput(e.OriginalSource)) return;
            if(board && Keyboard.IsKeyDown(Key.Space)) return;
            e.Handled=true;
            surface.Focus();
            if(board && tool!="") {ToolClick(index,e.GetPosition(surface));return;}
            if(!IsSelected(f) || e.ClickCount==2) Select(f);
            if(e.ClickCount==2) OpenEntry(f);
            else if(board && MultipleBoardItems && SelectedMarks().Any())
                BeginTransform(f,null,e.GetPosition(surface),0,0);
            else if(board && SelectionCount==1) BeginMove(index,e.GetPosition(surface));
            else if(CanCutSelection && surface.CaptureMouse()) {
                moveSource=f;
                pressed=e.GetPosition(surface);
                dragged=false;
            }
        };
        if(Mode==Mode.Masonry) {BuildMasonryCard(index,tile);return tile;}
        bool thumbnail=board && DetailLevel==1;
        if(board && !f.Folder && MediaCard.Renders(f)) {
            var layout=gridLayout;
            var host=Icon(f,side,true,true);
            host.Height=tile.Height;
            host.ClipToBounds=true;
            MediaCard.Attach(host,f,tile,Playback,ratio=>PreviewRatio(layout,f,ratio));
            if(thumbnail && tile.Tag is not MediaCard.VideoControls) tile.Child=host;
            else tile.Child=new StackPanel{Children={host}};
            return tile;
        }
        var icon=Icon(f,board?side-(thumbnail?22:58):iconSize,board||iconSize>=44);
        if(thumbnail) {tile.Child=icon;return tile;}
        var name=Text(f.Name,board?15:SystemFonts.IconFontSize);
        if(!board) HighlightNames?.Highlight(name,f.Name);
        name.ToolTip=f.Name;
        name.FlowDirection=f.Name.FirstOrDefault(char.IsLetter) is >= '\u0590' and <= '\u08ff' ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if(board || Mode<=Mode.Medium) {
            var stack=new StackPanel();
            stack.Children.Add(icon.Space(0,board?16:4));
            name.TextAlignment=TextAlignment.Center;
            if(!board) { name.TextWrapping=TextWrapping.Wrap;name.MaxHeight=36; }
            stack.Children.Add(tile.NameSlot(name,name).Space(5,board?8:3,5));
            tile.Child=stack;
        } else if(Mode==Mode.Details) {
            var grid=new Grid();
            AddColumns(grid);
            var first=new DockPanel();
            Put(first,icon.Space(7,0,8));
            string suffix=!f.Folder && Files.Extensions && HighlightNames==null?Path.GetExtension(f.Name):"";
            if(suffix.Length>0 && suffix.Length<=12 && f.Name.Length>suffix.Length) {
                name.Text=f.Name.Substring(0,f.Name.Length-suffix.Length);
                var parts=new Grid();
                parts.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                parts.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                var extension=Text(suffix,SystemFonts.IconFontSize);
                Grid.SetColumn(extension,1);
                parts.Children.Add(name);parts.Children.Add(extension);
                parts.SizeChanged+=(_,_)=>name.MaxWidth=Math.Max(0,parts.ActualWidth-extension.ActualWidth);
                parts.ClipToBounds=true;
                first.Children.Add(tile.NameSlot(parts,name).Space(0,0,8));
            } else first.Children.Add(tile.NameSlot(name,name).Space(0,0,8));
            grid.Children.Add(first);
            string[] fields={f.DateText,f.Type,f.SizeText};
            for(int j=0;j<3;j++) {
                var label=Text(fields[j],SystemFonts.IconFontSize,"CFCFCF").Space(7,0,8);
                if(j==2) label.TextAlignment=TextAlignment.Right;
                Grid.SetColumn(label,j+1);
                grid.Children.Add(label);
            }
            if(BinColumns) {
                var path=Text(f.OriginalFolder??"",SystemFonts.IconFontSize,"CFCFCF").Space(7,0,8);
                path.ToolTip=f.OriginalFolder;
                Grid.SetColumn(path,4);grid.Children.Add(path);
            }
            tile.Child=grid;
        } else {
            var line=new DockPanel();
            if(HomeTiles && index<driveStart) Put(line,Glyph("\uE735",14,"FFD166").Space(4,0,10),Dock.Right);
            Put(line,icon.Space(7,0,9));
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var caption=tile.NameSlot(name,name);
            stack.Children.Add(caption);
            if(Mode==Mode.Content || Mode==Mode.Tiles) {
                if(f.Free>=0 && f.Size>0) {
                    double used=Math.Max(0,1-(double)f.Free/f.Size);
                    if(HomeTiles) {
                        stack.Children.Remove(caption);
                        var title=new DockPanel();
                        Put(title,Text($"{used:P0}",12,"DFDFDF"),Dock.Right);
                        title.Children.Add(caption);
                        stack.Children.Add(title);
                    }
                    var meter=new Grid{Height=HomeTiles?11:6,Background=Color("484848")};
                    meter.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(used,GridUnitType.Star)});
                    meter.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-used,GridUnitType.Star)});
                    meter.Children.Add(new Border{Background=Color(used>=.9?"E34836":"60CDFF")});
                    stack.Children.Add(meter.Space(0,3,0,3));
                }
                stack.Children.Add(Text(f.Free>=0 ? f.SizeText : f.Type+"   "+f.SizeText,12,"BDBDBD"));
            }
            line.Children.Add(stack.Space(0,0,6));
            tile.Child=line;
        }
        return tile;
    }
}
