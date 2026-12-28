using System;
using System.Drawing;
using System.Drawing.Drawing2D;
namespace Portal { internal static class Artwork {
    static readonly Color Accent=Ink.Blue;
    static Color Hex(int hex){return Color.FromArgb((hex>>16)&255,(hex>>8)&255,hex&255);}
    static GraphicsPath Round(float x,float y,float w,float h,float r)
    {
        float d=r*2;
        var p=new GraphicsPath();
        p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();return p;
    }
    static void Tile(Graphics g,Color fill,Color border,float x,float y,float w,float h,float radius)
    {
        using(var path=Round(x,y,w,h,radius))
        using(var brush=new SolidBrush(fill)){
            g.FillPath(brush,path);
            if(border.A>0)using(var edge=new Pen(border,1f))g.DrawPath(edge,path);
        }
    }
    static Pen Line(Color color,float weight)
    {
        return new Pen(color,weight){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
    }
    static void Glow(Graphics g,int x,int y,int w,int h,Color tint)
    {
        using(var shape=new GraphicsPath()){
            shape.AddEllipse(x,y,w,h);
            using(var gradient=new PathGradientBrush(shape)){
                gradient.CenterColor=tint;gradient.SurroundColors=new[]{Color.FromArgb(0,tint)};
                g.FillEllipse(gradient,x,y,w,h);
            }
        }
    }
    static void Star(Graphics g,int x,int y,int r,Color color)
    {
        using(var b=new SolidBrush(color))using(var p=new GraphicsPath()){
            p.AddBezier(x,y-r,x,y-1,x+1,y,x+r,y);p.AddBezier(x+r,y,x+1,y,x,y+1,x,y+r);
            p.AddBezier(x,y+r,x,y+1,x-1,y,x-r,y);p.AddBezier(x-r,y,x-1,y,x,y-1,x,y-r);
            g.FillPath(b,p);
        }
    }
    static void Monitor(Graphics g,int x,int y,bool left)
    {
        var state=g.Save();g.TranslateTransform(x,y);
        Glow(g,-6,79,122,16,Color.FromArgb(70,85,112,168));
        using(var stand=new LinearGradientBrush(new Rectangle(0,72,108,15),Hex(0xA9B8D8),Hex(0xDEE6F7),90f))
            g.FillPolygon(stand,new[]{new Point(46,72),new Point(62,72),new Point(65,85),new Point(43,85)});
        Tile(g,Hex(0xFDFEFF),Hex(0xC1CFE8),32,84,44,4,2);
        for(int i=6;i>0;--i)Tile(g,Color.FromArgb(5,59,96,171),Color.Transparent,-i*.5f,3-i*.45f,108+i,74+i,11);
        Tile(g,Color.White,Hex(0xCCD8EF),0,0,108,74,10);
        using(var screen=Round(4,4,100,66,6.6f)){
            using(var sky=new LinearGradientBrush(new Rectangle(4,4,100,66),left?Hex(0x9585FB):Hex(0x46B4DD),left?Hex(0x4864DB):Hex(0x6BE2D0),32f))
                g.FillPath(sky,screen);
            var clip=g.Save();g.SetClip(screen,CombineMode.Intersect);
            using(var waves=new GraphicsPath()){
                if(left)waves.AddBezier(0,18,34,61,69,6,110,42);
                else waves.AddBezier(0,42,52,10,74,57,110,16);
                waves.AddLine(110,79,0,79);waves.CloseFigure();
                using(var wave=new LinearGradientBrush(new Rectangle(0,16,110,60),left?Hex(0x74ACFF):Hex(0x47B3D8),
                    left?Hex(0x6A48CE):Hex(0x3F78CC),79f))g.FillPath(wave,waves);
            }
            using(var waves=new GraphicsPath()){
                if(left)waves.AddBezier(0,58,41,19,62,80,110,40);
                else waves.AddBezier(0,40,47,76,67,22,110,61);
                waves.AddLine(110,79,0,79);waves.CloseFigure();
                using(var wave=new LinearGradientBrush(new Rectangle(0,37,110,36),left?Hex(0x5F79EC):Hex(0x5C91F3),
                    left?Hex(0x394EC0):Hex(0x5172D7),76f))g.FillPath(wave,waves);
            }
            using(var curve=Line(Color.FromArgb(95,255,255,255),1f)){
                if(left)g.DrawBezier(curve,0,47,31,6,61,68,110,27);
                else g.DrawBezier(curve,0,27,55,67,73,18,110,53);
            }
            if(!left)using(var shape=new GraphicsPath()){
                shape.AddPolygon(new[]{new Point(56,22),new Point(75,35),new Point(67,36),new Point(71,44),new Point(66,46),new Point(62,38),new Point(57,44)});
                using(var outline=Line(Color.FromArgb(145,37,72,144),2.3f))g.DrawPath(outline,shape);
                g.FillPath(Brushes.White,shape);
            }
            g.Restore(clip);
        }
        g.Restore(state);
    }
    internal static void Illustration(Graphics g)
    {
        Glow(g,324,-69,258,245,Color.FromArgb(106,200,190,255));
        Glow(g,402,-24,289,217,Color.FromArgb(109,146,234,233));
        using(var dots=new SolidBrush(Color.FromArgb(120,135,169,220)))
            for(int x=352;x<382;x+=7)for(int y=47;y<69;y+=7)g.FillEllipse(dots,x,y,1.9f,1.9f);
        Star(g,403,34,8,Hex(0x8D8AF1));Star(g,573,134,6,Hex(0x53C6BA));Star(g,585,24,5,Hex(0x88A7EC));
        Monitor(g,351,58,true);Monitor(g,479,36,false);
        Glow(g,441,64,56,52,Color.FromArgb(80,18,52,123));
        g.FillEllipse(Brushes.White,450,65,38,38);
        using(var border=new Pen(Hex(0xDDE7F9),1))g.DrawEllipse(border,450,65,38,38);
        using(var send=Line(Accent,2.2f))using(var back=Line(Hex(0x13A99F),2.2f)){
            g.DrawLines(send,new[]{new Point(460,81),new Point(477,81),new Point(473,77)});
            g.DrawLines(back,new[]{new Point(477,87),new Point(460,87),new Point(464,91)});
        }
    }
}}
