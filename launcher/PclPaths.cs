using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Drawing;
using System.Diagnostics;
using System.Security.Cryptography;

partial class MinecraftConnect
{
    static partial class Pcl
    {
#if !STANDALONE
        // Existing two-line records follow PCL. A third line pins one verified instance.
        sealed class Link
        {
            public string Exe, Digest, Dir;
            public string RootPath { get {return Dir==null?Root(Exe):InstanceRoot(Dir);} }
            public string Record { get {return Exe+"\n"+Digest+(Dir==null?"":"\n"+Dir);} }
            public void Save(){Atomic(Pref,Utf.GetBytes(Record),true);}
            public void Verify(){
                if(!Matches(Local(Exe),Digest,SHA256.Create()))throw new IOException("启动器已变化，请按 R 重新选择。");
                if(Dir!=null && !Instance(Dir))throw new IOException("所选实例已变化，请按 R 重新选择。");
            }
        }
#endif
        static string Local(string path)
        {
            if(String.IsNullOrWhiteSpace(path)||path.Length<3||path[1]!=':'||path[2]!='\\'||
               path.IndexOf(':',2)>=0||path.IndexOfAny(new[]{'\r','\n','\0','$'})>=0)
                throw new IOException("请选择本机磁盘上的路径，路径中不能含 $。");
            var full=Path.GetFullPath(path);
            if(full.Length>3)full=full.TrimEnd('\\');
            for(var d=new DirectoryInfo(full);d!=null;d=d.Parent){
                if((d.Exists||File.Exists(d.FullName)) && (File.GetAttributes(d.FullName)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("所选目录含链接，请选择实际位置。");
            }
            return full;
        }
        static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static string InstanceRoot(string dir)
        {
            var parent=Directory.GetParent(Local(dir));
            if(parent==null || parent.Name!="versions" || parent.Parent==null)
                throw new IOException("请在游戏目录的 versions 下选择实例。");
            return parent.Parent.FullName;
        }
#if !STANDALONE
        static Link SavedLink()
        {
            if(!File.Exists(Pref))return null;
            try {
                var a=File.ReadAllLines(Pref,Utf);
                if(a.Length!=2 && a.Length!=3)return null;
                var link=new Link{Exe=Local(a[0]),Digest=a[1],Dir=a.Length==3?Local(a[2]):null};
                if(new FileInfo(link.Exe).Length>=67108864)return null;
                link.Verify();
                if(link.Dir!=null)InstanceRoot(link.Dir);
                return link;
            }catch(Exception){return null;}
        }
#endif
        static IEnumerable<string> FindGames(string picked)
        {
            string path=Local(picked);
            if(!Directory.Exists(path))return new string[0];
            var parent=Directory.GetParent(path);
            if(parent!=null && parent.Name=="versions")
                return Instance(path)?new[]{path}:new string[0];
            if(parent!=null && Path.GetFileName(path)=="versions")path=parent.FullName;
            var roots=new List<string>{path,Path.Combine(path,".minecraft")};
            return roots.SelectMany(r=>Instances(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
#if !STANDALONE
        static string NewFolder(string parent,string label)
        {
            parent=Local(parent);
            if(parent.Split('\\').Any(part=>Same(part,"saves")||Same(part,"versions")))
                throw new IOException("请在旧存档和版本文件夹之外选择下载位置。");
            for(int i=1;i<=999;i++){
                string folder=Path.Combine(parent,label+(i==1?"":"-"+i));
                if(!Directory.Exists(folder)&&!File.Exists(folder))return folder;
            }
            throw new IOException("请换一个下载位置。");
        }
        static void CreateFresh(string folder)
        {
            folder=Local(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(folder));
            // Atomic claim. Never import into a directory created by another program.
            string stage=folder+".new-"+Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            try{Directory.Move(stage,folder);}
            finally{if(Directory.Exists(stage))Directory.Delete(stage,false);}
        }
        static string PickFolder(string title)
        {
            using(var picker=new FolderBrowserDialog{Description=title,ShowNewFolderButton=true})
                return picker.ShowDialog()==DialogResult.OK?Local(picker.SelectedPath):null;
        }
        static void CheckLauncherLocation(string path)
        {
            var temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\')+"\\";
            if(path.StartsWith(temp,StringComparison.OrdinalIgnoreCase) ||
                path.IndexOf(@"\AppData\Local\Temp\",StringComparison.OrdinalIgnoreCase)>=0)
                throw new IOException("PCL 无法从 Windows 临时目录运行，请改选长期保存的位置。");
        }
        static void AddPath(ComboBox box,string path,bool select)
        {
            int index=box.Items.IndexOf(path);
            if(index<0)index=box.Items.Add(path);
            if(select)box.SelectedIndex=index;
        }
        static void DiscoverGames(ComboBox games,string exe,bool choose)
        {
            string dir=Path.GetDirectoryName(exe);
            var roots=new List<string>();
            try{roots.Add(Root(exe));}catch(IOException){}
            roots.Add(dir);
            if(Directory.Exists(dir) && Directory.GetParent(dir)!=null){
                try{roots.AddRange(Directory.EnumerateDirectories(dir).Where(x=>Directory.Exists(Path.Combine(x,"versions"))));}
                catch(UnauthorizedAccessException){}
            }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),".minecraft"));
            foreach(string root in roots.Distinct(StringComparer.OrdinalIgnoreCase)){
                try{
                    foreach(var game in FindGames(root)){
                        AddPath(games,game,choose);choose=false;
                    }
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        sealed class Deployment
        {
            public string Exe,HashValue,Game,InstallDir;
            public bool DownloadLauncher;
        }
        static Deployment SelectPaths(bool install,out bool disconnect)
        {
            disconnect=false;
            var saved=SavedLink();
            string gameParent=PrivateRoot,appParent=null;
            var app=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
            var game=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
            var info=new Label{AutoEllipsis=true,UseMnemonic=false,BackColor=Color.FromArgb(231,240,225),Padding=new Padding(10,8,10,6)};
            var action=new Button{Text="确认并继续",BackColor=Color.FromArgb(32,82,66),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
            var unlink=new Button{Text="取消联动",DialogResult=DialogResult.No};
            var cancel=new Button{Text="返回",DialogResult=DialogResult.Cancel};
            var pickApp=new Button{Text="选择已有 PCL2…"};
            var pickGame=new Button{Text="选择已有游戏…"};
            var appPath=new Button{Text="PCL2 下载到…"};
            var gamePath=new Button{Text="游戏下载到…"};
            app.Items.Add("下载官方 PCL2  2.99.1.1");
            game.Items.Add("新建独立游戏  ·  26.4  /  Fabric 0.20.1");
            app.SelectedIndex=game.SelectedIndex=0;
            if(saved!=null){
                AddPath(app,saved.Exe,true);
                if(saved.Dir!=null)AddPath(game,saved.Dir,!install);
            }else if(File.Exists(Pref)){
                // A moved launcher must not hide the old game, and vice versa.
                var last=File.ReadAllLines(Pref,Utf);
                if(last.Length>=2){
                    try{
                        string exe=Local(last[0]);
                        if(File.Exists(exe)&&new FileInfo(exe).Length<67108864&&Matches(exe,last[1],SHA256.Create()))
                            AddPath(app,exe,true);
                    }catch(IOException){}
                }
                if(last.Length==3){
                    try{
                        InstanceRoot(last[2]);
                        if(Instance(last[2]))AddPath(game,last[2],!install);
                    }catch(IOException){}
                }
            }
            foreach(string exe in new[]{Managed,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Binary)}){
                if(File.Exists(exe) && Matches(exe,ExeHash,SHA256.Create()))AddPath(app,exe,app.SelectedIndex==0);
            }
            DiscoverGames(game,app.SelectedIndex>0?app.Text:Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Binary),!install&&game.SelectedIndex==0);
            bool gameChosen=false;
            Deployment plan=null;
            using(var win=new Form{Text="FriendsMC · 联机设置",ClientSize=new Size(696,447),
                    BackColor=Color.FromArgb(251,251,245),ForeColor=Color.FromArgb(29,60,52),
                    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
                    StartPosition=FormStartPosition.CenterScreen,AutoScaleMode=AutoScaleMode.Dpi,
                    Font=SystemFonts.MessageBoxFont,AcceptButton=action,CancelButton=cancel}){
                Action<Control,int,int,int,int> place=(c,x,y,w,h)=>{c.SetBounds(x,y,w,h);win.Controls.Add(c);};
                place(new Label{Text="01    PCL2 启动器     ·     选择已有程序，或指定新下载位置"},20,18,650,22);
                place(app,20,43,655,28);
                place(pickApp,20,76,156,32);place(appPath,185,76,156,32);
                place(new Label{Text="02    Minecraft     ·     选择游戏根目录、versions 或具体实例。下拉列表只显示兼容的版本。"},20,130,655,23);
                place(game,20,155,655,28);
                place(pickGame,20,188,156,32);place(gamePath,185,188,156,32);
                place(info,20,235,655,105);
                place(new Label{Text="保留已有版本和存档。联机期间临时切换 PCL 的目录和版本，退出 PCL 后恢复。"},20,355,655,27);
                place(unlink,20,391,118,36);place(cancel,417,391,96,36);place(action,522,391,153,36);
                Action preview=()=>{
                    try{
                        var p=new Deployment();
                        p.DownloadLauncher=app.SelectedIndex==0;
                        if(game.SelectedIndex==0)p.InstallDir=NewFolder(gameParent,"FriendsMC-26.4");
                        else p.Game=Local(game.Text);
                        p.Exe=p.DownloadLauncher?Path.Combine(appParent==null && p.InstallDir!=null?
                            p.InstallDir:NewFolder(appParent??Home,"PCL2"),Binary):Local(app.Text);
                        info.Text=(p.DownloadLauncher?"下载启动器   ":"使用启动器   ")+p.Exe+"\n\n"+
                            (p.Game==null?"新装游戏      "+GameDir(p.InstallDir):"复用实例      "+p.Game);
                        action.Text=p.Game==null?"确认安装":p.DownloadLauncher?"下载并关联":"关联并打开";
                        action.Enabled=true;plan=p;
                    }catch(Exception ex){plan=null;action.Enabled=false;info.Text=ex.Message;}
                };
                Action<Action> safe=fn=>{try{fn();}catch(Exception ex){MessageBox.Show(win,ex.Message,"FriendsMC");}};
                app.SelectedIndexChanged+=(s,e)=>preview();
                game.SelectedIndexChanged+=(s,e)=>preview();
                game.SelectionChangeCommitted+=(s,e)=>gameChosen=true;
                app.SelectionChangeCommitted+=(s,e)=>safe(()=>{
                    if(app.SelectedIndex>0)DiscoverGames(game,app.Text,!gameChosen && game.SelectedIndex==0);
                });
                pickApp.Click+=(s,e)=>safe(()=>{
                    using(var dlg=new OpenFileDialog{Title="选择可信来源的 PCL2",Filter="PCL2 (*.exe)|*.exe",RestoreDirectory=true}){
                        if(dlg.ShowDialog(win)!=DialogResult.OK)return;
                        var path=Local(dlg.FileName);
                        if(FileVersionInfo.GetVersionInfo(path).ProductName!="Plain Craft Launcher")
                            throw new IOException("请选择 Plain Craft Launcher 程序。");
                        AddPath(app,path,true);
                        DiscoverGames(game,path,!gameChosen && game.SelectedIndex==0);
                    }
                });
                pickGame.Click+=(s,e)=>safe(()=>{
                    var path=PickFolder("选择包含 versions 的游戏目录、versions 或具体实例");
                    if(path==null)return;
                    var entries=FindGames(path).ToArray();
                    if(entries.Length==0)throw new IOException("此处未发现完整的 26.4 + Fabric Loader 0.20.1。可另选目录，或点「游戏下载到…」独立新装。");
                    foreach(string d in entries)AddPath(game,d,false);
                    gameChosen=true;game.SelectedItem=entries[0];
                });
                appPath.Click+=(s,e)=>safe(()=>{var path=PickFolder("选择 PCL2 下载位置，将创建独立子目录");
                    if(path!=null){appParent=path;app.SelectedIndex=0;preview();}});
                gamePath.Click+=(s,e)=>safe(()=>{var path=PickFolder("选择游戏下载位置，将创建独立子目录");
                    if(path!=null){gameChosen=true;gameParent=path;game.SelectedIndex=0;preview();}});
                action.Click+=(s,e)=>safe(()=>{
                    if(plan==null)return;
                    CheckLauncherLocation(plan.Exe);
                    if(plan.InstallDir!=null)CheckLauncherLocation(Path.Combine(plan.InstallDir,Installer));
                    if(plan.Game!=null){
                        InstanceRoot(plan.Game);
                        if(!Instance(plan.Game))throw new IOException("游戏实例已变化，请重新选择。");
                    }
                    plan.HashValue=ExeHash;
                    if(!plan.DownloadLauncher){
                        if(new FileInfo(plan.Exe).Length>=67108864 || FileVersionInfo.GetVersionInfo(plan.Exe).ProductName!="Plain Craft Launcher")
                            throw new IOException("请选择本地 Plain Craft Launcher。");
                        plan.HashValue=Hash(File.ReadAllBytes(plan.Exe));
                        if(plan.HashValue!=ExeHash && (saved==null||saved.Digest!=plan.HashValue||!Same(saved.Exe,plan.Exe)) &&
                           Ask("此程序与已核验的官方版本不同。仅在确认来源可信时允许自动打开。\n"+plan.Exe,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                    }
                    string summary="PCL2\n"+plan.Exe+"\n\nMinecraft\n"+(plan.Game??GameDir(plan.InstallDir))+"\n\n";
                    if(Ask(summary+(plan.Game==null?InstallMessage:"复用此实例并记住这两个位置？原有存档和版本保留。"),MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                    win.DialogResult=DialogResult.OK;
                });
                preview();
                var result=win.ShowDialog();
                disconnect=result==DialogResult.No;
                return result==DialogResult.OK?plan:null;
            }
        }

        static string SelectionLease {get{return Path.Combine(Home,"selection.json");}}
        // Keep only the two selection keys. Restore each one only if PCL still points
        // at the choice we made, preserving unrelated settings and manual changes.
        static void SelectForRun(Link link)
        {
            if(link.Dir==null)return;
            var root=link.RootPath;
            string config=Local(Settings(Path.GetDirectoryName(link.Exe)));
            string ini=Local(Path.Combine(root,"PCL.ini"));
            string name=Path.GetFileName(link.Dir);
            string oldRoot=Ini(config,"LaunchFolderSelect"),oldVersion=Ini(ini,"Version");
            bool change=true;
            if(oldRoot!=""){
                try{change=!Same(Local(Root(link.Exe)),root);}catch(IOException){}
            }
            if(!change && oldVersion==name)return;
            if(Running())throw new IOException("请先退出 PCL。");
            var values=new[]{config,root,oldRoot,oldVersion,name,change?"1":"0"};
            Atomic(SelectionLease,Utf.GetBytes(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(values)),false);
            if(change)WriteValue(config,"LaunchFolderSelect",root.TrimEnd('\\')+"\\");
            if(oldVersion!=name)WriteValue(ini,"Version",name);
        }
        static void RestoreSelection()
        {
            if(!File.Exists(SelectionLease))return;
            var a=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<string[]>(File.ReadAllText(SelectionLease,Utf));
            if(a==null||a.Length!=6||!a[0].EndsWith(@"\PCL\Setup.ini",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("上次选择记录损坏，请检查 "+SelectionLease);
            string config=Local(a[0]), root=Local(a[1]), ini=Local(Path.Combine(root,"PCL.ini"));
            if(a[3]!=a[4] && Ini(ini,"Version")==a[4])WriteValue(ini,"Version",a[3]);
            string selected=Ini(config,"LaunchFolderSelect");
            if(a[5]=="1" && selected!="" && Same(Path.GetFullPath(selected.Replace("$",Directory.GetParent(Path.GetDirectoryName(config)).FullName+"\\")).TrimEnd('\\'),root))
                WriteValue(config,"LaunchFolderSelect",a[2]);
            File.Delete(SelectionLease);
        }
#endif
    }
}
