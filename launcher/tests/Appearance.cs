using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Shell;
using System.Windows.Interop;
using System.Runtime.InteropServices;

// Offline WPF regression test. Use the signed launcher and an isolated temporary folder.
class AppearanceTest {
 static Window w; static object d; static Type desktop;
 const BindingFlags bf=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
 static void Put(string name,object value){desktop.GetField(name,bf).SetValue(d,value);}
 static void F(string name,params object[] a){desktop.GetMethod(name,bf).Invoke(d,a);}
 static FrameworkElement El(string name){var x=w.FindName(name) as FrameworkElement;if(x==null)throw new Exception("missing "+name);return x;}
 static void Click(string name){var b=(Button)El(name);Check(b.IsEnabled,"disabled "+name);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
 static void Check(bool a,string m){if(!a)throw new Exception(m);}
 static void Pump(int wait=20){
  var frame=new DispatcherFrame();
  DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(wait)};
  timer.Tick+=(s,e)=>{timer.Stop();frame.Continue=false;};timer.Start();
  Dispatcher.PushFrame(frame);w.UpdateLayout();
 }
 static Rect Bounds(FrameworkElement el){
  var pt=el.TranslatePoint(new Point(0,0),(VisualContent()));
  return new Rect(pt,new Size(el.ActualWidth,el.ActualHeight));
 }
 static FrameworkElement VisualContent(){return (FrameworkElement)w.Content;}
 static void Size(double ww,double hh){w.Width=ww;w.Height=hh;Pump(100);}
 static void AssertHeader(){
  var names=new[]{"HomeTab","ModsTab","ConfigTab","Website","Closet","Account","Theme","Minimize","Maximize","Close"};
  var els=names.Select(El).ToArray();
  foreach(var el in els){
   Rect r=Bounds(el);Check(r.Width>=27 && r.Height>=27 && r.Right<=w.ActualWidth+1 && r.Left>=-1 && el.IsVisible,el.Name+" "+r);
   foreach(var other in els.Where(x=>x!=el)){
    Rect z=Rect.Intersect(r,Bounds(other));Check(z.IsEmpty || z.Width<1 || z.Height<1,"overlap "+el.Name+" "+other.Name+" "+z);
   }
  }
 }
 [DllImport("user32.dll",CharSet=CharSet.Auto)] static extern IntPtr SendMessage(IntPtr hwnd,int m,IntPtr wp,IntPtr lp);
 static IntPtr NativeXY(Point p){
   return new IntPtr(((int)Math.Round(p.X)&65535)|((int)Math.Round(p.Y)<<16));
 }
 static int Hit(double x,double y){
  var pos=NativeXY(w.PointToScreen(new Point(x,y)));
  return SendMessage(new WindowInteropHelper(w).Handle,0x84,IntPtr.Zero,pos).ToInt32();
 }
 [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
 static void VerifyFrame(bool dark){
  int corners,edge,night;
  var handle=new WindowInteropHelper(w).Handle;
  int hc=DwmGetWindowAttribute(handle,33,out corners,sizeof(int));
  int he=DwmGetWindowAttribute(handle,34,out edge,sizeof(int));
  int hn=DwmGetWindowAttribute(handle,20,out night,sizeof(int));
  var border=(Border)El("SafeFrame");
  Console.WriteLine("DWM round={0}/{1} border={2}/{3:X} dark={4}/{5} fallback={6}",hc,corners,he,edge,hn,night,border.BorderThickness.Left);
  if(hc>=0)Check(corners==2,"native corner preference");
  if(hn>=0)Check((night!=0)==dark,"native dark mode");
  if(he>=0){
   var color=((SolidColorBrush)border.BorderBrush).Color;
   Check((color.R|(color.G<<8)|(color.B<<16))==edge,"themed outer edge");
  }
  var group=Bounds(El("CaptionGroup"));
  foreach(var name in new[]{"Minimize","Maximize","Close"}){
    var button=Bounds(El(name));
    Check(group.Contains(button),name+" caption group");
    Check(Hit(button.Left+button.Width/2,button.Top+button.Height/2)==1,name+" hit test");
  }
  Check(El("TitleBar").ActualHeight>=58,"caption height");
 }
 static void ChromeChecks(){
  Size(1080,674);
  var frame=new WindowInteropHelper(w).Handle;
  var close=Bounds(El("Close"));
  Console.WriteLine("NcHitTest "+Hit(474,30)+" "+Hit(1,150)+" "+Hit(w.ActualWidth-2,150)+" "+Hit(close.Left+16,close.Top+15));
  Check(Hit(474,30)==2,"caption drag");
  Check(Hit(1,150)==10 && Hit(w.ActualWidth-2,150)==11,"resize");
  Check(Hit(close.Left+16,close.Top+15)==1,"close click");
  SendMessage(frame,0xa3,new IntPtr(2),NativeXY(w.PointToScreen(new Point(474,30))));
  Pump(170);Check(w.WindowState==WindowState.Maximized,"double click maximize");AssertHeader();
  Console.WriteLine("Max bounds "+w.ActualWidth+"x"+w.ActualHeight+" work area "+SystemParameters.WorkArea);
  var area=El("Surface");
  var origin=area.PointToScreen(new Point(0,0));var right=area.PointToScreen(new Point(area.ActualWidth,area.ActualHeight));
  Console.WriteLine("Surface "+origin+" - "+right+" physical pixels scale "+PresentationSource.FromVisual(w).CompositionTarget.TransformToDevice.M11);
  var work=SystemParameters.WorkArea;
  var transform=PresentationSource.FromVisual(w).CompositionTarget.TransformFromDevice;
  var left=transform.Transform(origin);var corner=transform.Transform(right);
  if(work.Contains(left))Check(corner.X<=work.Right+1 && corner.Y<=work.Bottom+1,"work area");
  Click("Maximize");Pump(150);Check(w.WindowState==WindowState.Normal,"restore");
  Click("Minimize");Pump(130);Check(w.WindowState==WindowState.Minimized,"minimize");
  w.WindowState=WindowState.Normal;Pump(120);Click("Close");Pump();Check(!w.IsVisible,"close");
 }
 static int Shown(){
  return ((StackPanel)El("ModList")).Children.OfType<FrameworkElement>().Count(row=>row.IsVisible);
 }
 [STAThread]static int Main(string[] args){
  string dir=Path.Combine(Path.GetTempPath(),"ui-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(dir);
  try{
   var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
   SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
   var a=Assembly.LoadFrom(Path.GetFullPath(args[0]));
   desktop=a.GetType("MinecraftConnect+Desktop",true);
   d=Activator.CreateInstance(desktop,new object[]{null,dir});
   w=(Window)desktop.GetField("win",bf).GetValue(d);
   w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-12000;w.Top=-10000;
   w.ShowInTaskbar=false;w.ShowActivated=false;
   string homepage=null;Put("openPage",new Action<string>(page=>homepage=page));
   w.Show();Pump(150);
   Check(((Image)El("Logo")).Source!=null && w.Icon!=null,"embedded icons");
   Click("Website");Check(homepage=="https://mc.example.com/mc","public homepage");
   Put("protocolReady",true);Click("Website");
   Check(homepage=="https://mc.example.com/mc#friendsmc-launcher-ready","public ready marker");
   Check(El("Moon").IsVisible,"day mode");VerifyFrame(false);Click("Theme");Pump(50);VerifyFrame(true);
   string file=Path.Combine(dir,"appearance.txt");
   Check(File.ReadAllText(file)=="night" && El("Sun").IsVisible,"night mode");
   Put("player","TestUser12345678");F("Meta");AssertHeader();
   string once=new string('a',64);
   Put("siteTicket",new Func<string>(()=>once));
   foreach(bool ready in new[]{true,false}){
    Put("protocolReady",ready);homepage=null;Click("Website");
    for(int i=0;i<100 && homepage==null;i++)Pump(25);
    Check(homepage=="https://mc.example.com/mc"+(ready?"#site-ready=":"#site=")+once,"single-use homepage link");
   }
   Put("siteTicket",new Func<string>(()=>{throw new IOException();}));
   homepage=null;Click("Website");for(int i=0;i<100 && homepage==null;i++)Pump(25);
   Check(homepage=="https://mc.example.com/mc","anonymous fallback");
   foreach(int width in new[]{790,820,889,899,931,950,959,960,999,1029,1030,1080}){Size(width,590);AssertHeader();}
   Click("ModsTab");Pump(100);
   for(int i=0;i<100 && Shown()==0;i++)Pump(50);
   int count=Shown();Check(count>0,"manifest load");
   var search=(TextBox)El("ModSearch");
   search.Text="聊天";Pump();Check(Shown()>0 && Shown()<count,"CJK search");
   search.Text="fAbRiC-aPI-";Pump();Check(Shown()>0 && Shown()<count,"case-insensitive name");
   search.Text="x509_nomatch";Pump();Check(Shown()==0 && El("NoMatches").IsVisible,"empty search");
   Click("ClearSearch");Pump();Check(Shown()==count,"reset search");
   Click("ConfigTab");Click("Existing");Pump();
   Check(El("Picker").IsVisible && !El("Website").IsEnabled && El("Minimize").IsEnabled,"picker");
   Click("CancelPick");Click("HomeTab");Click("Account");Pump();
   Check(El("Binding").IsVisible && !El("ModsTab").IsEnabled && El("Close").IsEnabled,"pairing");
   Click("CancelBind");Click("Theme");Pump();
   Check(File.ReadAllText(file)=="day" && El("Moon").IsVisible,"day mode persisted");
   VerifyFrame(false);ChromeChecks();app.Shutdown();
   Console.WriteLine("PASS title bar, homepage, theme, mods and dialogs");return 0;
  }catch(Exception error){Console.WriteLine(error.GetBaseException());return 1;}
  finally{
   // No recursion. Leave unexpected files intact.
   string file=Path.Combine(dir,"appearance.txt");
   if(File.Exists(file))File.Delete(file);
   if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
  }
 }
}
