using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

sealed partial class Explorer
{
    readonly Grid documents=new(){Visibility=Visibility.Collapsed,Background=Color("101820")};
    readonly WebView2 web=new();
    readonly JavaScriptSerializer json=new(){MaxJsonLength=70*1024*1024};
    readonly DispatcherTimer autosave=new(){Interval=TimeSpan.FromMilliseconds(350)};
    readonly Dictionary<string,string> drafts=new();
    readonly Dictionary<string,string> opened=new(),documentStamps=new();
    bool closeReady,closingEditor;
    string closeRequest;
    async void DrainEditor() {
        if(closingEditor) return;
        closingEditor=true;
        var id=closeRequest=Guid.NewGuid().ToString("N");
        web.IsEnabled=false;
        try {
            SendEditor(new {action="drain",id});
            await System.Threading.Tasks.Task.Delay(5000);
            if(closeRequest!=id) return;
        } catch(Exception ex) {System.Diagnostics.Debug.WriteLine(ex);}
        if(closeRequest==id) {
            closeRequest=null;closingEditor=false;web.IsEnabled=true;
            if(MessageBox.Show(this,"The editor did not respond. Close without the latest changes?","Documents",
                MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes) FinishClose();
        }
    }
    void FinishClose() {
        closeRequest=null;closingEditor=false;closeReady=true;
        Dispatcher.InvokeAsync(Close);
    }
    string documentRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RasmoExplorer","Documents");
    string documentPage="";
    string activeDocument;
    bool webReady,initializing,refreshAfterExport;
    const string EditorPage="https://editor.rasmo.invalid/index.html";

    Action setEditorTheme;
    void InitDocuments() {
        void EditorTheme() {
            web.DefaultBackgroundColor=Appearance.Light?System.Drawing.Color.White:System.Drawing.Color.FromArgb(16,24,32);
            if(web.CoreWebView2!=null)
                web.CoreWebView2.Profile.PreferredColorScheme=Appearance.Light?CoreWebView2PreferredColorScheme.Light:CoreWebView2PreferredColorScheme.Dark;
        }
        EditorTheme();
        Appearance.Changed+=EditorTheme;
        Closed+=(_,_)=>Appearance.Changed-=EditorTheme;
        setEditorTheme=EditorTheme;
        documents.Children.Add(Text("Opening document…",15,"475569").Space(30));
        documents.Children.Add(web);
        autosave.Tick+=(_,_)=>AutoSave();
        Closing+=(_,e)=>{
            if(jobs.Count>0) {e.Cancel=true;MessageBox.Show(this,"Wait for queued transfers to finish.","File transfers");return;}
            if(webReady && !closeReady) {e.Cancel=true;DrainEditor();return;}
            if(!FlushDocuments()) {
                e.Cancel=MessageBox.Show(this,"Your document could not be saved. Close without saving?","Documents",
                    MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes;
            }
            if(e.Cancel) {closeReady=false;web.IsEnabled=true;}
        };
        Closed+=(_,_)=>{closeRequest=null;autosave.Stop();web.Dispose();};

    }

    void SetFileMode() {
        if(activeDocument==null) return;
        if(webReady && activeDocument!=null) SendEditor(new { action="hide" });
        activeDocument=null;
        FlushDocuments();
        files.Visibility=Visibility.Visible;
        documents.Visibility=Visibility.Collapsed;
        EditorMemory(true);
        files.NavigationTools.Visibility=Visibility.Visible;
        UpdateSelection();
        if(refreshAfterExport) {refreshAfterExport=false;Refresh();}
    }

    void EditorMemory(bool inactive) {
        if(!webReady) return;
        try {
            web.CoreWebView2.MemoryUsageTargetLevel=inactive?CoreWebView2MemoryUsageTargetLevel.Low:CoreWebView2MemoryUsageTargetLevel.Normal;
        } catch(Exception ex) when(ex is NotImplementedException or System.Runtime.InteropServices.COMException or NotSupportedException) {
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
    }

    static string DocumentKey(string folder)=>FolderData.Hash(folder.TrimEnd('\\'));

    async void ShowDocument(string page="") {
        if(current==null || current.Path==Files.Home || current.Path==Files.PC || current.Path==Files.Bin) return;
        SetFileMode();
        documentPage=page;
        if(!Directory.Exists(current.Path)) {
            MessageBox.Show(this,"Open an available folder first.","Documents");
            return;
        }
        activeDocument=DocumentKey(current.Path)+page;
        files.Visibility=Visibility.Collapsed;
        documents.Visibility=Visibility.Visible;
        EditorMemory(false);
        UpdateSelection();
        RenderPages();
        try {
            if(webReady) {OpenEditorPage();return;}
            if(initializing) return;
            initializing=true;
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(documentRoot,"WebView"));
            await web.EnsureCoreWebView2Async(env);
            var browser=web.CoreWebView2;
            setEditorTheme();
            browser.Settings.AreHostObjectsAllowed=false;
            browser.Settings.IsStatusBarEnabled=false;
            browser.Settings.AreDefaultContextMenusEnabled=false;
            browser.Settings.IsZoomControlEnabled=false;
            browser.SetVirtualHostNameToFolderMapping("editor.rasmo.invalid",Path.Combine(Path.GetDirectoryName(typeof(Explorer).Assembly.Location),"editor"),CoreWebView2HostResourceAccessKind.DenyCors);
            browser.NavigationStarting+=(_,e)=>{e.Cancel=e.Uri!=EditorPage;};
            browser.NewWindowRequested+=(_,e)=>e.Handled=true;
            browser.WebMessageReceived+=EditorMessage;
            browser.NavigationCompleted+=(_,e)=>{
                initializing=false;
                if(!e.IsSuccess) {EditorFailed("Could not load the local editor.");return;}
                webReady=true;
                if(activeDocument!=null) OpenEditorPage();
            };
            browser.Navigate(EditorPage);
        } catch(Exception ex) {initializing=false;EditorFailed(ex.Message);}
    }
    void EditorFailed(string error) {
        SetFileMode();
        MessageBox.Show(this,error,"Documents",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    void SendEditor(object data)=>web.CoreWebView2.PostWebMessageAsJson(json.Serialize(data));

    void OpenEditorPage() {
        var key=activeDocument;
        try {
            Directory.CreateDirectory(documentRoot);
            string path=FolderData.PathFor(current.Path,"document"+documentPage+".json");
            FolderData.Recover(path);
            string file=FolderData.Import(Path.Combine(documentRoot,key+".json"),path);
            if(!drafts.TryGetValue(key,out var data)) {
                documentStamps[key]=FolderData.Stamp(path);
                if(File.Exists(file)) data=File.ReadAllText(file);
            }
            opened[key]=path;
            SendEditor(new {action="load",key,title=pages.Find(p=>p.Doc && p.Id==documentPage)?.Name??Files.Label(current.Path),data});
            if(file!=path) SendEditor(new {action="error",key,message="Document is local only. Check folder permissions."});
            web.Focus();
        } catch(Exception ex) {EditorFailed(ex.Message);}
    }

    Task<string> saving;
    string savingKey,savingData;

    async void AutoSave() {
        autosave.Stop();
        if(saving!=null || activeDocument==null || !drafts.TryGetValue(activeDocument,out var data)) return;
        var key=activeDocument;
        string path=opened[key],expected=documentStamps[key];
        savingKey=key;
        savingData=data;
        var work=saving=Task.Run(()=>FolderData.SaveText(path,data,expected));
        try {await work;} catch(Exception) { /* The same task is observed by CompleteSave. */ }
        if(saving==work) CompleteSave();
    }

    void CompleteSave() {
        var key=savingKey;
        var data=savingData;
        var work=saving;
        saving=null;savingKey=null;savingData=null;
        try {
            var revision=work.GetAwaiter().GetResult();
            if(!opened.ContainsKey(key)) return;
            documentStamps[key]=revision;
            if(!drafts.TryGetValue(key,out var latest)) return;
            if(!ReferenceEquals(latest,data)) {autosave.Start();return;}
            drafts.Remove(key);
            SavedDocument(key);
        } catch(Exception ex) {DocumentError(key,ex);}
    }
    void SavedDocument(string key) {
        if(activeDocument!=key) return;
        SendEditor(new {action="saved",key});
        var currentPage=pages.Find(p=>p.Doc && p.Id==documentPage);
        if(documentPreview!=null && currentPage!=null)
            PreviewPage(documentPreview,currentPage,entries,previews.Token);
    }
    void DocumentError(string key,Exception ex) {
        Diagnostics.Record("document-save",ex);
        if(activeDocument==key) SendEditor(new {action="error",message=ex is FolderData.Conflict ?
            "File changed elsewhere. Your draft is still open. Export before closing." :
            "Couldn't save. Check disk space and permissions."});
    }
    bool FlushDocuments() {
        if(saving!=null) CompleteSave();
        autosave.Stop();
        foreach(var pair in drafts.ToArray()) {
            try {
                documentStamps[pair.Key]=FolderData.SaveText(opened[pair.Key],pair.Value,documentStamps[pair.Key]);
                drafts.Remove(pair.Key);
                SavedDocument(pair.Key);
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {DocumentError(pair.Key,ex);}
        }
        return drafts.Count==0;
    }

    void EditorMessage(object sender,CoreWebView2WebMessageReceivedEventArgs e) {
        if(e.Source!=EditorPage) return;
        try {
            var data=json.Deserialize<Dictionary<string,string>>(e.WebMessageAsJson);
            if(data.TryGetValue("action",out var action) && action=="drained") {
                if(closingEditor && data["id"]==closeRequest) {
                    if(data["ok"]=="yes") FinishClose();
                    else {closeRequest=null;closingEditor=false;web.IsEnabled=true;}
                }
                return;
            }
            if(!data.TryGetValue("key",out var key) || !opened.ContainsKey(key)) return;
            switch(data["action"]) {
                case "save":
                    drafts[key]=data["data"];
                    autosave.Stop();autosave.Start();
                    if(activeDocument!=key) FlushDocuments();
                    break;
                case "flush": FlushDocuments();break;
                case "failed": EditorFailed(data["message"]);break;
                case "export":
                    if(key!=activeDocument) break;
                    var title=new string(data["title"].Where(c=>!Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
                    var dialog=new SaveFileDialog {Title="Download Microsoft Word document",Filter="Word Document (*.docx)|*.docx",
                        FileName=string.IsNullOrEmpty(title)?"Document":title,DefaultExt=".docx",AddExtension=true,OverwritePrompt=true,
                        InitialDirectory=current.Path};
                    if(dialog.ShowDialog(this)==true) {
                        File.WriteAllBytes(dialog.FileName,Convert.FromBase64String(data["base64"]));
                        SendEditor(new {action="exported"});
                        refreshAfterExport=Files.Same(Path.GetDirectoryName(dialog.FileName),current.Path);
                    }
                    break;
            }
        } catch(Exception ex) {SendEditor(new {action="error",message=ex.Message});}
    }
}
