using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

partial class MinecraftConnect {
    sealed partial class Install {
        internal string JavaWindow { get; private set; }
        internal string RuntimeNote { get; private set; }

        static string LocalFolder(string raw){
            if(String.IsNullOrWhiteSpace(raw))return null;
            try{
                string path=raw.Trim().Trim('"');
                if(path.Length<3 || path[1]!=':' || path[2]!='\\' || path.Contains(";"))return null;
                path=Path.GetFullPath(path);
                if(path.Length>3)path=path.TrimEnd(Path.DirectorySeparatorChar);
                if(new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)return null;
                CheckPath(path);
                return path;
            }catch(Exception){return null;}
        }
        static string[] FolderList(string parent){
            try{
                if(LocalFolder(parent)!=null && Directory.Exists(parent))
                    return Directory.GetDirectories(parent);
            }catch(Exception){}
            return new string[0];
        }
        static string[] PclBins(){
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\PCL")){
                    if(key==null)return new string[0];
                    var raw=key.GetValue("LaunchArgumentJavaAll") as string;
                    if(String.IsNullOrEmpty(raw) || raw.Length>262144)return new string[0];
                    var rows=new JavaScriptSerializer().Deserialize<Dictionary<string,object>[]>(raw);
                    return rows.Where(x=>x!=null && x.ContainsKey("Path") && x["Path"] is string)
                               .Select(x=>(string)x["Path"]).ToArray();
                }
            }catch(Exception){return new string[0];}
        }
        IEnumerable<string> ConfiguredBins(){
            string home=LocalFolder(Environment.GetEnvironmentVariable("JAVA_HOME"));
            if(home!=null)yield return Path.Combine(home,"bin");
            foreach(var bin in PclBins())yield return bin;
            foreach(var bin in (Environment.GetEnvironmentVariable("PATH")??"").Split(';'))yield return bin;
            var program=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach(var vendor in FolderList(program)){
                ct.ThrowIfCancellationRequested();
                yield return Path.Combine(vendor,"bin");
                foreach(var homeDir in FolderList(vendor))yield return Path.Combine(homeDir,"bin");
            }
        }
        IEnumerable<string> GameRuntimes(){
            var app=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var locations=new List<string>{Path.Combine(app,".minecraft","runtime")};
            if(existing!=null){
                locations.Add(Path.Combine(existing.Library,"runtime"));
                locations.Add(Path.Combine(existing.Library,"java"));
            }
            locations.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                      "FriendsMC","FriendsMC-26.4","java"));
            foreach(var parent in locations.Distinct(StringComparer.OrdinalIgnoreCase)){
                yield return parent;
                foreach(var d in FolderList(parent)){
                    yield return d;
                    foreach(var inner in FolderList(d))yield return inner;
                }
            }
        }
        static bool X64Java(string path){
            if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
            using(var reader=new BinaryReader(File.OpenRead(path))){
                if(reader.ReadUInt16()!=0x5a4d)return false;
                reader.BaseStream.Position=0x3c;
                reader.BaseStream.Position=reader.ReadUInt32();
                if(reader.ReadUInt32()!=0x4550 || reader.ReadUInt16()!=0x8664)return false;
            }
            return FileVersionInfo.GetVersionInfo(path).FileMajorPart==25;
        }
        bool Probe(string bin){
            string exe=Path.Combine(bin,"java.exe"), window=Path.Combine(bin,"javaw.exe");
            if(!X64Java(exe)||!X64Java(window))return false;
            var home=Directory.GetParent(bin);
            if(home==null||!File.Exists(Path.Combine(home.FullName,"lib","modules"))||
               !File.Exists(Path.Combine(bin,"server","jvm.dll")))return false;
            var cfg=new ProcessStartInfo(exe,"-XX:+UnlockDiagnosticVMOptions -XX:-UseBASE64Intrinsics -XshowSettings:properties -version"){
                UseShellExecute=false,WorkingDirectory=bin,CreateNoWindow=true,
                RedirectStandardError=true,RedirectStandardOutput=true
            };
            using(var proc=Process.Start(cfg)){
                var err=proc.StandardError.ReadToEndAsync();
                var output=proc.StandardOutput.ReadToEndAsync();
                var clock=Stopwatch.StartNew();
                while(!proc.WaitForExit(100)){
                    if(ct.IsCancellationRequested||clock.ElapsedMilliseconds>4500){
                        try{proc.Kill();}catch(InvalidOperationException){}
                        ct.ThrowIfCancellationRequested();
                        return false;
                    }
                }
                if(proc.ExitCode!=0 || !Task.WaitAll(new Task[]{err,output},1000))return false;
                var lines=err.Result.Split('\n').Select(line=>line.Trim()).ToArray();
                if(!lines.Contains("java.specification.version = 25") || !lines.Contains("os.arch = amd64") ||
                   !lines.Contains("sun.arch.data.model = 64"))return false;
            }
            JavaWindow=window;
            RuntimeNote="复用本机 Java 25";
            report(RuntimeNote,1,1);
            return true;
        }
        bool FindJava(Entry[] java){
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var raw in ConfiguredBins()){
                ct.ThrowIfCancellationRequested();
                var bin=LocalFolder(raw);
                if(bin==null||!seen.Add(bin))continue;
                try{if(Probe(bin))return true;}
                catch(OperationCanceledException){throw;}
                catch(Exception){}
            }
            // Files in an imported game are not trusted as Java just by name.
            // Match the launcher's complete pinned distribution first.
            foreach(var raw in GameRuntimes()){
                ct.ThrowIfCancellationRequested();
                string home=LocalFolder(raw);
                if(home==null)continue;
                string bin=Path.Combine(home,"bin");
                if(!seen.Add(bin)||!File.Exists(Path.Combine(bin,"javaw.exe")))continue;
                try{
                    if(java.All(e=>Verified(e,Path.Combine(home,e.Relative.Substring(e.Relative.IndexOf('/',5)+1)))) &&
                       Probe(bin))return true;
                }catch(OperationCanceledException){throw;}
                catch(Exception){}
            }
            return false;
        }
        void PrepareJava(){
            report("校验 Java 25 运行环境",0,1);
            var java=files.Where(x=>x.Url=="-").ToArray();
            var entry=java.Single(x=>x.Relative.EndsWith("/bin/javaw.exe",StringComparison.Ordinal));
            if(java.All(x=>x.Good())){
                JavaWindow=entry.Path;
                RuntimeNote="复用已校验的 Java 25";
                report(RuntimeNote,1,1);
                return;
            }
            report("检测本机 64 位 Java 25",0,1);
            if(FindJava(java))return;
            var pkg=files.Single(x=>x.Relative=="runtime.zip");
            report("校验 Java 25 缓存包",0,1);
            if(!pkg.Good())DownloadBatch(new[]{pkg},"Java 25",1);
            report("解压 Java 25",0,java.Length);
            using(var zip=new System.IO.Compression.ZipArchive(File.OpenRead(pkg.Path))){
                int i=0;
                foreach(var e in java){
                    ct.ThrowIfCancellationRequested();
                    if(!e.Good()){
                        var item=zip.GetEntry(e.Relative.Substring(5));
                        if(item==null)throw new InvalidDataException(e.Relative);
                        using(var s=item.Open())Write(e,s);
                    }
                    if(++i%25==0||i==java.Length)report("解压并校验 Java 25",i,java.Length);
                }
            }
            JavaWindow=entry.Path;
            RuntimeNote="已补齐 Java 25";
        }
    }
}
