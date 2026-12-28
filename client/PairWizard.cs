using System;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace Portal {
    internal sealed class PairWizard:Surface {
        readonly string folder;
        readonly PositionButton left,right,top,bottom;
        readonly Picker networks;
        readonly TextBox address;
        readonly Label title,sub,result;
        readonly Button refresh,primary;
        readonly Panel verify;
        readonly Label code,verifyInfo;
        readonly CheckBox keys,clip,files;
        CancellationTokenSource attempt;
        TaskCompletionSource<bool> decision;
        internal Settings Result;
        internal PairWizard(string dir):base("连接两台电脑",616,598) {
            folder=dir;
            title=L("这台电脑放在哪里？",28,83,392,47,26,TextColor,true);
            sub=L("按实际位置选，一左一右，或一上一下。",29,131,400,30,15,Dim,false);
            left=new PositionButton(true,scale){Bounds=R(28,170,131,116)};
            right=new PositionButton(false,scale){Bounds=R(171,170,131,116)};
            top=new PositionButton(true,scale,true){Bounds=R(314,170,131,116)};
            bottom=new PositionButton(false,scale,true){Bounds=R(457,170,131,116)};
            Controls.AddRange(new Control[]{left,right,top,bottom});
            top.Click+=delegate{ChoosePosition(true,true);};bottom.Click+=delegate{ChoosePosition(false,true);};
            left.Click+=delegate{SelectPosition(true);};right.Click+=delegate{SelectPosition(false);};
            L("连接网络",29,299,150,33,16,TextColor,true);
            L("插好网线后可刷新，也可用同一局域网",183,300,404,32,13,Dim,false).TextAlign=ContentAlignment.MiddleRight;
            networks=Choices(29,343,469);refresh=B("刷新",509,339,78,35,false,delegate{FindCards();});
            L("对方 IPv4",29,389,106,34,14,TextColor,false);
            address=new TextBox{Bounds=R(148,397,187,26),MaxLength=15,Font=Face(16,false),BackColor=PanelColor,ForeColor=TextColor,BorderStyle=BorderStyle.None};
            Controls.Add(address);L("选填，留空会自动查找",362,389,228,34,14,Dim,false);
            result=L("选好这台电脑的位置，即可开始配对。",29,433,558,43,14,Mint,false);
            primary=B("开始配对",28,484,560,47,true,delegate{if(attempt==null)BeginPair();else Cancel();});
            var help=B("连接帮助",25,545,112,36,false,delegate{Help(this);});
            var privacy=B("隐私与权限",149,545,124,36,false,delegate{Privacy(this);});
            ((LinkButton)help).Quiet=((LinkButton)privacy).Quiet=true;help.ForeColor=privacy.ForeColor=Dim;
            L("本地加密直连",330,545,258,36,13,Dim,false).TextAlign=ContentAlignment.MiddleRight;
            verify=new Panel{Bounds=R(0,69,616,471),BackColor=Night};
            Controls.Add(verify);
            verify.Paint+=delegate(object sender,PaintEventArgs e) {
                var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Ink.Blend(g,R(28,110,560,94),U(16),Color.FromArgb(229,234,255),Color.FromArgb(217,245,243));
                Ink.Fill(g,R(28,212,560,119),U(14),Color.White,Ink.Line,1);
            };
            Put(L("两边的数字一样吗？",28,16,562,46,26,TextColor,true));
            Put(L("只信任眼前这台电脑。若两边数字不同，请取消配对。",29,67,560,33,15,Dim,false));
            code=L("",28,110,560,94,43,Mint,true);Put(code);code.TextAlign=ContentAlignment.MiddleCenter;code.BackColor=Color.Transparent;
            keys=Check("共享键盘和鼠标，允许对方在普通桌面操作",43,220,533,true);Put(keys);
            clip=Check("同步新复制的文本和小图片，可能包含未标记的密码",43,259,533,false);Put(clip);
            files=Check("自动接收对方的文件，存入桌面上的「传送门收件箱」",43,298,536,false);Put(files);
            verifyInfo=L("两端都确认后生效。以上功能可以随时关闭。",29,342,561,49,14,Dim,false);Put(verifyInfo);
            Put(B("取消配对",28,407,142,48,false,delegate{Cancel();}));
            Button agree=null;
            agree=B("数字一致，信任并配对",183,407,405,48,true,delegate{
                if(decision==null||!decision.TrySetResult(true))return;
                keys.Enabled=clip.Enabled=files.Enabled=false;agree.Enabled=false;verifyInfo.Text="已确认，等待另一台电脑确认…";
            });Put(agree);
            verify.Visible=false;
            Shown+=delegate{FindCards();};
            FormClosing+=delegate{Cancel();};
        }
        protected override void OnPaintBackground(PaintEventArgs e){
            base.OnPaintBackground(e);
            if(scale<=0)return;
            Ink.Fill(e.Graphics,R(136,391,211,34),U(9),Color.White,Ink.Line,1);
            Graphics g=e.Graphics;var saved=g.Save();
            g.SetClip(R(0,67,616,108),System.Drawing.Drawing2D.CombineMode.Intersect);
            g.TranslateTransform(U(222),U(67));g.ScaleTransform(scale*.61f,scale*.61f);
            Artwork.Illustration(g);g.Restore(saved);
        }
        void Put(Control c){verify.Controls.Add(c);}
        void SelectPosition(bool isLeft){ChoosePosition(isLeft,false);}
        void ChoosePosition(bool first,bool vertical){
            left.Selected=!vertical&&first;right.Selected=!vertical&&!first;
            top.Selected=vertical&&first;bottom.Selected=vertical&&!first;
            foreach(var c in new[]{left,right,top,bottom}){c.AccessibleDescription=c.Selected?"已选择":"未选择";c.Invalidate();}
            var other=vertical?(first?bottom:top):(first?right:left);
            result.Text="另一台选「"+other.Text+"」，然后两台都点「开始配对」。";
            result.ForeColor=Mint;
        }
        void FindCards(){
            networks.Items.Clear();networks.SelectedIndex=-1;
            try{foreach(var card in LinkNic.List())networks.Items.Add(card);}catch{}
            if(networks.Items.Count>0){networks.SelectedIndex=0;if(result.ForeColor==Amber)result.Text="网络已刷新。请确认两端设备能通过所选网络互访。";}
            else Error("没有可用的本地 IPv4 网络。插好网线或连上 Wi-Fi 后点刷新。");
        }
        void Cancel(){
            if(decision!=null)decision.TrySetResult(false);
            if(attempt!=null)attempt.Cancel();
        }
        void Error(string s){result.Text=s;result.ForeColor=Amber;}
        void Pages(bool onCode){
            foreach(Control c in Controls)
                if(c!=verify && c.Top-BodyOrigin.Y>=U(69) && c.Top-BodyOrigin.Y<U(540))c.Visible=!onCode;
            verify.Visible=onCode;
            if(onCode)verify.BringToFront();
        }
        void DisplayCode(string value){
            code.Text=value.Substring(0,4)+"   "+value.Substring(4);
            foreach(Control c in verify.Controls)c.Enabled=true;
            verifyInfo.Text="两端都确认后生效。以上功能可以随时关闭。";
            Pages(true);keys.Focus();
        }
        Task<bool> Ask(string value,CancellationTokenSource pending){
            var answer=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try {
                BeginInvoke((Action)delegate{
                    if(IsDisposed||pending!=attempt||pending.IsCancellationRequested){answer.TrySetResult(false);return;}
                    decision=answer;DisplayCode(value);
                });
            }catch{answer.TrySetResult(false);}
            return answer.Task;
        }
        void Busy(bool busy){
            foreach(Control c in new Control[]{left,right,top,bottom,networks,refresh,address})c.Enabled=!busy;
            if(!busy){Pages(false);primary.Text="开始配对";}
            else{
                primary.Text="取消查找";result.ForeColor=Mint;
                result.Text=left.Selected||top.Selected ?
                    "等待"+(top.Selected?"下方":"右边")+"的电脑加入…  找不到时，可在对方电脑上填写本机 IPv4。":
                    "正在查找"+(bottom.Selected?"上方":"左边")+"的电脑…  请确保对方已点「开始配对」。";
            }
        }
        async void BeginPair(){
            if(!left.Selected&&!right.Selected&&!top.Selected&&!bottom.Selected){Error("请先选择这台电脑的位置。");return;}
            LinkNic card=networks.SelectedItem as LinkNic;
            if(card==null){Error("请刷新并选择连接两台电脑的网卡。");return;}
            string manual=address.Text.Trim();
            IPAddress target=null;
            if(manual!="" && (!IPAddress.TryParse(manual,out target)||target.ToString()!=manual||!card.Allows(target))){
                Error("对方地址必须与本机不同，且能通过这张网卡在同一网段直连。");return;
            }
            var pending=new CancellationTokenSource();
            attempt=pending;pending.CancelAfter(150000);Busy(true);
            bool isLeft=left.Selected||top.Selected, vertical=top.Selected||bottom.Selected;
            try {
                var pair=await Task.Run(()=>LinkPair.Run(card,isLeft,target,digits=>Ask(digits,pending),pending.Token,vertical));
                if(IsDisposed||pending.IsCancellationRequested)return;
                if(InteractiveDesktopState.Read()!=InteractiveDesktopKind.CurrentUserDefault){Error("已离开登录桌面，请重新配对。");return;}
                var s=new Settings{PairCode=pair[0],Remote=pair[1],Local=card.Address.ToString(),InterfaceId=card.Id,Left=isLeft,Vertical=vertical,Speed=100,Input=keys.Checked,Clipboard=clip.Checked,ReceiveFiles=files.Checked};
                try{s.Save(folder);}catch{Error("配对信息写入失败，请检查当前 Windows 用户目录。");return;}
                Result=s;DialogResult=DialogResult.OK;Close();
            }catch(Exception e){
                if(!IsDisposed)Error(pending.IsCancellationRequested?"已结束查找，请重新开始。":e is System.IO.InvalidDataException?"请按一左一右或一上一下选择位置，并使用相同版本。":e is SocketException?"没有连上对方，请检查网络权限或手动输入对方 IPv4。":"未完成双方确认。请检查两边的位置和网络，重新配对。");
            }finally{
                if(decision!=null)decision.TrySetResult(false);decision=null;
                attempt=null;pending.Dispose();
                if(!IsDisposed)Busy(false);
            }
        }
    }
}



