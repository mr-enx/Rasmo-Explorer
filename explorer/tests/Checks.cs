using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
public class Checks {
 static string Time(Action act){
    act(); var ms=new double[7];
    for(int i=0;i<ms.Length;i++){var s=Stopwatch.StartNew();act();ms[i]=s.Elapsed.TotalMilliseconds;}
    Array.Sort(ms);return ms[3].ToString("F2",System.Globalization.CultureInfo.InvariantCulture);
 }
 static void Check(bool ok,string name){if(!ok) throw new Exception(name);Console.WriteLine("PASS "+name);}
 public static void Run(Assembly a){
    var f=a.GetType("Rasmo.Explorer.Files");var t=a.GetType("Rasmo.Explorer.Entry");
    var filter=f.GetMethod("Filter",BindingFlags.Static|BindingFlags.NonPublic);
    var ctor=t.GetConstructors()[0];var sort=f.GetMethod("Sort");var read=f.GetMethod("Read");
    var b=a.GetType("Rasmo.Explorer.BoardLayout");var board=b.GetConstructors()[0];
    var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"RasmoTest-"+Guid.NewGuid().ToString("N"))).FullName;
    try {
      var args=new object[]{Environment.SystemDirectory,CancellationToken.None};
      Console.WriteLine("System32 read ms "+Time(()=>read.Invoke(null,args)));
      foreach(int n in new[]{1000,10000,50000,100000}){
        var input=Array.CreateInstance(t,n);var rng=new Random(42);var names=new string[n];
        for(int i=0;i<n;i++){var name=names[i]="Photo_"+rng.Next(10000000)+"_"+i+".jpg";input.SetValue(ctor.Invoke(new object[]{Path.Combine(dir,name),name,false,"JPEG",123L,new DateTime(2025,1,1).AddSeconds(rng.Next(100000)),false,-1L}),i);}
        Console.WriteLine(n+" sort name "+Time(()=>sort.Invoke(null,new object[]{input.Clone(),0,true}))+" date "+Time(()=>sort.Invoke(null,new object[]{input.Clone(),1,true}))+" filter "+Time(()=>filter.Invoke(null,new object[]{input,"123"}))+" board "+Time(()=>board.Invoke(new object[]{dir,input,8,dir,"",false})));
      }
      var longName=Path.Combine(dir,new string('x',205)+".txt");
      var nativePath=(string)f.GetMethod("Win32Path",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{longName});
      Check(longName.Length>=260 && nativePath.Length==longName.Length+4 && nativePath.EndsWith(longName),"extended native path");
      var hiddenGrid=Directory.CreateDirectory(Path.Combine(dir,".rasmo")).FullName;
      var bulk=Path.Combine(hiddenGrid,"boardbulk.grid");
      using(var writer=new BinaryWriter(File.Create(bulk))){
          writer.Write(17);writer.Write(0);writer.Write(3000);
          for(int i=0;i<3000;i++){
              writer.Write("Note");writer.Write(12*(i%50));writer.Write(8*(i/50));writer.Write(8);writer.Write(6);
              writer.Write("متن "+i);writer.Write("#n"+i);writer.Write(0);
          }
      }
      var empty=Array.CreateInstance(t,0);
      var crowded=board.Invoke(new object[]{dir,empty,8,null,"bulk",false});
      var marks=b.GetField("Marks",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
      Check(((System.Collections.IList)marks.GetValue(crowded)).Count==3000 &&
          (bool)b.GetMethod("CommitPreview",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(crowded,null) &&
          ((System.Collections.IList)marks.GetValue(board.Invoke(new object[]{dir,empty,8,null,"bulk",false}))).Count==3000,"3000 Persian Board notes");
      File.Delete(bulk);
      var model=Path.Combine(dir,"triangle.obj");
      var png=Path.Combine(dir,"triangle.png");
      File.WriteAllText(model,"v 0 0 0\\nv 1 0 0\\nv 0 1 0\\nf 1 2 3\\n".Replace("\\n","\n"));
      using(var render=Process.Start(new ProcessStartInfo(Path.GetFullPath("dist/ModelRenderer.exe"),"\""+model+"\" \""+png+"\""){UseShellExecute=false,CreateNoWindow=true})){
        Check(render.WaitForExit(15000) && render.ExitCode==0 && new FileInfo(png).Length>100,"3D model thumbnail");
      }
      File.Delete(png);File.Delete(model);
      var file=Path.Combine(dir,"نمونه.txt");File.WriteAllText(file,"Rasmo");
      var copy=Path.Combine(dir,"copy.txt"); File.Copy(file,copy);
      var dest=Path.Combine(dir,"rename.txt");
      a.GetType("Rasmo.Explorer.PathMove").GetMethod("Move",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{copy,dest});
      Check(!File.Exists(copy)&&File.ReadAllText(dest)=="Rasmo","move and Persian filename");
      var inbox=Directory.CreateDirectory(Path.Combine(dir,"inbox")).FullName;
      var outbox=Directory.CreateDirectory(Path.Combine(dir,"outbox")).FullName;
      var transfer=a.GetType("Rasmo.Explorer.ShellTransfer").GetMethod("Run",BindingFlags.Static|BindingFlags.NonPublic);
      Action<string,string,bool> send=(source,target,move)=>{
          var done=new System.Collections.Generic.List<string>();
          var moved=new System.Collections.Generic.List<string>();
          var errors=new System.Collections.Generic.List<string>();
          var job=(System.Threading.Tasks.Task)transfer.Invoke(null,new object[]{IntPtr.Zero,target,new[]{source},move,done,moved,errors});
          Check(job.Wait(10000) && errors.Count==0 && done.Count==1 && File.ReadAllText(done[0])=="Rasmo" && File.Exists(source)!=move,"shell "+(move?"move":"copy"));
      };
      send(file,inbox,false); send(Path.Combine(inbox,Path.GetFileName(file)),outbox,true);
      Directory.Delete(inbox); File.Delete(Path.Combine(outbox,Path.GetFileName(file)));Directory.Delete(outbox);
      if(Environment.GetEnvironmentVariable("RASMO_TEST_RECYCLE")=="1"){
          var recycle=a.GetType("Rasmo.Explorer.FileView+Recycled");
          var sample=Path.Combine(dir,"Rasmo-recycle-"+Guid.NewGuid().ToString("N")+".txt");
          File.WriteAllText(sample,"temporary test");
          var item=recycle.GetConstructors()[0].Invoke(new object[]{sample});
          recycle.GetMethod("Delete").Invoke(item,null);
          Check(!File.Exists(sample),"delete temporary sample into recycle bin");
          recycle.GetMethod("Restore").Invoke(item,null);
          Check(File.ReadAllText(sample)=="temporary test","restore from recycle bin");
          File.Delete(sample);
      }
      var all=(Array)read.Invoke(null,new object[]{dir,CancellationToken.None});
      Check(all.Length==2,"folder read");
      var sub=Directory.CreateDirectory(Path.Combine(dir,".rasmo")).FullName;
      var grid=Path.Combine(sub,"board.grid");
      using(var w=new BinaryWriter(File.Create(grid))){w.Write(14);w.Write(1);w.Write("@rename.txt");w.Write(88);w.Write(44);w.Write(12);w.Write(0);w.Write(1);w.Write("Arrow");w.Write(0);w.Write(0);w.Write(0);w.Write(0);w.Write("@rename.txt");w.Write("@نمونه.txt");}
      var commit=b.GetMethod("CommitPreview",BindingFlags.NonPublic|BindingFlags.Instance);
      Func<object> load=()=>board.Invoke(new object[]{dir,all,8,null,"",false});
      var original=load();var index=b.GetProperty("Item");
      var before=index.GetValue(original,new object[]{dest});
      File.SetAttributes(dest,FileAttributes.Hidden);
      var subset=Array.CreateInstance(t,1);
      subset.SetValue(all.Cast<object>().Single(x=>file.Equals(t.GetProperty("Path").GetValue(x,null))),0);
      var filtered=board.Invoke(new object[]{dir,subset,8,null,"",false});
      Check((bool)commit.Invoke(filtered,null),"save filtered board");
      File.SetAttributes(dest,FileAttributes.Normal);
      var restored=load();
      Check(before.Equals(index.GetValue(restored,new object[]{dest})),"hidden position");
      Check(((System.Collections.IList)b.GetField("Marks",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).GetValue(restored)).Count==1,"hidden arrow");
      Check(!(bool)commit.Invoke(original,null),"stale writer blocked");
      using(var w=new BinaryWriter(File.Create(grid))){
        w.Write(19);w.Write(1);w.Write("@rename.txt");w.Write(15);w.Write(29);w.Write(12);w.Write(0);
        w.Write(1);w.Write("Frame");w.Write(0);w.Write(0);w.Write(12);w.Write(12);
        w.Write("Frame");w.Write("#frame");w.Write((byte)1);
      }
      var frame=load();
      var pos=index.GetValue(frame,new object[]{dest});
      Check(pos.ToString().Contains("15") && (bool)commit.Invoke(frame,null) &&
            pos.Equals(index.GetValue(load(),new object[]{dest})),"legacy frame with no notes");
      var data=a.GetType("Rasmo.Explorer.FolderData");
      var save=data.GetMethod("SaveText",BindingFlags.NonPublic|BindingFlags.Static);
      var doc=Path.Combine(sub,"document.json");
      var stamp=save.Invoke(null,new object[]{doc,"one",null});
      save.Invoke(null,new object[]{doc,"two",stamp});
      try {save.Invoke(null,new object[]{doc,"old",stamp});throw new Exception("Stale document saved");}
      catch(TargetInvocationException ex){Check(ex.InnerException is IOException && File.ReadAllText(doc)=="two","document conflict");}
      var journalId=Guid.NewGuid().ToString("N");var pending=doc+"."+journalId+".tmp";
      File.WriteAllText(pending,"recovered");
      var stampFile=data.GetMethod("Stamp",BindingFlags.Static|BindingFlags.NonPublic,null,new[]{typeof(string)},null);
      File.WriteAllText(doc+".resume",journalId+"|"+stampFile.Invoke(null,new object[]{doc})+"|"+stampFile.Invoke(null,new object[]{pending}));
      data.GetMethod("Recover",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{doc});
      Check(File.ReadAllText(doc)=="recovered" && !File.Exists(doc+".resume"),"interrupted save replay");
      var legacy=Path.Combine(dir,"legacy.grid"); var portable=Path.Combine(sub,"board2.grid");
      using(var w=new BinaryWriter(File.Create(legacy))){
        w.Write(11);w.Write(1);w.Write(dest);w.Write(13);w.Write(-1);w.Write(0d);w.Write(.66);w.Write(12);w.Write(0);
        w.Write(1);w.Write("Note");w.Write(-2);w.Write(3);w.Write(8);w.Write(8);w.Write("hello");w.Write("#note");
        w.Write(.3);w.Write(.8);w.Write(0);w.Write("");
      }
      data.GetMethod("Import",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{legacy,portable,true,true});
      var migrated=board.Invoke(new object[]{dir,all,8,null,"2",false});
      Check(File.Exists(legacy) && File.Exists(portable) && index.GetValue(migrated,new object[]{dest}).ToString().Contains("Column = 13, Row = 0") && (bool)commit.Invoke(migrated,null),"legacy note migration, original retained");
      using(var w=new BinaryWriter(File.Create(grid))) {w.Write(19);w.Write(22);}
      var broken=load();
      Check(!(bool)commit.Invoke(broken,null) && new FileInfo(grid).Length==8,"corrupt file protected");
    } finally {Directory.Delete(dir,true);}
 }
}
