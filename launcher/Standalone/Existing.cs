using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

partial class MinecraftConnect {
    static partial class Pcl {
        // Only metadata and known game paths are used. Never launch a selected
        // EXE or execute JVM arguments, libraries or download URLs from its JSON.
        public sealed class Existing {
            public readonly string VersionDir, Library, Data, Client;
            public Existing(string version,string data) {
                VersionDir=Local(version);
                Library=InstanceRoot(VersionDir);
                Data=Local(data);
                if(!Same(VersionDir,Data) && !Same(Library,Data))
                    throw new IOException("数据目录与版本不匹配，请重新选择已有游戏。");
                if(VersionDir.Contains(";")||VersionDir.Split('\\').Any(x=>Same(x,"saves")))
                    throw new IOException("请勿选择存档内部或含分号的路径。");
                if(!Instance(VersionDir))
                    throw new IOException("原实例已移动、不可用或版本不匹配，请在设置中重新选择 26.4 + Fabric 0.20.1。");
                var jar=Path.Combine(VersionDir,Path.GetFileName(VersionDir)+".jar");
                Client=Local(File.Exists(jar)?jar:Path.Combine(Library,"versions","26.4","26.4.jar"));
                Install.CheckPath(Path.Combine(Data,"mods"));
                Install.CheckPath(Path.Combine(Data,"saves"));
            }
        }
        public static string[] Discover(string path){
            path=Local(path.Trim().Trim('"'));
            if(Path.GetFileName(path)=="mods" && Directory.GetParent(path)!=null)
                path=Directory.GetParent(path).FullName;
            return FindGames(path).ToArray();
        }
        static string[] LastRecord(){
            if(!File.Exists(Pref)||new FileInfo(Pref).Length>8192)return null;
            var a=File.ReadAllLines(Pref,Utf);
            return a.Length==2||a.Length==3?a:null;
        }
        public static string Previous(){
            try {
                var a=LastRecord();
                if(a==null)return "";
                return a.Length==3?Local(a[2]):Local(Root(Local(a[0])));
            }catch(Exception){return "";}
        }
        public static int DataChoice(string version) {
            string library=InstanceRoot(version);
            var a=LastRecord();
            string exe=null;
            if(a!=null){
                try{
                    if((a.Length==3 && Same(Local(a[2]),version)) ||
                       (a.Length==2 && Same(Local(Root(Local(a[0]))),library)))exe=Local(a[0]);
                }catch(IOException){}
            }
            var ini=Settings(version);
            if(Ini(ini,"VersionArgumentIndieV2")!="" || Ini(ini,"VersionArgumentIndie")=="1" ||
               Ini(ini,"VersionArgumentIndie")=="2" || (exe!=null && File.Exists(Settings(Path.GetDirectoryName(exe)))))
                return Same(GameFolder(exe,library,version),version)?0:1;
            // No reliable isolation flag: show both locations and require a choice when ambiguous.
            bool local=HasData(version), shared=HasData(library);
            return local==shared?-1:(local?0:1);
        }
        static bool HasData(string p) {
            return File.Exists(Path.Combine(p,"options.txt")) || Directory.Exists(Path.Combine(p,"mods")) ||
                   Directory.Exists(Path.Combine(p,"saves"));
        }
    }

