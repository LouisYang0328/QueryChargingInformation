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
        private static readonly string[] panelTitles={"小程序面板","小程序","Mini Programs"};
        private static readonly string[] clientProcesses={"Weixin","WeChat"};
        private static readonly string[] panelProcesses={"Weixin","WeChat","WeChatAppEx"};
        private static readonly string[] recentTitles={"最近使用","最近使用的小程序","我的小程序","最近","Recent","My Mini Programs"};
        private static readonly string[] detailTitles={"场站详情","站点详情","电站详情","充电站详情"};
        private static readonly SemaphoreSlim uiWorker=new SemaphoreSlim(1);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd,ref Point point);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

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

        internal static Task<bool> TryOpenRecentAsync(string platform) {
            return RunBounded(token=>{
                var names=PlatformNames(platform);
                if(names.Length==0) return false;
                var panel=OneWindow(panelTitles,panelProcesses);
                if(panel==null) {
                    var main=OneWindow(new[]{"微信","WeChat","Weixin"},clientProcesses);
                    if(main==null) return false;
                    // Restrict the search to named navigation controls. Chat cards can also contain app names.
                    var bar=Unique(main,new[]{"导航","导航栏","导航工具栏","Navigation"},
                        ControlType.ToolBar,ControlType.Pane,ControlType.Group);
                    if(bar==null || !Invoke(Unique(bar,panelTitles,ControlType.Button),token)) return false;
                    for(int i=0;i<6 && panel==null && !token.IsCancellationRequested;i++) {
                        token.WaitHandle.WaitOne(150);
                        panel=OneWindow(panelTitles,panelProcesses);
                    }
                }
                if(panel==null || token.IsCancellationRequested) return false;
                // Only launch a tile from an explicitly exposed recent/favorites container.
                var sections=panel.FindAll(TreeScope.Descendants,Names(recentTitles));
                foreach(AutomationElement section in sections) {
                    var role=section.Current.ControlType;
                    if(role!=ControlType.List && role!=ControlType.Pane && role!=ControlType.Group) continue;
                    var item=Unique(section,names,ControlType.Button,ControlType.ListItem,ControlType.Hyperlink);
                    if(Invoke(item,token)) return true;
                }
                return false;
            });
        }

        internal static Task<bool> TryReturnToListAsync(WechatFrame frame) {
            return RunBounded(token=>{
                if(frame==null || GetForegroundWindow()!=frame.WindowHandle) return false;
                if(!frame.Lines.Any(line=>line.Top<frame.Height*.22 &&
                    detailTitles.Contains(line.Text.Replace(" ","").Trim()))) return false;
                var root=AutomationElement.FromHandle(frame.WindowHandle);
                if(!PlatformNames(frame.Platform).Contains(root.Current.Name) ||
                    !IsOwner(root,new[]{"WeChatAppEx"})) return false;
                var back=Unique(root,new[]{"返回","返回上一页","Back"},ControlType.Button);
                if(back==null) return ClickBackChevron(frame,token);
                var windowBounds=root.Current.BoundingRectangle;
                var buttonBounds=back.Current.BoundingRectangle;
                if(buttonBounds.IsEmpty || !windowBounds.Contains(buttonBounds) ||
                   buttonBounds.Right>windowBounds.Left+windowBounds.Width*.33 ||
                   buttonBounds.Bottom>windowBounds.Top+windowBounds.Height*.22) return false;
                return GetForegroundWindow()==frame.WindowHandle && Invoke(back,token);
            });
        }

        private static bool ClickBackChevron(WechatFrame frame,CancellationToken token) {
            var heading=frame.Lines.FirstOrDefault(line=>detailTitles.Contains(line.Text.Replace(" ","").Trim())
                && line.Top<frame.Height*.14 && line.Left>14 && line.Left<frame.Width*.27);
            if(heading==null || token.IsCancellationRequested) return false;
            var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
            try {
                var origin=new Point();
                if(!ClientToScreen(frame.WindowHandle,ref origin)) return false;
                double scale=GetDpiForWindow(frame.WindowHandle)/96.0;
                int width=(int)Math.Min(heading.Left-2,58*scale);
                int y=Math.Max(0,(int)(heading.Top+heading.Height/2-11*scale));
                int height=(int)(22*scale);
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
                        && r.Top>0 && r.Bottom<height && r.Width>=5*scale && r.Width<=13*scale
                        && r.Height>=10*scale && r.Height<=19*scale && IsBackChevron(r,ink)).ToArray();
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
            if(platform==Catalog.Orange || platform=="滴滴充电") return new[]{"滴滴充电","小桔充电"};
            if(platform==Catalog.Star || platform==Catalog.Cloud) return new[]{platform};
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
        private static AutomationElement OneWindow(string[] names,string[] processes) {
            var windows=AutomationElement.RootElement.FindAll(TreeScope.Children,Names(names)).Cast<AutomationElement>()
                .Where(w=>IsOwner(w,processes) && !w.Current.IsOffscreen).Take(2).ToArray();
            return windows.Length==1?windows[0]:null;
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
