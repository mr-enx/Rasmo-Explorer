using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Rasmo.Explorer;

// Accessed on the WPF dispatcher. Decoders only return frozen images.
// A disappearing tile releases its own request, not another tile's preview.
sealed class PreviewCache {
    sealed class Pending {
        internal readonly CancellationTokenSource Stop=new();
        internal Task<(BitmapSource image,int count)> Work;
        internal int Readers;
    }
    readonly Dictionary<(string,int,DateTime,long),Pending> loading=new();
    readonly Dictionary<(string,int,DateTime,long),(BitmapSource Image,int Count,long Cost,LinkedListNode<(string,int,DateTime,long)> Node)> images=new();
    readonly LinkedList<(string,int,DateTime,long)> order=new();
    readonly long budget;
    readonly int capacity;
    long bytes;
    internal PreviewCache(int megabytes,int count) {budget=megabytes*1024L*1024;capacity=count;}
    internal bool TryGet((string,int,DateTime,long) key,out BitmapSource image) {
        image=null;
        if(!images.TryGetValue(key,out var hit)) return false;
        order.Remove(hit.Node);
        order.AddLast(hit.Node);
        image=hit.Image;
        return true;
    }
    internal void Trim(long limit) {
        while(order.Count>0 && (bytes>limit || images.Count>capacity)) {
            var key=order.First.Value;
            bytes-=images[key].Cost;
            images.Remove(key);
            order.RemoveFirst();
        }
    }
    internal async Task<(BitmapSource image,int count)> Get((string,int,DateTime,long) key,
        Func<CancellationToken,Task<(BitmapSource image,int count)>> decode,CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        if(TryGet(key,out var cached)) return (cached,images[key].Count);
        if(!loading.TryGetValue(key,out var pending)) {
            pending=new Pending();
            pending.Work=decode(pending.Stop.Token);
            loading.Add(key,pending);
        }
        pending.Readers++;
        var stopped=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration=cancel.Register(()=>stopped.TrySetResult(true));
        try {
            if(!pending.Work.IsCompleted) await Task.WhenAny(pending.Work,stopped.Task);
            cancel.ThrowIfCancellationRequested();
            var value=await pending.Work;
            if(!images.ContainsKey(key)) {
                var image=value.image;
                long cost=image==null?64:(long)image.PixelWidth*image.PixelHeight*Math.Max(4,(image.Format.BitsPerPixel+7)/8);
                if(cost<=budget) {
                    images.Add(key,(image,value.count,cost,order.AddLast(key)));
                    bytes+=cost;
                    Trim(budget);
                }
            }
            return value;
        } finally {
            if(--pending.Readers==0) {
                loading.Remove(key);
                if(!pending.Work.IsCompleted) pending.Stop.Cancel();
                _=pending.Work.ContinueWith(t=>{if(t.IsFaulted) _=t.Exception;pending.Stop.Dispose();},TaskScheduler.Default);
            }
        }
    }
}
