using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
namespace Portal {
    internal sealed class Picker:LinkButton {
        internal readonly List<object> Items=new List<object>();
        int selected=-1;
        readonly ContextMenuStrip list=new ContextMenuStrip();
        internal event EventHandler SelectedIndexChanged;
        internal int SelectedIndex {
            get{return selected;}
            set{
                int next=value>=0&&value<Items.Count?value:-1;
                bool changed=next!=selected;
                selected=next;
                Text=next<0?"选择网络":Items[next].ToString();
                if(changed&&SelectedIndexChanged!=null)SelectedIndexChanged(this,EventArgs.Empty);
            }
        }
        internal object SelectedItem{
            get{return selected<0||selected>=Items.Count?null:Items[selected];}
            set{SelectedIndex=Items.IndexOf(value);}
        }
        internal Picker(){
            Text="选择网络";UseMnemonic=false;AutoEllipsis=true;TextAlign=ContentAlignment.MiddleLeft;
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
            BackColor=Surface.PanelColor;ForeColor=Surface.TextColor;FlatAppearance.MouseOverBackColor=Color.FromArgb(48,63,92);
            list.RenderMode=ToolStripRenderMode.System;
        }
        protected override void OnClick(EventArgs e){
            base.OnClick(e);
            while(list.Items.Count>0){ var old=list.Items[0]; list.Items.RemoveAt(0); old.Dispose(); }
            if(Items.Count==0)return;
            for(int i=0;i<Items.Count;i++){
                int n=i;
                var item=new ToolStripMenuItem(Items[n].ToString().Replace("&","&&")){Checked=n==selected};
                item.Click+=delegate{SelectedIndex=n;};list.Items.Add(item);
            }
            list.MinimumSize=new Size(Width,0);
            list.Show(this,new Point(0,Height));
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);
            int x=Width-Height/2,y=Height/2,s=Math.Max(4,Height/9);
            using(var p=new Pen(Enabled?Surface.Mint:Surface.Dim,2))e.Graphics.DrawLines(p,new[]{new Point(x-s,y-s/2),new Point(x,y+s/2),new Point(x+s,y-s/2)});
        }
        protected override void Dispose(bool disposing){if(disposing)list.Dispose();base.Dispose(disposing);}
    }
}

