using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NearCharge
{
    public sealed class StationMap : FrameworkElement
    {
        private IList<Row> rows = new List<Row>();
        private Row selected;
        private double radius=5, zoom=1, east, north;
        private Point? drag;
        private static SolidColorBrush Brush(string hex) {
            var brush=(SolidColorBrush)new BrushConverter().ConvertFromString(hex); brush.Freeze(); return brush;
        }
        private static readonly Brush Land=Brush("#F0F6EF"), GridLine=Brush("#D9E5D9"), Ring=Brush("#BDD4C4"),
            Green=Brush("#197761"), Dark=Brush("#173E33"), Center=Brush("#356C9D"), Dim=Brush("#557260"), Lime=Brush("#C8EE83");
        private static readonly Typeface Face = new Typeface("Microsoft YaHei UI");
        public string CenterLabel { get; set; } = "示例中心";
        public event Action<Row> Picked;
        private double Scale { get { return Math.Max(1,Math.Min(ActualWidth,ActualHeight)-32)/(radius*2)*zoom; } }
        private Point At(double x,double y) { return new Point(ActualWidth/2+(x-east)*Scale,ActualHeight/2-(y-north)*Scale); }
        public void ShowRows(IList<Row> items, Row choice, double km) {
            rows=items; selected=choice;
            if (radius != km) { radius=km; Reset(); }
            InvalidateVisual();
        }
        public void Select(Row row,bool center) {
            selected=row;
            if (center && row != null) { east=row.Station.East; north=row.Station.North; }
            InvalidateVisual();
        }
        public void Zoom(double factor) { zoom=Math.Min(8,Math.Max(.5,zoom*factor)); InvalidateVisual(); }
        public void Reset() { zoom=1; east=north=0; InvalidateVisual(); }
        private FormattedText Label(string value,int size,Brush color) {
            return new FormattedText(value,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,Face,size,color,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
        protected override void OnRender(DrawingContext dc) {
            var rect=new Rect(RenderSize);
            dc.DrawRectangle(Land,null,rect);
            var pen=new Pen(GridLine,1);
            var origin=At(0,0);
            double unit=Scale;
            while(unit<30) unit*=2;
            while(unit>80) unit/=2;
            for(double x=(origin.X%unit+unit)%unit;x<rect.Width;x+=unit) dc.DrawLine(pen,new Point(x,0),new Point(x,rect.Height));
            for(double y=(origin.Y%unit+unit)%unit;y<rect.Height;y+=unit) dc.DrawLine(pen,new Point(0,y),new Point(rect.Width,y));
            for(int i=1;i<=2;i++) {
                double r=radius*Scale*i/2;
                dc.DrawEllipse(null,new Pen(Ring,1),origin,r,r);
            }
            dc.DrawEllipse(Center,new Pen(Brushes.White,2),origin,6,6);
            dc.DrawText(Label(CenterLabel,11,Center),new Point(origin.X+7,origin.Y+6));
            foreach(var row in rows.OrderBy(r=>r==selected)) {
                var p=At(row.Station.East,row.Station.North);
                bool on=row==selected;
                dc.DrawEllipse(on?Lime:Green,new Pen(on?Dark:Brushes.White,2),p,on?9:6,on?9:6);
                if(on) {
                    var label=Label(row.Name,12,Brushes.White);
                    var box=new Rect(Math.Max(0,Math.Min(rect.Width-label.Width-16,p.X-label.Width/2-8)),p.Y-34,label.Width+16,21);
                    dc.DrawRoundedRectangle(Dark,null,box,4,4);
                    dc.DrawText(label,new Point(box.X+8,box.Y+1));
                }
            }
            dc.DrawText(Label("↑ 北",12,Dim),new Point(10,5));
            string scale=(unit/Scale).ToString("0.##")+" km";
            dc.DrawLine(new Pen(Dim,2),new Point(12,rect.Height-8),new Point(12+unit,rect.Height-8));
            dc.DrawText(Label(scale,11,Dim),new Point(12,rect.Height-26));
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e) { Zoom(e.Delta>0?1.35:1/1.35); e.Handled=true; }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) {
            Point p=e.GetPosition(this);
            var nearest=rows.Select(r=>new { Row=r, Distance=(At(r.Station.East,r.Station.North)-p).Length })
                .Where(hit=>hit.Distance<=12).OrderBy(hit=>hit.Distance).FirstOrDefault();
            if(nearest!=null) { Picked?.Invoke(nearest.Row); return; }
            drag=p; CaptureMouse(); Cursor=Cursors.SizeAll;
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            if (!drag.HasValue) return;
            var p=e.GetPosition(this); var delta=p-drag.Value;
            east-=delta.X/Scale; north+=delta.Y/Scale; drag=p; InvalidateVisual();
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if(IsMouseCaptured) ReleaseMouseCapture(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) { drag=null; Cursor=null; }
    }
}
