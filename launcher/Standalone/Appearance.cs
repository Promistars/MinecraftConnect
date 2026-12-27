using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

partial class MinecraftConnect {
    sealed partial class Desktop {
        // Display preferences are local and independent of device binding and instance selection.
        string AppearanceFile { get {return Path.Combine(Path.GetDirectoryName(settings),"appearance.txt");} }
        bool night, updating;
        readonly BitmapImage[] scenes=new BitmapImage[2];
        readonly WindowChrome chrome=new WindowChrome{
            CaptionHeight=56,ResizeBorderThickness=new Thickness(6),
            GlassFrameThickness=new Thickness(1),CornerRadius=new CornerRadius(0),UseAeroCaptionButtons=false
        };
        static readonly string[][] palette={
            new[]{"FrameEdge","#9EBEB0","#386052"},new[]{"Mist","#E4F2E9","#12353B"},
            new[]{"Selected","#CFEADD","#20534F"},new[]{"CaptionPlate","#A6FFFFFF","#55112F40"},
            new[]{"CaptionEdge","#489AB6AA","#55487482"},new[]{"TabInk","#0A5743","#ACF4D6"},
            new[]{"Ink","#1A352F","#E7F4F2"},new[]{"Sub","#536A63","#A2B9C4"},
            new[]{"Paper","#F3F6F1","#0D1D2A"},new[]{"Bar","#F7FAF5","#102432"},
            new[]{"Panel","#FFFFFF","#142C3C"},new[]{"Field","#F0F5F0","#0E2332"},
            new[]{"Outline","#C2D2C9","#3E5B6A"},new[]{"Rule","#DBE5DD","#284555"},
            new[]{"Accent","#12614D","#85DCBD"},new[]{"Tint","#E0F2E8","#1C433F"},
            new[]{"ActionFace","#14765B","#85E2BD"},new[]{"OnAction","#FFFFFF","#0B352D"},
            new[]{"ActionBase","#0A513E","#469B83"},new[]{"KeyBorder","#80FFFFFF","#80103B30"},
            new[]{"Hover","#10195B42","#18CEFFED"},new[]{"Pressed","#25134F36","#33C2F2E3"},
            new[]{"Track","#D8E6DF","#365565"},new[]{"Scroll","#B4C6BE","#4F7284"},
            new[]{"Sky","#FCF6E4","#062438"},new[]{"HeroInk","#123C32","#FFF2D3"},
            new[]{"HeroSub","#31594A","#C6E3E2"},new[]{"WordShade","#94B499","#2C6867"},
            new[]{"Glass","#D9FFFDF4","#C3224351"},new[]{"GlassLine","#7391AA94","#9C7195A0"},
            new[]{"Warn","#984517","#FFC584"},new[]{"WarningTint","#FFF1DD","#483626"}
        };
        // A one-pixel DWM margin keeps the native shadow and rounded corners available.
        // On older desktops leave the normal resize frame and use a WPF hairline.
        [DllImport("dwmapi.dll", ExactSpelling=true)]
        static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
        const int DwmDark=20, DwmCorners=33, DwmBorder=34, DwmCaption=35;
        static bool SetFrameAttribute(IntPtr handle,int attribute,int value){
            return DwmSetWindowAttribute(handle,attribute,ref value,sizeof(int))>=0;
        }
        int FrameColor(string name){
            var color=((SolidColorBrush)win.Resources[name]).Color;
            return color.R|(color.G<<8)|(color.B<<16);
        }
        void ApplyFrame(){
            var handle=new System.Windows.Interop.WindowInteropHelper(win).Handle;
            if(handle==IntPtr.Zero)return;
            var border=Get<Border>("SafeFrame");
            var edge=win.IsActive?"FrameEdge":"Rule";
            bool native=false;
            try{
                SetFrameAttribute(handle,DwmDark,night?1:0);
                SetFrameAttribute(handle,DwmCorners,2);
                SetFrameAttribute(handle,DwmCaption,FrameColor("Bar"));
                native=SetFrameAttribute(handle,DwmBorder,FrameColor(edge));
            }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
            border.SetResourceReference(Border.BorderBrushProperty,edge);
            border.BorderThickness=new Thickness(!native && win.WindowState==WindowState.Normal ? 1 : 0);
        }
        LinearGradientBrush Rail(string from,string middle,string to){
            var brush=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5)};
            foreach(var stop in new[]{new{Key=from,At=0.0},new{Key=middle,At=.55},new{Key=to,At=1.0}}){
                brush.GradientStops.Add(new GradientStop(((SolidColorBrush)win.Resources[stop.Key]).Color,stop.At));
            }
            brush.Freeze();return brush;
        }
        void DisplayTheme(bool dark){
            int i=dark?1:0;
            if(scenes[i]==null){
                var art=new BitmapImage();art.BeginInit();art.CacheOption=BitmapCacheOption.OnLoad;
                using(var stream=typeof(Desktop).Assembly.GetManifestResourceStream(dark?"windmill-night.jpg":"windmill-day.jpg")){
                    art.StreamSource=stream;art.EndInit();
                }
                art.Freeze();scenes[i]=art;
            }
            night=dark;
            foreach(var pair in palette){
                var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair[1+i]));b.Freeze();
                win.Resources[pair[0]]=b;
            }
            win.Resources["TopWash"]=Rail("Mist","Bar","Paper");
            win.Resources["BottomWash"]=Rail("Bar","Panel","Bar");
            ApplyFrame();
            Get<Image>("Art").Source=scenes[i];
            Visible("Moon",!night);Visible("Sun",night);
            Btn("Theme").ToolTip=night?"切换到日景":"切换到夜景";
            AutomationProperties.SetName(Btn("Theme"),Btn("Theme").ToolTip.ToString());
            PlaceScene();
        }
        void PlaceScene(){
            var target=Get<Canvas>("Scene");
            double w=target.ActualWidth,h=target.ActualHeight;
            if(w<1||h<1)return;
            // Keep the mill center at the same horizontal anchor. Never stretch the artwork.
            var art=Get<Image>("Art");
            double ratio=art.Source.Width/art.Source.Height;
            double width=Math.Min(Math.Max(w,h*ratio),Math.Min(1.7*w,2.53*h));
            double height=width/ratio;
            art.Width=width;art.Height=height;
            Canvas.SetLeft(art,width<w?w-width:.76*(w-width));
            Canvas.SetTop(art,Math.Round((h-height)*(h>height?1:.39)));
            if(width<w || h>height+1){
                bool fadeTop=h>height+1;
                var fade=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(fadeTop?0:1,fadeTop?1:0)};
                fade.GradientStops.Add(new GradientStop(Colors.Transparent,0));
                fade.GradientStops.Add(new GradientStop(Colors.Black,.17));
                art.OpacityMask=fade;
            }else art.OpacityMask=null;
            var sky=((SolidColorBrush)win.Resources["Sky"]).Color;
            var veil=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,0)};
            sky.A=(byte)(width/w>1.22?235:night?52:100);
            veil.GradientStops.Add(new GradientStop(sky,0));
            sky.A=(byte)(width/w>1.22?192:night?28:70);
            veil.GradientStops.Add(new GradientStop(sky,.33));
            sky.A=0;veil.GradientStops.Add(new GradientStop(sky,.58));
            veil.Freeze();Get<System.Windows.Shapes.Rectangle>("Haze").Fill=veil;
            var title=Get<StackPanel>("HeroText");
            title.Margin=new Thickness(Math.Min(130,Math.Max(40,Math.Round(w*.065))),0,0,0);
            Get<FrameworkElement>("HeroWord").Width=Math.Round(Math.Min(396,Math.Max(287,w*.307)));
            double scale=Math.Min(1,Math.Max(.73,(h-26)/271));
            if(scale>=1)title.LayoutTransform=Transform.Identity;
            else title.LayoutTransform=new ScaleTransform(scale,scale);
        }
        // A maximized native frame extends beyond the work area by its resize borders.
        // Keep the custom caption and footer inside this monitor on mixed-DPI desktops.
        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect { public int Left,Top,Right,Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct ScreenBounds { public int Size; public NativeRect Monitor,Work; public int Flags; }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr handle,uint fallback);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle,out NativeRect rect);
        [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor,ref ScreenBounds info);
        Thickness FramePadding(){
            if(win.WindowState!=WindowState.Maximized)return new Thickness();
            var source=PresentationSource.FromVisual(win);
            var handle=new System.Windows.Interop.WindowInteropHelper(win).Handle;
            var info=new ScreenBounds{Size=Marshal.SizeOf(typeof(ScreenBounds))};
            NativeRect r;
            if(source==null || handle==IntPtr.Zero || !GetWindowRect(handle,out r) ||
               !GetMonitorInfo(MonitorFromWindow(handle,2),ref info))return new Thickness();
            var m=source.CompositionTarget.TransformFromDevice;
            var a=info.Work;
            return new Thickness(Math.Max(0,a.Left-r.Left)*m.M11,Math.Max(0,a.Top-r.Top)*m.M22,
                Math.Max(0,r.Right-a.Right)*m.M11,Math.Max(0,r.Bottom-a.Bottom)*m.M22);
        }
        void FitChrome(){
            var area=Get<Grid>("Surface");
            var pad=FramePadding();
            Get<Border>("SafeFrame").Padding=pad;
            var edge=Get<Border>("SafeFrame").BorderThickness;
            double width=win.ActualWidth-pad.Left-pad.Right-edge.Left-edge.Right;
            double height=win.ActualHeight-pad.Top-pad.Bottom-edge.Top-edge.Bottom;
            if(width<=0||height<=0)return;
            double scale=Math.Min(1,Math.Min(width/790,height/544));
            if(Math.Abs(area.LayoutTransform.Value.M11-scale)>.001){
                area.LayoutTransform=scale<1?(Transform)new ScaleTransform(scale,scale):Transform.Identity;
            }
            chrome.CaptionHeight=Math.Max(18,60*scale+pad.Top-6);
            double space=width/Math.Max(.1,scale);
            Visible("ClosetWord",space>=1030);
            Visible("WebsiteWord",space>=950);
            Visible("BrandName",space>=899);
            Get<StackPanel>("Brand").Margin=new Thickness(0,0,space>=960?29:14,0);
            foreach(string t in new[]{"HomeTab","ModsTab","ConfigTab"})Btn(t).Width=space>=960?91:75;
            Label("Nickname").MaxWidth=space>=960?157:133;
            DockPopups();
        }
        void DockPopups(){
            var area=Get<Grid>("Workspace");
            if(area.ActualHeight<=0)return;
            foreach(var id in new[]{"Picker","Binding"}){
                var card=(Border)Get<Grid>(id).Children[0];
                card.MaxHeight=Math.Max(200,area.ActualHeight-22);
            }
        }
        void UpdateCaption(){
            bool max=win.WindowState==WindowState.Maximized;
            Visible("RestoreOutline",max);Visible("MaxOutline",!max);
            Btn("Maximize").ToolTip=max?"还原":"最大化";
            AutomationProperties.SetName(Btn("Maximize"),Btn("Maximize").ToolTip.ToString());
        }
        void UpdateAccess(){
            bool mask=Get<Grid>("Picker").Visibility==Visibility.Visible || Get<Grid>("Binding").Visibility==Visibility.Visible;
            Get<Grid>("Workspace").IsEnabled=!updating;
            Get<Grid>("Pages").IsEnabled=!mask;
            Get<StackPanel>("Tools").IsEnabled=!mask&&!updating;
            Get<StackPanel>("Tabs").IsEnabled=!mask&&!updating;
        }
        void StatusIcon(){
            string title=Label("Status").Text;
            bool warn=title=="操作未完成"||title=="游戏异常退出"||title=="本次操作已取消";
            string show=warn?"StatusWarn":(updating||busy)?"StatusBusy":address!=null?"StatusNet":"StatusOk";
            foreach(string icon in new[]{"StatusOk","StatusBusy","StatusNet","StatusWarn"})Visible(icon,icon==show);
            var badge=Get<Border>("StatusIcon");
            badge.SetResourceReference(Border.BackgroundProperty,warn?"WarningTint":"Tint");
            badge.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,warn?"Warn":"Accent");
        }
        void InitAppearance(){
            WindowChrome.SetWindowChrome(win,chrome);
            foreach(var name in new[]{"HomeTab","ModsTab","ConfigTab","Website","Closet","Account","Theme","Minimize","Maximize","Close"})
                WindowChrome.SetIsHitTestVisibleInChrome(Btn(name),true);
            using(var icon=System.Drawing.Icon.ExtractAssociatedIcon(typeof(Desktop).Assembly.Location)){
                win.Icon=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            }
            using(var stream=typeof(Desktop).Assembly.GetManifestResourceStream("meadow.png")){
                var mark=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                mark.Freeze();
                Get<Image>("Logo").Source=mark;
            }
            bool dark=false;
            try{var file=new FileInfo(AppearanceFile);dark=file.Exists&&file.Length<=16&&File.ReadAllText(file.FullName)=="night";}
            catch(IOException){}catch(UnauthorizedAccessException){}
            DisplayTheme(dark);
            Get<Canvas>("Scene").SizeChanged+=(s,e)=>PlaceScene();
            Get<Grid>("Workspace").SizeChanged+=(s,e)=>DockPopups();
            win.SourceInitialized+=(s,e)=>ApplyFrame();
            win.Activated+=(s,e)=>ApplyFrame();
            win.Deactivated+=(s,e)=>ApplyFrame();
            win.StateChanged+=(s,e)=>{UpdateCaption();ApplyFrame();FitChrome();};
            win.LocationChanged+=(s,e)=>{if(win.WindowState==WindowState.Maximized)FitChrome();};
            win.SizeChanged+=(s,e)=>FitChrome();
            On("Theme",()=>{
                DisplayTheme(!night);
                try{Pcl.SaveSettings(AppearanceFile,night?"night":"day");}
                catch(IOException){State("外观已切换","无法保存外观，下次启动会读取原设置。");}
                catch(UnauthorizedAccessException){State("外观已切换","无法保存外观，下次启动会读取原设置。");}
            });
            On("Close",()=>win.Close());
            On("Minimize",()=>win.WindowState=WindowState.Minimized);
            On("Maximize",()=>win.WindowState=win.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized);
            var box=Get<TextBox>("ModSearch");
            box.TextChanged+=(s,e)=>FilterMods();
            On("ClearSearch",()=>{box.Clear();box.Focus();});
            UpdateCaption();
        }
        static readonly Dictionary<string,string> names=new Dictionary<string,string>(StringComparer.Ordinal){
            {"asphodel_api","Asphodel API"},{"yet_another_config_lib_v3","Yet Another Config Lib"},
            {"skinlayers3d","3D 皮肤层"},{"fabric-api","Fabric API"},{"immersiveoverlays","沉浸式叠加效果"},
            {"cloth-config","Cloth Config"},{"modmenu","模组菜单"},{"xaerominimap","Xaero 小地图"},
            {"malilib","MaLiLib"},{"tweakeroo","Tweakeroo"},{"xaeroworldmap","Xaero 世界地图"},
            {"mezz_config","Mezz Config"},{"jei","JEI 配方查询"},{"jade","Jade 方块信息"},
            {"litematica","建筑投影"},{"sodium","Sodium 渲染优化"},{"imblocker","输入法冲突修复"},
            {"boatiview","Boat Item View"},{"jecharacters","通用拼音搜索"},{"continuity","Continuity"},
            {"chat_heads","聊天头像"},{"minihud","MiniHUD"},{"litematica-printer","投影打印机"},
            {"easyplacefixplus","轻松放置修复"},{"bobby","Bobby 远景缓存"},{"effortless","轻松建造"},
            {"itemscroller","Item Scroller 快速合成"},{"trade_cycling","村民交易刷新"},
            {"fabric-language-kotlin","Fabric Language Kotlin"},{"libipn","libIPN"},
            {"inventoryprofilesnext","一键背包整理 NEXT"},{"chatupgrade","聊天增强与截图"}
        };
        int modGeneration;
        static TextBlock ModText(string text,string brush,int size){
            var t=new TextBlock{Text=text,FontSize=size,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            t.SetResourceReference(TextBlock.ForegroundProperty,brush);return t;
        }
        void PopulateMods(string[][] entries){
            var rows=Get<StackPanel>("ModList");rows.Children.Clear();
            foreach(var item in entries){
                string id=item.Length>2?item[2]:"",title;
                if(!names.TryGetValue(id,out title))title=item[0];
                var tag=new Border{Padding=new Thickness(10,4,10,4),CornerRadius=new CornerRadius(5),VerticalAlignment=VerticalAlignment.Center};
                bool ok=item[1]=="已安装"||item[1]=="已下载";
                bool missing=item[1]=="待补装";
                tag.SetResourceReference(Border.BackgroundProperty,ok?"Tint":missing?"WarningTint":"Field");
                tag.Child=ModText(item[1],ok?"Accent":missing?"Warn":"Sub",12);
                var line=new Grid{Margin=new Thickness(10,0,10,0),Height=49,ToolTip=item[0],Tag=title+" "+item[0]+" "+id+" "+item[1]};
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(5,GridUnitType.Star)});
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(9,GridUnitType.Star)});
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(112)});
                var label=ModText(title,"Ink",14);
                label.FontWeight=FontWeights.SemiBold;label.Margin=new Thickness(0,0,10,0);
                var file=ModText(title==item[0]?"":item[0],"Sub",13);
                file.FontFamily=new FontFamily("Consolas, Microsoft YaHei UI");
                Grid.SetColumn(file,1);Grid.SetColumn(tag,2);tag.HorizontalAlignment=HorizontalAlignment.Right;
                line.Children.Add(label);line.Children.Add(file);line.Children.Add(tag);
                var edge=new Border{BorderThickness=new Thickness(0,0,0,1),Child=line,Tag=line.Tag};
                edge.SetResourceReference(Border.BorderBrushProperty,"Rule");
                edge.MouseEnter+=(s,e)=>edge.SetResourceReference(Border.BackgroundProperty,"Hover");
                edge.MouseLeave+=(s,e)=>edge.ClearValue(Border.BackgroundProperty);
                edge.Background=Brushes.Transparent;
                rows.Children.Add(edge);
            }
            FilterMods();
        }
        void FilterMods(){
            var input=Get<TextBox>("ModSearch").Text;
            string query=input.Trim();
            var rows=Get<StackPanel>("ModList").Children;
            int shown=0;
            foreach(FrameworkElement row in rows){
                bool match=((string)row.Tag).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
                row.Visibility=match?Visibility.Visible:Visibility.Collapsed;
                if(match)shown++;
            }
            Visible("SearchHint",input.Length==0);Visible("ClearSearch",input.Length!=0);
            Visible("NoMatches",shown==0&&query.Length>0);
            Label("ModNote").Text=Pcl.Revision+(query.Length==0?"    ·    材质包需在游戏内启用":"    ·    找到 "+shown+" 项");
            Get<ScrollViewer>("ModScroll").ScrollToTop();
        }
    }
}
