using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Effects;
using Microsoft.VisualBasic.FileIO;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class FileView
{
    readonly Canvas toolbarLayer=new(){ClipToBounds=true};
    readonly Border cardBar=Box(null,"303030",9);
    readonly TextBlock markLabel=Text("",13);
    Button deleteButton;

    void BuildCardBar() {
        toolbarLayer.Children.Add(handles);
        toolbarLayer.Children.Add(cardBar);
        toolbarLayer.PreviewMouseWheel+=(_,e)=>{
            if(board && !surface.IsMouseCaptured) ZoomAt(e.Delta>0?1.12:1/1.12,e.GetPosition(surface));
            e.Handled=true;
        };
        overlays.PreviewMouseWheel+=(_,e)=>{
            if(board && !surface.IsMouseCaptured) ZoomAt(e.Delta>0?1.12:1/1.12,e.GetPosition(surface));
            e.Handled=true;
        };
        cardBar.Visibility=Visibility.Collapsed;
        cardBar.BorderBrush=Color("585858");
        cardBar.BorderThickness=new Thickness(1);
        cardBar.Effect=new DropShadowEffect{BlurRadius=12,ShadowDepth=3,Opacity=.48};
        deleteButton=Btn(Glyph("\uE74D",16,"FF9898"),DeleteSelection,"Delete",33);
        deleteButton.Focusable=false;
        BuildNoteTools();
        BuildArrowTools();
        var content=Row(markLabel.Space(6,0,6),noteTools,arrowTools,Line(true),deleteButton);
        cardBar.Child=new Viewbox{Child=content.Space(6,4,6,4),StretchDirection=StretchDirection.DownOnly};
        cardBar.MouseLeftButtonDown+=(_,e)=>e.Handled=true;
    }
    CardStyle CurrentStyle=>gridLayout.StyleOf(Selected.Path);
    internal void DeleteSelection() {
        if(noteInput!=null) FinishNote(false);
        var marks=SelectedMarks().ToArray();
        if(SelectionCount==0) {
            if(marks.Length>0 && gridLayout.RemoveMarks(marks)) Select(null);
            return;
        }
        if(items.Any(f=>f.InBin && IsSelected(f))) {BinAction("delete");return;}
        if(!CanDeleteSelection) return;
        var selection=items.Where(IsSelected).ToArray();
        var subject=selection.Length==1?selection[0].Path:selection.Length+" selected items";
        if(MessageBox.Show(Window.GetWindow(this),"Move to the Windows Recycle Bin?\n\n"+subject+ (marks.Length>0?"\n\nSelected annotations will also be removed from the board.":""),
            "Delete from Windows",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try {
            foreach(var file in selection) {
                if(visible.TryGetValue(Array.IndexOf(items,file),out var tile)) MediaCard.Release(tile);
            }
            if(!FileOwners.Confirm(Window.GetWindow(this),selection.Select(f=>f.Path),"delete")) return;
            RecyclePaths(selection.Select(f=>f.Path).ToArray());
            if(marks.Length>0 && !gridLayout.RemoveMarks(marks))
                MessageBox.Show(Window.GetWindow(this),"Could not remove the selected annotations.","Delete failed");
        } catch(OperationCanceledException) {}
          catch(Exception ex) {MessageBox.Show(Window.GetWindow(this),ex.Message,"Delete failed");}
        finally {Transferred?.Invoke();}
    }
    static bool CanRecycle(Entry f) {
        if(f.InBin) return false;
        try {
            return System.IO.Path.GetDirectoryName(f.Path)!=null && !f.Path.StartsWith(@"\\") &&
                new System.IO.DriveInfo(f.Path).DriveType==System.IO.DriveType.Fixed &&
                !Array.Exists(Files.DefaultFolders,p=>Files.Same(p.Path,f.Path));
        } catch(ArgumentException) {return false;}
    }
    void ApplyStyle(CardStyle style) {
        if(!board || Selected==null) return;
        if(gridLayout.Customize(Selected.Path,style)) {
            int index=indices[Selected.Path];
            if(visible.TryGetValue(index,out var old)) {
                surface.Children.Remove(old);
                visible.Remove(index);
            }
            RenderBoard();
        }
        Changed?.Invoke();
        surface.Focus();
    }
    void PositionCardBar() {
        handles.Children.Clear();
        CloseNoteMenu();
        cardBar.Visibility=Visibility.Collapsed;
        if(reconnecting!=null) return;
        if((transforming && lastOffset!=default) || (moving>=0 && target!=gridLayout[items[moving].Path])) return;
        Rect rect;
        if(MultipleBoardItems) {
            rect=Rect.Empty;
            foreach(var item in items.Where(IsSelected)) {
                var cell=gridLayout.CardBounds(item.Path);
                rect.Union(new Rect(World(gridLayout[item.Path]),new Size(cell.Width*GridStep,cell.Height*GridStep)));
            }
            foreach(var mark in SelectedMarks()) rect.Union(SelectionBounds(mark));
        } else if(Selected!=null) {
            double side=CurrentStyle.Size*GridStep;
            rect=new Rect(World(gridLayout[Selected.Path]),new Size(side,gridLayout.Rows(Selected.Path)*GridStep));
        } else if(selectedMark!=null && (noteInput!=null || gridLayout.Marks.Contains(selectedMark))) {
            if(selectedMark.Width>0) rect=MarkRect(selectedMark);
            else if(selectedMark.Kind=="Arrow") {
                var points=LinkRoute(selectedMark,out int sourceSide,out int targetSide);
                if(points==null) return;
                ShowArrowEnd(selectedMark,points.First(),true,targetSide);
                ShowArrowEnd(selectedMark,points.Last(),false,sourceSide);
                rect=Rect.Empty;
                foreach(var point in points) rect.Union(point);
            }
            else {
                if(!LinkBounds(selectedMark.Text,out var from) || !LinkBounds(selectedMark.End,out var to)) return;
                var a=from.TopLeft;var b=to.TopLeft;
                rect=new Rect(new Point((a.X+b.X)/2,(a.Y+b.Y)/2),new Size(0,0));
            }
        } else return;
        if(!rect.IntersectsWith(new Rect(surface.RenderSize))) return;
        if(rect.Width>0 && selectedMark?.Kind!="Arrow" && noteInput==null && !MultipleBoardItems) ShowHandles(rect);
        UpdateNoteTools();
        UpdateArrowTools();
        markLabel.Visibility=selectedMark?.Kind is "Group" or "Line"?Visibility.Visible:Visibility.Collapsed;
        markLabel.Text=selectedMark?.Kind;
        deleteButton.IsEnabled=CanDeleteBoardSelection || SelectionCount>0 && items[0].InBin;
        deleteButton.ToolTip=SelectionCount==0?"Remove from board":items[0].InBin?"Delete permanently…":"Move to Recycle Bin…";
        cardBar.MaxWidth=Math.Max(0,surface.ActualWidth-16);
        cardBar.Visibility=Visibility.Visible;
        cardBar.Measure(new Size(cardBar.MaxWidth,double.PositiveInfinity));
        var bounds=cardBar.DesiredSize;
        double left=rect.X+rect.Width/2-bounds.Width/2;
        double top=rect.Y-bounds.Height-(selectedMark?.Kind=="Arrow"?16:12);
        if(selectedMark?.Kind is "Frame" or "Group") top-=Math.Max(20,29*Zoom);
        if(top<6) top=rect.Bottom+12;
        Canvas.SetLeft(cardBar,Math.Max(8,Math.Min(left,surface.ActualWidth-bounds.Width-8)));
        Canvas.SetTop(cardBar,Math.Max(6,Math.Min(top,surface.ActualHeight-bounds.Height-6)));
    }
}
