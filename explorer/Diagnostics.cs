using System;
using System.IO;
using System.Threading;

namespace Rasmo.Explorer;

// Keep diagnostics local, bounded and free of paths, filenames and document content.
static class Diagnostics {
    static int busy;
    static long next;
    internal static void Record(string component,Exception error) {
        if(DateTime.UtcNow.Ticks<Interlocked.Read(ref next) || Interlocked.Exchange(ref busy,1)!=0) return;
        var line=$"{DateTime.UtcNow:O} {component} {error.GetType().Name} {error.HResult:X8}"+Environment.NewLine;
        ThreadPool.QueueUserWorkItem(_=>{
            try {
                var root=Directory.CreateDirectory(FolderData.Root);
                if((root.Attributes&FileAttributes.ReparsePoint)!=0) return;
                var file=Path.Combine(root.FullName,"diagnostics.log");
                FolderData.Check(file);
                using var output=new FileStream(file,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read);
                if(output.Length>128*1024) output.SetLength(0);
                output.Position=output.Length;
                using var writer=new StreamWriter(output);
                writer.Write(line);
            } catch(Exception) { /* Logging must never interrupt the file operation. */ }
            finally {
                Interlocked.Exchange(ref next,DateTime.UtcNow.AddSeconds(3).Ticks);
                Interlocked.Exchange(ref busy,0);
            }
        });
    }
}
