using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    enum Section { Info, Search, Pages }
    Section section=Section.Pages;
    readonly Button[] sectionButtons=new Button[3];
    readonly ScrollViewer infoPane=new(),pagesPane=new();
    readonly DockPanel searchPane=new();
    readonly TextBox detailSearch=new(){Height=34,FontSize=14};
    readonly TextBlock resultCount=Text("",12,"B0B9C1");
    readonly ListBox results=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    object searchedItems;
    int searchedRevision;

    void InitDetails() {
        var panel=new DockPanel();
        details.Child=panel;
        var strip=new Grid();
        var buttons=Row();
        buttons.HorizontalAlignment=HorizontalAlignment.Center;
        strip.Children.Add(buttons);
        var close=Btn(Glyph("\uE711",12),ToggleDetails,"Close details",30);
        close.HorizontalAlignment=HorizontalAlignment.Right;
        strip.Children.Add(close);
        Put(panel,Box(strip,"292929",12).Space(8,10,8,2),Dock.Top);
        foreach(var mode in new[]{Section.Info,Section.Search,Section.Pages}) {
            string glyph=mode switch {Section.Info=>"\uE946",Section.Search=>"\uE721",_=>"\uE80A"};
            var button=Btn(Glyph(glyph,16),()=>ShowSection(mode),mode.ToString(),36);
            sectionButtons[(int)mode]=button;
            buttons.Children.Add(button.Space(3,5,3,5));
        }
        var content=new Grid();
        panel.Children.Add(content);
        infoPane.Content=info.Space(16,16,16);
        pagesPane.Content=Box(pagePanel,"242424",14).Space(8,8,8);
        foreach(var pane in new[]{infoPane,pagesPane}) {
            pane.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            pane.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            content.Children.Add(pane);
        }
        content.Children.Add(searchPane.Space(12,12,12,8));
        var input=new DockPanel();
        Put(input,Glyph("\uE721",15,"AABBCD").Space(10,0,6));
        Put(input,Btn(Glyph("\uE711",10),()=>{detailSearch.Clear();detailSearch.Focus();},"Clear search",28),Dock.Right);
        input.Children.Add(detailSearch);
        Put(searchPane,Box(input,"333333",7),Dock.Top);
        Put(searchPane,resultCount.Space(4,10,4,8),Dock.Top);
        searchPane.Children.Add(results);
        ScrollViewer.SetHorizontalScrollBarVisibility(results,ScrollBarVisibility.Disabled);
        results.ItemTemplate=(DataTemplate)FindResource("DetailResult");
        results.ItemContainerStyle=(Style)FindResource("DetailRow");
        detailSearch.TextChanged+=(_,_)=>RefreshResults(true);
        results.PreviewMouseDown+=(_,e)=>{
            if(e.ChangedButton!=MouseButton.Left ||
                ItemsControl.ContainerFromElement(results,e.OriginalSource as DependencyObject) is not ListBoxItem item) return;
            e.Handled=true;
            results.SelectedItem=item.Content;
            detailSearch.Focus();
            GoToResult();
        };
    }

    void ShowSection(Section mode) {
        section=mode;
        details.Visibility=Visibility.Visible;
        for(int i=0;i<sectionButtons.Length;i++) {
            var b=sectionButtons[i];
            b.Background=i==(int)mode?Color("F0F0F0"):Brushes.Transparent;
            ((TextBlock)b.Content).Foreground=Color(i==(int)mode?"222222":"D6D6D6");
        }
        infoPane.Visibility=mode==Section.Info?Visibility.Visible:Visibility.Collapsed;
        searchPane.Visibility=mode==Section.Search?Visibility.Visible:Visibility.Collapsed;
        pagesPane.Visibility=mode==Section.Pages?Visibility.Visible:Visibility.Collapsed;
        RenderPages();
        UpdateSelection();
        if(mode==Section.Search) {
            details.UpdateLayout();
            detailSearch.Focus();
            detailSearch.SelectAll();
        }
    }

    void RefreshResults(bool force=false) {
        if(section!=Section.Search || details.Visibility!=Visibility.Visible) return;
        var (source,revision)=files.SearchVersion;
        if(!force && source==searchedItems && revision==searchedRevision) return;
        searchedItems=source;searchedRevision=revision;
        var hits=files.SearchItems(detailSearch.Text).ToArray();
        results.ItemsSource=hits;
        resultCount.Text=string.IsNullOrWhiteSpace(detailSearch.Text)?
            (files.Mode==Mode.Board?"Search this board":"Search this folder"):
            hits.Length==0?"No results":hits.Length==1?"1 result":hits.Length+" results";
        if(hits.Length>0) results.ScrollIntoView(hits[0]);
    }

    void GoToResult() {
        if(results.Items.Count==0) return;
        if(results.SelectedIndex<0) results.SelectedIndex=0;
        var hit=(FileView.SearchHit)results.SelectedItem;
        if(activeDocument!=null) {SetFileMode();UpdateLayout();}
        files.FocusResult(hit);
    }
}

sealed partial class FileView
{
    internal record SearchHit(Entry File,BoardMark Mark) {
        public string Title=>File==null?Mark.Text:File.SearchName;
        public string Label=>Title.Replace('\r',' ').Replace('\n',' ').Trim();
        public string Kind=>Mark?.Kind??(File.Folder?"Folder":File.Type);
        public string Icon=>Mark!=null?(Mark.Kind=="Note"?"\uE70B":"\uE7C3"):File.Folder?"\uE8B7":"\uE8A5";
    }
    internal (object,int) SearchVersion=>(items,gridLayout?.Revision??-1);
    internal IEnumerable<SearchHit> SearchItems(string value) {
        string needle=Normal(value);
        if(needle.Length==0) yield break;
        bool Match(string text)=>Normal(text).IndexOf(needle,StringComparison.CurrentCultureIgnoreCase)>=0;
        foreach(var file in items)
            if(Match(file.SearchName)) yield return new(file,null);
        if(board && gridLayout!=null)
            foreach(var mark in gridLayout.Marks)
                if(mark.Width>0 && Match(mark.Text)) yield return new(null,mark);
    }

    internal void FocusResult(SearchHit hit) {
        int index=hit.File==null?-1:Array.IndexOf(items,hit.File);
        if(hit.File!=null && index<0) return;
        if(!board) {
            if(index<0) return;
            Select(hit.File);
            scroll.Value=Mode==Mode.Masonry?masonryCells[index].Top:ItemTop(index);
            return;
        }
        if(gridLayout==null) return;
        var mark=hit.Mark==null?null:gridLayout.Marks.Find(m=>m.End==hit.Mark.End);
        if(index<0 && mark==null) return;
        var bounds=mark==null?gridLayout.CardBounds(hit.File.Path):new Rect(mark.Start.X,mark.Start.Y,mark.Width,mark.Height);
        foundNote=mark;
        Select(hit.File);
        var scale=Math.Min(surface.ActualWidth/(bounds.Width*Step),surface.ActualHeight/(bounds.Height*Step));
        Fly(new(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2,
            Math.Max(Camera.MinZoom,Math.Min(3,scale*.70))));
    }
}
