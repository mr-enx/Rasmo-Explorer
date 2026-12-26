using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;

namespace Rasmo.Explorer;

static class FolderData
{
    internal const string Name=".rasmo";
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RasmoExplorer");
    internal static string Hash(string folder) {
        using var sha=SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(folder.ToUpperInvariant()))).Replace("-","");
    }
    internal static string PathFor(string folder,string name)=>Path.Combine(folder,Name,name);
    internal static void Check(string path) {
        var dir=Path.GetDirectoryName(path);
        if(Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint) ||
           File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Linked Rasmo metadata is not supported.");
    }
    internal static void Prepare(string path) {
        var dir=Path.GetDirectoryName(path);
        if(!Directory.Exists(Path.GetDirectoryName(dir))) throw new DirectoryNotFoundException();
        Check(path);
        var info=Directory.CreateDirectory(dir);
        if(!info.Attributes.HasFlag(FileAttributes.Hidden)) info.Attributes|=FileAttributes.Hidden;
    }
    internal static void Write(string path,Action<Stream> write,bool replace=true) {
        Prepare(path);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) write(output);
            if(replace && File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally {
            try {File.Delete(temp);} catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
    }

    // Compare the exact bytes that were read, even on filesystems with coarse timestamps.
    internal static string Stamp(Stream stream) {
        using var sha=SHA256.Create();
        var value=Convert.ToBase64String(sha.ComputeHash(stream));
        stream.Position=0;
        return value;
    }
    internal static string Stamp(string path) {
        Check(path);
        try {
            using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            return Stamp(input);
        } catch(FileNotFoundException) {return null;}
          catch(DirectoryNotFoundException) {return null;}
    }
    internal sealed class Conflict : IOException {
        internal Conflict():base("Another window changed this file. Reload before editing again.") {}
    }
    static FileStream Gate(string path)=>new(path+".writing",FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);

    // Publish a tiny journal only after the data is complete. If the process
    // dies during replacement, replay only against the exact previous revision.
    internal static void Recover(string path) {
        var marker=path+".resume";
        if(!File.Exists(marker)) return;
        Check(marker);
        using var gate=Gate(path);
        if(!File.Exists(marker)) return;
        if(new FileInfo(marker).Length>140) throw new InvalidDataException("Invalid recovery record.");
        var record=File.ReadAllText(marker).Split('|');
        if(record.Length!=3 || !Guid.TryParseExact(record[0],"N",out _))
            throw new InvalidDataException("Invalid recovery record.");
        var temp=path+"."+record[0]+".tmp";
        var expected=Stamp(path);
        if(expected==record[2]) {TryDelete(marker);return;}
        if((expected??"")!=record[1] || Stamp(temp)!=record[2])
            throw new IOException("An interrupted save could not be verified. The existing file was preserved.");
        if(expected==null) File.Move(temp,path);
        else File.Replace(temp,path,null);
        TryDelete(marker);
    }
    internal static string Commit(string path,string temp,string expected) {
        var next=Stamp(temp);
        using var gate=Gate(path);
        if(Stamp(path)!=expected) throw new Conflict();
        if(next==expected) {File.Delete(temp);return next;}
        var marker=path+".resume";
        var journal=temp+".resume";
        string id=temp.Substring(path.Length+1,32);
        try {
            using(var output=File.Open(journal,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                var bytes=Encoding.ASCII.GetBytes(id+"|"+expected+"|"+next);
                output.Write(bytes,0,bytes.Length);
                output.Flush(true);
            }
            File.Move(journal,marker);
            try {
                if(expected==null) File.Move(temp,path);
                else File.Replace(temp,path,null);
            } finally {TryDelete(marker);}
        } finally {TryDelete(journal);}
        return next;
    }
    static void TryDelete(string path) {
        try {File.Delete(path);} catch(IOException) {} catch(UnauthorizedAccessException) {}
    }
    internal static string SaveText(string path,string data,string expected) {
        Prepare(path);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                using(var writer=new StreamWriter(output,new UTF8Encoding(false),4096,true)) writer.Write(data);
                output.Flush(true);
            }
            return Commit(path,temp,expected);
        } finally {try {File.Delete(temp);} catch(IOException) {} catch(UnauthorizedAccessException) {}}
    }

    // Migrate once. Retain the originals, but don't attach them to a new folder reusing the old address.
    internal static string Import(string legacy,string path,bool board=false,bool migrate=true) {
        Check(path);
        if(File.Exists(path) || !File.Exists(legacy) || File.Exists(legacy+".migrated")) return path;
        if(!migrate) return legacy;
        try {
            Write(path,output=>{
                using var input=File.OpenRead(legacy);
                if(board) ConvertGrid(input,output);
                else input.CopyTo(output);
            },false);
            using var marker=File.Open(legacy+".migrated",FileMode.OpenOrCreate,FileAccess.Write);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
            if(!File.Exists(path)) return legacy;
        }
        return path;
    }

    // File references have a prefix distinct from #mark IDs, even for filenames starting with '#'.
    internal static string Encode(string value)=>value.StartsWith("#",StringComparison.Ordinal) || value=="" ? value : "@"+Path.GetFileName(value);
    internal static string Decode(string folder,string value) {
        if(value=="" || value[0]=='#') return value;
        if(value[0]!='@' || value.Length<2) throw new InvalidDataException();
        var name=value.Substring(1);
        if(name=="." || name==".." || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0) throw new InvalidDataException();
        return Path.Combine(folder,name);
    }

    // Rewrite references without filtering out unavailable or hidden cards during migration.
    static void ConvertGrid(Stream input,Stream output) {
        using var r=new BinaryReader(input);
        using var w=new BinaryWriter(output,Encoding.UTF8,true);
        void Copy(int bytes) {
            var data=r.ReadBytes(bytes);
            if(data.Length!=bytes) throw new EndOfStreamException();
            w.Write(data);
        }
        int Count() {
            int n=r.ReadInt32();
            if(n<0) throw new InvalidDataException();
            w.Write(n);
            return n;
        }
        int v=r.ReadInt32();
        if(v<1 || v>11) throw new InvalidDataException();
        w.Write(v+10);
        for(int i=Count();i>0;i--) {
            w.Write(Encode(r.ReadString()));
            Copy(8+(v>=5?16:0)+(v>=3?8:0));
        }
        if(v>=4) for(int i=Count();i>0;i--) {
            var kind=r.ReadString();
            w.Write(kind);
            Copy(16);
            var text=r.ReadString();
            w.Write(kind is "Line" or "Arrow"?Encode(text):text);
            w.Write(Encode(r.ReadString()));
            if(v>=10 && kind=="Arrow") Copy(2);
            if(v>=9 && kind=="Frame") Copy(1);
            if(kind=="Note") {
                if(v>=11) Copy(16);
                if(v>=6) Copy(v>=7?4:2);
                if(v>=8) w.Write(r.ReadString());
            }
        }
        if(input.Position!=input.Length) throw new InvalidDataException();
    }
}
