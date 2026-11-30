using System;
using System.Diagnostics;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace NearCharge
{
    internal static class WechatNavigation
    {
        private static readonly string[] detailTitles={"场站详情","站点详情","电站详情","充电站详情","价格详情","充电价格详情","费用说明","滴滴充电有礼"};
        private static readonly SemaphoreSlim uiWorker=new SemaphoreSlim(1);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd,ref Point point);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        internal static string SelectedConnector(WechatFrame frame) {
            if(frame.Platform!=Platforms.StateGrid || frame.WindowHandle!=GetForegroundWindow()) return null;
            var tabs=frame.Lines.Where(l=>l.Top>frame.Height*.085 && l.Top<frame.Height*.19 &&
                (WechatPrices.Clean(l.Text)=="快充桩" || WechatPrices.Clean(l.Text)=="慢充桩")).ToArray();
            if(tabs.Length==0) return null;
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                var origin=new Point();
                if(!ClientToScreen(frame.WindowHandle,ref origin)) return null;
                var active=new List<string>();
                foreach(var tab in tabs) {
                    int left=(int)tab.Left, top=(int)(tab.Top+tab.Height), width=(int)tab.Width, height=(int)(tab.Height*.9);
                    if(left<0 || top<0 || width<4 || height<4 || left+width>frame.Width || top+height>frame.Height) continue;
                    using(var bitmap=new Bitmap(width,height)) {
                        using(var graphics=Graphics.FromImage(bitmap)) graphics.CopyFromScreen(origin.X+left,origin.Y+top,0,0,bitmap.Size);
                        for(int y=0;y<height;y++) {
                            int green=0;
                            for(int x=0;x<width;x++) {
                                var c=bitmap.GetPixel(x,y);
                                if(c.G>110 && c.G-c.R>27 && c.G-c.B>9) green++;
                            }
                            if(green<width*.43) continue;
                            active.Add(WechatPrices.Clean(tab.Text).StartsWith("快")?"快充":"慢充");
                            break;
                        }
                    }
                }
                return active.Distinct().Count()==1?active[0]:null;
            } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        internal static async Task<bool> TryExpandStateGridAsync(WechatFrame frame) {
            if(frame.Platform!=Platforms.StateGrid || !WechatPrices.Nearby(frame)) return false;
            var filter=frame.Lines.FirstOrDefault(l=>WechatPrices.Clean(l.Text)=="免费停车" && l.Top>frame.Height*.32);
            if(filter==null || !frame.Lines.Any(l=>WechatPrices.Clean(l.Text)=="高速路站" && Math.Abs(l.Top-filter.Top)<filter.Height)) return false;
            var handle=FindStateGridSheetHandle(frame,filter);
            return handle.HasValue && await WechatWindow.TryDragUpAsync(frame,handle.Value.X,handle.Value.Y,(int)(frame.Height*.15));
        }

        private static Point? FindStateGridSheetHandle(WechatFrame frame,WechatLine filter) {
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                if(frame.WindowHandle!=GetForegroundWindow()) return null;
                var origin=new Point();
                if(!ClientToScreen(frame.WindowHandle,ref origin)) return null;
                double scale=filter.Height/14.0;
                int left=frame.Width/2-(int)(24*scale), top=(int)(filter.Top-26*scale);
                int width=(int)(48*scale), height=(int)(22*scale);
                if(left<0 || top<0 || width<12 || height<10 || top+height>=frame.Height) return null;
                using(var image=new Bitmap(width,height)) {
                    using(var graphics=Graphics.FromImage(image)) graphics.CopyFromScreen(origin.X+left,origin.Y+top,0,0,image.Size);
                    var ink=new bool[width,height];
                    for(int x=0;x<width;x++) for(int y=0;y<height;y++) {
                        var c=image.GetPixel(x,y);
                        int max=Math.Max(c.R,Math.Max(c.G,c.B)), min=Math.Min(c.R,Math.Min(c.G,c.B));
                        ink[x,y]=min>=155 && max<=224 && max-min<=15;
                    }
                    var shapes=Components(ink).Where(r=>r.Width>=18*scale && r.Width<=39*scale && r.Height>=2*scale &&
                        r.Height<=12*scale && Math.Abs(r.Left+r.Width/2.0-width/2.0)<4*scale && r.Top>=1 && r.Bottom<height).ToArray();
                    return shapes.Length==1?new Point(left+shapes[0].Left+shapes[0].Width/2,top+shapes[0].Top+shapes[0].Height/2):(Point?)null;
                }
            } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        private static List<Rectangle> Components(bool[,] pixels) {
            int width=pixels.GetLength(0),height=pixels.GetLength(1);
            var boxes=new List<Rectangle>();
            var stack=new Stack<Point>();
            for(int x=0;x<width;x++) for(int y=0;y<height;y++) {
                if(!pixels[x,y]) continue;
                int l=x,r=x,t=y,b=y;
                pixels[x,y]=false; stack.Push(new Point(x,y));
                while(stack.Count>0) {
                    var p=stack.Pop();
                    l=Math.Min(l,p.X); r=Math.Max(r,p.X); t=Math.Min(t,p.Y); b=Math.Max(b,p.Y);
                    for(int nx=Math.Max(0,p.X-1);nx<=Math.Min(width-1,p.X+1);nx++)
                    for(int ny=Math.Max(0,p.Y-1);ny<=Math.Min(height-1,p.Y+1);ny++) {
                        if(!pixels[nx,ny]) continue;
                        pixels[nx,ny]=false; stack.Push(new Point(nx,ny));
                    }
                }
                boxes.Add(Rectangle.FromLTRB(l,t,r+1,b+1));
            }
            return boxes;
        }

        internal static Task<bool> TryBackAsync(WechatFrame frame, bool verifiedStation) {
            return RunBounded(token=>{
                if(frame==null || GetForegroundWindow()!=frame.WindowHandle) return false;
                if(!verifiedStation && !frame.Lines.Any(line=>line.Top<frame.Height*.105 &&
                    detailTitles.Contains(line.Text.Replace(" ","").Trim()))) return false;
                var root=AutomationElement.FromHandle(frame.WindowHandle);
                if(!PlatformNames(frame.Platform).Contains(root.Current.Name) ||
                    !IsOwner(root,new[]{"WeChatAppEx"})) return false;
                var back=Unique(root,new[]{"返回","返回上一页","Back"},ControlType.Button);
                if(back==null) return ClickBackChevron(frame,token,verifiedStation);
                var windowBounds=root.Current.BoundingRectangle;
                var buttonBounds=back.Current.BoundingRectangle;
                if(buttonBounds.IsEmpty || !windowBounds.Contains(buttonBounds) ||
                   buttonBounds.Right>windowBounds.Left+windowBounds.Width*.33 ||
                   buttonBounds.Bottom>windowBounds.Top+windowBounds.Height*.22) return false;
                return GetForegroundWindow()==frame.WindowHandle && Invoke(back,token);
            });
        }

        private static bool ClickBackChevron(WechatFrame frame,CancellationToken token,bool verifiedStation) {
            var heading=frame.Lines.FirstOrDefault(line=>detailTitles.Contains(line.Text.Replace(" ","").Trim())
                && line.Top<frame.Height*.105 && line.Left>14);
            if((heading==null && !verifiedStation) || token.IsCancellationRequested) return false;
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                var origin=new Point();
                if(!ClientToScreen(frame.WindowHandle,ref origin)) return false;
                double scale=heading==null?Math.Max(GetDpiForWindow(frame.WindowHandle)/96.0,frame.Width/403.0):heading.Height/18.0;
                int width=(int)Math.Min(heading==null?54*scale:heading.Left-2,54*scale);
                int y=Math.Max(0,(int)((heading==null?42*scale:heading.Top+heading.Height/2)-14*scale));
                int height=(int)(28*scale);
                if(width<16 || height<16 || y+height>frame.Height) return false;
                using(var image=new Bitmap(width,height)) {
                    using(var graphics=Graphics.FromImage(image))
                        graphics.CopyFromScreen(origin.X,origin.Y+y,0,0,image.Size);
                    var ink=new bool[width,height];
                    for(int x=0;x<width;x++) for(int row=0;row<height;row++) {
                        var c=image.GetPixel(x,row);
                        ink[x,row]=Math.Max(c.R,Math.Max(c.G,c.B))<100;
                    }
                    var candidates=Components((bool[,])ink.Clone()).Where(r=>r.Left>8*scale && r.Right<width-1
                        && r.Top>0 && r.Bottom<height && r.Width>=3*scale && r.Width<=14*scale
                        && r.Height>=8*scale && r.Height<=20*scale && IsBackChevron(r,ink)).ToArray();
                    if(candidates.Length!=1 || token.IsCancellationRequested) return false;
                    var arrow=candidates[0];
                    return WechatWindow.TryClickRecognized(frame,arrow.Left+arrow.Width/2.0,y+arrow.Top+arrow.Height/2.0);
                }
            } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        private static bool IsBackChevron(Rectangle box,bool[,] ink) {
            int center=box.Top+box.Height/2;
            int tip=box.Left+(int)(box.Width*.45);
            int arm=box.Left+(int)(box.Width*.55);
            bool left=false, upper=false, lower=false;
            for(int x=box.Left;x<box.Right;x++) for(int y=box.Top;y<box.Bottom;y++) {
                if(!ink[x,y]) continue;
                if(x<=tip && Math.Abs(y-center)<=2) left=true;
                if(x>=arm && y<=box.Top+box.Height/4) upper=true;
                if(x>=arm && y>=box.Bottom-1-box.Height/4) lower=true;
            }
            return left && upper && lower && !ink[box.Right-1,center];
        }

        private static string[] PlatformNames(string platform) {
            if(platform==Platforms.Didi || platform=="滴滴充电") return new[]{"滴滴充电","小桔充电"};
            if(platform==Platforms.Teld || platform==Platforms.StateGrid || platform==Platforms.StarCharge) return new[]{platform};
            return new string[0];
        }
        private static Condition Names(string[] names) {
            var conditions=names.Select(n=>(Condition)new PropertyCondition(AutomationElement.NameProperty,n)).ToArray();
            return conditions.Length==1?conditions[0]:new OrCondition(conditions);
        }
        private static bool IsOwner(AutomationElement window,string[] processes) {
            using(var process=Process.GetProcessById(window.Current.ProcessId))
                return processes.Contains(process.ProcessName,StringComparer.OrdinalIgnoreCase);
        }
        private static AutomationElement Unique(AutomationElement parent,string[] names,params ControlType[] roles) {
            var controls=parent.FindAll(TreeScope.Descendants,Names(names)).Cast<AutomationElement>()
                .Where(e=>roles.Contains(e.Current.ControlType) && !e.Current.IsOffscreen && e.Current.IsEnabled)
                .Take(2).ToArray();
            return controls.Length==1?controls[0]:null;
        }
        private static bool Invoke(AutomationElement element,CancellationToken token) {
            object pattern;
            if(element==null || !element.TryGetCurrentPattern(InvokePattern.Pattern,out pattern) ||
               token.IsCancellationRequested) return false;
            ((InvokePattern)pattern).Invoke();
            return true;
        }
        private static async Task<bool> RunBounded(Func<CancellationToken,bool> action,int timeout=2600) {
            if(!uiWorker.Wait(0)) return false;
            var stop=new CancellationTokenSource();
            var token=stop.Token;
            var worker=Task.Run(()=>{
                try { return action(token); }
                catch(Exception) { return false; } // The window or its accessibility provider may disappear.
                finally { uiWorker.Release(); }
            });
            if(await Task.WhenAny(worker,Task.Delay(timeout)).ConfigureAwait(false)!=worker) {
                stop.Cancel();
                // A blocked accessibility call may return later. Its token must stay valid until then.
                _=worker.ContinueWith(t=>stop.Dispose(),TaskScheduler.Default);
                return false;
            }
            stop.Dispose();
            return await worker.ConfigureAwait(false);
        }
    }
}
