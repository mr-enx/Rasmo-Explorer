using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    sealed class FolderPage {
        public string Id {get;set;}
        public bool Doc {get;set;}
        public string Name {get;set;}
    }
    Button addPageButton;
    readonly StackPanel pagePanel=new(),pageList=new();
    readonly ScrollViewer pageScroll=new(){MaxHeight=360,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    List<FolderPage> pages=new();
    readonly Dictionary<string,bool> boardPageContents=new();
    Entry[] boardStatusEntries;
    string boardPage="",pageFolder;
    CancellationTokenSource previews;
    Border documentPreview;
    string PageIndex=>FolderData.PathFor(pageFolder,"pages.json");

    void InitPages() {
        InitDetails();
        var heading=new DockPanel();
        heading.Children.Add(Text("Pages",13).Space(12));
        pagePanel.Children.Add(heading);
        pagePanel.Children.Add(Line());
        pageScroll.Content=pageList;
        pagePanel.Children.Add(pageScroll);
        pagePanel.Children.Add(Line());
        var add=addPageButton=Btn(Glyph("\uE710",15),null,"Add page");
        add.IsEnabled=true;
        add.Click+=(_,_)=>Menu(add,new[]{
            Option("Board",()=>AddPage(false),glyph:"\uE80A"),
            Option("Document",()=>AddPage(true),glyph:"\uE8A5")
        });
        pagePanel.Children.Add(add.Space(6,0,6,6));
        Closed+=(_,_)=>previews?.Cancel();
    }

    string pageStamp;
    void LoadPages() {
        previews?.Cancel();
        detailSearch.Clear();
        pageList.Children.Clear();
        pagePanel.Visibility=Visibility.Collapsed;
        if(!Files.Same(pageFolder??"",current.Path)) boardPage=current.Page;
        pageStamp=null;
        pageFolder=current.Path;
        pages=new();
        boardPageContents.Clear();
        addPageButton.Visibility=Visibility.Collapsed;
        if(pageFolder==Files.Home || pageFolder==Files.PC || pageFolder==Files.Bin) {
            pagePanel.Visibility=Visibility.Visible;
            pageList.Children.Add(Text("Open a folder to use pages.",13,"BBBBBB").Space(12,10,0,10));
            return;
        }
        try {
            FolderData.Check(PageIndex);
            FolderData.Recover(PageIndex);
            pageStamp=FolderData.Stamp(PageIndex);
            bool indexed=pageStamp!=null;
            if(indexed) pages=json.Deserialize<List<FolderPage>>(File.ReadAllText(PageIndex));
            if(pages==null || pages.Any(p=>p==null || string.IsNullOrWhiteSpace(p.Name) ||
                (p.Id!="" && !Guid.TryParseExact(p.Id,"N",out _))) ||
                pages.GroupBy(p=>(p.Doc,p.Id.ToUpperInvariant())).Any(g=>g.Count()>1))
                throw new InvalidDataException("Invalid page list.");
            if(!pages.Any(p=>!p.Doc)) pages.Insert(0,new(){Id="",Name="Board"});
            string old=Path.Combine(documentRoot,DocumentKey(pageFolder)+".json");
            if(!indexed && (File.Exists(FolderData.PathFor(pageFolder,"document.json")) ||
                File.Exists(old) && !File.Exists(old+".migrated"))) pages.Add(new(){Id="",Doc=true,Name="Document"});
            if(!pages.Any(p=>!p.Doc && p.Id==boardPage)) boardPage=pages.First(p=>!p.Doc).Id;
            addPageButton.Visibility=Visibility.Visible;
        } catch(Exception ex) {
            pages=new();
            pagePanel.Visibility=Visibility.Visible;
            pageList.Children.Add(Text("Cannot load pages",13,"FF9999").Space(12));
            pageList.ToolTip=ex.Message;
        }
    }

    bool SavePages(List<FolderPage> updated) {
        try {
            pageStamp=FolderData.SaveText(PageIndex,json.Serialize(updated),pageStamp);
            pages=updated;
            boardPageContents.Clear();
            return true;
        } catch(Exception ex) {
            MessageBox.Show(this,ex.Message,"Could not save pages");
            return false;
        }
    }

    void AddPage(bool doc) {
        var n=pages.Count(p=>p.Doc==doc)+1;
        var page=new FolderPage{Doc=doc,Name=(doc?"Document":"Board")+(n==1?"":" "+n),
            Id=doc && n==1 && !File.Exists(PageIndex)?"":Guid.NewGuid().ToString("N")};
        if(!SavePages(new List<FolderPage>(pages){page})) return;
        OpenPage(page);
        pageScroll.ScrollToEnd();
    }

    void ConfirmDeletePage(FolderPage page) {
        string question=$"آیا مطمئن هستید که می‌خواهید صفحهٔ «{page.Name}» را حذف کنید؟";
        if(!page.Doc) {
            question+="\nفایل‌های پوشه حذف نمی‌شوند.";
            if(pages.Count(p=>!p.Doc)==1) question+="\nبه جای آخرین برد، یک برد تازه ساخته می‌شود.";
        }
        if(MessageBox.Show(this,question,"حذف صفحه",MessageBoxButton.YesNo,MessageBoxImage.Warning,
            MessageBoxResult.No,MessageBoxOptions.RtlReading|MessageBoxOptions.RightAlign)==MessageBoxResult.Yes)
            DeletePage(page);
    }

    void DeletePage(FolderPage page) {
        if(!pages.Contains(page)) return;
        var path=FolderData.PathFor(pageFolder,page.Doc?"document"+page.Id+".json":"board"+page.Id+".grid");
        var previous=pages;
        var remaining=pages.Where(p=>p!=page).ToList();
        if(!remaining.Any(p=>!p.Doc)) remaining.Insert(0,new(){Id=Guid.NewGuid().ToString("N"),Name="Board"});
        try {
            if(saving!=null) CompleteSave();
            FolderData.Check(path);
            if(!SavePages(remaining)) return;
            File.Delete(path);
        } catch(Exception ex) {
            if(pages!=previous) SavePages(previous);
            MessageBox.Show(this,ex.Message,"Could not delete page");
            RenderPages();
            return;
        }
        var fallback=pages.First(p=>!p.Doc);
        if(page.Doc) {
            var key=DocumentKey(pageFolder)+page.Id;
            opened.Remove(key);
            documentStamps.Remove(key);
            drafts.Remove(key);
            if(activeDocument==key) {OpenPage(pages.First(p=>!p.Doc && p.Id==boardPage));return;}
        } else if(boardPage==page.Id) {
            boardPage=fallback.Id;
            boardLayout=null;
            if(current.Mode==Mode.Board) Display();
        }
        RenderPages();
    }

    void OpenPage(FolderPage page) {
        if(page.Doc) {ShowDocument(page.Id);return;}
        SetFileMode();
        boardPage=page.Id;
        boardLayout=null;
        current.ChosenMode=Mode.Board;
        Display();
        RenderPages();
    }

    void RenderPages() {
        UpdateFolderBoardStatus();
        previews?.Cancel();
        documentPreview=null;
        if(details.Visibility!=Visibility.Visible || section!=Section.Pages || pages.Count==0) return;
        previews=new();
        pagePanel.Visibility=Visibility.Visible;
        pageList.Children.Clear();
        var all=SortedEntries();
        foreach(var page in pages) {
            bool selected=page.Doc?activeDocument!=null && documentPage==page.Id:
                activeDocument==null && current.Mode==Mode.Board && boardPage==page.Id;
            var row=new DockPanel().Space(3,5,3,10);
            var grip=new Thumb{Width=22,Cursor=Cursors.SizeNS,Opacity=0};
            row.Background=System.Windows.Media.Brushes.Transparent;
            var handle=new Grid{Height=108,VerticalAlignment=VerticalAlignment.Top};
            var dots=new UniformGrid{Rows=3,Columns=2,Width=12,Height=18};
            var fill=Color("AAAAAA");
            for(int i=0;i<6;i++) dots.Children.Add(new System.Windows.Shapes.Ellipse{Width=3,Height=3,Fill=fill});
            handle.Children.Add(dots);
            handle.Children.Add(grip);
            Put(row,handle);
            grip.DragCompleted+=(_,e)=>{
                if(e.Canceled || Math.Abs(e.VerticalChange)<12) return;
                int at=pages.IndexOf(page);
                if(at<0 || row.ActualHeight<=0) return;
                var target=Math.Max(0,Math.Min(pages.Count-1,at+(int)Math.Round(e.VerticalChange/row.ActualHeight)));
                if(at==target) return;
                var order=pages.ToList();
                order.RemoveAt(at);order.Insert(target,page);
                if(SavePages(order)) RenderPages();
            };
            var card=new StackPanel{Width=190};
            row.Children.Add(card);
            var frame=Box(Glyph(page.Doc?"\uE8A5":"\uE80A",24,"58616C"),page.Doc?"101820":"191919",6);
            if(selected && page.Doc) documentPreview=frame;
            frame.Width=190;frame.Height=108;
            frame.BorderThickness=new Thickness(selected?2:1);
            frame.BorderBrush=Color(selected?"70C9FF":"444444");
            var open=Btn(frame,()=>OpenPage(page),page.Name,190);
            open.Height=108;open.Padding=new Thickness(0);
            var preview=new Grid();
            preview.Children.Add(open);
            var remove=Btn(Glyph("\uE74D",14,"FF9999"),()=>ConfirmDeletePage(page),"Delete page",26);
            remove.Height=26;
            remove.Padding=new Thickness(0);
            remove.Background=Color("303030");
            remove.HorizontalAlignment=HorizontalAlignment.Right;
            remove.VerticalAlignment=VerticalAlignment.Top;
            remove.Visibility=Visibility.Hidden;
            row.MouseEnter+=(_,_)=>remove.Visibility=Visibility.Visible;
            row.MouseLeave+=(_,_)=>remove.Visibility=Visibility.Hidden;
            preview.Children.Add(remove.Space(0,6,6));
            card.Children.Add(preview);
            var name=new TextBox{Height=25,Text=page.Name,Background=System.Windows.Media.Brushes.Transparent,
                Foreground=Color(selected?"90D6FF":"DDDDDD"),BorderThickness=new Thickness(0),Padding=new Thickness(4),ToolTip="Rename page"};
            name.KeyDown+=(_,e)=>{
                if(e.Key==Key.Escape) name.Text=page.Name;
                if(e.Key==Key.Enter || e.Key==Key.Escape) {e.Handled=true;open.Focus();}
            };
            name.LostKeyboardFocus+=(_,_)=>{
                string value=name.Text.Trim();
                if(pages.Contains(page) && value.Length>0 && value!=page.Name) {
                    var before=page.Name;page.Name=value;
                    if(!SavePages(pages)) page.Name=before;
                }
                name.Text=page.Name;
            };
            card.Children.Add(name.Space(0,3));
            pageList.Children.Add(row);
            var token=previews.Token;
            bool queued=false;
            void OnVisible(object sender,EventArgs args) {
                if(token.IsCancellationRequested || queued) {frame.LayoutUpdated-=OnVisible;return;}
                if(!frame.IsVisible || !frame.IsDescendantOf(pageScroll)) return;
                double y=frame.TranslatePoint(new Point(),pageScroll).Y;
                if(y>pageScroll.ActualHeight+120 || y < -230) return;
                queued=true;
                frame.LayoutUpdated-=OnVisible;
                PreviewPage(frame,page,all,token);
            }
            frame.LayoutUpdated+=OnVisible;
            frame.Unloaded+=(_,_)=>frame.LayoutUpdated-=OnVisible;
        }
    }

    void UpdateFolderBoardStatus() {
        if(boardStatusEntries!=entries) {
            boardStatusEntries=entries;
            boardPageContents.Clear();
        }
        if(current==null || !Files.Same(current.Path,pageFolder) || !Path.IsPathRooted(pageFolder) ||
            activeDocument!=null || empty!=EmptyFolderMessage) {
            folderBoardStatus.Visibility=Visibility.Collapsed;
            return;
        }

        bool hasDocument=pages.Any(p=>p.Doc);
        bool hasBoardItems=false;
        foreach(var page in pages.Where(p=>!p.Doc)) {
            if(page.Id==boardPage && boardLayout!=null)
                boardPageContents[page.Id]=boardLayout.Error==null && boardLayout.Marks.Count>0;
            else if(!boardPageContents.ContainsKey(page.Id)) {
                var layout=new BoardLayout(pageFolder,entries,files.BoardColumns,page:page.Id,inspectOnly:true);
                boardPageContents[page.Id]=layout.Error==null && layout.Marks.Count>0;
            }
            hasBoardItems|=boardPageContents[page.Id];
        }

        if(!hasBoardItems && !hasDocument) {
            folderBoardStatus.Visibility=Visibility.Collapsed;
            return;
        }

        folderBoardStatusText.Text=(hasBoardItems,hasDocument) switch {
            (true,true)=>"Board items and document",
            (true,false)=>"Board has items",
            _=>"Document exists"
        };
        folderBoardStatus.Visibility=Visibility.Visible;
    }

    async void PreviewPage(Border frame,FolderPage page,Entry[] all,CancellationToken cancel) {
        var folder=pageFolder;
        int columns=files.BoardColumns;
        try {
            if(page.Doc) {
                var path=FolderData.PathFor(folder,"document"+page.Id+".json");
                if(!File.Exists(path)) return;
                var snippet=await Task.Run(()=>{
                    FolderData.Check(path);
                    var doc=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=70*1024*1024}
                        .Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
                    return doc["title"]+"\n\n"+(doc.TryGetValue("preview",out var body)?body:"");
                },cancel);
                if(cancel.IsCancellationRequested) return;
                var label=Text(snippet,10,"CBD8E5");
                label.TextWrapping=TextWrapping.Wrap;label.VerticalAlignment=VerticalAlignment.Top;
                frame.Child=label.Space(14,10,14,8);
            } else {
                var result=await Task.Run(()=>{
                    var layout=new BoardLayout(folder,all,columns,null,page.Id,false,true);
                    return (layout,image:FileView.Overview(layout,all,cancel));
                },cancel);
                if(cancel.IsCancellationRequested || all.Length==0 && result.layout.Marks.Count==0) return;
                var bounds=result.image.Drawing.Bounds;
                var canvas=new Canvas{Width=bounds.Width,Height=bounds.Height,ClipToBounds=true};
                canvas.Children.Add(new Image{Source=result.image,Width=bounds.Width,Height=bounds.Height});
                // Keep the overview inexpensive even in very large folders.
                foreach(var entry in all.Take(32)) {
                    var r=result.layout.CardBounds(entry.Path);
                    var size=Math.Min(r.Width,r.Height)*.92;
                    if(size*96/bounds.Height<5) continue;
                    var icon=Icon(entry,32);
                    var thumb=new Viewbox{Child=icon,Width=size,Height=size};
                    Canvas.SetLeft(thumb,r.Left-bounds.Left+(r.Width-size)/2);
                    Canvas.SetTop(thumb,r.Top-bounds.Top+(r.Height-size)/2);
                    canvas.Children.Add(thumb);
                }
                frame.Child=new Viewbox{Child=canvas}.Space(5,5,5,5);
            }
        } catch(Exception ex) {if(!cancel.IsCancellationRequested) frame.ToolTip=ex.Message;}
    }
}
