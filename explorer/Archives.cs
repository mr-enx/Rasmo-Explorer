using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualBasic.FileIO;
using static Rasmo.Explorer.Ui;

namespace Rasmo.Explorer;

static class Archives
{
    internal static readonly string Tool=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WinRAR","WinRAR.exe");
    internal static bool Supported(string path)=>Files.Same(Path.GetExtension(path),".zip") || Files.Same(Path.GetExtension(path),".rar");
    internal static bool Exists(string path)=>File.Exists(path) || Directory.Exists(path);

    internal static bool NeedsPassword(string path) {
        if(Files.Same(Path.GetExtension(path),".zip")) return ZipEncrypted(path);
        var info=new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(Tool),"Rar.exe"),
            "lt -cfg- -p- "+Quote(path)) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
        };
        using var process=Process.Start(info);
        bool encrypted=false;
        string line;
        while((line=process.StandardOutput.ReadLine())!=null)
            if(line.TrimStart().StartsWith("Flags:",StringComparison.Ordinal) && line.Contains("encrypted")) encrypted=true;
        process.WaitForExit();
        // Encrypted headers prevent listing altogether.
        if(process.ExitCode==11) return true;
        if(process.ExitCode!=0) throw new InvalidDataException("Unable to read the RAR archive.");
        return encrypted;
    }

    static bool ZipEncrypted(string path) {
        using var stream=File.OpenRead(path);
        using var reader=new BinaryReader(stream);
        // The end record follows the central directory and precedes an optional comment.
        int size=(int)Math.Min(stream.Length,65535+22);
        stream.Position=stream.Length-size;
        byte[] tail=reader.ReadBytes(size);
        int end=tail.Length-22;
        while(end>=0 && (BitConverter.ToUInt32(tail,end)!=0x06054b50 ||
            end+22+BitConverter.ToUInt16(tail,end+20)!=tail.Length)) end--;
        if(end<0) throw new InvalidDataException("Invalid ZIP directory.");
        long count=BitConverter.ToUInt16(tail,end+10);
        long offset=BitConverter.ToUInt32(tail,end+16);
        if(count==ushort.MaxValue || offset==uint.MaxValue) {
            stream.Position=stream.Length-size+end-20;
            if(reader.ReadUInt32()!=0x07064b50) throw new InvalidDataException("Missing ZIP64 locator.");
            reader.ReadUInt32();
            stream.Position=reader.ReadInt64();
            if(reader.ReadUInt32()!=0x06064b50) throw new InvalidDataException("Invalid ZIP64 directory.");
            stream.Position+=28;
            count=reader.ReadInt64();
            stream.Position+=8;
            offset=reader.ReadInt64();
        }
        stream.Position=offset;
        for(long i=0;i<count;i++) {
            if(reader.ReadUInt32()!=0x02014b50) throw new InvalidDataException("Invalid ZIP entry.");
            stream.Position+=4;
            if((reader.ReadUInt16()&1)!=0) return true;
            stream.Position+=18;
            int variable=reader.ReadUInt16()+reader.ReadUInt16()+reader.ReadUInt16();
            stream.Position+=12+variable;
        }
        return false;
    }

    internal static string Suggest(string[] paths,string format) {
        string source=paths[0], parent=Path.GetDirectoryName(source);
        string stem=paths.Length>1?"Archive":Directory.Exists(source)?Path.GetFileName(source):Path.GetFileNameWithoutExtension(source);
        stem=stem.TrimEnd(' ','.');
        if(stem.Length==0 || Files.Same(stem,FolderData.Name)) stem="Archive";
        string suffix=format==null?"":"."+format.ToLowerInvariant();
        string name=stem;
        for(int i=2;Exists(Path.Combine(parent,name+suffix));i++) name=stem+" ("+i+")";
        return name;
    }

    static string Quote(string value)=>"\""+value+"\"";

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters {
        public ulong Reads,Writes,Other,BytesRead,BytesWritten,OtherBytes;
    }
    [DllImport("kernel32.dll")]
    static extern bool GetProcessIoCounters(IntPtr process,out IoCounters counters);

    static long InputSize(string path) {
        var attributes=File.GetAttributes(path);
        if((attributes&FileAttributes.ReparsePoint)!=0) return 0;
        if((attributes&FileAttributes.Directory)==0) return new FileInfo(path).Length;
        return Directory.EnumerateFileSystemEntries(path).Sum(InputSize);
    }

    static void Run(string command,string password,string arguments,long total,IProgress<int> progress) {
        if(!File.Exists(Tool)) throw new IOException("Install WinRAR in Program Files to use ZIP and RAR archives.");
        if((command=="a" && password=="-") || password.Contains('"') || password.EndsWith("\\") || password.Length>127)
            throw new IOException("Use up to 127 characters without double quotes or a trailing backslash. A single dash is reserved by WinRAR.");
        string key=password.Length==0?"":Quote("-p"+password);
        var info=new ProcessStartInfo(Tool,command+" -cfg- -ibck -inul "+key+" "+arguments) {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(Tool)
        };
        using var process=Process.Start(info);
        // WinRAR also reads metadata and the verification pass. Reserve 100% for publication.
        int last=0;
        while(!process.WaitForExit(120)) {
            if(progress==null || total<=0 || !GetProcessIoCounters(process.Handle,out var io)) continue;
            double bytes=io.BytesRead;
            int percent=(int)Math.Min(99,bytes*100.0/total);
            if(percent>last) progress.Report(last=percent);
        }
        if(process.ExitCode!=0) throw new IOException(command=="x"
            ?"Extraction failed. Check the password and make sure the archive is complete. (WinRAR "+process.ExitCode+")"
            :"Compression failed. Check file access and available space. (WinRAR "+process.ExitCode+")");
    }

    internal static void Create(string[] paths,string target,string password,int level=3,IProgress<int> progress=null) {
        if(level<0 || level>5) throw new ArgumentOutOfRangeException(nameof(level));
        if(paths.Length==0 || paths.Any(p=>!Exists(p))) throw new IOException("A selected item is no longer available.");
        if(paths.Select(p=>Path.GetFileName(p)).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=paths.Length)
            throw new IOException("Selected items must have distinct names.");
        string temp=Path.Combine(Path.GetDirectoryName(target),Guid.NewGuid().ToString("N")+Path.GetExtension(target));
        string list=Path.GetTempFileName();
        try {
            File.WriteAllLines(list,paths,Encoding.Unicode);
            string format=Path.GetExtension(target).Substring(1).ToLowerInvariant();
            string method="-m"+level+(level==5 && format=="rar"?" -s":"");
            Run("a",password,method+" -ep1 -t -af"+format+" "+Quote(temp)+" @"+Quote(list),
                progress==null?0:paths.Sum(InputSize),progress);
            File.Move(temp,target);
            progress?.Report(100);
        } finally {
            File.Delete(list);
            File.Delete(temp);
        }
    }

    internal static void Extract(string source,string target,string password,IProgress<int> progress=null) {
        using var input=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        string temp=Path.Combine(Path.GetDirectoryName(target),Guid.NewGuid().ToString("N")+".tmp");
        Directory.CreateDirectory(temp);
        try {
            Run("x",password,"-or -ol- "+Quote(source)+" "+Quote(temp)+"\\",input.Length,progress);
            if(!Directory.EnumerateFileSystemEntries(temp).Any()) throw new IOException("No files were extracted.");
            Directory.Move(temp,target);
            progress?.Report(100);
        } finally {
            if(Directory.Exists(temp)) Directory.Delete(temp,true);
        }
    }
}

