using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace Rasmo.Explorer;

// Coordinates are signed cell indices, independent of screen size, zoom and pan.
readonly record struct Cell(int Column, int Row, double FractionX=0, double FractionY=0)
{
    // Keep integer buckets for the spatial index and the exact point for cursor placement.
    public double X=>Column+FractionX;
    public double Y=>Row+FractionY;
    public static Cell AtPoint(double x,double y) {
        int col=(int)Math.Floor(x),row=(int)Math.Floor(y);
        return new(col,row,x-col,y-row);
    }
    public Cell Shifted(int dx,int dy)=>new(Column+dx,Row+dy,FractionX,FractionY);
    public Cell Offset(Vector delta,double pitch) => Shifted(
        (int)Math.Round(delta.X/pitch,MidpointRounding.AwayFromZero),
        (int)Math.Round(delta.Y/pitch,MidpointRounding.AwayFromZero));
}

readonly record struct CardStyle(int Size,int Tint)
{
    public const int Min=6,Max=30;
    public static readonly CardStyle Default=new(BoardLayout.Span,0);
    public static readonly string[] Palette={"757575","F24822","FF9E42","FFC943","66D575","5AD8CC","3DADFF","874FFF","F849C1",
        "D9D9D9","FFC7C2","FFE0C2","FFECBD","CDF4D3","C6FAF6","C2E5FF","DCCCFF","FFC2EC"};
    public static readonly string[] Colors=new[]{"242424","244963","244F4F","345238","655121","6B3C29","693441","53396B"}.Concat(Palette).ToArray();
    public bool Valid=>Size>=Min && Size<=Max && Tint>=0 && Tint<Colors.Length;
}

enum NoteStyle : byte { Solid, Tinted, Outline, TextOnly }
record BoardMark(string Kind,Cell Start,int Width,int Height,string Text,string End="") {
    public static readonly string[] NoteColors=new[]{"FFE18A","FFAC91","FFA8C9","CEB4FF","8FCBFF","83E2E0","B2E79A","EFEFEF"}.Concat(CardStyle.Palette).ToArray();
    public int FrameTint {get;init;}
    public static readonly string[] ArrowColors=new[]{"75D7FF","FFFFFF","000000"}.Concat(CardStyle.Palette).ToArray();
    public static readonly double[] ArrowWidths={2.5,1,1.5,4,6,8};
    public int ArrowTint {get;init;}
    public int ArrowWeight {get;init;}
    public string FrameColor=>FrameTint==0?"70BDE8":CardStyle.Colors[FrameTint];
    public string Formatting {get;init;}="";
    public int NoteColor {get;init;}
    public NoteStyle Style {get;init;}=Kind=="Frame"?NoteStyle.Tinted:NoteStyle.Solid;
    public string Accent=>Kind=="Frame"?FrameColor:NoteColors[NoteColor];
    public TextAlignment Horizontal {get;init;}=TextAlignment.Center;
    public VerticalAlignment Vertical {get;init;}=VerticalAlignment.Center;
    // Area marks use the otherwise empty endpoint field for a stable identity.
    public string End {get;init;}=Width>0 && End=="" ? "#"+Guid.NewGuid().ToString("N") : End;
    // Links have no position. Store the two edge numbers in their unused cell.
    public int SourceSide=>Start.Column;
    public int TargetSide=>Start.Row;
}

