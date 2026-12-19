using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

partial class MinecraftConnect
{
    // The only eligible target is a verified earlier launcher in our own launch
    // chain. No destination path comes from the protocol, arguments or network.
    sealed class OriginalLauncher : IDisposable
    {
        readonly Process original;
        readonly string path, hash;
        readonly Version version;
        static string Here { get { return typeof(MinecraftConnect).Assembly.Location; } }
        static string Signal(int pid) { return InstanceName()+".handoff."+pid; }

        OriginalLauncher(Process p,string file,Version v,string digest){
            original=p;path=file;version=v;hash=digest;
        }
        public void Dispose(){original.Dispose();}

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Entry {
            public uint size,usage,pid;
            public UIntPtr heap;
            public uint module,threads,parent;
            public int priority;
            public uint flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string name;
        }
        [DllImport("kernel32.dll")] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags,uint id);
        [DllImport("kernel32.dll")] static extern bool Process32FirstW(SafeFileHandle snapshot,ref Entry entry);
        [DllImport("kernel32.dll")] static extern bool Process32NextW(SafeFileHandle snapshot,ref Entry entry);

        static Process Parent(Process child){
            using(var snap=CreateToolhelp32Snapshot(2,0)){
                var entry=new Entry{size=(uint)Marshal.SizeOf(typeof(Entry))};
                if(snap.IsInvalid || !Process32FirstW(snap,ref entry))return null;
                do{
                    if(entry.pid!=child.Id)continue;
                    var p=Process.GetProcessById((int)entry.parent);
                    if(p.StartTime>child.StartTime || p.SessionId!=child.SessionId){p.Dispose();return null;}
                    return p;
                }while(Process32NextW(snap,ref entry));
            }
            return null;
        }
        static bool LocalFile(string file){
            if(!Path.IsPathRooted(file) || file.StartsWith(@"\\") ||
               !String.Equals(Path.GetExtension(file),".exe",StringComparison.OrdinalIgnoreCase))return false;
            var drive=new DriveInfo(Path.GetPathRoot(file));
            if(drive.DriveType!=DriveType.Fixed && drive.DriveType!=DriveType.Removable)return false;
            var info=new FileInfo(file);
            if(!info.Exists || info.Length>8388608 || info.IsReadOnly ||
               (info.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            for(var dir=info.Directory;dir!=null;dir=dir.Parent)
                if((dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        static string Hash(string file){
            using(var input=File.OpenRead(file))
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
        }
        static bool Known(string file,out Version v,out string digest){
            v=null;digest=null;
            if(!LocalFile(file))return false;
            digest=Hash(file);
            using(var r=new StreamReader(typeof(MinecraftConnect).Assembly.GetManifestResourceStream("LauncherHistory.txt"))){
                string line;
                while((line=r.ReadLine())!=null){
                    var fields=line.Split('|');
                    if(fields.Length==2 && fields[1]==digest && Version.TryParse(fields[0],out v) && v<Build)
                        return AssemblyName.GetAssemblyName(file).Version==v;
                }
            }
            return false;
        }
        static Release VerifiedSelf(){
            if(!IsUpdateCopy() || !File.Exists(Manifest) || new FileInfo(Manifest).Length>4096)return null;
            var r=Release.Verify(File.ReadAllText(Manifest));
            if(r.Number!=Build || !String.Equals(Here,r.FileName,StringComparison.OrdinalIgnoreCase)
                || !LocalFile(Here) || Hash(Here)!=r.Hash)return null;
            return r;
        }

        // Legacy console builds wait for the cached child until it exits. A brief
        // handoff releases that wait before the real GUI opens. A newer parent
        // uses the same signal directly, so no extra handoff is needed.
        public static bool Start(ProcessStartInfo info){
            using(var self=Process.GetCurrentProcess())
            using(var ready=new EventWaitHandle(false,EventResetMode.AutoReset,Signal(self.Id)))
            using(var child=Process.Start(info)){
                if(child==null)return false;
                for(int i=0;i<50 && !child.HasExited;i++)
                    if(ready.WaitOne(100))return true;
                return !child.HasExited;
            }
        }
        static OriginalLauncher Find(Process p){
            for(int hops=0;p!=null && hops<6;hops++){
                string file=p.MainModule.FileName;
                bool cache=String.Equals(Path.GetDirectoryName(file),Updates,StringComparison.OrdinalIgnoreCase);
                Version v;string h;
                if(!cache){
                    if(Known(file,out v,out h))return new OriginalLauncher(p,file,v,h);
                    break;
                }
                if(!String.Equals(file,Here,StringComparison.OrdinalIgnoreCase) && !Known(file,out v,out h))break;
                var next=Parent(p);p.Dispose();p=next;
            }
            if(p!=null)p.Dispose();
            return null;
        }
        public static bool Capture(bool web,out OriginalLauncher target){
            target=null;
            if(!IsUpdateCopy())return false;
            try{
                if(VerifiedSelf()==null)return false;
                Process parent;
                using(var self=Process.GetCurrentProcess())parent=Parent(self);
                if(parent==null)return false;
                var id=parent.Id;
                bool same=String.Equals(parent.MainModule.FileName,Here,StringComparison.OrdinalIgnoreCase);
                target=Find(parent);
                EventWaitHandle ready;
                if(EventWaitHandle.TryOpenExisting(Signal(id),out ready)){
                    using(ready)ready.Set();
                    return false;
                }
                if(target==null || same)return false;
                var start=new ProcessStartInfo(Here,web?"--web-start "+WebLaunchUri:""){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Updates
                };
                return Start(start);
            }catch(Exception){return false;}
        }
        public string Complete(){
            string tmp=null;
            try{
                if(!original.WaitForExit(6000))throw new IOException();
                var release=VerifiedSelf();
                if(release==null || !LocalFile(path) || Hash(path)!=hash)throw new IOException();
                var dir=Path.GetDirectoryName(path);
                string id=Guid.NewGuid().ToString("N");
                string stage=Path.Combine(dir,".friendsmc-"+id+".tmp");
                string backup=path+"."+version+".bak";
                if(File.Exists(backup) || Directory.Exists(backup))backup=path+"."+version+"-"+id+".bak";
                using(var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    tmp=stage;
                    using(var input=File.OpenRead(Here))input.CopyTo(output);
                    output.Flush(true);
                }
                if(Hash(tmp)!=release.Hash || !LocalFile(path) || Hash(path)!=hash)throw new IOException();
                File.Replace(tmp,path,backup);
                tmp=null;
                if(Hash(path)!=release.Hash || Hash(backup)!=hash)throw new IOException();
                return "原启动文件已更新，下次直接双击 "+Path.GetFileName(path)+" 即可。";
            }catch(Exception){
                return "原启动文件未能更新。可在设置中创建桌面快捷方式，直接打开图形版。";
            }finally{
                if(tmp!=null)try{File.Delete(tmp);}catch(Exception){}
            }
        }
    }
}
