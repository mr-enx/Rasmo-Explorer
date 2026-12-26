using System;
using System.IO;
using System.Data.OleDb;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Security.Cryptography;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed class NameQuery {
    internal static string Fold(string value)=>value.Replace('ي','ی').Replace('ك','ک').Replace('ى','ی')
        .Replace("\u200C","").Replace("\u200D","").Replace(" ","").Replace("\u0640","");
    readonly string[][] clauses;
    readonly string[] positive;
    internal NameQuery(string raw) {
        var groups=new List<List<string>>{new()};
        bool exclude=false;
        foreach(Match token in Regex.Matches(raw,"-?\"[^\"]*\"|\\S+")) {
            string word=token.Value;
            if(word.Equals("OR",StringComparison.OrdinalIgnoreCase) || word=="|"){groups.Add(new());continue;}
            if(word.Equals("AND",StringComparison.OrdinalIgnoreCase)) continue;
            if(word.Equals("NOT",StringComparison.OrdinalIgnoreCase)){exclude=true;continue;}
            word=Fold(word.Replace("\"",""));
            if(word.Length>0 && word!="-") groups.Last().Add((exclude?"-":"")+word);
            exclude=false;
        }
        clauses=groups.Where(g=>g.Count>0).Select(g=>g.ToArray()).ToArray();
        positive=clauses.SelectMany(g=>g).Where(w=>w[0]!='-').Distinct().ToArray();
    }
    internal bool Accept(string text) {
        var name=Fold(text);
        foreach(var group in clauses) {
            bool ok=true;
            foreach(var w in group) {
                bool exclude=w[0]=='-';
                if((name.IndexOf(exclude?w.Substring(1):w,StringComparison.OrdinalIgnoreCase)>=0)==exclude){ok=false;break;}
            }
            if(ok) return true;
        }
        return clauses.Length==0;
    }
    internal void Highlight(TextBlock label,string text) {
        if(positive.Length==0) return;
        var folded=Fold(text);
        var marks=new bool[folded.Length];
        foreach(var word in positive) for(int i=0;(i=folded.IndexOf(word,i,StringComparison.OrdinalIgnoreCase))>=0;i+=word.Length)
            for(int j=i;j<i+word.Length;j++) marks[j]=true;
        label.Inlines.Clear();
        int start=0,k=0;bool on=false;
        for(int i=0;i<=text.Length;i++) {
            if(i<text.Length && " \u200C\u200D\u0640".Contains(text[i])) continue;
            bool next=i<text.Length && marks[k++];
            if(i<text.Length && next==on) continue;
            if(i>start) {
                var run=new Run(text.Substring(start,i-start));
                if(on){run.Background=Color("805513","FFE086");run.Foreground=Color("FFFFFF","181818");}
                label.Inlines.Add(run);
            }
            on=next;start=i;
        }
    }
}

record Found(string Path,string Detail,NameQuery Query);
sealed class FoundRow:StackPanel {
    public FoundRow() {
        var name=Text("",14);var path=Text("",12,"B0B9C1");
        Children.Add(name);Children.Add(path);
        Margin=new Thickness(6,4,6,4);
        DataContextChanged+=(_,e)=>{
            if(e.NewValue is not Found hit) return;
            name.Text=System.IO.Path.GetFileName(hit.Path);
            hit.Query?.Highlight(name,name.Text);
            path.Text=hit.Detail+hit.Path;ToolTip=hit.Path;
        };
    }
}