sealed partial class BoardLayout
{
    public readonly List<BoardMark> Marks=new();
    public bool Change(BoardMark before,BoardMark after) {
        if(Error!=null) return false;
        var old=Marks.ToArray();
        if(before!=null) Marks.Remove(before);
        if(before?.Width>0 && after==null) RemoveLinks(before.End);
        if(after!=null) Marks.Add(after);
        if(Save(null)) return true;
        Marks.Clear();Marks.AddRange(old);
        return false;
    }
    internal bool RemoveMarks(BoardMark[] marks) {
        if(Error!=null) return false;
        var old=Marks.ToArray();
        var selected=new HashSet<BoardMark>(marks);
        var ids=new HashSet<string>(marks.Where(m=>m.Width>0).Select(m=>m.End));
        Marks.RemoveAll(m=>selected.Contains(m) || (m.Width==0 && (ids.Contains(m.Text) || ids.Contains(m.End))));
        if(Save(null)) return true;
        Marks.Clear();Marks.AddRange(old);
        return false;
    }
    void RemoveLinks(string id)=>Marks.RemoveAll(m=>m.Width==0 && (m.Text==id || m.End==id));
    public bool Shift(BoardMark mark,Cell destination,bool preview=false) {
        if(Error!=null) return false;
        int dx=destination.Column-mark.Start.Column,dy=destination.Row-mark.Start.Row;
        if(dx==0 && dy==0) return true;
        Cell Offset(Cell c)=>c.Shifted(dx,dy);
        bool Inside(Cell c)=>c.Column>=mark.Start.Column && c.Row>=mark.Start.Row &&
            c.Column<mark.Start.Column+mark.Width && c.Row<mark.Start.Row+mark.Height;
        if(mark.Kind=="Note") {
            if(!preview) return Change(mark,mark with {Start=destination});
            Marks[Marks.IndexOf(mark)]=mark with {Start=destination};
            return true;
        }
        var group=positions.Where(p=>Inside(p.Value)).ToDictionary(p=>p.Key,p=>p.Value);
        foreach(var c in group.Values)
            if(At(Offset(c)) is string other && !group.ContainsKey(other)) return false;
        var marks=Marks.ToArray();
        foreach(var c in group.Values) RemoveAnchor(c);
        foreach(var p in group) Place(p.Key,Offset(p.Value));
        for(int i=0;i<Marks.Count;i++)
            if(Marks[i]==mark || (Marks[i].Width>0 && Inside(Marks[i].Start) &&
                (Marks[i].Kind=="Note" || (Marks[i].Start.Column+Marks[i].Width<=mark.Start.Column+mark.Width &&
                Marks[i].Start.Row+Marks[i].Height<=mark.Start.Row+mark.Height))))
                Marks[i]=Marks[i] with {Start=Offset(Marks[i].Start)};
        if(preview) return true;
        if(Save(null)) return true;
        Marks.Clear(); Marks.AddRange(marks);
        foreach(var c in group.Values) RemoveAnchor(Offset(c));
        foreach(var p in group) Place(p.Key,p.Value);
        return false;
    }
    internal void Rollback(LayoutState state)=>Apply(state);
    internal bool CommitPreview()=>Error==null && Save(null);
    internal bool PreviewResize(string path,Cell start,int size) {
        var style=StyleOf(path) with {Size=size};
        if(!style.Valid || (At(start) is string other && other!=path)) return false;
        RemoveAnchor(positions[path]);
        Place(path,start);
        styles[path]=style;
        return true;
    }
    readonly Dictionary<string,CardStyle> styles=new(StringComparer.OrdinalIgnoreCase);
    public CardStyle StyleOf(string path)=>styles.TryGetValue(path,out var style)?style:CardStyle.Default;
    readonly Dictionary<string,double> ratios=new(StringComparer.OrdinalIgnoreCase);
    readonly int initialColumns;
    readonly Entry[] entries;
    public int MaxRows {get;private set;}=CardStyle.Max;
    public Rect CardBounds(string path) {
        var c=positions[path];
        return new Rect(c.X,c.Y,StyleOf(path).Size,Rows(path));
    }
    public int Rows(string path,int width=0) {
        if(width==0) width=StyleOf(path).Size;
        if(!ratios.TryGetValue(path,out var ratio)) return width;
        // Suppress floating point noise at integral cell boundaries.
        double height=width*ratio;
        return Math.Max(1,(int)Math.Ceiling(height-height*1e-15));
    }
    public bool SetRatio(string path,double ratio) {
        if(!(ratio>0 && ratio<=32768) || !positions.ContainsKey(path)) return false;
        int old=Rows(path);
        ratios[path]=ratio;
        MaxRows=Math.Max(MaxRows,Rows(path,CardStyle.Max));
        return old!=Rows(path);
    }
    public void Reflow() {
        if(Saved || Error!=null) return;
        occupied.Clear();regions.Clear();
        int row=0,height=0,col=0;
        foreach(var f in entries) {
            Place(f.Path,new Cell(col*Stride,row));
            height=Math.Max(height,Rows(f.Path));
            if(++col==initialColumns) {row+=height+1;col=height=0;}
        }
    }
    public const int Span=12;
    public const int Stride=Span+1;
    readonly Dictionary<string,Cell> positions=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Cell,string> occupied=new();
    // Index anchors by tile-sized regions so zooming out doesn't scan every tiny grid square.
    readonly Dictionary<Cell,HashSet<Cell>> regions=new();
    readonly Dictionary<string,int> layers=new(StringComparer.OrdinalIgnoreCase);
    int front;
    public int Layer(string path)=>layers[path];
    readonly string file,legacy;
    readonly bool portable;
    public Cell this[string path] => positions[path];
    public string At(Cell cell) => occupied.TryGetValue(cell,out var path) ? path : null;
    public bool Saved {get;private set;}
    public int Revision {get;private set;}
    public string Error {get;private set;}

