using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    readonly StackPanel fileCommands=Row();
    readonly TextBlock folderBoardStatus=Text("",12).Space(6,0,8);
    readonly Run folderBoardStatusText=new();
    Button newItem,cutItem,copyItem,pasteItem,renameItem,deleteItem;
    static readonly string[] viewNames={"Extra large icons","Large icons","Medium icons","Small icons","List","Details","Tiles","Content","Board","Masonry"};
    static readonly string[] viewIcons={"\uE91B","\uE8B9","\uF0E2","\uF0E3","\uEA37","\uE8FD","\uECA5","\uE8A4","\uE80A","Masonry"};
    static FrameworkElement ViewIcon(string glyph,double size,string color) =>
        glyph=="Masonry" ? new System.Windows.Shapes.Path {
            Width=size,Height=size,Fill=Color(color),Stretch=Stretch.Fill,
            Data=Geometry.Parse("M0,0 H6 V8 H0 Z M0,10 H6 V14 H0 Z M8,0 H14 V4 H8 Z M8,6 H14 V14 H8 Z")
        } : Glyph(glyph,size,color);
    UIElement Commands() {
        var band=new DockPanel{Height=48,Background=Color("202020")};
        var pane=Btn(Row(Glyph("\uE8A4",16,"77CFFF"),Text("Details").Space(8)),ToggleDetails,"Details pane (Alt+Shift+P)");
        Put(band,pane.Space(0,0,10),Dock.Right);
        var tools=Row().Space(12);
        var buttons=tools.Children;
        newItem=Btn(Row(Glyph("\uECC8"),Text("New").Space(8),Glyph("\uE70D",10).Space(10)),()=>{
            Menu(newItem,new[]{
                Option("Folder",()=>CreateNew(true),glyph:"\uE8B7"),
                Option("Text Document",()=>CreateNew(false),glyph:"\uE8A5")
            });
        });
        buttons.Add(newItem);
        buttons.Add(Line(true));
        buttons.Add(fileCommands);
        InitBinCommands();
        buttons.Add(binCommands);
        Button Command(string icon,string tip,Action run) {
            var button=Btn(Glyph(icon),run,tip,40);
            fileCommands.Children.Add(button);
            return button;
        }
        cutItem=Command("\uE8C6","Cut (Ctrl+X)",()=>files.CopySelection(true));
        copyItem=Command("\uE8C8","Copy (Ctrl+C)",()=>files.CopySelection(false));
        pasteItem=Command("\uE77F","Paste (Ctrl+V)",PasteFiles);
        renameItem=Command("\uE8AC","Rename",files.RenameSelection);
        deleteItem=Command("\uE74D","Delete",files.DeleteSelection);
        buttons.Add(files.NavigationTools);
        buttons.Add(Line(true));
        void Drop(string title,string icon,Func<IEnumerable<FrameworkElement>> list) {
            var b=Btn(Row(Glyph(icon,16,"A4DEFE"),Text(title).Space(8),Glyph("\uE70D",10).Space(9)),null).Space(2,0,2);
            b.IsEnabled=true;
            b.Click+=(_,_)=>Menu(b,list());
            buttons.Add(b);
        }
        Drop("Sort","\uE8CB",SortOptions);
        Drop("View","\uE8FD",ViewOptions);
        buttons.Add(Line(true));
        var more=Btn(Glyph("\uE712"),null,"See more",36);
        more.IsEnabled=true;
        more.Click+=(_,_)=>Menu(more,new FrameworkElement[]{
            Option("Theme · System",()=>Appearance.Select("System"),Appearance.Mode=="System"),
            Option("Theme · Light",()=>Appearance.Select("Light"),Appearance.Mode=="Light"),
            Option("Theme · Dark",()=>Appearance.Select("Dark"),Appearance.Mode=="Dark"),
            Line(),
            Option("File name extensions",()=>{
                Files.Extensions=!Files.Extensions;
                ExplorerPreferences.Save(("ShowExtensions",Files.Extensions?1:0));
                Refresh();
            },Files.Extensions),
            Option("Hidden items",()=>{
                Files.ShowHidden=!Files.ShowHidden;
                ExplorerPreferences.Save(("ShowHidden",Files.ShowHidden?1:0));
                Refresh();
            },Files.ShowHidden),
            Line(),
            Option("Restore previous tabs",()=>{restoreTabs=!restoreTabs;ExplorerPreferences.Save(("RestoreTabs",restoreTabs?1:0));},restoreTabs),
            Option("Find duplicate files",FindDuplicates),
            InstallationOption()
        });
        buttons.Add(more);
        Put(band,tools);
        folderBoardStatus.Visibility=Visibility.Collapsed;
        folderBoardStatus.HorizontalAlignment=HorizontalAlignment.Left;
        folderBoardStatus.TextWrapping=TextWrapping.Wrap;
        var boardLink=new Hyperlink(folderBoardStatusText) {
            Foreground=Color("77CFFF"),ToolTip="Open Board view",Cursor=Cursors.Hand
        };
        boardLink.Click+=(_,_)=>{
            if(current!=null && current.Mode!=Mode.Board) View(Mode.Board,remember:false);
        };
        folderBoardStatus.Inlines.Add(boardLink);
        band.Children.Add(folderBoardStatus);
        return band;
    }

    Button Option(string name,Action action,bool active=false,string glyph=null) {
        var row=Row(Glyph(active?"\uE73E":"",12,"60CDFF").Space(3,0,8));
        row.Children[0].SetValue(WidthProperty,16d);
        if(glyph!=null) row.Children.Add(ViewIcon(glyph,16,"C7E9FF").Space(0,0,10));
        row.Children.Add(Text(name));
        var button=Btn(row,()=>{menu.IsOpen=false;action();});
        button.HorizontalContentAlignment=HorizontalAlignment.Left;
        return button;
    }
    void Menu(Button source,IEnumerable<FrameworkElement> choices) {
        if(menu!=null) menu.IsOpen=false;
        var panel=new StackPanel{Width=215,Margin=new Thickness(4)};
        foreach(var choice in choices) panel.Children.Add(choice);
        var box=Box(panel,"2C2C2C",8);
        box.BorderBrush=Color("505050");
        box.BorderThickness=new Thickness(1);
        menu=new Popup{PlacementTarget=source,Placement=PlacementMode.Bottom,VerticalOffset=4,
            StaysOpen=false,AllowsTransparency=true,Child=box};
        menu.IsOpen=true;
    }
    IEnumerable<FrameworkElement> SortOptions() {
        for(int i=0;i<FileView.Fields.Length;i++) {
            int field=i;
            yield return Option(FileView.Fields[i],()=>SetSort(field,current.Desc),current.Sort==field);
        }
        yield return Line();
        yield return Option("Ascending",()=>SetSort(current.Sort,false),!current.Desc);
        yield return Option("Descending",()=>SetSort(current.Sort,true),current.Desc);
    }
    IEnumerable<FrameworkElement> ViewOptions() {
        yield return Option("Compact view",files.ToggleCompact,files.Compact);
        yield return Line();
        for(int i=0;i<viewNames.Length;i++) {
            var mode=(Mode)i;
            if(mode==Mode.Board) yield return Line();
            yield return Option(viewNames[i],()=>View(mode),current.Mode==mode,viewIcons[i]);
        }
    }
    void RememberView(Mode mode) {
        if(current.Path==Files.Home) {current.HomeMode=mode;return;}
        current.ChosenMode=mode;
        ExplorerPreferences.Save(("ViewMode",(int)mode));
    }
    void View(Mode mode,bool remember=true) {
        if(FullBoard && mode!=Mode.Board) FullScreen();
        SetFileMode();
        if(remember) RememberView(mode);
        else if(current.Path==Files.Home) current.HomeMode=mode;
        else current.ChosenMode=mode;
        Display(true);
        RenderPages();
    }
    void ToggleDetails() {
        if(details.Visibility!=Visibility.Visible) {ShowSection(section);return;}
        sizing?.Cancel();
        details.Visibility=Visibility.Collapsed;
        previews?.Cancel();
        if(activeDocument!=null) web.Focus();
        else files.Focus();
    }
    UIElement StatusBar() {
        var band=new DockPanel{Height=28,Background=Color("202020")};
        var shortcuts=Row();
        foreach(var mode in new[]{Mode.Details,Mode.Large,Mode.Masonry}) {
            var b=Btn(ViewIcon(viewIcons[(int)mode],14,"EEEEEE"),()=>View(mode),viewNames[(int)mode],28);
            b.Height=24;
            shortcuts.Children.Add(b);
        }
        Put(band,shortcuts.Space(6,0,6),Dock.Right);
        Put(band,transferLabel.Space(6,0,6),Dock.Right);
        band.Children.Add(status.Space(14));
        return band;
    }
    void CreateNew(bool folder) {
        if(CanAddItems && !copying) CreateAt(current.Mode==Mode.Board?files.DropPosition(true):default,folder);
    }
    void UpdateCommands() {
        files.NavigationTools.IsEnabled=!copying;
        bool inBin=current?.Path==Files.Bin;
        binCommands.Visibility=inBin?Visibility.Visible:Visibility.Collapsed;
        newItem.Visibility=inBin?Visibility.Collapsed:Visibility.Visible;
        restoreItems.IsEnabled=removeItems.IsEnabled=inBin && files.SelectionCount>0;
        emptyBin.IsEnabled=inBin && entries.Length>0;
        newItem.IsEnabled=CanAddItems && !copying;
        cutItem.IsEnabled=files.CanCutSelection;
        copyItem.IsEnabled=files.CanCopySelection;
        renameItem.IsEnabled=files.CanCutSelection;
        deleteItem.IsEnabled=files.CanDeleteBoardSelection;
        pasteItem.IsEnabled=CanAddItems && clipboardReady;
    }
    System.Threading.CancellationTokenSource sizing;
    async void FolderSize(Entry file,TextBlock label) {
        using var request=sizing=new();
        try {
            await System.Threading.Tasks.Task.Delay(300,request.Token);
            int skipped=0;
            long total=await System.Threading.Tasks.Task.Run(()=>Scan.Size(file.Path,request.Token,()=>skipped++),request.Token);
            if(!request.IsCancellationRequested) label.Text="Size   "+FileView.Bytes(total)+(skipped>0?" (partial)":"");
        } catch(OperationCanceledException){} catch(Exception){label.Text="Size unavailable";}
        finally {if(sizing==request) sizing=null;}
    }
    void UpdateSelection() {
        UpdateCommands();
        UpdateFolderBoardStatus();
        var file=files.Selected;
        status.Text=files.Count+(files.Count==1?" item":" items");
        if(file!=null) status.Text+="    |    1 item selected    "+file.SizeText;
        else if(files.SelectionCount>1) status.Text+="    |    "+files.SelectionCount+" items selected    "+files.SelectedSize();
        if(searchState.Length>0) status.Text+="    |    "+searchState;
        if(files.Mode==Mode.Board && files.ResultStatus.Length>0) status.Text=files.ResultStatus;
        if(files.LayoutError!=null) status.Text=files.LayoutError;
        status.ToolTip=files.LayoutError;
        fileCommands.Visibility=files.Mode==Mode.Board || current.Path==Files.Bin?Visibility.Collapsed:Visibility.Visible;
        RefreshResults();
        sizing?.Cancel();sizing=null;
        info.Children.Clear();
        if(activeDocument!=null) {
            fileCommands.Visibility=files.NavigationTools.Visibility=Visibility.Collapsed;
            status.Text="Document";
            info.Children.Add(Text(pages.Find(p=>p.Doc && p.Id==documentPage)?.Name??"Document",18));
            info.Children.Add(Text(current.Path,12,"BBBBBB").Space(0,12));

            return;
        }
        if(details.Visibility!=Visibility.Visible || section!=Section.Info) return;
        if(files.SelectionCount>1) {
            info.Children.Add(Text(files.SelectionCount+" items selected",18));
            return;
        }
        if(file==null) {
            info.Children.Add(Text(Files.Label(current.Path),18));
            info.Children.Add(Text("Select a file to see its details.",SystemFonts.IconFontSize,"BBBBBB").Space(0,12));
            return;
        }
        info.Children.Add(Icon(file,180,true));
        var title=Text(file.Name,17);
        title.TextWrapping=TextWrapping.Wrap;
        info.Children.Add(title.Space(0,16,0,10));
        info.Children.Add(Line());
        void Field(string key,string value) {
            if(value.Length==0) return;
            info.Children.Add(Text(key,12,"BDBDBD").Space(0,12,0,3));
            var text=Text(value);
            text.TextWrapping=TextWrapping.Wrap;
            info.Children.Add(text);
        }
        if(file.Folder && !file.InBin && System.IO.Path.IsPathRooted(file.Path)) {
            var size=Text("Calculating size…",12,"BDBDBD").Space(0,8);
            info.Children.Add(size);
            FolderSize(file,size);
        }
        Field("Type",file.Type);
        Field("Size",file.SizeText);
        Field("Date modified",file.DateText);
        if(file.InBin) Field("Original location",file.OriginalFolder??"");
        else Field("Path",file.Path);
    }
    void Keys(object sender,KeyEventArgs e) {
        if(e.Key==Key.F11 && files.Mode==Mode.Board && activeDocument==null ||
           FullBoard && e.Key==Key.Escape && !files.TypingNote && !files.TypingFrame && !files.BoardGestureActive) {
            FullScreen();e.Handled=true;return;
        }
        if(activeDocument==null && files.Mode==Mode.Board && e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control) {
            ShowSection(Section.Search);
            e.Handled=true;
            return;
        }
        if(searchPane.IsKeyboardFocusWithin) {
            if(e.Key==Key.Escape) {ToggleDetails();e.Handled=true;}
            else if(e.Key==Key.Enter) {GoToResult();e.Handled=true;}
            else if(detailSearch.IsKeyboardFocused && e.Key is Key.Up or Key.Down && results.Items.Count>0) {
                results.SelectedIndex=Math.Max(0,Math.Min(results.Items.Count-1,results.SelectedIndex+(e.Key==Key.Down?1:-1)));
                results.ScrollIntoView(results.SelectedItem);
                e.Handled=true;
            }
            if(e.Handled || detailSearch.IsKeyboardFocused) return;
        }
        if(pagePanel.IsKeyboardFocusWithin && e.OriginalSource is TextBox) return;
        if(files.TypingNote || files.TypingFrame || files.Renaming) return;
        if(documents.IsVisible) return;
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        var mods=Keyboard.Modifiers;
        if(key==Key.Escape && menu?.IsOpen==true) menu.IsOpen=false;
        else if(key==Key.Escape && address.IsVisible) EndEdit();
        else if(key==Key.Escape && (search.IsKeyboardFocused || files.IsKeyboardFocusWithin && current.Filter.Length>0 && !files.BoardGestureActive)) { search.Clear();files.Focus(); }
        else if(files.Mode==Mode.Board && search.IsKeyboardFocused && key==Key.Enter)
            files.Find(search.Text,mods.HasFlag(ModifierKeys.Shift)?-1:1);
        else if(!copying && !search.IsKeyboardFocused && !address.IsKeyboardFocused &&
                mods==ModifierKeys.Control && key is Key.Z or Key.Y) files.NavigateHistory(key==Key.Z?-1:1);
        else if(files.Mode==Mode.Board && !search.IsKeyboardFocused && !address.IsKeyboardFocused &&
                (mods==ModifierKeys.None && key==Key.Delete || mods==ModifierKeys.Control && key is Key.C or Key.D)) {
            if(!files.BoardGestureActive) {
                if(key==Key.Delete) files.DeleteSelection();
                else if(key==Key.C) files.CopySelection(false);
                else files.DuplicateBoardSelection();
            }
        }
        else if(mods==ModifierKeys.Control && key==Key.A && !search.IsKeyboardFocused && !address.IsKeyboardFocused)
            files.SelectAllItems();
        else if(!search.IsKeyboardFocused && !address.IsKeyboardFocused &&
                mods==ModifierKeys.Control && key==Key.V) {
            if(files.Mode!=Mode.Board || !files.BoardGestureActive) PasteFiles();
        }
        else if(!search.IsKeyboardFocused && !address.IsKeyboardFocused && key==Key.F2) files.RenameSelection();
        else if(!search.IsKeyboardFocused && !address.IsKeyboardFocused && key==Key.Delete && mods==ModifierKeys.None) files.DeleteSelection();
        else if(key==Key.F5) Refresh();
        else if(key==Key.F4 || (mods==ModifierKeys.Control && key==Key.L) || (mods==ModifierKeys.Alt && key==Key.D)) Edit();
        else if(key==Key.F3 || (mods==ModifierKeys.Control && key==Key.F)) {search.Focus();search.SelectAll();}
        else if(mods==ModifierKeys.Control && key==Key.T) NewTab(Files.Home);
        else if(mods==ModifierKeys.Control && key==Key.W) CloseTab(current);
        else if(mods==ModifierKeys.Control && key==Key.Tab) Switch(tabs[(tabs.IndexOf(current)+1)%tabs.Count]);
        else if(mods==ModifierKeys.Alt && key==Key.Left) History(false);
        else if(mods==ModifierKeys.Alt && key==Key.Right) History(true);
        else if(mods==ModifierKeys.Alt && key==Key.Up) Up();
        else if(mods==(ModifierKeys.Alt|ModifierKeys.Shift) && key==Key.P) ToggleDetails();
        else if(mods==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.D0) View(Mode.Masonry);
        else if(mods==(ModifierKeys.Control|ModifierKeys.Shift) && key>=Key.D1 && key<=Key.D9) View((Mode)(key-Key.D1));
        else return;
        e.Handled=true;
    }
}
