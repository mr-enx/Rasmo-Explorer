using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Rasmo.Explorer;

static class ModelPreview
{
    static readonly SemaphoreSlim worker=new(1);
    static readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RasmoExplorer","ModelPreviews","v1");

    internal static bool Supports(string ext)=>ext is ".glb" or ".gltf" or ".fbx" or ".obj" or ".stl" or ".ply" or ".dae" or ".3ds" or ".3mf";

    internal static string CachePath(Entry file) {
        using var hash=SHA256.Create();
        var key=Encoding.UTF8.GetBytes($"{file.Path}|{file.Modified.Ticks}|{file.Size}");
        return Path.Combine(root,BitConverter.ToString(hash.ComputeHash(key)).Replace("-","")+".png");
    }

    static BitmapSource Decode(string path) {
        using var input=File.OpenRead(path);
        var image=BitmapFrame.Create(input,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    static int cleaned;
    static void Prune() {
        if(Interlocked.Exchange(ref cleaned,1)!=0 || !Directory.Exists(root)) return;
        try {
            var directory=new DirectoryInfo(root);
            if((directory.Attributes&FileAttributes.ReparsePoint)!=0 ||
               (directory.Parent.Attributes&FileAttributes.ReparsePoint)!=0) return;
            long total=0;
            foreach(var file in directory.EnumerateFiles("*.png").OrderByDescending(f=>f.LastWriteTimeUtc)) {
                if(file.Name.Length!=68 || !file.Name.Take(64).All(Uri.IsHexDigit) ||
                   (file.Attributes&FileAttributes.ReparsePoint)!=0) continue;
                total+=file.Length;
                if(total>128L*1024*1024 || file.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-90)) file.Delete();
            }
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {Debug.WriteLine(ex.Message);}
    }
    // Only queue visible models. Once started, finish the small PNG even if the tile unloads.
    internal static async Task<BitmapSource> Load(Entry file,CancellationToken token) {
        await worker.WaitAsync(token).ConfigureAwait(false);
        try {
            return await Task.Run(()=> {
                Prune();
                token.ThrowIfCancellationRequested();
                string path=CachePath(file);
                if(File.Exists(path)) {
                    try {return Decode(path);}
                    catch(Exception ex) when(ex is IOException or NotSupportedException or FileFormatException) {File.Delete(path);}
                }
                Directory.CreateDirectory(root);
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try {
                    var exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ModelRenderer.exe");
                    using var proc=Process.Start(new ProcessStartInfo(exe,$"\"{file.Path}\" \"{temp}\""){
                        UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory});
                    if(!proc.WaitForExit(12000)) {
                        proc.Kill();
                        proc.WaitForExit();
                        throw new IOException("Model preview timed out");
                    }
                    if(proc.ExitCode!=0) throw new IOException("Model preview unavailable");
                    var result=Decode(temp);
                    if(!File.Exists(path)) File.Move(temp,path);
                    return result;
                } finally {File.Delete(temp);}
            },token).ConfigureAwait(false);
        } finally {worker.Release();}
    }
}
