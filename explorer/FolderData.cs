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
        if(v<1 || v>7) throw new InvalidDataException();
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
            if(kind=="Note" && v>=6) Copy(v>=7?4:2);
        }
        if(input.Position!=input.Length) throw new InvalidDataException();
    }
}