static class Scan {
    static bool Allowed(FileSystemInfo f) {
        var flags=f.Attributes;
        return !Files.Same(f.Name,FolderData.Name) && (flags&FileAttributes.ReparsePoint)==0 &&
            ((flags&FileAttributes.Hidden)==0 || Files.ShowHidden && ((flags&FileAttributes.System)==0 || Files.ShowSystem));
    }
    internal static IEnumerable<FileSystemInfo> Walk(string root,CancellationToken cancel,Action skipped,bool all=false,bool breadthFirst=false) {
        var stack=new LinkedList<string>();stack.AddFirst(root);
        while(stack.Count>0) {
            cancel.ThrowIfCancellationRequested();
            IEnumerator<FileSystemInfo> it;
            try {
                var path=stack.First.Value;stack.RemoveFirst();
                var directory=new DirectoryInfo(path);
                if(Files.Same(directory.Name,FolderData.Name) || (directory.Attributes&FileAttributes.ReparsePoint)!=0) continue;
                it=directory.EnumerateFileSystemInfos().GetEnumerator();
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {skipped();continue;}
            using(it) while(true) {
                cancel.ThrowIfCancellationRequested();
                FileSystemInfo file;
                try {
                    if(!it.MoveNext()) break;
                    file=it.Current;
                    if(all ? (file.Attributes&FileAttributes.ReparsePoint)!=0 : !Allowed(file)) continue;
                    if(file is DirectoryInfo) {
                        if(breadthFirst) stack.AddLast(file.FullName);else stack.AddFirst(file.FullName);
                    }
                } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {skipped();break;}
                yield return file;
            }
        }
    }
    internal static long Size(string path,CancellationToken token,Action skipped) {
        if(File.Exists(path)) return new FileInfo(path).Length;
        long total=0;
        foreach(var f in Walk(path,token,skipped,true).OfType<FileInfo>()) {
            try {total+=f.Length;}catch(IOException){skipped();}
        }
        return total;
    }
    // Index hits arrive first. A disk pass fills gaps in non-indexed directories.
    internal static void Index(string root,NameQuery query,Action<string> add,CancellationToken token) {
        if(root.StartsWith(@"\\") || root.Length<3) return;
        using var conn=new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
        conn.Open();
        var scope="file:"+root.Replace('\\','/').TrimEnd('/').Replace("'","''")+"/";
        using var cmd=new OleDbCommand("SELECT System.ItemPathDisplay FROM SYSTEMINDEX WHERE SCOPE='"+scope+"'",conn);
        using var stop=token.Register(()=>{try{cmd.Cancel();}catch(Exception){}});
        using var reader=cmd.ExecuteReader();
        var prefix=root.TrimEnd('\\')+"\\";
        while(reader.Read()) {
            token.ThrowIfCancellationRequested();
            if(reader[0] is not string path || !path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) ||
                !query.Accept(Path.GetFileName(path))) continue;
            var parts=path.Substring(prefix.Length).Split('\\');
            string current=root;bool valid=true;
            foreach(var part in parts) {
                current=Path.Combine(current,part);
                FileSystemInfo item=Directory.Exists(current)?new DirectoryInfo(current):new FileInfo(current);
                if(!item.Exists || !Allowed(item)){valid=false;break;}
            }
            if(valid) add(path);
        }
    }
    internal static void Duplicates(IEnumerable<FileSystemInfo> source,Action<Found> emit,CancellationToken token,Action skipped) {
        var sizes=new Dictionary<long,List<FileInfo>>();
        foreach(var f in source.OfType<FileInfo>()) {
            try {
                if(!sizes.TryGetValue(f.Length,out var list)) sizes[f.Length]=list=new();
                list.Add(f);
            } catch(IOException){skipped();}
        }
        int number=0;
        var buffer=new byte[131072];
        foreach(var list in sizes.Values.Where(l=>l.Count>1)) {
            var hashes=new Dictionary<string,List<FileInfo>>();
            foreach(var f in list) {
                token.ThrowIfCancellationRequested();
                try {
                    using var input=File.OpenRead(f.FullName);
                    using var sha=SHA256.Create();
                    int n;
                    while((n=input.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();sha.TransformBlock(buffer,0,n,buffer,0);}
                    sha.TransformFinalBlock(Array.Empty<byte>(),0,0);
                    var hash=Convert.ToBase64String(sha.Hash);
                    if(!hashes.TryGetValue(hash,out var matches)) hashes[hash]=matches=new();
                    matches.Add(f);
                } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {skipped();}
            }
            foreach(var group in hashes.Values.Where(g=>g.Count>1)){
                number++;
                foreach(var f in group) emit(new(f.FullName,$"Group {number} · {FileView.Bytes(f.Length)}   ",null));
            }
        }
    }
}

sealed partial class Explorer {
    CancellationTokenSource treeRequest;
    TaskCompletionSource<bool> searchDelay;
    Entry[] searchSource,treeHits;
    int treeSort;
    bool treeDesc,useIndex;
    string searchState="";
    void CancelSearch() {
        treeRequest?.Cancel();
        treeRequest=null;
        searchDelay=null;
        searchSource=treeHits=null;
        searchState="";
    }
    void StartSearchNow()=>searchDelay?.TrySetResult(true);
    void SearchTree(Entry[] sorted,bool preserve) {
        if(searchSource==sorted && treeSort==current.Sort && treeDesc==current.Desc) {
            ShowHits(treeHits,preserve);
            return;
        }
        CancelSearch();
        searchSource=sorted;
        treeSort=current.Sort;treeDesc=current.Desc;
        var query=new NameQuery(current.Filter);
        files.HighlightNames=query;
        string root=current.Path;
        treeHits=sorted.Where(f=>query.Accept(f.SearchName)).Select(f=>f with {OriginalFolder=root}).ToArray();
        searchState="Searching…";
        ShowHits(treeHits,preserve);
        searchDelay=new();
        treeRequest=new();
        RunSearch(root,query,treeRequest,searchDelay.Task,treeSort,treeDesc,useIndex,treeHits);
    }
    void ShowHits(Entry[] hits,bool preserve) {
        treeHits=hits;
        var offset=files.Offset;
        files.Show(hits,current.Mode,current.Sort,current.Desc,searchState=="Searching…"?searchState:
            searchState.StartsWith("Search failed")?searchState:"No items match your search.",preserve,null);
        if(preserve) files.Restore(offset,Array.Empty<string>());
    }
    async void RunSearch(string root,NameQuery query,CancellationTokenSource request,Task immediate,
                         int field,bool desc,bool indexed,Entry[] local) {
        var token=request.Token;
        int skipped=0;
        bool unavailable=false;
        try {
            await Task.WhenAny(Task.Delay(260,token),immediate);
            token.ThrowIfCancellationRequested();
            searchDelay=null;
            var found=await Task.Run(()=>{
                var hits=new List<Entry>(local);
                var seen=new HashSet<string>(local.Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
                var types=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                var clock=System.Diagnostics.Stopwatch.StartNew();
                int published=local.Length;
                Entry[] Snapshot() {
                    var copy=hits.ToArray();
                    Files.Sort(copy,field,desc);
                    return copy;
                }
                void Preview() {
                    if(hits.Count==published || clock.ElapsedMilliseconds<180 || published>=4096) return;
                    var batch=Snapshot();
                    Dispatcher.Invoke(()=>{
                        if(!token.IsCancellationRequested) ShowHits(batch,true);
                    },System.Windows.Threading.DispatcherPriority.Background);
                    published=batch.Length;clock.Restart();
                }
                void Add(FileSystemInfo f) {
                    token.ThrowIfCancellationRequested();
                    try {
                        if(!seen.Add(f.FullName)) return;
                        var item=Files.FromInfo(f,types,Files.ShowHidden,Files.Extensions);
                        if(item!=null) hits.Add(item with {OriginalFolder=Path.GetDirectoryName(item.Path)});
                    } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {skipped++;}
                }
                if(indexed) try { Scan.Index(root,query,path=>{
                    Add(Directory.Exists(path)?new DirectoryInfo(path):new FileInfo(path));Preview();
                },token); } catch(Exception ex) when(ex is not OperationCanceledException){unavailable=true;}
                foreach(var f in Scan.Walk(root,token,()=>skipped++,breadthFirst:true)) {
                    if(query.Accept(f.Name)) Add(f);
                    Preview();
                }
                token.ThrowIfCancellationRequested();
                return Snapshot();
            },token);
            token.ThrowIfCancellationRequested();
            searchState=(skipped==0?"":$"{skipped} skipped")+(unavailable?" Index unavailable":"");
            ShowHits(found,true);
        } catch(OperationCanceledException) {}
          catch(Exception ex) {
            if(!token.IsCancellationRequested) {
                searchState="Search failed · "+ex.Message;
                ShowHits(treeHits,true);
            }
        } finally {
            if(request==treeRequest) treeRequest=null;
            request.Dispose();
        }
    }

    void FindDuplicates() {
        string root=current.Path;
        if(!Path.IsPathRooted(root)){MessageBox.Show(this,"Open a folder or drive first.");return;}
        var pane=new DockPanel{Margin=new Thickness(14)};
        var win=new Window{Owner=this,Title="Duplicate files"+" · "+root,
            Width=720,Height=510,MinWidth=500,MinHeight=300,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Color("202020"),Foreground=Color("F3F3F3"),Content=pane};
        var list=new ListBox{Background=Color("292929"),BorderThickness=new Thickness(0),ItemContainerStyle=(Style)FindResource("DetailRow"),
            ItemTemplate=new DataTemplate{VisualTree=new FrameworkElementFactory(typeof(FoundRow))}};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        var state=Text("Ready",12,"B0B9C1");
        CancellationTokenSource request=null;
        var stop=Btn("Stop",()=>request?.Cancel(),null,64);
        Button run=null;
        run=Btn("Scan",Start,null,80);
        var bar=new DockPanel();
        Put(bar,stop.Space(6),Dock.Right);Put(bar,run.Space(6),Dock.Right);
        bar.Children.Add(Text("Compare file contents · Read only"));
        Put(pane,bar,Dock.Top);
        void Reveal(){if(list.SelectedItem is Found hit) {win.Close();ShowLocation(hit.Path);}}
        var footer=new DockPanel();
        Put(footer,Btn("Open file location",Reveal),Dock.Right);footer.Children.Add(state);
        Put(pane,footer.Space(0,8),Dock.Bottom);pane.Children.Add(list);
        list.MouseDoubleClick+=(_,e)=>{if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject)!=null) Reveal();};
        list.KeyDown+=(_,e)=>{if(e.Key==Key.Enter) Reveal();};
        win.Closed+=(_,_)=>request?.Cancel();
        win.Show();Start();
        async void Start(){
            run.IsEnabled=false;stop.IsEnabled=true;list.Items.Clear();
            request=new();var token=request.Token;
            int skipped=0,visited=0;
            state.Text="Scanning…";
            try {
                await Task.Run(()=>{
                    var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var batch=new List<Found>();
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    void Flush(){
                        token.ThrowIfCancellationRequested();
                        Dispatcher.Invoke(()=>{
                            if(token.IsCancellationRequested) return;
                            foreach(var result in batch) list.Items.Add(result);
                            state.Text=$"{list.Items.Count:N0} matches · {visited:N0} checked";
                        },System.Windows.Threading.DispatcherPriority.Background);
                        batch.Clear();clock.Restart();
                    }
                    void Emit(Found hit){
                        token.ThrowIfCancellationRequested();
                        if(!seen.Add(hit.Path)) return;
                        batch.Add(hit);
                        if(batch.Count>=80 || clock.ElapsedMilliseconds>130) Flush();
                    }
                    var source=Scan.Walk(root,token,()=>skipped++).Where(f=>{
                        visited++;if(clock.ElapsedMilliseconds>200) Flush();return true;
                    });
                    Scan.Duplicates(source,Emit,token,()=>skipped++);
                    Flush();
                },token);
                state.Text=$"{list.Items.Count:N0} matches · {skipped} skipped";
            } catch(OperationCanceledException){state.Text=$"Stopped · {list.Items.Count:N0} matches";}
              catch(Exception ex){state.Text=ex.Message;}
            finally {run.IsEnabled=true;stop.IsEnabled=false;request.Dispose();request=null;}
        }
    }
}
