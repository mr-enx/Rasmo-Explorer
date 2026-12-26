using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer : Window
{
    const string EmptyFolderMessage="This folder is empty.";
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int flag,ref int value,int size);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [STAThread]
    static void Main(string[] args) {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        var app=new Application();
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Theme.xaml"))
            app.Resources=(ResourceDictionary)XamlReader.Load(stream);
        Appearance.Start(app);
        app.Exit+=(_,_)=>BoardLayout.FinishCameras();
        string start=null;
        if(args.Length==2 && args[0]=="--folder") {
            if(!Directory.Exists(args[1])) {
                MessageBox.Show("Folder unavailable\n"+args[1],"Rasmo Explorer",MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            start=Path.GetFullPath(args[1]);
        } else if(args.Length>0 && Directory.Exists(args[0])) start=Files.Resolve(args[0],Environment.CurrentDirectory);
        app.Run(new Explorer(start,args.Contains("--board"),args.Contains("--masonry")));
    }

    sealed class Tab {
        public string Path;
        public Mode? ChosenMode,HomeMode;
        public Mode Mode => Path==Files.Home ? HomeMode??Mode.Tiles :
            ChosenMode==Mode.Board && System.IO.Path.IsPathRooted(Path) && !string.IsNullOrWhiteSpace(Filter) ? Mode.Details :
            ChosenMode??(Path==Files.PC ? Mode.Tiles : Mode.Details);
        public Stack<string> Back=new(),Forward=new();
        public string Filter="",Page="";
        public double Offset;
        public string[] Picks=Array.Empty<string>();
        public int Sort=Files.ModifiedSort;
        public bool Desc=true;
    }
    readonly List<Tab> tabs=new();
    Tab current;
    readonly StackPanel tabStrip=Row(),crumbs=Row(),nav=new(),info=new();
    readonly TextBox address=new(),search=new();
    readonly TextBlock hint=Text("",SystemFonts.IconFontSize,"BEBEBE"),status=Text("",12);
    readonly FileView files=new();
    readonly DockPanel root=new();
    readonly Border details=Box(null,"202020");
    Button back,forward,up;
    Entry[] entries=Array.Empty<Entry>();
    BoardLayout boardLayout;
    Entry[] drives=Array.Empty<Entry>();
    CancellationTokenSource loading;
    string empty;
    bool updating,drivesOpen=true;
    Popup menu;
    Explorer(string start,bool startOnBoard=false,bool startMasonry=false,Tab initialTab=null) {
        Title="Rasmo Explorer";
        Width=Math.Min(1200,SystemParameters.WorkArea.Width*.92);
        Height=Math.Min(790,SystemParameters.WorkArea.Height*.91);
        MinWidth=780;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=Color("202020");
        Foreground=Color("F3F3F3");
        FontFamily=SystemFonts.IconFontFamily;
        FontSize=SystemFonts.IconFontSize;
        UseLayoutRounding=true;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        WindowChrome.SetWindowChrome(this,new WindowChrome{
            // Keep DWM in charge of the window outline and shadow.
            CaptionHeight=36,ResizeBorderThickness=new Thickness(5),GlassFrameThickness=new Thickness(1),
            UseAeroCaptionButtons=false
        });
        SourceInitialized+=(_,_)=>{
            const int immersiveDarkMode=20,cornerPreference=33;
            var hwnd=new WindowInteropHelper(this).Handle;
            int dark=Appearance.Light?0:1,round=2;
            DwmSetWindowAttribute(hwnd,immersiveDarkMode,ref dark,4);
            DwmSetWindowAttribute(hwnd,cornerPreference,ref round,4);
        };
        void UpdateChrome() {
            int dark=Appearance.Light?0:1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,20,ref dark,4);
        }
        Appearance.Changed+=UpdateChrome;
        Closed+=(_,_)=>Appearance.Changed-=UpdateChrome;
        var shell=new DockPanel();
        StateChanged+=(_,_)=>shell.Margin=WindowState==WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        Content=shell;
        Put(shell,TitleBar(),Dock.Top);
        var body=new Grid();
        body.Children.Add(root);
        InitDocuments();
        shell.Children.Add(body);
        Put(root,Navigation(),Dock.Top);
        Put(root,Commands(),Dock.Top);
        Put(root,new Border{Height=1,Background=Color("111111")},Dock.Top);
        Put(root,StatusBar(),Dock.Bottom);
        var sidebar=new ScrollViewer{Content=nav,MinWidth=140,Width=Math.Max(140,ExplorerPreferences.Read("SidebarWidth")??194),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=Color("191919")};
        Put(root,sidebar);
        root.SizeChanged+=(_,_)=>sidebar.MaxWidth=Math.Max(140,root.ActualWidth*.45);
        var divider=new Border{Width=1,Background=Color("333333")};
        var grip=new Border{Width=7,Cursor=Cursors.SizeWE,Background=Brushes.Transparent,Child=divider};
        grip.MouseEnter+=(_,_)=>divider.Background=Color("60CDFF");
        grip.MouseLeave+=(_,_)=>divider.Background=Color("333333");
        double offset=0;
        grip.MouseLeftButtonDown+=(_,e)=>{
            offset=e.GetPosition(root).X-sidebar.ActualWidth;
            e.Handled=grip.CaptureMouse();
        };
        grip.MouseMove+=(_,e)=>{
            if(grip.IsMouseCaptured)
                sidebar.Width=Math.Max(sidebar.MinWidth,Math.Min(sidebar.MaxWidth,e.GetPosition(root).X-offset));
        };
        grip.MouseLeftButtonUp+=(_,_)=>{
            if(!grip.IsMouseCaptured) return;
            grip.ReleaseMouseCapture();
            ExplorerPreferences.Save(("SidebarWidth",(int)Math.Round(sidebar.Width)));
        };
        Put(root,grip);
        details.Width=280;
        details.Visibility=Visibility.Collapsed;
        InitPages();
        Put(root,details,Dock.Right);
        var workspace=new Grid();
        workspace.Children.Add(files);
        workspace.Children.Add(documents);
        root.Children.Add(workspace);
        files.Open=p=>Navigate(p);
        files.OpenInTab=p=>NewTab(p,activate:false);
        files.Transferred=Refresh;
        files.Sort=n=>SetSort(n);
        files.ViewChanged=mode=>{RememberView(mode);UpdateSelection();RenderPages();};
        files.Changed=()=>{
            if(!initialRead && files.SelectionCount>0)
                foreach(var other in tabs) if(other!=current) other.Picks=Array.Empty<string>();
            UpdateSelection();
        };
        Closing+=(_,e)=>{if(!e.Cancel) files.FinishHistory();};
        InitUpdates();
        Closed+=(_,_)=>{sizing?.Cancel();SaveSession();};
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        DpiChanged+=(_,args)=>{
            if(dpi==args.NewDpi.PixelsPerDip) return;
            dpi=args.NewDpi.PixelsPerDip;
            Dispatcher.InvokeAsync(()=>{if(IsLoaded && current!=null) {files.RefreshDpi();Tabs();}});
        };
        StateChanged+=(_,_)=>{
            if(WindowState==WindowState.Minimized) {TrimIcons();MediaCard.Trim();}
            else RequestUpdate();
        };
        Closed+=(_,_)=>{sidebarLoad?.Cancel();CancelSearch();files.StopMeasurements();};
        InitDrop();
        PreviewKeyDown+=Keys;
        MouseDown+=(_,e)=>{
            if(e.ChangedButton==MouseButton.XButton1) History(false);
            if(e.ChangedButton==MouseButton.XButton2) History(true);
        };
        Loaded+=async (_,_)=>{
            if(initialTab==null) StartTabs(start);
            else {
                tabs.Add(initialTab);
                Switch(initialTab);
                initialTab=null;
            }
            if(startMasonry) View(Mode.Masonry,remember:false);
            else if(startOnBoard) View(Mode.Board,remember:false);
            if(current.Path!=Files.PC && current.Path!=Files.Home) {
                var found=await Task.Run(Files.Drives);
                if(IsLoaded && !drives.SequenceEqual(found)) {drives=found;Sidebar();}
            }
        };
    }

    UIElement TitleBar() {
        var title=new DockPanel{Height=41,Background=Color("202020")};
        var controls=Row();
        WindowChrome.SetIsHitTestVisibleInChrome(controls,true);
        void Caption(string glyph,Action action,string tip) {
            var b=Btn(Glyph(glyph,10),action,tip,46);
            b.Height=32;
            b.VerticalAlignment=VerticalAlignment.Top;
            if(tip=="Close") {
                b.MouseEnter+=(_,_)=>b.Background=Color("C42B1C");
                b.MouseLeave+=(_,_)=>b.Background=Brushes.Transparent;
            }
            controls.Children.Add(b);
        }
        Caption("\uE921",()=>WindowState=WindowState.Minimized,"Minimize");
        Caption("\uE922",()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized,"Maximize / Restore");
        StateChanged+=(_,_)=>((Button)controls.Children[1]).Content=Glyph(WindowState==WindowState.Maximized?"\uE923":"\uE922",10);
        Caption("\uE8BB",Close,"Close");
        Put(title,controls,Dock.Right);
        tabStrip.HorizontalAlignment=HorizontalAlignment.Left;
        WindowChrome.SetIsHitTestVisibleInChrome(tabStrip,true);
        title.Children.Add(tabStrip.Space(8,7));
        title.SizeChanged+=(_,_)=>{if(current!=null) Tabs();};
        EnableTabDrop(title,controls);
        return title;
    }
    void Tabs() {
        tabStrip.Children.Clear();
        double width=Math.Min(240,Math.Max(54,(ActualWidth-205)/tabs.Count));
        foreach(var tab in tabs) {
            var bar=new DockPanel{Width=width,Background=Brushes.Transparent};
            var remove=Btn(Glyph("\uE8BB",10),()=>CloseTab(tab),"Close tab",Math.Min(32,width-30)).Space(0,0,4);
            remove.Style=(Style)FindResource("TabCloseButton");
            Put(bar,remove,Dock.Right);
            var label=Text(Files.Label(tab.Path));
            var content=new DockPanel();
            var icon=tab==current && BinLoading?BinSpinner():LocationIcon(tab.Path);
            Put(content,icon.Space(4,0,9));
            content.Children.Add(label);
            var select=Btn(content,()=>{ if(tab!=current) Switch(tab); },tab.Path);
            select.Style=(Style)FindResource("TabButton");
            EnableTabDrag(select,tab);
            TabMenu(select,tab);
            select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            bar.Children.Add(select);
            var resting=Color(tab==current?"272727":"202020");
            var bg=new Border{Child=bar,Background=resting,CornerRadius=new CornerRadius(8,8,0,0)};
            EnableLocationDrop(bg,tab.Path,()=>{if(tab!=current && tabs.Contains(tab)) Switch(tab);});
            bg.MouseEnter+=(_,_)=>bg.Background=Color("2D2D2D");
            bg.MouseLeave+=(_,_)=>bg.Background=resting;
            tabStrip.Children.Add(bg);
        }
        tabStrip.Children.Add(Btn(Glyph("\uE710",14),()=>NewTab(Files.Home),"New tab (Ctrl+T)",34).Space(4));
    }
    FrameworkElement LocationIcon(string path) => path switch {
        Files.Bin=>Glyph("\uE74D",16,"77CFFF"),
        Files.Home=>Glyph("\uE80F",16,"77CFFF"),
        Files.PC=>Glyph("\uE7F8",16,"7ACFFF"),
        _=>Icon(new Entry(path,"",true,""),16)
    };

    Button pinButton;
    static string PinLabel(bool pinned)=>pinned?"Unpin from Home":"Pin to Home";
    static string PinIcon(bool pinned)=>pinned?"\uE735":"\uE734";

    void UpdatePinButton() {
        var path=current.Path.TrimEnd('\\');
        bool available=Path.IsPathRooted(path) && !string.IsNullOrEmpty(Path.GetDirectoryName(path));
        pinButton.Visibility=available?Visibility.Visible:Visibility.Collapsed;
        if(!available) return;
        bool pinned=Files.IsPinned(path);
        pinButton.Content=Glyph(PinIcon(pinned),16,pinned?"FFD166":"DFDFDF");
        pinButton.ToolTip=PinLabel(pinned);
    }
    internal void AddPinCommand(AppMenu menu,string path) {
        bool pinned=Files.IsPinned(path);
        menu.AddCommand(PinLabel(pinned),PinIcon(pinned),()=>SetPin(path,!pinned));
    }
    void PinMenu(Button button,string path) {
        var menu=new AppMenu();
        AddPinCommand(menu,path);
        button.ContextMenu=menu;
    }
    void SetPin(string path,bool pinned) {
        try {Files.SetPinned(path,pinned);}
        catch(Exception ex) {
            MessageBox.Show(this,ex.Message,"Pinned folders",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        RefreshPins();
    }
    static void RefreshPins() {
        foreach(var window in Application.Current.Windows.OfType<Explorer>().Where(w=>w.current!=null).ToArray()) {
            if(window.current.Path==Files.Home) window.LoadPath();
            else {
                window.UpdatePinButton();
                window.Sidebar();
            }
        }
    }

    UIElement Navigation() {
        var band=new DockPanel{Height=48,Background=Color("2C2C2C")};
        back=Btn(Glyph("\uE72B"),()=>History(false),"Back (Alt+Left)",40);
        forward=Btn(Glyph("\uE72A"),()=>History(true),"Forward (Alt+Right)",40);
        up=Btn(Glyph("\uE74A"),Up,"Up (Alt+Up)",40);
        Put(band,Row(back,forward,up,Btn(Glyph("\uE72C"),Refresh,"Refresh (F5)",40)).Space(6,0,10));
        var find=new DockPanel{Height=32,Width=250};
        band.SizeChanged+=(_,_)=>find.Width=Math.Max(175,Math.Min(340,ActualWidth*.24));
        var lens=Btn(Glyph("\uE721",14),()=>{search.Focus();StartSearchNow();},"Search this folder and subfolders",34);
        var indexOption=new MenuItem{Header="Windows index first",IsCheckable=true};
        indexOption.Click+=(_,_)=>{
            useIndex=indexOption.IsChecked;
            if(treeHits!=null){CancelSearch();Display();StartSearchNow();}
        };
        lens.ContextMenu=new ContextMenu();
        lens.ContextMenu.Items.Add(indexOption);
        Put(find,lens,Dock.Right);
        var overlay=new Grid();
        overlay.Children.Add(hint.Space(12));
        overlay.Children.Add(search.Space(6));
        search.ToolTip="Search this folder and subfolders · Esc to clear";
        search.KeyDown+=(_,e)=>{
            if(e.Key==Key.Enter && current.Mode!=Mode.Board && Path.IsPathRooted(current.Path)){e.Handled=true;StartSearchNow();}
        };
        search.TextChanged+=(_,_)=>{
            hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            if(!updating && current!=null) {
                CancelSearch();
                current.Filter=search.Text;
                if(FullBoard && current.Mode!=Mode.Board) FullScreen();
                if(current.Mode==Mode.Board && files.Mode==Mode.Board) files.Find(current.Filter);
                else Display();
            }
        };
        find.Children.Add(overlay);
        Put(band,Box(find,"383838",5).Space(8,8,12,8),Dock.Right);
        pinButton=Btn(null,()=>{
            var path=current.Path.TrimEnd('\\');
            SetPin(path,!Files.IsPinned(path));
        },null,34);
        Put(band,pinButton,Dock.Right);
        Activated+=(_,_)=>{if(current!=null && Files.ReloadPins()) RefreshPins();};
        var location=new Grid{Height=32,ClipToBounds=true};
        location.Children.Add(crumbs.Space(4,0,4));
        location.Children.Add(address.Space(6));
        address.Visibility=Visibility.Collapsed;
        address.LostKeyboardFocus+=(_,_)=>EndEdit();
        address.KeyDown+=(_,e)=>{
            if(e.Key==Key.Enter) {
                try {Navigate(Files.Resolve(address.Text,current.Path));}
                catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException) {
                    MessageBox.Show(this,"Enter a valid folder path.","Rasmo Explorer");
                }
                e.Handled=true;
            }
        };
        var border=Box(location,"383838",5).Space(0,8,0,8);
        border.MouseLeftButtonDown+=(_,_)=>Edit();
        location.SizeChanged+=(_,_)=>{if(current!=null) Breadcrumbs();};
        band.Children.Add(border);
        return band;
    }
    void Edit() {
        address.Text=current.Path;
        crumbs.Visibility=Visibility.Collapsed;
        address.Visibility=Visibility.Visible;
        address.Focus();
        address.SelectAll();
    }
    void EndEdit() {
        address.Visibility=Visibility.Collapsed;
        crumbs.Visibility=Visibility.Visible;
    }
    void Breadcrumbs() {
        crumbs.Children.Clear();
        string path=current.Path;
        crumbs.Children.Add(LocationIcon(path).Space(8,0,8));
        var chain=new List<string>();
        for(string part=path;part!=null;part=Files.Parent(part)) chain.Add(part);
        chain.Reverse();
        double available=((Grid)crumbs.Parent).ActualWidth-86;
        var segments=new List<Button>();
        for(int i=chain.Count-1;i>=0;i--) {
            string target=chain[i];
            var b=Btn(Text(Files.Label(target)),()=>Navigate(target),target);
            b.MaxWidth=Math.Max(70,Math.Min(240,available));
            b.Measure(new Size(double.PositiveInfinity,32));
            available-=b.DesiredSize.Width+16;
            if(available<0 && segments.Count>0) {
                var more=Btn(Glyph("\uE712",13),null);
                more.IsEnabled=true;
                var parents=chain.Take(i+1).ToArray();
                more.Click+=(_,_)=>Menu(more,parents.Select(p=>Option(Files.Label(p),()=>Navigate(p))));
                segments.Add(more);
                break;
            }
            segments.Add(b);
        }
        segments.Reverse();
        foreach(var b in segments) {
            crumbs.Children.Add(Glyph("\uE76C",10,"C6C6C6").Space(2,0,2));
            crumbs.Children.Add(b);
        }
    }

    readonly HashSet<string> expandedPaths=new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource sidebarLoad;

    static int TreeIndent(int depth)=>10+Math.Min(depth,5)*14;

    void AddBranch(StackPanel parent,Button link,string path,int depth,CancellationToken token) {
        var row=new DockPanel();
        var arrow=Glyph("\uE76C",10);
        var toggle=new Button{Content=arrow,Width=24}.Space(TreeIndent(depth));
        Put(row,toggle);
        row.Children.Add(link);
        parent.Children.Add(row);
        var children=new StackPanel();
        parent.Children.Add(children);
        CancellationTokenSource branch=null;
        toggle.Click+=(_,_)=>{
            if(!expandedPaths.Add(path)) expandedPaths.Remove(path);
            Update();
        };
        void Update() {
            bool open=expandedPaths.Contains(path);
            arrow.Text=open?"\uE70D":"\uE76C";
            toggle.ToolTip=(open?"Collapse ":"Expand ")+(depth==0?"drive":"folder");
            if(open) {
                branch=CancellationTokenSource.CreateLinkedTokenSource(token);
                LoadSidebarChildren(path,children,depth+1,branch.Token);
            } else {
                branch?.Cancel();
                branch?.Dispose();
                branch=null;
                children.Children.Clear();
            }
        }
        Update();
    }

    async void LoadSidebarChildren(string path,StackPanel panel,int depth,CancellationToken token) {
        int indent=TreeIndent(depth)+24;
        var message=Text("Loading\u2026",12,"AAAAAA").Space(indent,6,0,6);
        panel.Children.Add(message);
        try {
            var children=await Task.Run(()=>{
                var list=Files.Read(path,token);
                Files.Sort(list,0,false);
                return list;
            },token);
            if(token.IsCancellationRequested) return;
            if(children.Length==0) {message.Text=depth==1?"Empty drive":"Empty folder";return;}
            panel.Children.Clear();
            int count=0;
            foreach(var child in children) {
                if(token.IsCancellationRequested) return;
                var line=new DockPanel();
                Put(line,Icon(child,16).Space(child.Folder?0:indent,0,8));
                line.Children.Add(Text(child.Name));
                var button=Btn(line,()=>files.OpenEntry(child),child.Path);
                button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                if(child.Folder) {
                    PinMenu(button,child.Path);
                    EnableLocationDrop(button,child.Path,()=>{if(!Files.Same(current.Path,child.Path)) Navigate(child.Path);});
                    if(Files.Same(current.Path,child.Path)) button.Background=Color("333333");
                    AddBranch(panel,button,child.Path,depth,token);
                } else panel.Children.Add(button);
                if(++count%50==0) await System.Windows.Threading.Dispatcher.Yield();
            }
        } catch(OperationCanceledException) {}
          catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            message.Text=depth==1?"Drive unavailable":"Folder unavailable";
            message.ToolTip=ex.Message;
        }
    }

    void Sidebar() {
        sidebarLoad?.Cancel();
        sidebarLoad?.Dispose();
        sidebarLoad=new();
        nav.Children.Clear();
        nav.Margin=new Thickness(6,9,6,0);
        Button SidebarLink(FrameworkElement content,string path,string tip=null) {
            var button=Btn(content,()=>Navigate(path),tip);
            EnableLocationDrop(button,path,()=>{if(!Files.Same(current.Path,path)) Navigate(path);});
            button.PreviewMouseDown+=(_,e)=>{
                if(e.ChangedButton!=MouseButton.Middle) return;
                e.Handled=true;
                NewTab(path,activate:false);
            };
            return button;
        }
        void Link(string path,string name,int indent,bool pinned=false,bool drive=false) {
            var line=new DockPanel();
            Put(line,LocationIcon(path).Space(indent,0,10));
            if(pinned) Put(line,Glyph(PinIcon(true),12,"FFD166").Space(4,0,6),Dock.Right);
            line.Children.Add(Text(name));
            var b=SidebarLink(line,path,path);
            if(pinned) {PinMenu(b,path);OrderPin(b,path);}
            if(path.Length==3 && path[1]==':') b.PreviewMouseRightButtonUp+=(_,e)=>{
                e.Handled=true;
                var options=DriveTools.Menu(this,path,()=>Navigate(path));
                options.PlacementTarget=b;
                options.IsOpen=true;
            };
            b.Cursor=Cursors.Hand;
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            if(Files.Same(current.Path,path)) b.Background=Color("333333");
            if(!drive) {nav.Children.Add(b);return;}
            AddBranch(nav,b,path,0,sidebarLoad.Token);
        }
        Link(Files.Home,"Home",18);
        Link(Files.Bin,Files.Bin,18);
        nav.Children.Add(Line().Space(8,9,8,9));
        foreach(var p in Files.Pins.Where(f=>f.Path.Length>0)) Link(p.Path,p.Name,18,true);
        nav.Children.Add(Line().Space(8,9,8,9));
        var pc=new DockPanel{Cursor=Cursors.Hand,ForceCursor=true};
        Put(pc,Btn(Glyph(drivesOpen?"\uE70D":"\uE76C",10),()=>{drivesOpen=!drivesOpen;Sidebar();},"Show drives",24));
        var computer=SidebarLink(Row(LocationIcon(Files.PC),Text(Files.PC).Space(10)),Files.PC);
        computer.Padding=new Thickness(1,0,0,0);
        computer.HorizontalContentAlignment=HorizontalAlignment.Left;
        pc.Children.Add(computer);
        if(current.Path==Files.PC) pc.Background=Color("333333");
        nav.Children.Add(pc);
        if(drivesOpen) foreach(var drive in drives) Link(drive.Path,drive.Name,0,drive:true);
    }

    void NewTab(string path,bool activate=true) {
        var tab=new Tab{Path=path};
        var view=ExplorerPreferences.Read("ViewMode");
        if(view is int mode && Enum.IsDefined(typeof(Mode),mode)) tab.ChosenMode=(Mode)mode;
        var sort=ExplorerPreferences.Read("SortField");
        if(sort is int field && field>=0 && field<FileView.Fields.Length) tab.Sort=field;
        tab.Desc=ExplorerPreferences.Read("SortDescending")!=0;
        tabs.Add(tab);
        if(activate) Switch(tab);
        else Tabs();
    }
    void CloseTab(Tab tab) {
        int i=tabs.IndexOf(tab);
        if(i<0) return;
        if(tabs.Count==1) {Close();return;}
        tabs.Remove(tab);
        if(tab==current) Switch(tabs[Math.Min(i,tabs.Count-1)]);
        else Tabs();
    }
    void Switch(Tab tab) {CaptureTab();current=tab;LoadPath();}
    void Navigate(string path) {
        CaptureTab();
        if(!Files.Same(path,current.Path)) {
            current.Back.Push(current.Path);
            current.Forward.Clear();
        }
        current.Filter="";
        current.Path=path;
        current.Picks=Array.Empty<string>();current.Page="";
        offsets.TryGetValue(path,out current.Offset);
        LoadPath();
    }
    void Up() {
        var parent=Files.Parent(current.Path);
        if(parent!=null) Navigate(parent);
    }
    void History(bool next) {
        var stack=next?current.Forward:current.Back;
        if(stack.Count==0) return;
        CaptureTab();
        (next?current.Back:current.Forward).Push(current.Path);
        current.Path=stack.Pop();
        current.Picks=Array.Empty<string>();current.Page="";
        offsets.TryGetValue(current.Path,out current.Offset);
        current.Filter="";
        LoadPath();
    }
    void Refresh()=>LoadPath(preserve:true);
    async void LoadPath(bool preserve=false,string editPath=null) {
        CancelSearch();
        if(FullBoard && current.Mode!=Mode.Board) FullScreen();
        SetFileMode();
        revealPath=null;
        if(!preserve) boardPage=current.Page;
        LoadPages();
        partialPage=null;
        loading?.Cancel();
        loading?.Dispose();
        loading=new();
        var token=loading.Token;
        var path=current.Path;
        WatchFolder(path);
        Title=Files.Label(path)+" - Rasmo Explorer";
        if(editPath!=null) current.Filter="";
        updating=true;
        search.Text=current.Filter;
        hint.Text="Search "+Files.Label(path);
        updating=false;
        EndEdit();
        back.IsEnabled=current.Back.Count>0;
        forward.IsEnabled=current.Forward.Count>0;
        up.IsEnabled=Files.Parent(path)!=null;
        Tabs();
        Sidebar();
        UpdatePinButton();
        Breadcrumbs();
        if(!preserve) boardLayout=null;
        if(path==Files.Bin) {
            await LoadBinAsync(token,preserve);
            if(!preserve && !token.IsCancellationRequested) RestorePosition();
            return;
        }
        if(!preserve) {
            entries=Array.Empty<Entry>();
            empty="Working on it…";
            Display();
        }
        BoardLayout prepared=null;
        try {
            int field=current.Sort;
            bool desc=current.Desc;
            void Preview(Entry[] page) {
                Files.Sort(page,field,desc);
                Dispatcher.InvokeAsync(()=>{
                    if(token.IsCancellationRequested || !initialRead || current.Mode==Mode.Board || entries.Length!=0 ||
                       current.Filter.Length!=0 || current.Sort!=field || current.Desc!=desc) return;
                    entries=partialPage=page;
                    RememberOrder(page,page,field,desc);
                    Display();
                },System.Windows.Threading.DispatcherPriority.Background);
            }
            var pageId=boardPage;
            int columns=files.BoardColumns;
            bool prepareBoard=!preserve && current.Mode==Mode.Board;
            Action<Entry[]> first=preserve || current.Mode==Mode.Board ? null : Preview;
            var result=await Task.Run(()=>{
                var list=Files.ReadFolder(path,token,first);
                token.ThrowIfCancellationRequested();
                var order=Order(list,field,desc,path);
                token.ThrowIfCancellationRequested();
                var layout=prepareBoard ? new BoardLayout(path,order,columns,page:pageId) : null;
                return (list,order,layout);
            },token);
            if(token.IsCancellationRequested) return;
            entries=result.list;
            if(current.Mode==Mode.Board && pageId==boardPage && field==current.Sort && desc==current.Desc && columns==files.BoardColumns)
                prepared=result.layout;
            RememberOrder(entries,result.order,field,desc);
            if(path==Files.PC || path==Files.Home) {
                drives=entries.Where(d=>Path.GetDirectoryName(d.Path)==null).ToArray();
                Sidebar();
            }
            empty=EmptyFolderMessage;
        } catch(OperationCanceledException) {return;}
          catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            if(token.IsCancellationRequested) return;
            entries=Array.Empty<Entry>();
            empty=ex is UnauthorizedAccessException ? "Access to this folder is denied." : "This location is unavailable.";
        }
        partialPage=null;
        initialRead=false;
        boardLayout=prepared;
        if(preserve || (files.SelectionCount>0 && files.Count>0 && current.Mode!=Mode.Board)) files.RefreshVisible(()=>Display(true));
        else Display(prepared:prepared);
        if(!preserve) RestorePosition();
        if(editPath!=null) files.RenameAdded(editPath);
        RenderPages();
        UpdateSelection();
    }
    Entry[] ordered,orderSource,partialPage;
    int orderField,sortRequest;
    bool orderDescending;
    // Reuse a previous order only after a fresh scan confirms all metadata.
    // Weak references allow memory pressure to evict both arrays immediately.
    readonly List<(string Path,int Field,bool Desc,WeakReference<Entry[]> Input,WeakReference<Entry[]> Sorted)> recent=new();
    Entry[] Order(Entry[] source,int field,bool desc,string path) {
        bool cacheable=source.Length>=256 && Path.IsPathRooted(path);
        if(cacheable) {
            lock(recent) foreach(var item in recent) {
                if(item.Path==path && item.Field==field && item.Desc==desc &&
                   item.Input.TryGetTarget(out var old) && item.Sorted.TryGetTarget(out var sorted) &&
                   source.SequenceEqual(old)) return sorted;
            }
        }
        var result=(Entry[])source.Clone();
        Files.Sort(result,field,desc);
        if(cacheable) lock(recent) {
            if(recent.Count>=6) recent.RemoveAt(0);
            recent.Add((path,field,desc,new(source),new(result)));
        }
        if(path==Files.Home) result=result.OrderBy(f=>Array.IndexOf(Files.Pins,f) is int index && index>=0?index:int.MaxValue).ToArray();
        return result;
    }
    void RememberOrder(Entry[] source,Entry[] result,int field,bool desc) {
        orderSource=source;ordered=result;orderField=field;orderDescending=desc;
    }
    Entry[] SortedEntries() {
        if(orderSource!=entries || orderField!=current.Sort || orderDescending!=current.Desc)
            RememberOrder(entries,Order(entries,current.Sort,current.Desc,current.Path),current.Sort,current.Desc);
        return ordered;
    }
    async void SetSort(int field,bool? desc=null) {
        int request=++sortRequest;
        bool descending=desc??(field==current.Sort && !current.Desc);
        if(entries.Length>2048) {
            var source=entries;
            var path=current.Path;
            var token=loading.Token;
            var result=await Task.Run(()=>Order(source,field,descending,path));
            if(token.IsCancellationRequested || request!=sortRequest) return;
            if(source==entries) RememberOrder(source,result,field,descending);
        }
        current.Desc=descending;
        current.Sort=field;
        ExplorerPreferences.Save(("SortField",current.Sort),("SortDescending",current.Desc?1:0));
        Display(true);
    }
    void Display(bool preserve=false,BoardLayout prepared=null) {
        if(entries==partialPage && current.Mode==Mode.Board) entries=Array.Empty<Entry>();
        var sorted=SortedEntries();
        if(prepared==null && current.Mode==Mode.Board && (sorted.Length>0 || empty==EmptyFolderMessage || empty=="Recycle Bin is empty.") && (boardLayout==null || !boardLayout.Saved))
            boardLayout=new BoardLayout(current.Path,sorted,files.BoardColumns,page:boardPage);
        if(current.Mode!=Mode.Board && Path.IsPathRooted(current.Path) && !string.IsNullOrWhiteSpace(current.Filter)) {
            SearchTree(sorted,preserve);
            return;
        }
        CancelSearch();
        var filtered=current.Mode==Mode.Board || current.Filter.Length==0 ? sorted : Files.Filter(sorted,current.Filter);
        files.HighlightNames=current.Filter.Length>0 && current.Mode!=Mode.Board?new NameQuery(current.Filter):null;
        files.Show(filtered,current.Mode,current.Sort,current.Desc,entries.Length>0?"No items match your search.":empty,preserve,
            current.Mode==Mode.Board ? boardLayout : null,current.Path==Files.Home);
        if(current.Mode==Mode.Board && current.Filter.Length>0) files.Find(current.Filter);
    }
}
