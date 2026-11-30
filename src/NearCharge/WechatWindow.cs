using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace NearCharge
{
    public sealed class WechatLine
    {
        public string Text;
        public double Left, Top, Width, Height;
    }

    public sealed class WechatFrame
    {
        public string Platform;
        public IntPtr WindowHandle;
        public int Width, Height;
        public List<WechatLine> Lines = new List<WechatLine>();
        internal readonly List<WechatLine> NearbyListLines = new List<WechatLine>();
        internal string[] ConnectorLabels = new string[0];
        internal readonly List<WechatLine> PortBadges = new List<WechatLine>();
        internal bool IsMinimized;
        internal DateTime CapturedUtc;
    }

    public sealed class WechatWindowNotOpenException : InvalidOperationException
    {
        public WechatWindowNotOpenException(string message) : base(message) { }
    }

    public static class WechatWindow
    {
        private static readonly Regex BadgeCounter=new Regex(@"^(?:空闲|闲)(?:\d|$)");

        [StructLayout(LayoutKind.Sequential)]
        private struct Point32 { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect32 { public int Left, Top, Right, Bottom; }
        private delegate bool EnumWindow(IntPtr handle, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback,IntPtr state);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd,System.Text.StringBuilder text,int capacity);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd,int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd,out Rect32 rect);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out Rect32 rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref Point32 point);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd,ref Point32 point);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point32 point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr setting);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wParam,IntPtr lParam);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point32 point,uint flags);

        private static bool IsTarget(IntPtr handle,string platform) {
            var name=new System.Text.StringBuilder(256);
            GetWindowText(handle,name,name.Capacity);
            var title=name.ToString();
            bool match=(platform==Platforms.Teld || platform==Platforms.StateGrid || platform==Platforms.StarCharge) && title==platform
                || ((platform==Platforms.Didi || platform=="滴滴充电") && (title==Platforms.Didi || title=="滴滴充电"));
            if(!match || !IsWindowVisible(handle)) return false;
            int pid; GetWindowThreadProcessId(handle,out pid);
            try {
                using(var process=Process.GetProcessById(pid))
                    return string.Equals(process.ProcessName,"WeChatAppEx",StringComparison.OrdinalIgnoreCase);
            } catch(ArgumentException) { return false; }
            catch(InvalidOperationException) { return false; }
        }

        private static IntPtr Find(string platform) {
            var candidates=new List<IntPtr>();
            EnumWindows((h,p)=>{ if(IsTarget(h,platform)) candidates.Add(h); return true; },IntPtr.Zero);
            if(candidates.Count==0) throw new WechatWindowNotOpenException("请先在电脑版微信打开"+platform+"小程序。");
            if(candidates.Count>1) throw new InvalidOperationException("请只保留一个"+platform+"小程序窗口。");
            return candidates[0];
        }

        private static Rectangle Bounds(IntPtr hwnd) {
            Rect32 rect;
            var origin=new Point32();
            if(!GetClientRect(hwnd,out rect) || !ClientToScreen(hwnd,ref origin))
                throw new InvalidOperationException("小程序窗口已关闭。");
            return new Rectangle(origin.X,origin.Y,rect.Right-rect.Left,rect.Bottom-rect.Top);
        }

        // Reject overlays instead of taking a screenshot containing unrelated desktop content.
        private static bool Uncovered(IntPtr target,Rectangle bounds) {
            if(GetForegroundWindow()!=target || IsIconic(target)) return false;
            var a=new Point32 { X=bounds.Left+2,Y=bounds.Top+2 };
            var b=new Point32 { X=bounds.Right-3,Y=bounds.Bottom-3 };
            if(MonitorFromPoint(a,0)==IntPtr.Zero || MonitorFromPoint(b,0)==IntPtr.Zero) return false;
            bool reached=false;
            EnumWindows((h,p)=>{
                if(h==target) { reached=true; return false; }
                Rect32 rect; int cloaked;
                if(!IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h,out rect)) return true;
                var overlap=Rectangle.Intersect(bounds,Rectangle.FromLTRB(rect.Left,rect.Top,rect.Right,rect.Bottom));
                if(overlap.Width<=0 || overlap.Height<=0) return true;
                if(DwmGetWindowAttribute(h,14,out cloaked,sizeof(int))==0 && cloaked!=0) return true;
                var center=new Point32 { X=overlap.Left+overlap.Width/2,Y=overlap.Top+overlap.Height/2 };
                return GetAncestor(WindowFromPoint(center),2)==target;
            },IntPtr.Zero);
            return reached;
        }

        private static SoftwareBitmap Capture(WechatFrame frame) {
            var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                var area=Bounds(frame.WindowHandle);
                if(area.Width<100 || area.Height<100 || area.Width>OcrEngine.MaxImageDimension ||
                    area.Height>OcrEngine.MaxImageDimension) throw new InvalidOperationException("请将小程序窗口调整为普通大小。");
                if(!IsTarget(frame.WindowHandle,frame.Platform) || !Uncovered(frame.WindowHandle,area))
                    throw new InvalidOperationException("小程序窗口未完整显示，请移开遮挡后重试。");
                using(var bitmap=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppArgb)) {
                    using(var graphics=Graphics.FromImage(bitmap))
                        graphics.CopyFromScreen(area.Left,area.Top,0,0,area.Size,CopyPixelOperation.SourceCopy);
                    if(area!=Bounds(frame.WindowHandle) || !Uncovered(frame.WindowHandle,area) || !IsTarget(frame.WindowHandle,frame.Platform))
                        throw new InvalidOperationException("读取时窗口发生变化，请重试。");
                    var bits=bitmap.LockBits(new Rectangle(Point.Empty,area.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                    try {
                        var raw=new byte[checked(area.Width*area.Height*4)];
                        for(int row=0;row<area.Height;row++)
                            Marshal.Copy(IntPtr.Add(bits.Scan0,row*bits.Stride),raw,row*area.Width*4,area.Width*4);
                        frame.Width=area.Width; frame.Height=area.Height; frame.CapturedUtc=DateTime.UtcNow;
                        return SoftwareBitmap.CreateCopyFromBuffer(raw.AsBuffer(),BitmapPixelFormat.Bgra8,area.Width,area.Height,BitmapAlphaMode.Ignore);
                    } finally { bitmap.UnlockBits(bits); }
                }
            } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
        }

        // Offset hit tests select the document actually exposed at screen points even
        // when WeChat keeps the previous page's accessibility tree alive underneath.
        private static AutomationElement HitDocument(IntPtr hwnd,int x,int y) {
            var point=new Point32 { X=x, Y=y };
            if(GetAncestor(WindowFromPoint(point),2)!=hwnd) return null;
            var hit=AutomationElement.FromPoint(new System.Windows.Point(x,y));
            for(int i=0;hit!=null && i<30;i++) {
                if(hit.Current.ControlType==ControlType.Document) return hit;
                if(hit.Current.NativeWindowHandle==hwnd.ToInt64()) break;
                hit=TreeWalker.RawViewWalker.GetParent(hit);
            }
            return null;
        }

        private static List<WechatLine> ReadDocument(WechatFrame frame,bool background=false) {
            var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                bool minimized=background && IsIconic(frame.WindowHandle);
                var area=minimized?Rectangle.Empty:Bounds(frame.WindowHandle);
                if(!IsTarget(frame.WindowHandle,frame.Platform) ||
                    (!minimized && (area.Height<100 || area.Width<100 || (!background && !Uncovered(frame.WindowHandle,area))))) return null;
                var root=AutomationElement.FromHandle(frame.WindowHandle);
                var visible=new PropertyCondition(AutomationElement.IsOffscreenProperty,false);
                var documentType=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document);
                var pageFrames=root.FindAll(TreeScope.Descendants,new AndCondition(documentType,
                    new PropertyCondition(AutomationElement.NameProperty,"Page-Frame"),visible));
                AutomationElement document=frame.Platform==Platforms.StarCharge && !minimized
                    ?root.FindFirst(TreeScope.Descendants,new AndCondition(documentType,
                        new PropertyCondition(AutomationElement.NameProperty,"费用说明"),visible))
                    :null;
                if(document==null && pageFrames.Count>0) document=pageFrames[pageFrames.Count-1];
                if(document==null) {
                    if(background) return null;
                    foreach(double fraction in new[]{0.30,0.54,0.78}) {
                        var candidate=HitDocument(frame.WindowHandle,area.Left+area.Width/2,area.Top+(int)(area.Height*fraction));
                        if(candidate==null) continue;
                        if(document!=null && !Automation.Compare(document,candidate)) return null;
                        document=candidate;
                    }
                    if(document==null) return null;
                }
                if(minimized) {
                    var viewport=document.Current.BoundingRectangle;
                    if(viewport.IsEmpty || viewport.Width<100 || viewport.Height<100 || viewport.Width>3000 || viewport.Height>3000) return null;
                    // The minimized HWND has no usable client origin. Chromium still
                    // exposes its accessibility tree in the document's own coordinates.
                    area=Rectangle.FromLTRB((int)Math.Floor(viewport.Left),(int)Math.Floor(viewport.Top),
                        (int)Math.Ceiling(viewport.Right),(int)Math.Ceiling(viewport.Bottom));
                }
                var lineType=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text);
                var tariffBadge=new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Image),
                    new PropertyCondition(AutomationElement.NameProperty,"当前时段"));
                var lines=new List<WechatLine>();
                var navTitles=new OrCondition(new[]{"价格详情","充电价格详情","费用说明","场站详情","站点详情","电站详情","滴滴充电有礼","领券中心","充电有礼","充电券包","特省钱","优惠活动","广告详情","移动积分兑换","快充桩","慢充桩"}
                    .Select(n=>(Condition)new PropertyCondition(AutomationElement.NameProperty,n)).ToArray());
                var properties=new CacheRequest { TreeFilter=Automation.RawViewCondition };
                properties.Add(AutomationElement.NameProperty);
                properties.Add(AutomationElement.BoundingRectangleProperty);
                properties.Add(AutomationElement.IsOffscreenProperty);
                properties.Add(AutomationElement.ControlTypeProperty);
                AutomationElementCollection navigation, texts;
                using(properties.Activate()) {
                    navigation=root.FindAll(TreeScope.Descendants,new AndCondition(visible,lineType,navTitles));
                    texts=document.FindAll(TreeScope.Descendants,background
                        ? (Condition)new OrCondition(lineType,new AndCondition(visible,tariffBadge))
                        : new AndCondition(visible,new OrCondition(lineType,tariffBadge)));
                }
                if(texts.Count>1200) return null;
                object textPattern=null;
                if(background && (frame.Platform==Platforms.Didi || frame.Platform==Platforms.Teld))
                    document.TryGetCurrentPattern(TextPattern.Pattern,out textPattern);
                var visibleLines=new HashSet<(string Text,double Left,double Top)>();
                var listLines=background?new HashSet<(string Text,double Left,double Top)>():null;
                foreach(AutomationElement text in texts.Cast<AutomationElement>().Concat(navigation.Cast<AutomationElement>()
                    .Where(item=>item.Cached.BoundingRectangle.Bottom<area.Top+area.Height*
                        (item.Cached.Name=="快充桩" || item.Cached.Name=="慢充桩"?.205:.105)))) {
                    var entry=text.Cached;
                    var rect=entry.BoundingRectangle;
                    if(rect.IsEmpty || rect.Width<1 || rect.Height<1 || rect.Left<area.Left-1 || rect.Right>area.Right+1)
                        continue;
                    bool inViewport=!entry.IsOffscreen && rect.Top>=area.Top-1 && rect.Bottom<=area.Bottom+1;
                    if(!inViewport && !background) continue;
                    if(string.IsNullOrWhiteSpace(entry.Name)) continue;
                    var line=new WechatLine { Text=entry.Name.Trim(), Left=rect.Left-area.Left, Top=rect.Top-area.Top,
                        Width=rect.Width, Height=rect.Height };
                    var key=(line.Text,line.Left,line.Top);
                    if(inViewport && visibleLines.Add(key)) lines.Add(line);
                    if(!background || entry.ControlType!=ControlType.Text || !listLines.Add(key)) continue;
                    frame.NearbyListLines.Add(line);
                    if(textPattern is TextPattern pattern && line.Left>area.Width*.59 && BadgeCounter.IsMatch(WechatPrices.Clean(line.Text))) {
                        var kind=ReadAccessibleBadge(pattern,text,frame.Platform);
                        if(kind!=null) frame.PortBadges.Add(new WechatLine { Text=kind,Left=line.Left-1,Top=line.Top,
                            Width=1,Height=line.Height });
                    }
                }
                if(lines.Count<4 || !IsTarget(frame.WindowHandle,frame.Platform) ||
                    (minimized ? !IsIconic(frame.WindowHandle) : Bounds(frame.WindowHandle)!=area) ||
                    (!background && !Uncovered(frame.WindowHandle,area))) return null;
                if(lines.Any(l=>WechatPrices.Clean(l.Text)=="站点详情" || WechatPrices.Clean(l.Text)=="场站详情" ||
                    WechatPrices.Clean(l.Text)=="扫码充电")) {
                    AutomationElementCollection connectorTexts;
                    using(properties.Activate()) connectorTexts=background?texts:document.FindAll(TreeScope.Descendants,lineType);
                    frame.ConnectorLabels=connectorTexts.Cast<AutomationElement>().Where(l=>l.Cached.ControlType==ControlType.Text)
                        .Select(l=>l.Cached.Name).Where(WechatPrices.IsConnectorCount).Distinct().Take(12).ToArray();
                }
                frame.Width=area.Width; frame.Height=area.Height; frame.CapturedUtc=DateTime.UtcNow;
                frame.IsMinimized=minimized;
                return lines.OrderBy(l=>l.Top).ThenBy(l=>l.Left).ToList();
            } catch(ElementNotAvailableException) { return null; }
            catch(InvalidOperationException) { return null; }
            catch(ArgumentException) { return null; }
            catch(COMException) { return null; }
            finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
        }

        private static string ReadAccessibleBadge(TextPattern pattern,AutomationElement text,string platform) {
            try {
                var range=pattern.RangeFromChild(text);
                if(range==null || !(range.GetAttributeValue(TextPattern.ForegroundColorAttribute) is int color)) return null;
                return AccessibleBadgeColor(color,platform);
            } catch(ElementNotAvailableException) { return null; }
            catch(ArgumentException) { return null; }
            catch(InvalidOperationException) { return null; }
            catch(COMException) { return null; }
        }

        internal static string AccessibleBadgeColor(int color,string platform) {
            if(platform!=Platforms.Didi && platform!=Platforms.Teld) return null;
            int red=color&255, green=(color>>8)&255, blue=(color>>16)&255;
            if(red>=185 && red-green>=28 && green>=55 && red-blue>=65) return "快";
            if(platform==Platforms.Teld && green>=105 && green-red>=22 && green-blue>=7) return "慢";
            if(platform==Platforms.Didi && red>=105 && blue>=145 && blue-red>=13 && blue-green>=7 && blue<221) return "慢";
            return null;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,SemaphoreSlim> BackgroundReadGates =
            new System.Collections.Concurrent.ConcurrentDictionary<string,SemaphoreSlim>();

        internal static IntPtr ForegroundConnectorWindow(out string platform) {
            platform=null;
            var handle=GetForegroundWindow();
            if(handle==IntPtr.Zero || IsIconic(handle)) return IntPtr.Zero;
            if(IsTarget(handle,Platforms.StateGrid)) platform=Platforms.StateGrid;
            else if(IsTarget(handle,Platforms.StarCharge)) platform=Platforms.StarCharge;
            return platform!=null?handle:IntPtr.Zero;
        }

        internal static WechatFrame ReadForegroundConnectorWindow(IntPtr handle,string platform) {
            var gate=BackgroundReadGates.GetOrAdd(platform,_=>new SemaphoreSlim(1,1));
            if(!gate.Wait(0)) return null;
            try {
                if(handle!=GetForegroundWindow()) return null;
                var frame=ReadBackgroundFrame(platform,handle);
                return handle==GetForegroundWindow() && !frame.IsMinimized && frame.PortBadges.Count>0 ? frame : null;
            } finally { gate.Release(); }
        }

        private static WechatFrame ReadBackgroundFrame(string platform,IntPtr handle) {
            var frame=new WechatFrame { Platform=platform,WindowHandle=handle };
            frame.Lines=ReadDocument(frame,true);
            if(frame.Lines==null) throw new InvalidOperationException("当前后台页面未提供可读取的文字。");
            if(frame.IsMinimized || !WechatPrices.Nearby(frame)) return frame;

            ReadBackgroundBadges(frame);
            if((platform==Platforms.StateGrid || platform==Platforms.StarCharge) && frame.PortBadges.Count>0) {
                // The image contains the type and the accessibility tree identifies
                // the station. Confirm that they still describe the same layout.
                var check=new WechatFrame { Platform=platform,WindowHandle=handle };
                var lines=ReadDocument(check,true);
                if(lines==null || check.IsMinimized || check.Width!=frame.Width || check.Height!=frame.Height ||
                    !frame.Lines.Select(l=>(l.Text,l.Left,l.Top,l.Width,l.Height))
                        .SequenceEqual(lines.Select(l=>(l.Text,l.Left,l.Top,l.Width,l.Height))))
                    frame.PortBadges.Clear();
            }
            return frame;
        }

        internal static async Task<WechatFrame> ReadBackgroundAsync(string platform) {
            var gate=BackgroundReadGates.GetOrAdd(platform,_=>new SemaphoreSlim(1,1));
            const string timeoutMessage="后台读取超时，请稍后刷新。";
            using(var deadline=new CancellationTokenSource(8000)) {
                try {
                    await gate.WaitAsync(deadline.Token).ConfigureAwait(false);
                } catch(OperationCanceledException) {
                    throw new InvalidOperationException(timeoutMessage);
                }
                var job=Task.Run(()=>{
                    try { return ReadBackgroundFrame(platform,Find(platform)); }
                    finally { gate.Release(); }
                });
                // The UI can time out while the native provider is still busy.
                // Release the gate only when the worker has actually stopped.
                if(await Task.WhenAny(job,Task.Delay(Timeout.Infinite,deadline.Token)).ConfigureAwait(false)!=job) {
                    _=job.ContinueWith(faulted=>{ _=faulted.Exception; },CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                    throw new InvalidOperationException(timeoutMessage);
                }
                deadline.Cancel();
                return await job.ConfigureAwait(false);
            }
        }

        private static void ReadBackgroundBadges(WechatFrame frame) {
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                if(!frame.IsMinimized) {
                    var area=Bounds(frame.WindowHandle);
                    if(area.Width!=frame.Width || area.Height!=frame.Height) return;
                }
                if(frame.Width>3000 || frame.Height>3000) return;
                using(var bitmap=new Bitmap(frame.Width,frame.Height,PixelFormat.Format32bppRgb)) {
                    // Capture only the existing mini-program, even when another window covers it.
                    using(var graphics=Graphics.FromImage(bitmap)) {
                        var dc=graphics.GetHdc();
                        try { if(!PrintWindow(frame.WindowHandle,dc,3)) return; }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    foreach(var marker in frame.Lines.Where(l=>l.Left>frame.Width*.59 && BadgeCounter.IsMatch(WechatPrices.Clean(l.Text)))) {
                        var type=BadgeLeftOf(bitmap,marker,frame.Platform);
                        if(type==null) continue;
                        frame.PortBadges.Insert(0,new WechatLine { Text=type,Left=marker.Left-1,Top=marker.Top,
                            Width=1,Height=marker.Height });
                    }
                }
            } catch(System.ComponentModel.Win32Exception) { }
            catch(InvalidOperationException) { }
            finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        private static string BadgeLeftOf(Bitmap bitmap,WechatLine marker,string platform) {
            int right=(int)marker.Left, left=Math.Max(0,right-(int)(marker.Height*1.93));
            int top=Math.Max(0,(int)(marker.Top-marker.Height*.16));
            int bottom=Math.Min(bitmap.Height,(int)(marker.Top+marker.Height*1.14));
            int orange=0,green=0,muted=0;
            for(int y=top;y<bottom;y++) for(int x=left;x<right;x++) {
                var c=bitmap.GetPixel(x,y);
                if(c.R>=172 && c.R-c.G>=22 && c.G>=75 && c.G-c.B>=14 && c.R-c.B>=55) orange++;
                if(c.G>=105 && c.G-c.R>=22 && c.G-c.B>=6 && c.R<220) green++;
                if(c.R>=112 && c.B>=146 && c.B-c.R>=13 && c.B-c.G>=7 && c.B<221) muted++;
            }
            double threshold=(bottom-top)*(right-left)*.13;
            if(threshold<=0) return null;
            if(orange>=threshold && green<threshold) return "快";
            if(orange<threshold && (green>=threshold || (platform==Platforms.Didi && muted>=threshold))) return "慢";
            return null;
        }

        public static async Task<WechatFrame> ReadAsync(string platform) {
            var handle=Find(platform);
            if(IsIconic(handle)) { ShowWindowAsync(handle,9); await Task.Delay(250); }
            if(GetForegroundWindow()!=handle) {
                SetForegroundWindow(handle);
                await Task.Delay(300);
            }
            if(GetForegroundWindow()!=handle) throw new InvalidOperationException("Windows 未能切换到"+platform+"，请将小程序置前。");
            var frame=new WechatFrame { Platform=platform,WindowHandle=handle };
            var geometry=new WechatFrame { Platform=platform,WindowHandle=handle };
            var reading=Task.Run(()=>ReadDocument(geometry));
            var precise=await Task.WhenAny(reading,Task.Delay(2600))==reading ? await reading : null;
            if(precise!=null) { geometry.Lines=precise; return geometry; }
            var engine=OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"));
            if(engine==null) throw new InvalidOperationException("请安装 Windows 简体中文 OCR 语言功能。");
            using(var image=Capture(frame)) {
                var result=await engine.RecognizeAsync(image);
                foreach(var line in result.Lines) {
                    WechatLine current=null;
                    foreach(var word in line.Words.OrderBy(w=>w.BoundingRect.X)) {
                        var r=word.BoundingRect;
                        if(current==null || r.X-(current.Left+current.Width)>Math.Max(9,0.85*r.Height)) {
                            current=new WechatLine { Text=word.Text,Left=r.X,Top=r.Y,Width=r.Width,Height=r.Height };
                            frame.Lines.Add(current);
                        } else {
                            current.Text+=word.Text;
                            var bottom=Math.Max(current.Top+current.Height,r.Bottom);
                            current.Top=Math.Min(current.Top,r.Top); current.Height=bottom-current.Top;
                            current.Width=Math.Max(current.Width,r.Right-current.Left);
                        }
                    }
                }
            }
            return frame;
        }

        private static bool IsCurrent(WechatFrame frame,Rectangle area) {
            return frame.CapturedUtc>=DateTime.UtcNow.AddSeconds(-10) && frame.Width==area.Width && frame.Height==area.Height &&
                IsTarget(frame.WindowHandle,frame.Platform) && Uncovered(frame.WindowHandle,area);
        }

        internal static async Task<string> ReadConnectorBadgeAsync(WechatFrame frame) {
            string badge=ReadBadgeColor(frame);
            if(badge!=null) return badge;
            var engine=OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"));
            if(engine==null) return null;
            var capture=new WechatFrame { Platform=frame.Platform,WindowHandle=frame.WindowHandle };
            try {
                using(var image=Capture(capture)) {
                    var result=await engine.RecognizeAsync(image);
                    var words=result.Lines.SelectMany(l=>l.Words).Where(w=>w.BoundingRect.Y>capture.Height*.20 &&
                        w.BoundingRect.Bottom<capture.Height*.72 && w.BoundingRect.Right<capture.Width*.42)
                        .Select(w=>WechatPrices.Clean(w.Text)).ToArray();
                    bool fast=words.Any(w=>w=="快" || w=="快充" || w=="直流" || w=="超充");
                    bool slow=words.Any(w=>w=="慢" || w=="慢充" || w=="交流");
                    return fast && slow?"快慢充均有":fast?"快充":slow?"慢充":null;
                }
            } catch(InvalidOperationException) { return null; }
        }

        private static string ReadBadgeColor(WechatFrame frame) {
            if(frame.Platform!=Platforms.Teld && frame.Platform!=Platforms.StateGrid) return null;
            var counters=frame.Lines.Where(l=>l.Top>frame.Height*.23 && l.Top<frame.Height*.65 &&
                l.Left<frame.Width*.39 && WechatPrices.Clean(l.Text).StartsWith("空闲")).ToArray();
            if(counters.Length==0) return null;
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                var area=Bounds(frame.WindowHandle);
                if(!IsCurrent(frame,area)) return null;
                var kinds=new HashSet<string>();
                foreach(var counter in counters) {
                    int right=(int)(counter.Left-counter.Height*.19);
                    int left=Math.Max(1,(int)(counter.Left-counter.Height*2.95));
                    int top=(int)(counter.Top-counter.Height*.12), height=(int)(counter.Height*1.24);
                    if(right-left<6 || height<6 || top<0 || top+height>area.Height) continue;
                    using(var bitmap=new Bitmap(right-left,height)) {
                        using(var graphics=Graphics.FromImage(bitmap))
                            graphics.CopyFromScreen(area.Left+left,area.Top+top,0,0,bitmap.Size);
                        int orange=0, green=0;
                        for(int y=0;y<bitmap.Height;y++) for(int x=0;x<bitmap.Width;x++) {
                            var c=bitmap.GetPixel(x,y);
                            if(c.R>=172 && c.R-c.G>=24 && c.G>=75 && c.G-c.B>=16 && c.R-c.B>=64) orange++;
                            if(c.G>=102 && c.G-c.R>=31 && c.G-c.B>=10 && c.R<182) green++;
                        }
                        double threshold=bitmap.Width*bitmap.Height*.16;
                        // Only the saturated badge immediately left of the port counter is used.
                        if(orange>=threshold && green<threshold) kinds.Add("快充");
                        if(green>=threshold && orange<threshold) kinds.Add("慢充");
                    }
                }
                if(kinds.Count==2) return "快慢充均有";
                return kinds.FirstOrDefault();
            } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        internal static bool TryClickRecognized(WechatFrame frame,double x,double y) {
            if(frame==null || double.IsNaN(x) || double.IsNaN(y) || x<0 || y<0 || x>=frame.Width || y>=frame.Height) return false;
            var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                var area=Bounds(frame.WindowHandle);
                if(!IsCurrent(frame,area)) return false;
                var point=new Point32 { X=area.Left+(int)x,Y=area.Top+(int)y };
                var child=WindowFromPoint(point);
                if(child==IntPtr.Zero || GetAncestor(child,2)!=frame.WindowHandle || !ScreenToClient(child,ref point)) return false;
                var relative=new IntPtr((point.X&0xffff)|((point.Y&0xffff)<<16));
                if(!PostMessage(child,0x0201,new IntPtr(1),relative)) return false;
                return PostMessage(child,0x0202,IntPtr.Zero,relative);
            } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
        }

        public static bool TryScroll(WechatFrame frame,int wheelDelta,double heightFraction=.5) {
            if(frame==null || wheelDelta==0 || Math.Abs((long)wheelDelta)>1200 || !(heightFraction>.05 && heightFraction<.95)) return false;
            var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                var area=Bounds(frame.WindowHandle);
                if(!IsCurrent(frame,area)) return false;
                var point=new Point32 { X=area.Left+area.Width/2, Y=area.Top+(int)(area.Height*heightFraction) };
                IntPtr child=WindowFromPoint(point);
                if(GetAncestor(child,2)!=frame.WindowHandle || child==IntPtr.Zero) return false;
                return PostMessage(child,0x020A,new IntPtr(wheelDelta<<16),new IntPtr((point.X&0xffff)|((point.Y&0xffff)<<16)));
            } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
        }

        internal static async Task<bool> TryDragUpAsync(WechatFrame frame,int x,int y,int destinationY) {
            if(frame==null || destinationY<=0 || destinationY>=y || y>=frame.Height || x<=0 || x>=frame.Width) return false;
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            Point32 start, finish;
            IntPtr child;
            try {
                var area=Bounds(frame.WindowHandle);
                if(!IsCurrent(frame,area)) return false;
                start=new Point32 { X=area.Left+x,Y=area.Top+y };
                finish=new Point32 { X=area.Left+x,Y=area.Top+destinationY };
                child=WindowFromPoint(start);
                if(GetAncestor(child,2)!=frame.WindowHandle || !ScreenToClient(child,ref start) ||
                    !ScreenToClient(child,ref finish)) return false;
            } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }

            var last=start;
            if(!PostMessage(child,0x0201,new IntPtr(1),MousePosition(start))) return false;
            try {
                for(int step=1;step<=12;step++) {
                    if(GetForegroundWindow()!=frame.WindowHandle || GetAncestor(child,2)!=frame.WindowHandle) return false;
                    last.Y=start.Y+(finish.Y-start.Y)*step/12;
                    if(!PostMessage(child,0x0200,new IntPtr(1),MousePosition(last))) return false;
                    await Task.Delay(17);
                }
                return true;
            } finally { PostMessage(child,0x0202,IntPtr.Zero,MousePosition(last)); }
        }

        private static IntPtr MousePosition(Point32 point) {
            return new IntPtr((point.X&0xffff)|((point.Y&0xffff)<<16));
        }

    }
}
