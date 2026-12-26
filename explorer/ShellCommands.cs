using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Rasmo.Explorer;

// Keep the shell's menu alive while Windows requests submenus and owner-drawn items.
static partial class ShellCommands
{
    [ComImport,Guid("000214E6-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder {
        void ParseDisplayName(); void EnumObjects(); void BindToObject(); void BindToStorage(); void CompareIDs();
        void CreateViewObject(IntPtr hwnd,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IShellView view);
        void GetAttributesOf();
        void GetUIObjectOf(IntPtr hwnd,uint count,[In,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=1)] IntPtr[] children,
            ref Guid iid,IntPtr reserved,[MarshalAs(UnmanagedType.Interface)] out IContextMenu menu);
    }
    [ComImport,Guid("000214E3-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellView {
        void GetWindow(); void ContextSensitiveHelp(); void TranslateAccelerator(); void EnableModeless();
        void UIActivate(); void Refresh(); void CreateViewWindow(); void DestroyViewWindow();
        void GetCurrentInfo(); void AddPropertySheetPages(); void SaveViewState(); void SelectItem();
        void GetItemObject(uint scope,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IContextMenu menu);
    }
    [ComImport,Guid("000214E4-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IContextMenu {
        [PreserveSig] int QueryContextMenu(IntPtr menu,uint index,uint first,uint last,uint flags);
        void InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(UIntPtr id,uint flags,IntPtr reserved,[Out,MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder text,uint size);
    }
    [ComImport,Guid("000214F4-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2 {
        void QueryContextMenu(); void InvokeCommand(); void GetCommandString();
        [PreserveSig] int HandleMenuMsg(uint message,IntPtr w,IntPtr l);
    }
    [ComImport,Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3 {
        void QueryContextMenu(); void InvokeCommand(); void GetCommandString(); void HandleMenuMsg();
        [PreserveSig] int HandleMenuMsg2(uint message,IntPtr w,IntPtr l,out IntPtr result);
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct InvokeInfo {
        public int size,mask;
        public IntPtr owner,verb,parameters,directory;
        public int show,hotKey;
        public IntPtr icon;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void SHParseDisplayName(string path,IntPtr context,out IntPtr item,uint attributes,IntPtr result);
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHBindToParent(IntPtr item,ref Guid iid,out IShellFolder parent,out IntPtr child);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItem item);
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem {
        void BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IShellFolder folder);
    }
    [DllImport("shell32.dll")] static extern IntPtr ILFindLastID(IntPtr pidl);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point p);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu,uint flags,int x,int y,IntPtr hwnd,IntPtr options);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);

    internal static int WithMenu(Window owner,string[] paths,bool background=false,bool inspect=false,string findVerb=null) {
        if(paths.Length==0) throw new IOException("Select a file or folder.");
        var hwnd=new WindowInteropHelper(owner).Handle;
        var ids=new IntPtr[paths.Length];
        var children=new IntPtr[paths.Length];
        Guid folderId=typeof(IShellFolder).GUID,menuId=typeof(IContextMenu).GUID;
        IShellFolder folder=null;
        IContextMenu commands=null;
        IShellItem item=null;
        IShellView view=null;
        try {
            if(background) {
                var itemId=typeof(IShellItem).GUID;
                var handler=new Guid("3981E224-F559-11D3-8E3A-00C04F6837D5");
                var viewId=typeof(IShellView).GUID;
                SHCreateItemFromParsingName(paths[0],IntPtr.Zero,ref itemId,out item);
                item.BindToHandler(IntPtr.Zero,ref handler,ref folderId,out folder);
                folder.CreateViewObject(hwnd,ref viewId,out view);
                view.GetItemObject(0,ref menuId,out commands);
            } else {
                if(paths.Any(p=>!Files.Same(Path.GetDirectoryName(p),Path.GetDirectoryName(paths[0]))))
                    throw new IOException("Select items from one folder.");
                for(int i=0;i<paths.Length;i++) {
                    SHParseDisplayName(paths[i],IntPtr.Zero,out ids[i],0,IntPtr.Zero);
                    children[i]=ILFindLastID(ids[i]);
                }
                SHBindToParent(ids[0],ref folderId,out folder,out children[0]);
                folder.GetUIObjectOf(hwnd,(uint)paths.Length,children,ref menuId,IntPtr.Zero,out commands);
            }
            return Show(hwnd,commands,inspect,findVerb);
        } finally {
            if(commands!=null) Marshal.ReleaseComObject(commands);
            if(view!=null) Marshal.ReleaseComObject(view);
            if(folder!=null) Marshal.ReleaseComObject(folder);
            if(item!=null) Marshal.ReleaseComObject(item);
            foreach(var id in ids) if(id!=IntPtr.Zero) Marshal.FreeCoTaskMem(id);
        }
    }

    static int Show(IntPtr hwnd,IContextMenu commands,bool inspect,string findVerb) {
        var menu=CreatePopupMenu();
        if(menu==IntPtr.Zero) throw new IOException("Unable to create the Windows menu.");
        var source=HwndSource.FromHwnd(hwnd);
        IntPtr Forward(IntPtr window,int message,IntPtr w,IntPtr l,ref bool handled) {
            IntPtr result=IntPtr.Zero;
            if(message is 0x117 or 0x2B or 0x2C or 0x120) {
                if(commands is IContextMenu3 advanced)
                    handled=advanced.HandleMenuMsg2((uint)message,w,l,out result)==0;
                else if(commands is IContextMenu2 extended)
                    handled=extended.HandleMenuMsg((uint)message,w,l)==0;
            }
            return result;
        }
        try {
            int result=commands.QueryContextMenu(menu,0,1,0x7fff,0x100);
            Marshal.ThrowExceptionForHR(result);
            if(findVerb!=null) {
                var name=new System.Text.StringBuilder(260);
                for(uint index=0;index<(result&0xffff);index++) {
                    name.Clear();
                    // GCS_VERBW returns the locale-independent command name.
                    if(commands.GetCommandString((UIntPtr)index,4,IntPtr.Zero,name,260)==0 &&
                        Files.Same(name.ToString(),findVerb)) return 1;
                }
                return 0;
            }
            if(inspect) return GetMenuItemCount(menu);
            GetCursorPos(out var point);
            source.AddHook(Forward);
            int choice;
            try {choice=TrackPopupMenuEx(menu,0x102,point.X,point.Y,hwnd,IntPtr.Zero);}
            finally {source.RemoveHook(Forward);}
            if(choice!=0) Invoke(commands,hwnd,new IntPtr(choice-1));
            return choice;
        } finally {DestroyMenu(menu);}
    }

    internal static void Invoke(IContextMenu commands,IntPtr hwnd,IntPtr verb) {
        var info=new InvokeInfo {size=Marshal.SizeOf<InvokeInfo>(),owner=hwnd,verb=verb,show=1};
        commands.InvokeCommand(ref info);
    }
}
