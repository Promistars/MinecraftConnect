using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms=System.Windows.Forms;

partial class MinecraftConnect {
    static volatile string NetworkStatus;
    static partial class Pcl {
        const string InstanceName="FriendsMC 26.4 Xaero";
        public static string Revision {get{return "v"+LocalCatalog().Revision+"  ·  "+LocalCatalog().Items.Count+" 个模组";}}
        public static string[][] ListMods(string game){
            var catalog=LocalCatalog();
            var plan=InspectMods(catalog,Path.Combine(game,"mods"));
            return catalog.Items.Select(m=>new[]{m.Name,plan.Installed.Contains(m.Id)?"已安装":plan.Disabled.Contains(m.Id)?"已禁用":"待补装",m.Id}).Concat(ExtraRows(game)).ToArray();
        }
        public static void CheckGame(string dir){if(Directory.Exists(dir))CheckWritableInstance(dir);}
        // .NET Framework can block inside a proxy CONNECT even after Abort().
        // Only the caller can validate or install bytes. A late response is discarded.
        static byte[] TimedMod(string url,int size,int idleMs,Action<int> progress,
                               CancellationToken ct,string key){
            ct.ThrowIfCancellationRequested();
            var clock=Stopwatch.StartNew();
            object gate=new object();
            bool active=true;
            var job=Task.Run(()=>Download(url,size,idleMs,received=>{
                lock(gate){
                    if(!active)throw new OperationCanceledException();
                    clock.Restart();
                    progress(received);
                }
            },ct,key));
            var jobs=new Task[]{job};
            try{
                while(Task.WaitAny(jobs,150,ct)<0){
                    lock(gate){
                        if(clock.ElapsedMilliseconds>=idleMs)
                            throw new WebException("下载超时",WebExceptionStatus.Timeout);
                    }
                }
                return job.GetAwaiter().GetResult();
            }finally{
                lock(gate)active=false;
                job.ContinueWith(t=>t.Exception.Handle(e=>true),TaskContinuationOptions.OnlyOnFaulted);
            }
        }
        static byte[] FetchMod(ModItem item,Install.Batch batch,bool mirror,CancellationToken ct){
            string source=mirror?"relay 备用":"Modrinth";
            string key=mirror?BoundToken():null;
            batch.Show(item.Name,item.Size,0,false,source);
            var data=TimedMod(mirror?MirrorPrefix+item.Sha:item.Url,item.Size,mirror?30000:12000,
                received=>batch.Show(item.Name,item.Size,received,false,source),ct,key);
            ct.ThrowIfCancellationRequested();
            using(var stream=new MemoryStream(data)){
                if(data.Length!=item.Size||Digest(stream)!=item.Sha)
                    throw new InvalidDataException("模组校验失败");
            }
            batch.Show(item.Name,item.Size,item.Size,true,source);
            return data;
        }
        static string Failure(Exception ex){
            var web=ex as WebException;
            if(web!=null){
                using(var r=web.Response as HttpWebResponse){
                    if(r!=null){
                        if(r.StatusCode==HttpStatusCode.Unauthorized)return "设备验证未通过";
                        return "HTTP "+(int)r.StatusCode;
                    }
                }
                return web.Status==WebExceptionStatus.RequestCanceled||web.Status==WebExceptionStatus.Timeout
                    ?"下载超时":"连接失败";
            }
            return ex is InvalidDataException?"文件校验失败":ex.Message;
        }
        public static void PrepareMods(Install setup, Action<string,int,int> update,CancellationToken ct){
            string game=setup.Game;
            ct.ThrowIfCancellationRequested();
            update("核对服务器模组清单",0,1);
            Install.CheckPath(game);Directory.CreateDirectory(game);CheckWritableInstance(game);
            RefreshCatalog();
            var catalog=LocalCatalog();
            var plan=InspectMods(catalog,Path.Combine(game,"mods"));
            var batch=new Install.Batch(setup,plan.Missing.Count,plan.Missing.Sum(x=>(long)x.Size));
            bool useMirror=false;
            AddMissing(catalog,plan,game,item=>{
                string primary="",backup="";
                // Remember a successful fallback for this batch only. Never send
                // the device token to a URL selected by a mod or by a redirect.
                for(int attempt=0;attempt<3;attempt++){
                    ct.ThrowIfCancellationRequested();
                    bool mirror=attempt==1?!useMirror:useMirror;
                    try{
                        var data=FetchMod(item,batch,mirror,ct);
                        useMirror=mirror;
                        return data;
                    }catch(Exception ex){
                        ct.ThrowIfCancellationRequested();
                        if(!(ex is WebException || ex is IOException || ex is InvalidDataException ||
                             ex is CryptographicException || ex is ObjectDisposedException))throw;
                        if(mirror)backup=Failure(ex);else primary=Failure(ex);
                        if(attempt<2){
                            string detail=(mirror?"relay "+backup:"Modrinth "+primary)+
                                (mirror?"，正在切换到 Modrinth":"，正在切换到 relay 备用下载");
                            if(setup.Display!=null)setup.Display(detail,item.Name+" · "+SizeText(item.Size),0);
                            else update(detail,0,1);
                            if(attempt==1)ct.WaitHandle.WaitOne(650);
                        }
                    }
                }
                throw new IOException(item.Name+" 补装未完成。Modrinth "+primary+"，relay "+backup+
                                      "。请检查网络和设备绑定后点击「检查并补装」重试。");
            });
            const string cfg="xaero/minimap/Multiplayer_127.0.0.1/config.txt";
            string path=Path.Combine(game,cfg);
            Install.CheckPath(Path.GetDirectoryName(path));
            if(!File.Exists(path))Atomic(path,Utf.GetBytes("teleportationEnabled:false\n"),false);
            SyncExtras(setup,update,ct);
            update("模组与材质包校验完成",1,1);
        }
        public static void SaveSettings(string path,string value){Atomic(path,Utf.GetBytes(value),true);}
    }
    static string ReadPlayer(){
        if(!File.Exists(Profile))return null;
        var a=Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Profile),null,DataProtectionScope.CurrentUser)).Split('\n');
        if(a.Length!=3||!Regex.IsMatch(a[0],@"\A[A-Za-z0-9_]{3,16}\z"))throw new IOException("设备资料无法读取，请重新绑定。");
        return a[0];
    }
    static void Claim(string name,string code){
        if(!Regex.IsMatch(name,@"\A[A-Za-z0-9_]{3,16}\z")||!Regex.IsMatch(code,@"\A(?:[A-Za-z0-9_-]{24}|MOVE-[A-Za-z0-9_-]{32})\z"))
            throw new IOException("请核对代码，昵称须为 3–16 位英文字母、数字或下划线。");
        if(!File.Exists(Profile)){Register(code,name);return;}
        var bytes=new byte[32];
        using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
        string key=BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
        if(!ViaWebsite((code.Length==37?"MOVE ":"CLAIM ")+code+" "+name+" "+key))
            throw new IOException("绑定未通过，请确认邀请码或换机码和昵称大小写。原凭证已保留。");
        Save(name,key,"");Register();
    }
    static void Background(Task task){
        task.ContinueWith(t=>Console.WriteLine(t.Exception.GetBaseException().Message),TaskContinuationOptions.OnlyOnFaulted);
    }
    static async Task Listen(TcpListener server){
        try{
            while(true){
                TcpClient game=await server.AcceptTcpClientAsync().ConfigureAwait(false);
                Background(Relay(game));
            }
        }catch(ObjectDisposedException){}catch(SocketException){}catch(InvalidOperationException){}
    }
    // IShellLinkW, in Windows SDK vtable order. No command interpreter or script host.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW {
        void GetPath(IntPtr path,int size,IntPtr data,uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription(IntPtr text,int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)]string text);
        void GetWorkingDirectory(IntPtr text,int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)]string path);
        void GetArguments(IntPtr text,int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)]string args);
        void GetHotkey(out ushort key);
        void SetHotkey(ushort key);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation(IntPtr path,int size,out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)]string path,int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)]string path,uint reserved);
        void Resolve(IntPtr hwnd,uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)]string path);
    }
    static void SaveShortcut(string folder,string launcher){
        string path=Path.Combine(folder,"FriendsMC 启动器.lnk");
        if(File.Exists(path))throw new IOException("已存在同名快捷方式。请先检查或改名，原文件已保留。");
        string tmp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".lnk");
        var link=(IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
        try{
            link.SetPath(launcher);
            link.SetWorkingDirectory(Path.GetDirectoryName(launcher));
            link.SetDescription("FriendsMC 独立启动器");
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(tmp,true);
            File.Move(tmp,path);
        }finally{
            Marshal.FinalReleaseComObject(link);
            if(File.Exists(tmp))File.Delete(tmp);
        }
    }
    sealed partial class Desktop {
        internal Window win;
        readonly string settings=Path.Combine(Path.GetDirectoryName(Profile),"standalone","settings.txt");
        readonly MemoryMappedViewAccessor portMap;
        string root,player,address,afterBind;
        bool busy,playing,exit;
        TcpListener listener;
        CancellationTokenSource stop;
        readonly DispatcherTimer timer=new DispatcherTimer();
        T Get<T>(string name) where T:class {return (T)win.FindName(name);}
        TextBlock Label(string id){return Get<TextBlock>(id);}
        Button Btn(string id){return Get<Button>(id);}
        void Visible(string id,bool show){
            Get<FrameworkElement>(id).Visibility=show?Visibility.Visible:Visibility.Collapsed;
            if(id=="Picker"||id=="Binding")UpdateAccess();
        }
        void On(string id,Action f){Btn(id).Click+=(s,e)=>{try{f();}catch(Exception ex){Error(ex);}};}
        void Error(Exception ex){
            string message=ex.GetBaseException().Message;
            State("操作未完成",message);
            MessageBox.Show(win,message,"FriendsMC",MessageBoxButton.OK,MessageBoxImage.Information);
        }
        void State(string title,string text){
            Label("Status").Text=title;Label("Status").ToolTip=title;Label("Detail").Text=text;Label("Detail").ToolTip=text;StatusIcon();
        }
        public void BeginStartup(bool web,OriginalLauncher original){
            updating=true;UpdateAccess();
            var bar=Get<ProgressBar>("Progress");
            bar.IsIndeterminate=true;
            Visible("Progress",true);
            string ready=Label("Status").Text, detail=Label("Detail").Text;
            State("启动器更新","正在核对本机版本和签名…");
            EventHandler rendered=null;
            rendered=async (sender,args)=>{
                win.ContentRendered-=rendered;
                try{
                    string notice=await Task.Run(()=>CheckRelease(!IsUpdateCopy(),text=>{
                        win.Dispatcher.InvokeAsync(()=>{if(!exit && updating)State("启动器更新",text);});
                    }));
                    if(exit)return;
                    if(StartCached(web?"--web-start "+WebLaunchUri:"")){win.Close();return;}
                    if(original!=null){
                        State("正在更新原启动文件","正在校验新版，并为原文件保留备份…");
                        notice=await Task.Run(()=>original.Complete());
                        if(exit)return;
                    }
                    // Repair old console registrations as soon as the GUI starts,
                    // even when the user has not bound a device or joined a game.
                    RegisterProtocol();
                    await Task.Run(()=>OriginalLauncher.Maintain());
                    if(exit)return;
                    State(ready,notice??detail);
                }catch(Exception){
                    if(!exit)State(ready,"网页唤起登记失败。可在设置中重新启用。");
                }finally{
                    if(!exit){bar.IsIndeterminate=false;Visible("Progress",false);updating=false;UpdateAccess();StatusIcon();}
                }
            };
            win.ContentRendered+=rendered;
        }
        void Progress(string text,int at,int count){
            string detail=count>1?at+" / "+count+" 个文件":"正在检查本地文件";
            if(text.StartsWith("复用"))detail="无需下载 Java 运行包";
            if(text=="核对服务器模组清单")detail="检查清单签名和本机已安装的模组";
            if(text=="模组校验完成")detail="模组已就绪";
            DisplayStep(text,detail,100.0*at/Math.Max(1,count));
        }
        void DisplayStep(string title,string detail,double percent){
            win.Dispatcher.InvokeAsync(()=>{
                if(!busy || exit)return;
                State(title,detail);
                Get<ProgressBar>("Progress").Value=percent;
            });
        }
        string Instance {get{return External?dataDir:Path.Combine(root,"instance");}}
        int Memory {get{return (int)Get<Slider>("Ram").Value*1024;}}
        void SaveSettings(){SaveLocation(root,versionDir,dataDir);}
        void Meta(){
            Label("Meta").Text="Fabric 0.20.1      /      "+Pcl.Revision+"      /      Java 25  ·  "+Memory/1024+" GiB";
            Label("Version").Text="启动器  "+Build;
            Label("RamValue").Text=(Memory/1024)+" GiB";
            Label("Nickname").Text=player??"绑定设备";
            Label("Nickname").ToolTip=player;
            Get<TextBox>("Location").Text=Instance;
            Get<TextBox>("Location").ToolTip=Instance;
            Visible("ResetGame",External);
            Label("LocationTitle").Text=External?"已有版本  ·  "+Path.GetFileName(versionDir):"独立游戏目录";
            Label("LocationNote").Text=(External?"沿用原存档、模组和设置。":"")+"自动复用可用的本机 Java 25。缺少的运行文件保存在 "+root;
            Label("Hint").Text=External?"已关联   ·   "+Path.GetFileName(versionDir):"启动时自动检查并补齐游戏和模组";
            Label("Hint").ToolTip=Instance;
            Label("ActionText").Text=playing?"游戏运行中":player==null?"绑定并进服":"一键进服";
            Visible("Copy",address!=null);Visible("Connect",address==null);
            Visible("Progress",busy);Visible("Abort",busy&&stop!=null);
            foreach(var n in new[]{"Launch","Browse","Existing","ResetGame","Repair","Account","Connect","Sync","Closet","WebLink"})
                Btn(n).IsEnabled=!busy&&!playing;
            Btn("Account").IsEnabled=!busy&&!playing&&address==null;
            Btn("Closet").IsEnabled=!busy && player!=null;
            Get<Slider>("Ram").IsEnabled=!busy&&!playing;
            Visible("KeyP",!playing&&!busy);StatusIcon();
        }
        void Switch(string page){
            foreach(var n in new[]{"Hero","Mods","Config"}){
                Visible(n,n==page);
                var b=Btn(n=="Hero"?"HomeTab":n+"Tab");
                b.Tag=n==page?"active":null;
                System.Windows.Automation.AutomationProperties.SetItemStatus(b,n==page?"当前页面":"");
            }
            if(page=="Mods")ShowMods();
        }
        async void ShowMods(){
            try{
                int request=++modGeneration;
                var dir=CheckedInstance();
                var entries=await Task.Run(()=>Pcl.ListMods(dir));
                if(dir!=Instance||exit||request!=modGeneration)return;
                PopulateMods(entries);
            }catch(Exception ex){if(!exit)Error(ex);}
        }
        void OpenFolder(string path){
            Install.CheckPath(path);Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe","\""+path+"\""){UseShellExecute=false});
        }
        void Choose(){
            using(var f=new Forms.FolderBrowserDialog{Description="选择独立实例的父文件夹，将使用其中的 FriendsMC-26.4 目录。",ShowNewFolderButton=true}){
                if(f.ShowDialog()!=Forms.DialogResult.OK)return;
                var dir=f.SelectedPath;
                if(Path.GetFileName(dir)=="instance" && Directory.GetParent(dir)!=null && Directory.GetParent(dir).Name=="FriendsMC-26.4")
                    dir=Directory.GetParent(dir).FullName;
                if(Path.GetFileName(dir)!="FriendsMC-26.4")dir=Path.Combine(dir,"FriendsMC-26.4");
                if(dir.Split('\\').Any(x=>x=="saves"||x=="versions"))
                    throw new IOException("请在存档和版本文件夹之外选择独立安装位置。关联旧版本请点「使用已有游戏」。");
                Install.CheckPath(dir);
                SetLocation(dir,null,null);
            }
        }
        void Prompt(string mode){
            afterBind=mode;
            Get<TextBox>("Player").Text=player??"";
            Get<PasswordBox>("Code").Clear();Visible("Binding",true);
            Get<TextBox>("Player").Focus();
        }
        void Request(string mode){
            if(mode!="repair"&&mode!="mods"&&player==null){Prompt(mode);return;}
            Start(mode,null,null);
        }
        async void Start(string mode,string name,string code){
            if(busy||playing)return;
            busy=true;
            bool setup=mode=="play"||mode=="repair"||mode=="mods";
            if(setup)stop=new CancellationTokenSource();
            var ct=stop==null?CancellationToken.None:stop.Token;
            try{
                Meta();
                var existing=setup?Selected():null;
                if(mode!="repair"&&mode!="mods"&&address==null){
                    State("验证设备","正在连接 FriendsMC_server");
                    await Task.Run(()=>{if(code!=null)Claim(name,code);else Register();});
                    player=ReadPlayer();
                    if(exit)return;
                    ct.ThrowIfCancellationRequested();
                    listener=OpenGamePort();
                    address=listener.LocalEndpoint.ToString();
                    if(portMap!=null){portMap.Write(0,((IPEndPoint)listener.LocalEndpoint).Port);RegisterWebLaunch();}
                    Background(Listen(listener));
                    Meta();
                    State("联机已开启",address+"    ·    请保持启动器运行");
                }
                if(!setup)return;
                Pcl.CheckGame(Instance);
                var setupGame=new Install(root,Progress,ct,existing){Display=DisplayStep};
                int memory=Memory;
                await Task.Run(()=>{
                    if(mode!="mods")setupGame.Prepare();
                    if(existing!=null)Selected();
                    Pcl.PrepareMods(setupGame,Progress,ct);
                });
                ct.ThrowIfCancellationRequested();
                if(mode!="play"){
                    State("校验完成", (mode=="mods"?"":setupGame.RuntimeNote+"  ·  ")+setupGame.Summary+
                        (existing!=null && mode!="mods"?"  ·  复用 "+setupGame.Reused+" 个原游戏文件":""));
                    return;
                }
                if(exit)return;
                FriendsMCServerList.Save(Instance,address);
                var options=Path.Combine(Instance,"options.txt");
                if(!File.Exists(options))Pcl.SaveSettings(options,"onboardAccessibility:false\n");
                NetworkStatus=null;
                using(var proc=setupGame.Play(player,address,memory)){
                    playing=true;busy=false;Meta();State("游戏启动中 · "+setupGame.RuntimeNote,setupGame.Summary+"    ·    自动进服 "+address);
                    await Task.Run(()=>proc.WaitForExit());
                    NetworkStatus=null;
                    if(!exit)State(proc.ExitCode==0?"游戏已退出":"游戏异常退出",proc.ExitCode==0?"联机仍可用，点击一键进服即可重开。":"退出码 "+proc.ExitCode+"    ·    在设置中打开日志目录查看 latest.log");
                }
            }catch(OperationCanceledException){State("本次操作已取消","已完成的文件会保留，下次只补齐缺失或损坏的文件。");}
            catch(Exception e){
                if(!exit){
                    if(address==null)try{player=ReadPlayer();}catch{player=null;}
                    Error(e);
                }
            }finally{
                busy=playing=false;
                if(stop!=null){stop.Dispose();stop=null;}
                if(!exit){Meta();if(Get<Grid>("Mods").IsVisible)ShowMods();}
            }
        }
        bool protocolReady;
        string RegisterProtocol(){
            string path=EnableWebLaunch();
            protocolReady=true;
            return path;
        }
        // Only a single-use ticket goes in the fragment. Never send a device key to the browser.
        Func<string> siteTicket=()=>WebTicket(true);
        bool openingSite;
        async void VisitSite(){
            if(openingSite)return;
            openingSite=true;
            try{
                var account=player;
                string ticket=null;
                if(!String.IsNullOrEmpty(account)){
                    try{ticket=await Task.Run(siteTicket);}
                    catch(Exception){
                        if(!exit && account==player)State("官网已切换为普通访问","自动授权未完成，请在网页上用联机工具授权。");
                    }
                }
                if(exit || account!=player)return;
                string fragment=ticket==null ? (protocolReady?"#friendsmc-launcher-ready":"")
                    : (protocolReady?"#site-ready=":"#site=")+ticket;
                openPage("https://mc.example.com/mc"+fragment);
            }catch(Exception){State("未能打开官网","请检查默认浏览器设置。");}
            finally{openingSite=false;}
        }
        Action<string> openPage=url=>Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
        public Desktop(MemoryMappedViewAccessor map,string testDir=null){
            portMap=map;
            using(var s=typeof(Desktop).Assembly.GetManifestResourceStream("Shell.xaml"))win=(Window)XamlReader.Load(s);
            var work=SystemParameters.WorkArea;
            win.MinWidth=Math.Max(320,Math.Min(win.MinWidth,work.Width-12));
            win.MinHeight=Math.Max(310,Math.Min(win.MinHeight,work.Height-12));
            win.Width=Math.Min(work.Width-12,win.Width);win.Height=Math.Min(work.Height-12,win.Height);
            root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FriendsMC","FriendsMC-26.4");
            int ram=4096;
            if(testDir!=null){root=testDir;settings=Path.Combine(testDir,"test-settings.txt");}
            if(File.Exists(settings)){
                var v=File.ReadAllLines(settings);
                if((v.Length==2||v.Length==4)&&Path.IsPathRooted(v[0])&&Path.GetFileName(v[0])=="FriendsMC-26.4"&&int.TryParse(v[1],out ram)){
                    root=v[0];
                    if(v.Length==4){versionDir=v[2];dataDir=v[3];}
                }
            }
            InitAppearance();
            if(testDir==null)try{player=ReadPlayer();}catch{player=null;}
            Get<Slider>("Ram").Value=ram/1024;
            Get<Slider>("Ram").ValueChanged+=(s,e)=>{try{Meta();if(testDir==null)SaveSettings();}catch(Exception ex){Error(ex);}};
            On("HomeTab",()=>Switch("Hero"));On("ConfigTab",()=>Switch("Config"));On("ModsTab",()=>Switch("Mods"));
            On("Launch",()=>Request("play"));On("Connect",()=>Request("connect"));On("Sync",()=>Request("mods"));On("Repair",()=>Request("repair"));
            On("Browse",Choose);On("Abort",()=>{if(stop!=null)stop.Cancel();});
            ImportControls();
            On("Folder",()=>OpenFolder(CheckedInstance()));On("Logs",()=>OpenFolder(Path.Combine(CheckedInstance(),"logs")));
            On("Copy",()=>{Clipboard.SetText(address);State("已复制游戏地址",address);});
            On("Website",VisitSite);
            On("Closet",async()=>{try{await Task.Run(()=>OpenBrowser(true));}catch(Exception e){Error(e);}});
            On("WebLink",()=>{RegisterProtocol();State("网页唤起已启用","在 /mc 点击启动或授权即可。");});
            On("Shortcut",()=>{
                SaveShortcut(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),RegisterProtocol());
                State("桌面快捷方式已创建","以后双击「FriendsMC 启动器」即可直接打开图形界面。");
            });
            On("Account",()=>Prompt("connect"));On("CancelBind",()=>{Get<PasswordBox>("Code").Clear();Visible("Binding",false);});
            On("DoBind",()=>{
                var pwd=Get<PasswordBox>("Code");var code=pwd.Password.Trim();pwd.Clear();
                var who=Get<TextBox>("Player").Text.Trim();
                Visible("Binding",false);Start(afterBind,who,code);
            });
            win.PreviewKeyDown+=(s,e)=>{
                if(updating||System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.None)return;
                var key=e.Key;
                if(Get<Grid>("Binding").IsVisible||Get<Grid>("Picker").IsVisible){
                    if(key==System.Windows.Input.Key.Escape && !Versions.IsDropDownOpen && !Locations.IsDropDownOpen){
                        Btn(Get<Grid>("Binding").IsVisible?"CancelBind":"CancelPick").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        e.Handled=true;
                    }
                    return;
                }
                if(Get<TextBox>("ModSearch").IsKeyboardFocusWithin){
                    if(key==System.Windows.Input.Key.Escape){
                        Get<TextBox>("ModSearch").Clear();Btn("ModsTab").Focus();e.Handled=true;
                    }
                    return;
                }
                if(key==System.Windows.Input.Key.C && address!=null){Clipboard.SetText(address);State("已复制游戏地址",address);e.Handled=true;}
                if(key==System.Windows.Input.Key.K && Btn("Closet").IsEnabled){Btn("Closet").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));e.Handled=true;}
                if(key==System.Windows.Input.Key.P && Btn("Launch").IsEnabled){Request("play");e.Handled=true;}
            };
            timer.Interval=TimeSpan.FromSeconds(1);
            timer.Tick+=(s,e)=>{if(!busy&&NetworkStatus!=null){State("联机中    ·    "+address,NetworkStatus);NetworkStatus=null;}};
            timer.Start();
            win.Closing+=(s,e)=>{
                if((busy||playing)&&MessageBox.Show(win,playing?"关闭启动器会断开当前联机，仍要关闭吗？":"当前操作尚未完成，确定退出吗？","FriendsMC",MessageBoxButton.YesNo)!=MessageBoxResult.Yes){e.Cancel=true;return;}
                exit=true;timer.Stop();if(stop!=null)stop.Cancel();if(listener!=null)listener.Stop();
            };
            Meta();Switch("Hero");State(player==null?"欢迎来到 FriendsMC":"准备就绪",External?"已有游戏    ·    "+Instance:player==null?"首次进服请准备好服主发来的邀请码。":"自动选线    ·    本地直连优先，支持多线路热备");
        }
    }
    [STAThread]
    static void Main(string[] args){
        try{
            ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            bool web=args.Length==2&&args[0]=="--web-start";
            if(web&&args[1]==ClosetUri){OpenBrowser(true);return;}
            if(web&&args[1]!=WebLaunchUri&&args[1]!=PreviousWebLaunchUri){AuthorizeTab(args[1]);return;}
            OriginalLauncher original;
            bool handedOff=OriginalLauncher.Capture(web,out original);
            using(original)
            using(var mutex=new Mutex(false,InstanceName())){
                if(handedOff)return;
                bool own;
                try{own=mutex.WaitOne(IsUpdateCopy()?5000:0);}catch(AbandonedMutexException){own=true;}
                if(!own){MessageBox.Show("联机启动器已经运行。请从任务栏打开原窗口。","FriendsMC");return;}
                try{
                    using(var m=MemoryMappedFile.CreateOrOpen(InstanceName()+".port",sizeof(int)))
                    using(var port=m.CreateViewAccessor()){
                        port.Write(0,0);
                        var app=new Application();
                        var desktop=new Desktop(port);
                        desktop.BeginStartup(web,original);
                        app.Run(desktop.win);port.Write(0,0);
                    }
                }finally{mutex.ReleaseMutex();}
            }
        }catch(Exception ex){MessageBox.Show(ex.GetBaseException().Message,"FriendsMC · 启动失败");Environment.ExitCode=1;}
    }
}
