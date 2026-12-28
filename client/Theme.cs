using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Portal {
    internal static class Ink {
        internal static readonly Color Cloud=Color.FromArgb(243,246,252),Title=Color.FromArgb(23,37,65),
            Muted=Color.FromArgb(87,101,132),Line=Color.FromArgb(213,222,239),Blue=Color.FromArgb(75,92,219),
            Aqua=Color.FromArgb(16,142,129),Pale=Color.FromArgb(233,238,255);
        internal static GraphicsPath Box(float x,float y,float w,float h,float r){
            float d=Math.Min(Math.Min(w,h),2*r);var p=new GraphicsPath();
            p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);
            p.CloseFigure();return p;
        }
        internal static void Fill(Graphics g,RectangleF rect,float radius,Color fill,Color edge,float stroke){
            using(var path=Box(rect.X,rect.Y,rect.Width,rect.Height,radius)){
                using(var b=new SolidBrush(fill))g.FillPath(b,path);
                if(stroke>0)using(var p=new Pen(edge,stroke))g.DrawPath(p,path);
            }
        }
        internal static void Blend(Graphics g,RectangleF rect,float r,Color a,Color b){
            using(var path=Box(rect.X,rect.Y,rect.Width,rect.Height,r))
            using(var fill=new LinearGradientBrush(rect,a,b,18f))g.FillPath(fill,path);
        }
        internal static void Focus(Graphics g,Rectangle rect){
            using(var p=new Pen(Blue,1){DashStyle=DashStyle.Dot})
            using(var path=Box(4,4,rect.Width-9,rect.Height-9,9))g.DrawPath(p,path);
        }
    }
    internal class LinkButton:Button{
        internal bool Primary,Quiet;
        protected bool hovered;
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hovered=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hovered=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(this is Picker && Parent is Dashboard?Color.White:Parent.BackColor);float u=Font.SizeInPoints/11.25f*g.DpiX/96f;
            var area=new RectangleF(1,1,Width-2.3f,Height-2.3f);
            Color color=Enabled?ForeColor:Color.FromArgb(123,135,160);
            if(Primary&&Enabled) {
                Ink.Blend(g,area,11*u,hovered?Color.FromArgb(52,73,206):Ink.Blue,hovered?Color.FromArgb(91,72,207):Color.FromArgb(117,91,225));
                color=Color.White;
            }else if(!Quiet||hovered)Ink.Fill(g,area,10*u,hovered?Ink.Pale:Color.White,hovered?Color.FromArgb(162,178,228):Ink.Line,1.0f*u);
            bool pick=this is Picker;
            Rectangle text=pick?new Rectangle(Padding.Left,0,Width-Padding.Horizontal,Height):ClientRectangle;
            if(Primary&&Width>Height*5){
                text.Width-=(int)(18*u);
                int tw=TextRenderer.MeasureText(Text,Font).Width;
                float x=Width/2f+tw/2f-2*u,y=Height/2f;
                if(x+17*u<Width)using(var p=new Pen(color,1.8f*u){StartCap=LineCap.Round,EndCap=LineCap.Round}){
                    g.DrawLine(p,x,y,x+12*u,y);g.DrawLine(p,x+7*u,y-5*u,x+12*u,y);g.DrawLine(p,x+7*u,y+5*u,x+12*u,y);
                }
            }
            TextRenderer.DrawText(g,Text,Font,text,color,(pick?TextFormatFlags.Left:TextFormatFlags.HorizontalCenter)|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
            if(Focused&&ShowFocusCues)Ink.Focus(g,ClientRectangle);
        }
    }
    internal sealed class SwitchLine:CheckBox{
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            float u=Height/31f;
            float w=33*u,h=19*u,y=(Height-h)/2;
            Ink.Fill(g,new RectangleF(1,y,w,h),h/2,Checked?Ink.Blue:Color.FromArgb(189,201,221),Ink.Line,0);
            g.FillEllipse(Brushes.White,1+(Checked?w-h:0)+3*u,y+3*u,h-6*u,h-6*u);
            TextRenderer.DrawText(g,Text,Font,new Rectangle((int)(42*u),0,Width-(int)(42*u),Height),
                Enabled?Ink.Title:Ink.Muted,TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            if(Focused&&ShowFocusCues)Ink.Focus(g,ClientRectangle);
        }
    }
    internal sealed class PositionButton:Button {
        internal bool LeftSide,Selected;
        readonly bool stacked;
        bool hovered;
        readonly float scale;
        public PositionButton(bool left,float zoom,bool vertical=false){
            stacked=vertical;
            scale=zoom;LeftSide=left;Text=vertical?(left?"这台在上方":"这台在下方"):(left?"这台在左边":"这台在右边");AccessibleName=Text;Cursor=Cursors.Hand;
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;DoubleBuffered=true;
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hovered=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hovered=false;Invalidate();}
        static void Monitor(Graphics g,int x,int y,bool active,bool left) {
            Color frame=active?Ink.Title:Color.FromArgb(155,171,201);
            Ink.Fill(g,new Rectangle(x+19,y+30,8,8),1,frame,frame,0);
            Ink.Fill(g,new Rectangle(x+11,y+36,24,3),1.5f,frame,frame,0);
            Ink.Fill(g,new Rectangle(x,y,46,32),4,frame,frame,0);
            if(active){
                var area=new Rectangle(x+2,y+2,42,27);
                Ink.Blend(g,area,2,left?Color.FromArgb(72,85,238):Color.FromArgb(22,173,160),left?Color.FromArgb(172,130,244):Color.FromArgb(91,198,242));
                var s=g.Save();g.SetClip(area);
                using(var b=new SolidBrush(Color.FromArgb(105,255,255,255)))g.FillEllipse(b,x-8,y+18,36,27);
                using(var b=new SolidBrush(Color.FromArgb(65,255,255,255)))g.FillEllipse(b,x+10,y+13,45,39);
                g.Restore(s);
                int a=x+(left?28:10);
                var arrow=new[]{new Point(a,y+8),new Point(a+2,y+21),new Point(a+5,y+17),new Point(a+8,y+22),new Point(a+11,y+20),new Point(a+8,y+15),new Point(a+13,y+15)};
                g.FillPolygon(Brushes.White,arrow);
                using(var p=new Pen(Ink.Title,.8f))g.DrawPolygon(p,arrow);
            }else Ink.Fill(g,new Rectangle(x+2,y+2,42,27),2,Color.FromArgb(224,232,246),frame,0);
        }
        protected override void OnPaint(PaintEventArgs e){
            Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(Ink.Cloud);g.ScaleTransform(scale,scale);
            Color accent=LeftSide?Ink.Blue:Ink.Aqua;
            var rect=new RectangleF(1.5f,1.5f,Width/scale-3,Height/scale-3);
            Ink.Fill(g,rect,14,Selected?(LeftSide?Color.FromArgb(233,237,255):Color.FromArgb(226,247,244)):Color.White,Selected||hovered?accent:Ink.Line,Selected?2:1);
            float cx=Width/scale/2;
            var s=g.Save();
            if(stacked){
                g.TranslateTransform(cx-16.1f,12);
                g.ScaleTransform(.7f,.7f);
                Monitor(g,0,0,LeftSide,true);Monitor(g,0,46,!LeftSide,false);
            }else{
                g.TranslateTransform(cx-41.41f,28);
                g.ScaleTransform(.82f,.82f);
                Monitor(g,0,0,LeftSide,true);Monitor(g,55,0,!LeftSide,false);
            }
            g.Restore(s);
            using(var face=new Font("Microsoft YaHei UI",15,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var b=new SolidBrush(Selected?accent:Ink.Title))
            using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
                g.DrawString(Text,face,b,new RectangleF(0,73,2*cx,31),fmt);
            float x=Width/scale-18;
            if(Selected){
                using(var b=new SolidBrush(accent))g.FillEllipse(b,x-8,10,16,16);
                using(var p=new Pen(Color.White,1.8f))g.DrawLines(p,new PointF[]{new PointF(x-4,18),new PointF(x-1,21),new PointF(x+4,15)});
            }else using(var p=new Pen(Ink.Line,1.5f))g.DrawEllipse(p,x-7,11,14,14);
            g.ResetTransform();if(Focused&&ShowFocusCues)Ink.Focus(g,ClientRectangle);
        }
    }
}
