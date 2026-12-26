using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Threading.Tasks;

namespace Rasmo.Explorer;

readonly record struct Camera(double X,double Y,double Zoom) {
    // Keep transformed coordinates within the usable range of the WPF renderer.
    public const double MinZoom=.001,MaxZoom=1e6;
}
record LayoutState((string Path,Cell Cell,CardStyle Style)[] Cards,BoardMark[] Marks);

sealed partial class BoardLayout
{
    internal string Key=>file;
    static readonly Dictionary<string,(Camera View,Task Writer)> pendingCameras=new(StringComparer.OrdinalIgnoreCase);
    public Camera? ReadCamera() {
        lock(pendingCameras) if(pendingCameras.TryGetValue(file,out var queued)) return queued.View;
        try {
            var source=portable?FolderData.Import(legacy+".view",file+".view"):file+".view";
            using var reader=new BinaryReader(File.OpenRead(source));
            var view=new Camera(reader.ReadDouble(),reader.ReadDouble(),reader.ReadDouble());
            if(Math.Abs(view.X)<1e8 && Math.Abs(view.Y)<1e8 && view.Zoom>=Camera.MinZoom && view.Zoom<=Camera.MaxZoom) return view;
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
        return null;
    }
    public void WriteCamera(Camera view) {
        lock(pendingCameras) {
            if(pendingCameras.TryGetValue(file,out var queued)) {
                pendingCameras[file]=(view,queued.Writer);
                return;
            }
            pendingCameras[file]=(view,Task.Run(()=>{
                while(true) {
                    Camera latest;
                    lock(pendingCameras) latest=pendingCameras[file].View;
                    try {PersistCamera(latest);}
                    catch(Exception ex) {Diagnostics.Record("camera",ex);}
                    lock(pendingCameras) {
                        if(pendingCameras[file].View!=latest) continue;
                        pendingCameras.Remove(file);
                        return;
                    }
                }
            }));
        }
    }
    internal static void FinishCameras() {
        Task[] writers;
        lock(pendingCameras) writers=pendingCameras.Values.Select(pair=>pair.Writer).ToArray();
        Task.WaitAll(writers);
    }
    void PersistCamera(Camera view) {
        try {
            if(portable) {
                FolderData.Write(file+".view",stream=>{
                    using var output=new BinaryWriter(stream);
                    output.Write(view.X);output.Write(view.Y);output.Write(view.Zoom);
                });
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using var writer=new BinaryWriter(File.Create(file+".view"));
            writer.Write(view.X);writer.Write(view.Y);writer.Write(view.Zoom);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
            CameraError="Cannot save the camera position.";
        }
    }
    public string CameraError {get;private set;}

    public LayoutState Snapshot()=>new(positions.Keys.OrderBy(Layer)
        .Select(p=>(p,positions[p],StyleOf(p))).ToArray(),Marks.ToArray());

    void Apply(LayoutState state) {
        positions.Clear();occupied.Clear();regions.Clear();layers.Clear();styles.Clear();front=0;
        Marks.Clear();Marks.AddRange(state.Marks);
        foreach(var card in state.Cards) {
            Place(card.Path,card.Cell);
            styles[card.Path]=card.Style;
        }
    }
    public bool Restore(LayoutState state) {
        if(Error!=null || state.Cards.Length!=positions.Count || state.Cards.Any(c=>!positions.ContainsKey(c.Path))) return false;
        var old=Snapshot();
        Apply(state);
        if(Save(null)) return true;
        Apply(old);
        return false;
    }

    static string Category(Entry item)=>item.Folder?"Folders":Path.GetExtension(item.Path).ToLowerInvariant() switch {
        ".jpg" or ".jpeg" or ".webp" or ".heic" or ".png" or ".bmp" or ".svg" or ".gif" or ".avif" or ".tiff" or ".tif"=>"Images",
        ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".m4v" or ".wmv"=>"Videos",
        ".wav" or ".mp3" or ".flac" or ".ogg" or ".aac" or ".m4a" or ".opus" or ".wma"=>"Music",
        ".pdf"=>"PDF",
        ".docx" or ".doc" or ".xlsx" or ".txt" or ".md" or ".pptx" or ".csv" or ".rtf"=>"Documents",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz"=>"Archives",
        _=>"Other files"
    };

    // Treat manually drawn frames as protected areas. Their contents and notes stay put.
    public bool Arrange(Entry[] entries,int width) {
        if(Error!=null || entries.Length==0) return false;
        var old=Snapshot();
        foreach(var group in Marks.Where(m=>m.Kind=="Group").ToArray()) RemoveLinks(group.End);
        Marks.RemoveAll(m=>m.Kind=="Group");
        var fixedAreas=Marks.Where(m=>m.Kind is "Frame" or "Note")
            .Select(m=>new Rect(m.Start.Column,m.Start.Row,m.Width,m.Height)).ToList();
        bool Pinned(Entry f) {
            var a=positions[f.Path];
            int side=StyleOf(f.Path).Size;
            return fixedAreas.Any(r=>r.Contains(new Point(a.X,a.Y)) || r.Contains(new Point(a.X+side/2d,a.Y+Rows(f.Path)/2d)));
        }
        var free=entries.Where(f=>!Pinned(f)).ToArray();
        foreach(var f in free) RemoveAnchor(positions[f.Path]);
        int left=fixedAreas.Count==0?0:Math.Max(0,(int)fixedAreas.Max(a=>a.Right)+4);
        foreach(var f in entries.Where(f=>At(positions[f.Path])==f.Path))
            left=Math.Max(left,positions[f.Path].Column+StyleOf(f.Path).Size+4);
        width=Math.Max(CardStyle.Max,Math.Max(width,(int)Math.Sqrt(free.Length)*Stride));
        int groupX=left,groupY=3,rowBottom=3;
        foreach(var group in free.GroupBy(Category).OrderBy(g=>g.Key=="Folders"?0:1).ThenBy(g=>g.Key)) {
            var cards=group.OrderByDescending(f=>StyleOf(f.Path).Size).ToArray();
            int desired=Math.Min(width,Math.Max(3*Stride,(int)Math.Ceiling(Math.Sqrt(cards.Length))*Stride));
            int col=1,row=1,tallest=0,w=0;
            var packed=new List<(string path,int x,int y)>();
            foreach(var item in cards) {
                int side=StyleOf(item.Path).Size;
                if(col>1 && col+side>desired) {row+=tallest+1; col=1;tallest=0;}
                packed.Add((item.Path,col,row));
                col+=side+1; tallest=Math.Max(tallest,Rows(item.Path)); w=Math.Max(w,col);
            }
            int h=row+tallest+1;
            if(groupX>left && groupX+w>left+width) {groupX=left;groupY=rowBottom+5;}
            foreach(var c in packed) Place(c.path,new Cell(groupX+c.x,groupY+c.y));
            Marks.Add(new BoardMark("Group",new Cell(groupX,groupY),w,h,group.Key));
            rowBottom=Math.Max(rowBottom,groupY+h);
            groupX+=w+3;
        }
        if(Save(null)) return true;
        Apply(old);
        return false;
    }

    public bool PlaceCopies(string[] paths,Cell start,int columns,bool atCursor=false) {
        if(Error!=null) return false;
        var old=Snapshot();
        var known=paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(string path in known) if(positions.TryGetValue(path,out var at)) RemoveAnchor(at);
        int i=0;
        foreach(string path in known) {
            Cell next;
            do {
                next=start.Shifted(i%columns*Stride,i/columns*Stride);
                i++;
            } while(atCursor && i==1 ? At(next)!=null : Intersects(next,path));
            Place(path,next);
        }
        if(Save(null)) return true;
        Apply(old);
        return false;
    }
}