    sealed partial class Desktop {
        string versionDir, dataDir;
        bool External {get{return versionDir!=null;}}
        string[] choices=new string[0];
        ComboBox Versions {get{return Get<ComboBox>("Versions");}}
        ComboBox Locations {get{return Get<ComboBox>("DataChoice");}}
        Pcl.Existing Selected(){
            return External?new Pcl.Existing(versionDir,dataDir):null;
        }
        string CheckedInstance(){
            var slot=Selected();
            return slot==null?Instance:slot.Data;
        }
        void SetLocation(string cache,string version,string data){
            if(version!=null) new Pcl.Existing(version,data);
            new Install(cache,Progress,System.Threading.CancellationToken.None);
            SaveLocation(cache,version,data);
            root=cache;versionDir=version;dataDir=data;
            Meta();State(External?"已关联原游戏，回到启动页即可进服":"已切换到独立实例",Instance);
        }
        void SaveLocation(string cache,string version,string data){
            Pcl.SaveSettings(settings,cache+"\n"+Memory+(version==null?"":"\n"+version+"\n"+data));
        }
        void Scan(){
            Versions.Items.Clear();
            choices=new string[0];
            try{
                choices=Pcl.Discover(Get<TextBox>("SourcePath").Text);
                foreach(string d in choices)Versions.Items.Add(Path.GetFileName(d));
                if(choices.Length>0){
                    Versions.SelectedIndex=0;
                    return;
                }
                Label("SelectedPath").Text="未找到 26.4 + Fabric 0.20.1。请选择 .minecraft、versions 或具体版本目录。";
            }catch(Exception e){Label("SelectedPath").Text=e.Message;}
        }
        void ChangeVersion(){
            int index=Versions.SelectedIndex;
            Locations.Items.Clear();
            Btn("UseGame").IsEnabled=false;
            if(index<0)return;
            string version=choices[index];
            var parent=Directory.GetParent(version).Parent.FullName;
            Label("SelectedPath").Text="请确认原来存放 mods、saves 和 options.txt 的位置。";
            Locations.Items.Add("版本独立目录  ·  "+Path.GetFileName(version));
            Locations.Items.Add("共享游戏目录  ·  "+parent);
            try{
                Locations.SelectedIndex=External && versionDir==version?(dataDir==version?0:1):Pcl.DataChoice(version);
            }catch(Exception e){Label("SelectedPath").Text=e.Message+" 请手动选择数据目录。";}
        }
        Pcl.Existing Choice(){
            var v=choices[Versions.SelectedIndex];
            return new Pcl.Existing(v,Locations.SelectedIndex==0?v:Directory.GetParent(v).Parent.FullName);
        }
        void ChangeData(){
            Btn("UseGame").IsEnabled=false;
            if(Versions.SelectedIndex<0||Locations.SelectedIndex<0)return;
            try{
                var a=Choice();
                Label("SelectedPath").Text=a.Data;
                Label("ModeWarning").Text=(Locations.SelectedIndex==1?"共享目录的补装会影响其他共用版本。":"")+
                    "只选可信实例。启动时会加载原有模组，补装缺失项并更新多人游戏地址。";
                Btn("UseGame").IsEnabled=true;
            }catch(Exception e){Label("SelectedPath").Text=e.Message;}
        }
        void ImportControls(){
            Versions.SelectionChanged+=(s,e)=>ChangeVersion();
            Locations.SelectionChanged+=(s,e)=>ChangeData();
            Get<TextBox>("SourcePath").TextChanged+=(s,e)=>{
                Versions.Items.Clear();Btn("UseGame").IsEnabled=false;
                Label("SelectedPath").Text="选择文件夹，或粘贴路径后点击「识别」。";
                Label("ModeWarning").Text="";
            };
            On("Existing",()=>{
                Visible("Picker",true);
                string last=External?versionDir:Pcl.Previous();
                Get<TextBox>("SourcePath").Text=last;
                if(last!="")Scan();
                Get<TextBox>("SourcePath").Focus();
            });
            On("PickPath",()=>{
                using(var f=new Forms.FolderBrowserDialog{Description="选择 .minecraft、versions 或版本文件夹",ShowNewFolderButton=false}){
                    if(f.ShowDialog()!=Forms.DialogResult.OK)return;
                    Get<TextBox>("SourcePath").Text=f.SelectedPath;Scan();
                }
            });
            On("Scan",Scan);
            On("CancelPick",()=>Visible("Picker",false));
            On("UseGame",()=>{
                var a=Choice();
                if(Locations.SelectedIndex==1 && MessageBox.Show(win,
                   "此目录与其他版本共用。自动补装模组也会影响这些版本，确认使用该目录吗？\n"+a.Data,
                   "共享游戏目录",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                SetLocation(root,a.VersionDir,a.Data);
                Visible("Picker",false);
                Switch("Hero");
            });
            On("ResetGame",()=>SetLocation(root,null,null));
        }
    }
}