sealed partial class FileView
{
    void ArchiveDialog(string[] paths,string format) {
        bool extract=format==null;
        string title=extract?"Extract archive":"Compress to "+format;
        string parent=Path.GetDirectoryName(paths[0]);
        string suffix=extract?"":"."+format.ToLowerInvariant();
        var dialog=new Window{Owner=Window.GetWindow(this),Title=title,Width=430,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Color("242424"),ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false};
        var body=new StackPanel().Space(18,18,18,18);
        dialog.Content=body;
        body.Children.Add(Text(paths.Length==1?Path.GetFileName(paths[0]):paths.Length+" items",15));
        body.Children.Add(Text(extract?"Destination folder":"Archive name ("+suffix+")",13,"CCCCCC").Space(0,16,0,6));
        var name=new TextBox{Text=Archives.Suggest(paths,format),Height=36,Background=Color("363636"),MaxLength=255};
        body.Children.Add(name);
        var level=new ComboBox{Height=32,VerticalContentAlignment=VerticalAlignment.Center,
            ItemsSource=new[]{"Store (no compression)","Fastest","Fast","Normal","Good","Best (smallest size, slowest)"},SelectedIndex=3};
        if(!extract) {
            body.Children.Add(Text("Compression Level",13,"CCCCCC").Space(0,14,0,6));
            body.Children.Add(level);
        }
        CheckBox Option(string label,bool value) {
            var box=new CheckBox{Content=label,IsChecked=value,Foreground=Color("EEEEEE"),FontSize=14};
            body.Children.Add(box.Space(0,14));
            return box;
        }
        var option=Option(extract?"Replace archive with folder (move archive to Recycle Bin)":"Protect with password",extract);
        var open=extract?Option("Open folder after extraction",false):null;
        var password=new PasswordBox{Background=Color("363636"),Foreground=Color("FFFFFF"),Height=34,Padding=new Thickness(7,5,7,5)};
        var fields=new StackPanel();
        fields.Children.Add(Text("Password",13,"CCCCCC").Space(0,14,0,6));
        fields.Children.Add(password);
        body.Children.Add(fields);
        fields.Visibility=Visibility.Collapsed;
        if(!extract) {
            option.Checked+=(_,_)=>{fields.Visibility=Visibility.Visible;password.Focus();};
            option.Unchecked+=(_,_)=>fields.Visibility=Visibility.Collapsed;
        }
        var status=Text("",13,"FFBE86").Space(0,12);
        status.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(status);
        var bar=new ProgressBar{Maximum=100,Height=8,Foreground=Color("60CDFF"),Background=Color("404040"),BorderThickness=new Thickness(0)};
        var percent=Text("0%",14);
        var meter=new DockPanel{Visibility=Visibility.Collapsed};
        DockPanel.SetDock(percent,Dock.Right);
        meter.Children.Add(percent.Space(12));
        meter.Children.Add(bar);
        body.Children.Add(meter.Space(0,6));
        var cancel=Btn("Cancel",()=>dialog.DialogResult=false,null,80);
        cancel.IsCancel=true;
        bool busy=false;
        dialog.Closing+=(_,e)=>e.Cancel=busy;
        var ok=Btn(extract?"Extract":"Compress",async ()=>{
            string value=name.Text;
            if(!extract && value.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)) value=value.Substring(0,value.Length-suffix.Length);
            if(string.IsNullOrWhiteSpace(value) || value.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
               value.EndsWith(".") || value.EndsWith(" ") || Files.Same(value,FolderData.Name)) {
                status.Text="Enter a valid name.";return;
            }
            string key=extract || option.IsChecked==true?password.Password:"";
            if(fields.Visibility==Visibility.Visible && key.Length==0) {
                status.Text="Enter a password.";password.Focus();return;
            }
            try {
                string target=Path.Combine(parent,value+suffix);
                if(Archives.Exists(target)) {status.Text="That name already exists. Choose another name.";return;}
                busy=true;
                foreach(UIElement child in body.Children) child.IsEnabled=child==meter || child==status;
                int method=level.SelectedIndex;
                meter.Visibility=Visibility.Visible;
                bar.Value=0;
                percent.Text="0%";
                var progress=new Progress<int>(value=>{
                    bar.Value=value;
                    percent.Text=value+"%";
                });
                status.Text=extract?"Extracting…":"Compressing and verifying…";
                await Task.Run(()=>{
                    if(extract) Archives.Extract(paths[0],target,key,progress);
                    else Archives.Create(paths,target,key,method,progress);
                });
                RecordCreation(new[]{target});
                status.Text=extract?"Extracted":"Compressed and verified";
                await Task.Delay(350);
                if(extract && option.IsChecked==true) {
                    try {RecyclePaths(paths);}
                    catch(Exception ex) {MessageBox.Show(dialog,"Extracted successfully. Could not recycle the archive.\n"+ex.Message,title);}
                }
                busy=false;
                dialog.DialogResult=true;
                if(open?.IsChecked==true) Open?.Invoke(target);
                else Transferred?.Invoke();
            } catch(Exception ex) {
                status.Text=ex.Message;
                busy=false;
                meter.Visibility=Visibility.Collapsed;
                foreach(UIElement child in body.Children) child.IsEnabled=true;
            }
        },null,100);
        ok.IsDefault=true;
        ok.Background=Color("17577E");
        var actions=Row(cancel,ok.Space(8));
        actions.HorizontalAlignment=HorizontalAlignment.Right;
        body.Children.Add(actions.Space(0,6));
        dialog.Loaded+=async (_,_)=>{
            name.Focus();name.SelectAll();
            if(!extract) return;
            ok.IsEnabled=false;
            status.Text="Checking archive…";
            try {
                if(await Task.Run(()=>Archives.NeedsPassword(paths[0]))) {
                    fields.Visibility=Visibility.Visible;
                    password.Focus();
                }
                status.Text="";
                ok.IsEnabled=true;
            } catch(Exception ex) {status.Text=ex.Message;}
        };
        dialog.ShowDialog();
    }
}