    public BoardLayout(string folder,Entry[] all,int columns,string storage=null,string page="") {
        entries=all;initialColumns=columns;
        portable=storage==null && folder!=Files.Home && folder!=Files.PC && Path.IsPathRooted(folder);
        legacy=Path.Combine(storage??Path.Combine(FolderData.Root,"Boards"),FolderData.Hash(folder)+page+".grid");
        file=portable?FolderData.PathFor(folder,"board"+page+".grid"):legacy;
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in all) paths.Add(f.Path);
        try {
            var source=portable?FolderData.Import(legacy,file,true):file;
            if(File.Exists(source)) {
                using var reader=new BinaryReader(File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete));
                int version=reader.ReadInt32();
                bool relative=portable && source==file;
                if(relative) version-=10;
                string Resolve(string reference)=>relative?FolderData.Decode(folder,reference):reference;
                if(version<1 || version>11) throw new InvalidDataException();
                int count=reader.ReadInt32();
                if(count<0) throw new InvalidDataException();
                for(int i=0;i<count;i++) {
                    string path=Resolve(reader.ReadString());
                    var cell=new Cell(reader.ReadInt32(),reader.ReadInt32());
                    if(version>=5) {
                        double fx=reader.ReadDouble(),fy=reader.ReadDouble();
                        if(!(fx>=0 && fx<1 && fy>=0 && fy<1)) throw new InvalidDataException();
                        cell=new Cell(cell.Column,cell.Row,fx,fy);
                    }
                    if(version==1) cell=new Cell(cell.Column*Span,cell.Row*Span);
                    var style=version>=3 ? new CardStyle(reader.ReadInt32(),reader.ReadInt32()) : CardStyle.Default;
                    if(paths.Contains(path) && !positions.ContainsKey(path) && !occupied.ContainsKey(cell)) {
                        if(style.Valid) styles[path]=style;
                        Place(path,cell);
                    }
                }
                if(version>=4) {
                    int marks=reader.ReadInt32();
                    for(int i=0;i<marks;i++) {
                        var m=new BoardMark(reader.ReadString(),new(reader.ReadInt32(),reader.ReadInt32()),
                            reader.ReadInt32(),reader.ReadInt32(),reader.ReadString(),Resolve(reader.ReadString()));
                        if(version>=11 && m.Kind=="Note") {
                            double fx=reader.ReadDouble(),fy=reader.ReadDouble();
                            if(!(fx>=0 && fx<1 && fy>=0 && fy<1)) throw new InvalidDataException();
                            m=m with {Start=new Cell(m.Start.Column,m.Start.Row,fx,fy)};
                        }
                        if(version>=10 && m.Kind=="Arrow") {
                            int tint=reader.ReadByte(),weight=reader.ReadByte();
                            if(tint>=BoardMark.ArrowColors.Length || weight>=BoardMark.ArrowWidths.Length) throw new InvalidDataException();
                            m=m with {ArrowTint=tint,ArrowWeight=weight};
                        }
                        if(version>=9 && m.Kind=="Frame") {
                            // Legacy frames have zero style bits and a translucent fill.
                            int packed=reader.ReadByte();
                            int tint=packed & 63;
                            if(packed>=192) throw new InvalidDataException();
                            if(tint>=CardStyle.Colors.Length) throw new InvalidDataException();
                            m=m with {FrameTint=tint,Style=packed<64?NoteStyle.Tinted:packed<128?NoteStyle.Solid:NoteStyle.Outline};
                        }
                        if(m.Kind is "Line" or "Arrow") m=m with {Text=Resolve(m.Text)};
                        if(m.Kind=="Note") {
                            if(version>=6) {
                                var h=(TextAlignment)reader.ReadByte();
                                var v=(VerticalAlignment)reader.ReadByte();
                                if(h>TextAlignment.Center || v>VerticalAlignment.Bottom) throw new InvalidDataException();
                                m=m with {Horizontal=h,Vertical=v};
                                if(version>=7) {
                                    int color=reader.ReadByte();
                                    var style=(NoteStyle)reader.ReadByte();
                                    if(color>=BoardMark.NoteColors.Length || style>NoteStyle.TextOnly) throw new InvalidDataException();
                                    m=m with {NoteColor=color,Style=style,Formatting=version>=8?reader.ReadString():""};
                                }
                            } else m=m with {Horizontal=TextAlignment.Left,Vertical=VerticalAlignment.Top};
                        }
                        if(m.Kind is "Frame" or "Group" or "Note") {
                            paths.Add(m.End);
                            Marks.Add(m);
                        } else if(m.Kind is "Line" or "Arrow") Marks.Add(m with {Kind="Arrow"});
                    }
                    Marks.RemoveAll(m=>m.Kind=="Arrow" && (!paths.Contains(m.Text) || !paths.Contains(m.End)));
                }
                Saved=true;
                if(source!=file) CameraError="Layout is local only. Check folder permissions and refresh.";
            }
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) {
            Error="Could not read the saved layout. Changes will not be saved.";
        }

        // Fill holes only after all persisted items have claimed their cells.
        int next=0;
        foreach(var f in all) {
            if(positions.ContainsKey(f.Path)) continue;
            Cell free;
            do {
                free=new(next%columns*Stride,next/columns*Stride);
                next++;
            } while(Intersects(free,f.Path));
            Place(f.Path,free);
        }
    }

    static int Region(int value)=>(int)Math.Floor((double)value/Span);
    static Cell RegionOf(Cell c)=>new(Region(c.Column),Region(c.Row));
    public IEnumerable<Cell> Anchors(int left,int top,int right,int bottom) {
        if(((long)Region(bottom)-Region(top)+1)*((long)Region(right)-Region(left)+1)>regions.Count*4L+128) {
            foreach(var a in occupied.Keys)
                if(a.Column>=left && a.Column<=right && a.Row>=top && a.Row<=bottom) yield return a;
            yield break;
        }
        for(int r=Region(top);r<=Region(bottom);r++)
            for(int c=Region(left);c<=Region(right);c++)
                if(regions.TryGetValue(new Cell(c,r),out var cells))
                    foreach(var a in cells)
                        if(a.Column>=left && a.Column<=right && a.Row>=top && a.Row<=bottom)
                            yield return a;
    }
    bool Intersects(Cell cell,string path) {
        int width=StyleOf(path).Size,height=Rows(path);
        foreach(var a in Anchors(cell.Column-CardStyle.Max,cell.Row-MaxRows,cell.Column+width,cell.Row+height)) {
            int size=StyleOf(At(a)).Size;
            if(a.X+size>cell.X && a.Y+Rows(At(a))>cell.Y && a.X<cell.X+width && a.Y<cell.Y+height) return true;
        }
        return false;
    }
    void Place(string path,Cell cell) {
        if(!layers.ContainsKey(path)) layers[path]=++front;
        positions[path]=cell;
        occupied[cell]=path;
        var region=RegionOf(cell);
        if(!regions.TryGetValue(region,out var cells)) regions[region]=cells=new();
        cells.Add(cell);
    }
    void RemoveAnchor(Cell cell) {
        occupied.Remove(cell);
        var region=RegionOf(cell);
        var cells=regions[region];
        cells.Remove(cell);
        if(cells.Count==0) regions.Remove(region);
    }
    void Swap(string path,Cell target) {
        Cell from=positions[path];
        string other=At(target);
        RemoveAnchor(from);
        Place(path,target);
        if(other!=null) Place(other,from);
    }

    public bool Move(string path,Cell target) {
        Cell from=positions[path];
        if(from==target) return true;
        if(Error!=null) return false;
        Swap(path,target);
        if(Save(path)) return true;
        Swap(path,from);
        return false;
    }

    public bool Customize(string path,CardStyle style) {
        if(Error!=null || !style.Valid || !positions.ContainsKey(path)) return false;
        var old=StyleOf(path);
        if(old==style) return true;
        styles[path]=style;
        if(Save(path)) return true;
        styles[path]=old;
        return false;
    }
    internal bool SaveRename(string before,string after)=>Error==null && Save(null,before,after);
    internal bool SaveNames(Dictionary<string,string> names)=>Error==null && Save(null,names:names);
    bool Save(string path,string before=null,string after=null,Dictionary<string,string> names=null) {
        string Updated(string value) {
            if(names!=null && value!=null && names.TryGetValue(value,out var renamed)) value=renamed;
            if(before!=null && Files.Same(value,before)) value=after;
            return portable?FolderData.Encode(value):value;
        }
        string temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            if(portable) FolderData.Prepare(file);
            else Directory.CreateDirectory(Path.GetDirectoryName(file));
            using(var writer=new BinaryWriter(File.Open(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))) {
                bool exactNotes=Marks.Any(m=>m.Kind=="Note" && (m.Start.FractionX!=0 || m.Start.FractionY!=0));
                bool arrows=exactNotes || Marks.Any(m=>m.Kind=="Arrow" && (m.ArrowTint!=0 || m.ArrowWeight!=0));
                bool frames=arrows || Marks.Any(m=>m.Kind=="Frame" && (m.FrameTint!=0 || m.Style!=NoteStyle.Tinted));
                bool formatted=frames || Marks.Any(m=>m.Formatting.Length>0);
                bool notes=Marks.Any(m=>m.Kind=="Note");
                bool precise=frames || notes || positions.Values.Any(c=>c.FractionX!=0 || c.FractionY!=0);
                writer.Write((portable?10:0)+(exactNotes?11:arrows?10:frames?9:formatted?8:notes?7:precise?5:4));
                writer.Write(positions.Count);
                foreach(var key in System.Linq.Enumerable.OrderBy(positions.Keys,k=>k==path?int.MaxValue:layers[k])) {
                    writer.Write(Updated(key));
                    writer.Write(positions[key].Column);
                    writer.Write(positions[key].Row);
                    if(precise) {
                        writer.Write(positions[key].FractionX);
                        writer.Write(positions[key].FractionY);
                    }
                    var style=StyleOf(key);
                    writer.Write(style.Size);
                    writer.Write(style.Tint);
                }
                writer.Write(Marks.Count);
                foreach(var m in Marks) {
                    writer.Write(m.Kind); writer.Write(m.Start.Column); writer.Write(m.Start.Row);
                    writer.Write(m.Width); writer.Write(m.Height);
                    writer.Write(m.Kind is "Line" or "Arrow"?Updated(m.Text):m.Text);
                    writer.Write(Updated(m.End));
                    if(exactNotes && m.Kind=="Note") {
                        writer.Write(m.Start.FractionX);
                        writer.Write(m.Start.FractionY);
                    }
                    if(arrows && m.Kind=="Arrow") {
                        writer.Write((byte)m.ArrowTint);
                        writer.Write((byte)m.ArrowWeight);
                    }
                    if(frames && m.Kind=="Frame") writer.Write((byte)(m.FrameTint | ((m.Style==NoteStyle.Tinted?0:m.Style==NoteStyle.Solid?1:2)<<6)));
                    if(m.Kind=="Note") {
                        writer.Write((byte)m.Horizontal);
                        writer.Write((byte)m.Vertical);
                        writer.Write((byte)m.NoteColor);
                        writer.Write((byte)m.Style);
                        if(formatted) writer.Write(m.Formatting);
                    }
                }
            }
            if(File.Exists(file)) File.Replace(temporary,file,null);
            else File.Move(temporary,file);
            if(path!=null) layers[path]=++front;
            if(names==null) Revision++;
            Saved=true;
            return true;
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
            Error="Could not save the change. Refresh to retry.";
            try {File.Delete(temporary);} catch(IOException) {} catch(UnauthorizedAccessException) {}
            return false;
        }
    }
}
