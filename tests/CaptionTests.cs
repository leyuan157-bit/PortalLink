using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

// No application entry point, visible form, global input, installer, or network.
// The only dispatched button callback is this test form's cancellable Close.
internal static class CaptionTests
{
    sealed class Probe : LinkWindow
    {
        internal readonly Size Expected;
        internal int Requests;
        internal Probe(int width, int height, float zoom)
        {
            AutoScaleMode=AutoScaleMode.None;
            ShowInTaskbar=false;
            Text="传送门 Link";
            Expected=new Size((int)Math.Round(width*zoom),(int)Math.Round(height*zoom));
            ClientSize=Expected;
            SetFrame(zoom,SystemIcons.Application,"0.3.2");
            FormClosing+=delegate(object sender,FormClosingEventArgs e){Requests++;e.Cancel=true;};
        }
        protected override void SetVisibleCore(bool value)
        {
            if(value)throw new InvalidOperationException("A hidden form must not be shown");
            base.SetVisibleCore(false);
        }
    }
    static int checks;
    static void Check(bool condition,string label)
    {
        if(!condition)throw new InvalidOperationException(label);
        checks++;
    }
    static Rectangle ButtonBounds(Probe form,Button button)
    {
        var r=button.Bounds;
        for(Control p=button.Parent;p!=form;p=p.Parent)
        {
            Check(p!=null,"Caption button has no owner");
            Check(p.ClientRectangle.Contains(r),"Button clipped by "+p.Name+" "+r);
            r.Offset(p.Left,p.Top);
        }
        return r;
    }
    static Button Find(Probe form,string suffix,string label)
    {
        var matches=form.Controls.Find("Caption"+suffix,true);
        Check(matches.Length==1 && matches[0] is Button,"Expected one Caption"+suffix);
        var b=(Button)matches[0];
        Check(b.Enabled && b.AccessibleName!=null && b.AccessibleName.Contains(label),
              "Caption"+suffix+" needs an enabled, named button");
        return b;
    }
    static void Test(int width,int height,float zoom)
    {
        using(var f=new Probe(width,height,zoom))
        {
            // A handle is required for Form.Close() to go through WM_CLOSE.
            // Creating the handle does not call Show or run the real app.
            Check(f.Handle!=IntPtr.Zero && !f.Visible,"Hidden test window required");
            f.PerformLayout();
            Check(f.FormBorderStyle==FormBorderStyle.None,"Unexpected native caption");
            Check(f.ClientSize==f.Expected,"Client size drift "+f.ClientSize+" vs "+f.Expected);
            var close=Find(f,"Close","关闭");
            var controls=new[]{Find(f,"Minimize","最小化"),Find(f,"Maximize","最大化"),close};
            int edge=0,top=-1;
            foreach(var b in controls)
            {
                Rectangle r=ButtonBounds(f,b);
                Check(f.ClientRectangle.Contains(r),"Button outside window "+r);
                Check(r.Width>=20*zoom && r.Height>=20*zoom,"Small hit target "+r);
                Check(r.Left>=edge,"Overlapping or misordered caption controls "+r);
                Check(r.Top>=0 && r.Bottom<=Math.Ceiling(70*zoom),"Caption outside header "+r);
                Check(top<0 || Math.Abs(top-r.Top)<=1,"Misaligned caption controls "+r);
                edge=r.Right;
                top=r.Top;
            }
            Check(edge>f.ClientSize.Width/2,"Caption controls not on the right");
            // PerformClick refuses invisible parents. Calling OnClick invokes
            // the button's ordinary handler without synthesizing any input.
            typeof(Button).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic,
                null,new[]{typeof(EventArgs)},null).Invoke(close,new object[]{EventArgs.Empty});
            Application.DoEvents();
            Check(f.Requests==1 && !f.IsDisposed && f.IsHandleCreated && !f.Visible,
                "The close button must respect a cancelled FormClosing");
            Check(f.ClientSize==f.Expected && f.WindowState==FormWindowState.Normal,"Close cancellation changed geometry");
        }
    }
    [STAThread] static int Main()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            foreach(float scale in new[]{1f,1.25f,1.5f,2f})
            {
                foreach(Size size in new[]{new Size(620,460),new Size(616,598),new Size(616,653),new Size(424,518)})
                {
                    try {Test(size.Width,size.Height,scale);}
                    catch(Exception ex){throw new Exception("Scale "+scale+" "+size,ex);}
                }
                Console.WriteLine("PASS {0:0}% geometry, controls and cancellable close across four hidden forms",scale*100);
            }
            Console.WriteLine("PASS {0} checks. Hidden forms only. No real minimize, maximize, input or installation.",checks);
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
