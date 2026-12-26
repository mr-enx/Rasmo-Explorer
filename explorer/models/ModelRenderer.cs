using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Run native import in a short-lived process, separate from the Explorer UI.
static unsafe class ModelRenderer
{
    // Prefixes of Assimp 6's x64 C structures. Only read positions and indices.
    struct Scene { public uint flags; public IntPtr root; public uint count; public Mesh** meshes; }
    struct Mesh { public uint types,vertices,faces; public Point* positions; public IntPtr normals,tangents,bitangents;
        public fixed ulong colors[8],uv[8]; public fixed uint components[8]; public Face* indices; }
    struct Face { public uint count; public uint* indices; }
    struct Point { public float x,y,z; }
    [DllImport("Assimp64.dll",CallingConvention=CallingConvention.Cdecl)]
    static extern Scene* aiImportFileFromMemory(byte* data,uint length,uint flags,string hint);
    [DllImport("Assimp64.dll",CallingConvention=CallingConvention.Cdecl)]
    static extern void aiReleaseImport(Scene* scene);

    const int size=192;
    static readonly int[] pixels=new int[size*size];
    static readonly float[] depth=new float[size*size];

    static int Main(string[] args) {
        try {
            using var input=File.OpenRead(args[0]);
            if(input.Length==0 || input.Length>uint.MaxValue) return 1;
            const uint triangulate=8,preTransformVertices=256;
            Scene* scene;
            using(var mapped=MemoryMappedFile.CreateFromFile(input,null,0,MemoryMappedFileAccess.Read,HandleInheritability.None,true))
            using(var view=mapped.CreateViewAccessor(0,0,MemoryMappedFileAccess.Read)) {
                byte* data=null;
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
                try {scene=aiImportFileFromMemory(data,(uint)input.Length,triangulate|preTransformVertices,Path.GetExtension(args[0]).Substring(1).ToLowerInvariant());}
                finally {view.SafeMemoryMappedViewHandle.ReleasePointer();}
            }
            if(scene==null) return 1;
            try { Draw(scene); } finally { aiReleaseImport(scene); }
            if(!Array.Exists(pixels,p=>p!=0)) return 1;
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(size,size,96,96,PixelFormats.Bgra32,null,pixels,size*4)));
            using var output=File.Create(args[1]);
            encoder.Save(output);
            return 0;
        } catch(Exception) { return 1; }
    }

    static void Draw(Scene* scene) {
        float left=float.MaxValue,top=left,right=float.MinValue,bottom=right;
        for(int i=0;i<scene->count;i++) {
            var mesh=scene->meshes[i];
            for(int j=0;j<mesh->vertices;j++) {
                // Three-quarter orthographic view, looking down slightly.
                var v=mesh->positions[j];
                float z=.5f*v.x+.866f*v.z;
                float x=.866f*v.x-.5f*v.z,y=.342f*z-.94f*v.y;
                mesh->positions[j]=new Point{x=x,y=y,z=.94f*z+.342f*v.y};
                left=Math.Min(left,x); right=Math.Max(right,x);
                top=Math.Min(top,y); bottom=Math.Max(bottom,y);
            }
        }
        float scale=(size-12)/Math.Max(right-left,bottom-top);
        for(int i=0;i<depth.Length;i++) depth[i]=float.NegativeInfinity;
        for(int i=0;i<scene->count;i++) {
            var mesh=scene->meshes[i];
            var p=mesh->positions;
            for(int j=0;j<mesh->vertices;j++) {
                p[j].x=(p[j].x-(left+right)/2)*scale+size/2;
                p[j].y=(p[j].y-(top+bottom)/2)*scale+size/2;
                p[j].z*=scale;
            }
            for(int j=0;j<mesh->faces;j++) {
                var face=mesh->indices[j];
                if(face.count!=3) continue;
                var f=face.indices;
                if(f[0]<mesh->vertices && f[1]<mesh->vertices && f[2]<mesh->vertices)
                    Triangle(p[f[0]],p[f[1]],p[f[2]]);
            }
        }
    }

    static void Triangle(Point a,Point b,Point c) {
        float ux=b.x-a.x,uy=b.y-a.y,uz=b.z-a.z,vx=c.x-a.x,vy=c.y-a.y,vz=c.z-a.z;
        float nx=uy*vz-uz*vy,ny=uz*vx-ux*vz,nz=ux*vy-uy*vx;
        if(Math.Abs(nz)<.00001f) return;
        double light=(-.4*nx-.7*ny+.58*nz)*Math.Sign(nz)/Math.Sqrt(nx*nx+ny*ny+nz*nz);
        int shade=105+(int)(115*Math.Max(-.35,light));
        int color=unchecked((int)0xff000000) | (shade<<16) | ((shade+12)<<8) | (shade+24);
        int x0=Math.Max(0,(int)Math.Min(a.x,Math.Min(b.x,c.x))),x1=Math.Min(size-1,(int)Math.Max(a.x,Math.Max(b.x,c.x)));
        int y0=Math.Max(0,(int)Math.Min(a.y,Math.Min(b.y,c.y))),y1=Math.Min(size-1,(int)Math.Max(a.y,Math.Max(b.y,c.y)));
        for(int y=y0;y<=y1;y++) for(int x=x0;x<=x1;x++) {
            float u=((x-a.x)*vy-(y-a.y)*vx)/nz,v=((y-a.y)*ux-(x-a.x)*uy)/nz;
            if(u<0 || v<0 || u+v>1) continue;
            float z=a.z+u*uz+v*vz;
            int k=y*size+x;
            if(z>depth[k]) {depth[k]=z;pixels[k]=color;}
        }
    }
}
