using System;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;

class GuiStartup {
    [StructLayout(LayoutKind.Sequential)] struct Counts {
        public long a,b,c,d;
        public uint faults,total,active,dead;
    }
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr CreateJobObjectW(IntPtr sa,IntPtr name);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool QueryInformationJobObject(IntPtr job,int info,out Counts counts,int size,IntPtr n);
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    static void Gui(string file){
        var bytes=File.ReadAllBytes(file);
        Check(BitConverter.ToUInt16(bytes,BitConverter.ToInt32(bytes,60)+92)==2,"not GUI");
    }
    static AutomationElement Get(AutomationElement win,string name){
        return win.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,name));
    }
    static string Registered(){
        using(var k=Registry.CurrentUser.OpenSubKey(@"Software\Classes\friendsmc-mc\shell\open\command")){
            string cmd=(string)k.GetValue("");
            string path=cmd.Split('"')[1];
            Check(cmd=="\""+path+"\" --web-start \"%1\"","unexpected app handler");
            Gui(path);
            return path;
        }
    }
    static int Count(IntPtr job){
        Counts c;
        Check(QueryInformationJobObject(job,1,out c,Marshal.SizeOf(typeof(Counts)),IntPtr.Zero),"job query");
        return (int)c.total;
    }
    [STAThread] static int Main(string[] args){
        try {
            string app=Path.GetFullPath(args[0]);
            Gui(app);
            string version=AssemblyName.GetAssemblyName(app).Version.ToString();
            IntPtr job=CreateJobObjectW(IntPtr.Zero,IntPtr.Zero);
            Check(AssignProcessToJobObject(job,Process.GetCurrentProcess().Handle),"job start "+Marshal.GetLastWin32Error());
            if(args.Length==3){
                string source=Path.GetFullPath(args[1]);
                string dir=Directory.CreateDirectory("self-"+Guid.NewGuid().ToString("N")).FullName;
                string target=Path.Combine(dir,"我的联机工具 (2).exe");
                File.Copy(source,target);
                string mode=args[2];
                if(mode=="custom")using(var fs=File.Open(target,FileMode.Append))fs.WriteByte(42);
                if(mode=="readonly")File.SetAttributes(target,FileAttributes.ReadOnly);
                byte[] prior=File.ReadAllBytes(target);
                bool replace=mode=="update";
                string priorVersion=AssemblyName.GetAssemblyName(source).Version.ToString();
                for(int run=0;run<(replace?2:1);run++){
                    int before=Count(job);
                    var existing=Process.GetProcesses().Select(p=>p.Id).ToArray();
                    using(var first=Process.Start(new ProcessStartInfo(target){UseShellExecute=false,WorkingDirectory=dir})){
                        var sw=Stopwatch.StartNew();
                        bool ok=false;
                        while(sw.ElapsedMilliseconds<54000 && !ok){
                            Thread.Sleep(150);
                            foreach(var p in Process.GetProcesses().Where(p=>!existing.Contains(p.Id) && (p.ProcessName.StartsWith("MinecraftConnect-")||p.Id==first.Id))){
                                try{
                                    if(p.HasExited||p.MainWindowHandle==IntPtr.Zero)continue;
                                    string gui=p.MainModule.FileName;
                                    if(!File.ReadAllBytes(gui).SequenceEqual(File.ReadAllBytes(app)))continue;
                                    var w=AutomationElement.FromHandle(p.MainWindowHandle);
                                    var status=Get(w,"Status");var btn=Get(w,"Launch");var ver=Get(w,"Version");
                                    if(status==null||btn==null||!btn.Current.IsEnabled||ver==null||!ver.Current.Name.Contains(version))continue;
                                    Console.WriteLine(mode+" "+run+" "+Path.GetFileName(gui)+" "+ver.Current.Name+" originalExited="+first.HasExited+" "+Get(w,"Detail").Current.Name);
                                    Check(p.CloseMainWindow() && p.WaitForExit(8000),"GUI close");
                                    ok=true;break;
                                }catch(InvalidOperationException){if(!p.HasExited)throw;}
                            }
                        }
                        Check(ok,"no updated GUI");
                        Check(first.WaitForExit(9000),"original not closed");
                    }
                    int processes=Count(job)-before;
                    Console.WriteLine("Processes "+processes);
                    if(run==1)Check(processes==1,"extra process at second startup");
                    Check(File.ReadAllBytes(target).SequenceEqual(replace?File.ReadAllBytes(app):prior),"wrong target state");
                    if(replace){
                        Gui(target);
                        Check(File.ReadAllBytes(target+"."+priorVersion+".bak").SequenceEqual(prior),"backup changed");
                    }else Check(Directory.GetFiles(dir,"*.bak").Length==0,"unexpected backup");
                    Check(Directory.GetFiles(dir,"*.tmp").Length==0,"temporary files");
                }
                Console.WriteLine("PASS "+mode+" "+priorVersion+" -> "+version);
                return 0;
            }
            if(args.Length==2){
                string old=Path.GetFullPath(args[1]);Gui(old);
                foreach(string mode in new[]{"upgrade","uri"}){
                    Check(File.ReadAllBytes(Registered()).SequenceEqual(File.ReadAllBytes(app)),"unverified handler");
                    int before=Count(job);
                    var info=mode=="upgrade"?new ProcessStartInfo(old){UseShellExecute=false}:new ProcessStartInfo("friendsmc-mc://launch/"){UseShellExecute=true};
                    var existing=Process.GetProcesses().Select(p=>p.Id).ToArray();
                    using(var original=Process.Start(info)){
                        var elapsed=Stopwatch.StartNew();
                        bool ok=false;
                        while(elapsed.ElapsedMilliseconds<52500 && !ok){
                            Thread.Sleep(200);
                            foreach(var p in Process.GetProcesses().Where(p=>!existing.Contains(p.Id) && (p.ProcessName.StartsWith("MinecraftConnect-")||p.ProcessName=="FriendsMCLauncher"))){
                                if(p.HasExited || p.MainWindowHandle==IntPtr.Zero)continue;
                                var path=p.MainModule.FileName;
                                if(!File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(app)))continue;
                                var w=AutomationElement.FromHandle(p.MainWindowHandle);
                                var status=Get(w,"Status");var btn=Get(w,"Launch");var ver=Get(w,"Version");
                                if(status==null||btn==null||!btn.Current.IsEnabled||ver==null||!ver.Current.Name.Contains(version)||status.Current.Name=="启动器更新")continue;
                                Console.WriteLine(mode+" "+Path.GetFileName(path)+" "+ver.Current.Name+" "+status.Current.Name);
                                Check(p.CloseMainWindow() && p.WaitForExit(6500),"GUI close");
                                ok=true;break;
                            }
                        }
                        Check(ok,"Did not find ready window");
                        if(original!=null)Check(original.WaitForExit(5500)&&original.ExitCode==0,"original app exit");
                    }
                    Console.WriteLine(mode+" job processes="+(Count(job)-before));
                    if(mode=="upgrade")Check(Count(job)-before==2,"unexpected helper");
                }
                return 0;
            }
            foreach(string mode in new[]{"cold","web"}){
                var start=Stopwatch.StartNew();
                string file=mode=="cold"?app:Registered();
                Check(File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(app)),"installed app differs");
                int before=Count(job);
                using(var p=Process.Start(new ProcessStartInfo(file,mode=="cold"?"":"--web-start friendsmc-mc://launch/"){UseShellExecute=false})){
                    try{
                        bool ready=false;
                        string last="";
                        while(!p.HasExited && start.ElapsedMilliseconds<53000){
                            Thread.Sleep(125);p.Refresh();
                            if(p.MainWindowHandle==IntPtr.Zero)continue;
                            var w=AutomationElement.FromHandle(p.MainWindowHandle);
                            var state=Get(w,"Status");var btn=Get(w,"Launch");var ver=Get(w,"Version");
                            if(state==null||btn==null||ver==null)continue;
                            string now=state.Current.Name;
                            if(now!=last){Console.WriteLine(mode+" "+start.ElapsedMilliseconds+"ms "+now);last=now;}
                            if(!btn.Current.IsEnabled || now=="启动器更新")continue;
                            Check(ver.Current.Name.Contains(version),"wrong version");
                            ((InvokePattern)Get(w,"ConfigTab").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                            for(int i=0;i<20 && Get(w,"Shortcut")==null;i++)Thread.Sleep(75);
                            Check(Get(w,"Shortcut")!=null,"shortcut control not found");
                            ready=true;break;
                        }
                        Check(ready,"launcher did not become ready");
                        Gui(Registered());
                    }finally{
                        if(!p.HasExited && p.MainWindowHandle!=IntPtr.Zero)p.CloseMainWindow();
                        Check(p.WaitForExit(8000) && p.ExitCode==0,"close failed");
                    }
                }
                Console.WriteLine(mode+" process count="+(Count(job)-before));
                Check(Count(job)-before==1,"unexpected child process");
            }
            string folder=Directory.CreateDirectory("links-"+Guid.NewGuid().ToString("N")).FullName;
            var m=Assembly.LoadFrom(app).GetType("MinecraftConnect").GetMethod("SaveShortcut",BindingFlags.Static|BindingFlags.NonPublic);
            m.Invoke(null,new object[]{folder,Registered()});
            string lnk=Directory.GetFiles(folder,"*.lnk").Single();
            Check(new FileInfo(lnk).Length>0,"no Windows shortcut");
            bool refused=false;
            try{m.Invoke(null,new object[]{folder,Registered()});}catch(TargetInvocationException e){refused=e.InnerException is IOException;}
            Check(refused,"existing link overwritten");
            Console.WriteLine("PASS "+version+" installed copy + GUI launches + native shortcut");
            return 0;
        }catch(Exception ex){Console.WriteLine(ex.GetBaseException());return 1;}
    }
}
