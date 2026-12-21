using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Tools.WindowsInstallerXml.Bootstrapper;

[assembly: BootstrapperApplication(typeof(Fluxform.Bootstrapper.FluxformBootstrapperApplication))]

namespace Fluxform.Bootstrapper
{
    public sealed class FluxformBootstrapperApplication : BootstrapperApplication
    {
        protected override void Run()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new InitiatrixForm(this)) Application.Run(form);
        }
    }

    internal static class T
    {
        internal static readonly Color Void=C(12,9,22),Obsidian=C(29,20,45),Carbon=C(40,31,56),Raised=C(61,44,85),Scar=C(47,43,60),Gold=C(244,195,146),Cyan=C(104,201,211),Violet=C(111,63,197),Flux=C(168,85,247),Hi=C(226,181,255),Text=C(232,228,224),Muted=C(201,193,220),Dim=C(165,152,191),Danger=C(242,120,148),Green=C(91,211,164),Amber=C(230,189,120);
        internal static Color C(int r,int g,int b){return Color.FromArgb(r,g,b);} internal static Color A(int a,Color c){return Color.FromArgb(a,c.R,c.G,c.B);}
        private static FontFamily creature; private static PrivateFontCollection privateFonts;
        internal static Font Body(float s,FontStyle st){return new Font("Segoe UI",s,st,GraphicsUnit.Point);}
        internal static Font Editorial(float s,FontStyle st){return new Font("Georgia",s,st,GraphicsUnit.Point);}
        internal static Font Mono(float s,FontStyle st){return new Font("Consolas",s,st,GraphicsUnit.Point);}
        internal static Font Display(float s,FontStyle st){LoadFont();return new Font(creature??SystemFonts.DefaultFont.FontFamily,s,st,GraphicsUnit.Point);}
        private static void LoadFont(){if(creature!=null)return;try{byte[] b=ResBytes("creature.ttf");if(b==null)return;privateFonts=new PrivateFontCollection();IntPtr p=Marshal.AllocCoTaskMem(b.Length);try{Marshal.Copy(b,0,p,b.Length);privateFonts.AddMemoryFont(p,b.Length);creature=privateFonts.Families[0];}finally{Marshal.FreeCoTaskMem(p);}}catch{}}
        internal static byte[] ResBytes(string name){try{Assembly a=Assembly.GetExecutingAssembly();foreach(string n in a.GetManifestResourceNames())if(n.EndsWith("."+name,StringComparison.OrdinalIgnoreCase)||n.EndsWith(name,StringComparison.OrdinalIgnoreCase))using(Stream s=a.GetManifestResourceStream(n))using(var m=new MemoryStream()){s.CopyTo(m);return m.ToArray();}}catch{}return null;}
        internal static Image ResImage(string name){byte[] b=ResBytes(name);if(b==null)return null;try{return Image.FromStream(new MemoryStream(b));}catch{return null;}}
        internal static GraphicsPath Round(Rectangle r,int radius){var p=new GraphicsPath();int d=radius*2;p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;}
        internal static void FillRound(Graphics g,Rectangle r,int radius,Color fill,Color border){using(var p=Round(r,radius))using(var b=new SolidBrush(fill)){g.FillPath(b,p);if(border.A>0)using(var pen=new Pen(border,1))g.DrawPath(pen,p);}}
        internal static string Bytes(long bytes){if(bytes<=0)return "unknown";string[] u={"B","KiB","MiB","GiB"};double v=bytes;int i=0;while(v>=1024&&i<3){v/=1024;i++;}return v.ToString(i==0?"0":"0.0")+" "+u[i];}
    }

    internal class BP:Panel{public BP(){DoubleBuffered=true;SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.ResizeRedraw,true);BackColor=Color.Transparent;}}
    internal class Thumb:Control
    {
        internal Image Image;internal bool Active;
        internal Thumb(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);BackColor=Color.Transparent;Cursor=Cursors.Hand;}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.InterpolationMode=InterpolationMode.HighQualityBicubic;var r=ClientRectangle;r.Width--;r.Height--;using(var path=T.Round(r,8)){using(var fill=new SolidBrush(T.Carbon))g.FillPath(fill,path);if(Image!=null){var old=g.Clip;g.SetClip(path);double scale=Math.Max((double)r.Width/Image.Width,(double)r.Height/Image.Height);int w=(int)(Image.Width*scale),h=(int)(Image.Height*scale);g.DrawImage(Image,r.X+(r.Width-w)/2,r.Y+(r.Height-h)/2,w,h);if(!Active)using(var dim=new SolidBrush(Color.FromArgb(38,Color.Black)))g.FillRectangle(dim,r);g.Clip=old;}using(var pen=new Pen(Active?T.Gold:T.A(95,T.Violet),Active?1.8f:1f))g.DrawPath(pen,path);}
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Invalidate();}
    }
    internal class FB:Button
    {
        internal bool Primary;internal Color Accent=T.Gold;internal Color TextColor=T.Text;internal FB(){FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;ForeColor=T.Text;Font=T.Body(9.25f,FontStyle.Bold);BackColor=T.Raised;Height=38;Cursor=Cursors.Hand;SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);AccessibleRole=AccessibleRole.PushButton;}
        protected override void OnPaint(PaintEventArgs e){e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;Rectangle r=ClientRectangle;r.Width--;r.Height--;bool hover=Enabled&&r.Contains(PointToClient(MousePosition));Color fill=!Enabled?T.Carbon:Primary?(hover?Color.FromArgb(188,101,248):T.Flux):hover?T.Scar:T.Raised;using(var p=T.Round(r,9))using(var b=new SolidBrush(fill)){e.Graphics.FillPath(b,p);using(var pen=new Pen(Primary?T.Hi:Accent,Primary?1.4f:.8f))e.Graphics.DrawPath(pen,p);}TextRenderer.DrawText(e.Graphics,Text,Font,r,Enabled?(Primary?Color.White:TextColor):T.Dim,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);if(Focused)using(var pen=new Pen(T.Cyan,1)){pen.DashStyle=DashStyle.Dot;e.Graphics.DrawRectangle(pen,4,4,Width-9,Height-9);}}
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Invalidate();}
    }
    internal class SignalRail:Control
    {
        private static readonly string[] Labels={"FREE","LOCAL PROCESSING","NO ACCOUNT","VERIFIED PAYLOAD"};
        private static readonly Color[] Accents={T.Gold,T.Cyan,T.Cyan,T.Flux};
        private static readonly int[] Widths={82,152,120,138};
        internal SignalRail(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);BackColor=Color.Transparent;Font=T.Body(7.45f,FontStyle.Bold);Size=new Size(492,34);}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;var outer=ClientRectangle;outer.Width--;outer.Height--;using(var shell=T.Round(outer,17))using(var fill=new SolidBrush(Color.FromArgb(17,19,30))){g.FillPath(fill,shell);using(var border=new Pen(T.A(165,T.Violet),1.15f))g.DrawPath(border,shell);using(var sheen=new Pen(Color.FromArgb(20,T.Cyan),1f))g.DrawLine(sheen,18,2,Width-20,2);g.SetClip(shell);}
            int x=0;using(var sep=new Pen(Color.FromArgb(34,T.Text),1f))for(int i=0;i<4;i++){if(i>0)g.DrawLine(sep,x+1,8,x+1,Height-9);DrawSignal(g,x,i);x+=Widths[i];}
            g.ResetClip();
        }
        private void DrawSignal(Graphics g,int x,int index)
        {
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix;
            var textSize=TextRenderer.MeasureText(g,Labels[index],Font,new Size(int.MaxValue,int.MaxValue),flags);
            int groupWidth=14+7+textSize.Width,start=x+Math.Max(0,(Widths[index]-groupWidth)/2),cx=start+7,cy=Height/2;Color a=Accents[index];using(var pen=new Pen(a,1.35f))using(var brush=new SolidBrush(a))
            {
                if(index==0){g.DrawEllipse(pen,cx-5,cy-5,10,10);g.FillEllipse(brush,cx-2,cy-2,4,4);}
                else if(index==1){for(int yy=0;yy<2;yy++)for(int xx=0;xx<2;xx++)g.FillRectangle(brush,cx-5+xx*6,cy-5+yy*6,4,4);}
                else if(index==2){g.DrawEllipse(pen,cx-3,cy-6,6,6);g.DrawArc(pen,cx-6,cy-1,12,9,180,180);}
                else{pen.Width=1.8f;pen.StartCap=LineCap.Round;pen.EndCap=LineCap.Round;g.DrawLines(pen,new[]{new Point(cx-5,cy),new Point(cx-1,cy+4),new Point(cx+6,cy-5)});}
            }
            TextRenderer.DrawText(g,Labels[index],Font,new Rectangle(start+21,0,Math.Max(textSize.Width+2,Widths[index]-21),Height),T.Text,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        }
    }
    internal class RL:Control
    {
        private class Run{internal string Text;internal Font Font;internal Color Color;}
        private readonly List<Run> runs=new List<Run>();
        internal RL(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);BackColor=Color.Transparent;}
        internal RL Add(string text,Font font,Color color){runs.Add(new Run{Text=text,Font=font,Color=color});return this;}
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;int x=0,maxH=0;var sizes=new List<Size>();const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix;
            foreach(var r in runs){var z=TextRenderer.MeasureText(e.Graphics,r.Text,r.Font,new Size(int.MaxValue,int.MaxValue),flags);sizes.Add(z);if(z.Height>maxH)maxH=z.Height;}
            for(int i=0;i<runs.Count;i++){var r=runs[i];int y=Math.Max(0,(Height-maxH)/2)+(maxH-sizes[i].Height)/2;TextRenderer.DrawText(e.Graphics,r.Text,r.Font,new Rectangle(x,y,Math.Max(sizes[i].Width+2,Width-x),sizes[i].Height+3),r.Color,flags);x+=sizes[i].Width+2;}
        }
    }
    internal class InfoCard:Control
    {
        private readonly string title,body;private readonly Color accent;
        internal InfoCard(string title,string body,Color accent){this.title=title;this.body=body;this.accent=accent;SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);BackColor=Color.Transparent;}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;var r=ClientRectangle;r.Width--;r.Height--;using(var path=T.Round(r,10))using(var fill=new SolidBrush(T.Carbon)){g.FillPath(fill,path);using(var border=new Pen(T.A(72,accent),1))g.DrawPath(border,path);}using(var bar=new SolidBrush(accent))g.FillRectangle(bar,10,10,3,14);
            using(var tf=T.Body(7.8f,FontStyle.Bold))TextRenderer.DrawText(g,title,tf,new Rectangle(20,7,Width-30,18),accent,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            using(var bf=T.Body(7.8f,FontStyle.Regular))TextRenderer.DrawText(g,body,bf,new Rectangle(12,27,Width-22,Height-32),T.Muted,TextFormatFlags.Left|TextFormatFlags.Top|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        }
    }
    internal class CancelDialog:Form
    {
        [DllImport("user32.dll")]private static extern bool ReleaseCapture();[DllImport("user32.dll")]private static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);
        internal CancelDialog(string installRoot)
        {
            Text="Cancel FLUXFORM setup";ClientSize=new Size(620,342);StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.None;BackColor=T.Void;ForeColor=T.Text;Font=T.Body(9,FontStyle.Regular);AutoScaleMode=AutoScaleMode.Dpi;DoubleBuffered=true;KeyPreview=true;MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;
            var close=new FB{Text="×",Primary=false,TextColor=T.Muted,Font=T.Display(14,FontStyle.Bold)};close.SetBounds(Width-52,11,34,32);close.Click+=delegate{DialogResult=DialogResult.Cancel;};
            Controls.Add(close);
            Controls.Add(Line("STOP ACQUISITION?",24,66,560,34,16,FontStyle.Bold,T.Text,true));
            Controls.Add(Line("Choose whether to keep verified partial downloads for a later resume, or permanently delete the entire selected installation folder, including user data it may contain.",26,108,552,54,9.2f,FontStyle.Regular,T.Muted,false));
            var target=new InfoCard("INSTALLATION TARGET",installRoot,T.Cyan);target.SetBounds(24,168,572,62);Controls.Add(target);
            var keep=new FB{Text="Keep files and stop",Primary=true};keep.SetBounds(24,248,180,40);keep.Click+=delegate{DialogResult=DialogResult.Yes;};
            var remove=new FB{Text="Delete all and stop",Accent=T.Danger,TextColor=T.Danger};remove.SetBounds(218,248,180,40);remove.Click+=delegate{DialogResult=DialogResult.No;};
            var cont=new FB{Text="Continue install"};cont.SetBounds(412,248,184,40);cont.Click+=delegate{DialogResult=DialogResult.Cancel;};
            Controls.Add(keep);Controls.Add(remove);Controls.Add(cont);
            Controls.Add(Line("Either stop choice exits setup after acquisition reaches a safe boundary.",24,302,570,20,8.1f,FontStyle.Regular,T.Dim,false));
            AcceptButton=keep;CancelButton=cont;
        }
        private static Label Line(string text,int x,int y,int w,int h,float size,FontStyle style,Color color,bool display){return new Label{Text=text,Left=x,Top=y,Width=w,Height=h,ForeColor=color,BackColor=Color.Transparent,Font=display?T.Display(size,style):T.Body(size,style),AutoEllipsis=true};}
        protected override void OnPaint(PaintEventArgs e){var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;using(var br=new LinearGradientBrush(ClientRectangle,T.Void,T.Obsidian,90f))g.FillRectangle(br,ClientRectangle);using(var xpen=new Pen(T.A(75,T.Flux),1.8f)){g.DrawLine(xpen,18,18,32,32);g.DrawLine(xpen,32,18,18,32);}TextRenderer.DrawText(g,"FLUXFORM   /   SETUP",T.Body(8,FontStyle.Bold),new Rectangle(42,15,260,24),T.Dim,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);TextRenderer.DrawText(g,"ACQUISITION CONTROL",T.Body(7.6f,FontStyle.Bold),new Rectangle(Width-238,17,176,20),T.Gold,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);using(var line=new Pen(T.A(110,T.Gold),1))g.DrawLine(line,24,52,Width-24,52);var footer=new Rectangle(0,Height-56,Width,56);using(var fb=new SolidBrush(T.A(226,T.Void)))g.FillRectangle(fb,footer);using(var sep=new Pen(T.A(72,T.Gold),1))g.DrawLine(sep,24,Height-56,Width-24,Height-56);using(var edge=new Pen(T.A(90,T.Violet),1f))g.DrawRectangle(edge,0,0,Width-1,Height-1);}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Y<52){ReleaseCapture();SendMessage(Handle,0xA1,new IntPtr(2),IntPtr.Zero);}}
    }

    internal sealed class ComponentOption:CheckBox
    {
        private bool hovered;
        internal ComponentOption()
        {
            AutoSize=false;
            FlatStyle=FlatStyle.Flat;
            Cursor=Cursors.Hand;
            Font=T.Body(10,FontStyle.Bold);
            AccessibleRole=AccessibleRole.CheckButton;
            SetStyle(ControlStyles.UserPaint|ControlStyles.ResizeRedraw|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.SupportsTransparentBackColor,true);
            BackColor=Color.Transparent;
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hovered=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hovered=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float scale=Width/280f;
            int pad=(int)(14*scale), track=(int)(40*scale), h=(int)(20*scale);
            int x=Width-pad-track, y=pad;
            var bounds=new Rectangle(1,1,Width-3,Height-3);
            Color edge=Focused?T.Cyan:hovered?T.Hi:Checked?T.Violet:T.Scar;
            T.FillRound(g,bounds,12,hovered?T.Raised:Checked?T.Carbon:T.Obsidian,edge);
            T.FillRound(g,new Rectangle(x,y,track,h),h/2,Checked?T.Violet:T.Void,Checked?T.Hi:T.Dim);
            int inset=(int)(3*scale), dot=h-2*inset;
            using(var brush=new SolidBrush(Checked?Color.White:T.Dim))
                g.FillEllipse(brush,Checked?x+track-dot-inset:x+inset,y+inset,dot,dot);
            const TextFormatFlags flags=TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g,Text,Font,new Rectangle(pad,y-2,x-2*pad,h+4),T.Text,flags|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter);
            int top=y+h+(int)(8*scale);
            using(var body=T.Body(9,FontStyle.Regular))
                TextRenderer.DrawText(g,AccessibleDescription,body,new Rectangle(pad,top,Width-2*pad,Height-top-4),T.Muted,flags|TextFormatFlags.WordBreak);
        }
    }
    internal class FT:CheckBox
    {
        internal FT(){AutoSize=false;Height=30;ForeColor=T.Text;Font=T.Body(9,FontStyle.Regular);FlatStyle=FlatStyle.Flat;SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);AccessibleRole=AccessibleRole.CheckButton;}
        protected override void OnPaint(PaintEventArgs e){e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;e.Graphics.Clear(T.Obsidian);var box=new Rectangle(2,5,42,20);using(var p=T.Round(box,10))using(var b=new SolidBrush(Checked?T.Violet:T.Carbon)){e.Graphics.FillPath(b,p);using(var pen=new Pen(Checked?T.Hi:T.Dim,1))e.Graphics.DrawPath(pen,p);}using(var b=new SolidBrush(Enabled?(Checked?Color.White:T.Muted):T.Dim))e.Graphics.FillEllipse(b,Checked?26:6,8,14,14);TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle(54,0,Width-54,Height),Enabled?T.Text:T.Dim,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak);if(Focused)using(var pen=new Pen(T.Cyan,1)){pen.DashStyle=DashStyle.Dot;e.Graphics.DrawRectangle(pen,0,0,Width-2,Height-2);}}
    }
    internal class FP:Control{internal double Fraction;internal FP(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.ResizeRedraw,true);Height=12;}protected override void OnPaint(PaintEventArgs e){e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;var r=ClientRectangle;r.Inflate(0,2);r.Width--;r.Height--;T.FillRound(e.Graphics,r,7,T.Carbon,T.Scar);int w=(int)((r.Width-4)*Math.Max(0,Math.Min(1,Fraction)));if(w>3){var f=new Rectangle(r.X+2,r.Y+2,w,r.Height-4);using(var br=new LinearGradientBrush(f,T.Violet,T.Cyan,0f))using(var p=T.Round(f,6))e.Graphics.FillPath(br,p);}}}
    internal class Art:Control
    {
        internal Image Image;internal bool Cover=true;internal int Radius=14;internal int Shade;internal Art(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint|ControlStyles.ResizeRedraw,true);}
        protected override void OnPaint(PaintEventArgs e){e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;var r=ClientRectangle;r.Width--;r.Height--;using(var p=T.Round(r,Radius)){using(var b=new SolidBrush(T.Carbon))e.Graphics.FillPath(b,p);if(Image!=null){var old=e.Graphics.Clip;e.Graphics.SetClip(p);double scale=Cover?Math.Max((double)r.Width/Image.Width,(double)r.Height/Image.Height):Math.Min((double)r.Width/Image.Width,(double)r.Height/Image.Height);int w=(int)(Image.Width*scale),h=(int)(Image.Height*scale);e.Graphics.DrawImage(Image,r.X+(r.Width-w)/2,r.Y+(r.Height-h)/2,w,h);if(Shade>0)using(var shade=new SolidBrush(Color.FromArgb(Math.Min(220,Shade),5,4,10)))e.Graphics.FillRectangle(shade,r);e.Graphics.Clip=old;}using(var pen=new Pen(T.A(120,T.Flux),1.2f))e.Graphics.DrawPath(pen,p);}}
    }

    internal sealed class InitiatrixForm:Form
    {
        private readonly FluxformBootstrapperApplication ba;private readonly Dictionary<string,BP> pages=new Dictionary<string,BP>(StringComparer.OrdinalIgnoreCase);
        private readonly FB backB=new FB(),nextB=new FB(),cancelB=new FB(),closeB=new FB();private readonly Label hint=new Label(),shareCountdown=new Label(),configSummary=new Label(),manifestState=new Label(),phaseTitle=new Label(),phaseDetail=new Label(),byteLabel=new Label(),tipLabel=new Label();
        private readonly TextBox folderBox=new TextBox(),logBox=new TextBox();private readonly ComponentOption voiceT=new ComponentOption(),renderT=new ComponentOption(),vcamT=new ComponentOption();private readonly FT downloadT=new FT(),shareT=new FT(),backgroundT=new FT(),logonT=new FT();private readonly FP bar=new FP();
        private readonly Timer countdownTimer=new Timer(),progressTimer=new Timer(),tipTimer=new Timer(),ambientTimer=new Timer(),featureFadeTimer=new Timer();
        private readonly Art heroArt=new Art(),featureArt=new Art(),anatomyArt=new Art();private readonly Label featureTitle=new Label(),featureBody=new Label(),featureCounter=new Label(),featureCapture=new Label();private readonly List<Thumb> featureThumbs=new List<Thumb>();private readonly List<Label> readinessRows=new List<Label>();
        private readonly Image imgBrand=T.ResImage("brand.png"),imgHero=T.ResImage("hero.jpg"),imgGenesis=T.ResImage("genesis.jpg");private readonly Image[] shots={T.ResImage("studio.jpg"),T.ResImage("identities.jpg"),T.ResImage("refinement.jpg"),T.ResImage("makeup.jpg"),T.ResImage("lighting.jpg"),T.ResImage("voice.jpg"),T.ResImage("output.jpg"),T.ResImage("render.jpg")};
        private readonly string[] names={"LIVE STUDIO","IDENTITIES","REFINEMENT","MAKEUP","LIGHTING","VOICE STUDIO","CLEAN OUTPUT","RENDER STUDIO"};
        private readonly string[] bodies={"Pin the adjustments you use most. Switch between saved looks with cues while keeping the editor off your stream.","Start with a bundled portrait or an image you have permission to use. Save each look with its own settings.","Explore facial regions with the camera off. Use the anatomy preview to see where each adjustment applies.","Adjust skin, eyes and lips. Save a preset to reuse the same makeup across looks.","Choose a lighting preset, adjust its strength and compare the result with the original frame.","Route your microphone through a local voice model. Test the result before sending audio to another app.","Capture the clean window in OBS. Check the output policy before going live. Ctrl+M blacks video and silences program voice.","Import a local video, choose a workflow and queue exports. Review progress and compare results from the same workspace."};
        private readonly string[] tips={"FLUXFORM stores identities as local JSON documents. Voice files are referenced, not copied into every identity.","Visual models and restoration components are separate. Check their availability before starting a transformation.","Sharing is optional and disabled unless explicitly enabled. User-controlled data is never included in release torrents.","Clean output is intended for OBS/virtual-camera workflows. Validate camera routing inside FLUXFORM after first launch.","Interrupted payload downloads can resume. Cancel safely; verified cache is preserved when installation is incomplete."};
        private string current="contact";private int featureIndex,tipIndex,countdownTicks,finalStatus;private bool installed,applying,cancelRequested,blocker,auditMode,manifestExact;private LaunchAction action=LaunchAction.Install;private string cancelFilePath;private string operationId="";
        private long coreC=2620648869,coreU=4732095653,voiceC=3969116832,voiceU=6290122405,vcamC=340000,vcamU=1100000;

        internal InitiatrixForm(FluxformBootstrapperApplication app)
        {
            ba=app;Text="FLUXFORM Setup";Width=1040;Height=660;StartPosition=FormStartPosition.CenterScreen;FormBorderStyle=FormBorderStyle.None;BackColor=T.Void;Font=T.Body(9,FontStyle.Regular);AutoScaleMode=AutoScaleMode.Dpi;DoubleBuffered=true;KeyPreview=true;MinimizeBox=true;MaximizeBox=false;ShowIcon=true;cancelFilePath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"FLUXFORM","install-cancel.request");try{byte[] iconBytes=T.ResBytes("installer-icon.ico");if(iconBytes!=null)using(var iconStream=new MemoryStream(iconBytes))Icon=new Icon(iconStream);}catch{}
            if(ba.Command.Display!=Display.Full){Opacity=0;ShowInTaskbar=false;}auditMode=!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLUXFORM_INITIATRIX_AUDIT"));if(auditMode){Opacity=1;ShowInTaskbar=true;}ProcessCommandLineOverrides();
            closeB.Text="×";closeB.Primary=false;closeB.Font=T.Display(16,FontStyle.Bold);closeB.Click+=delegate{Close();};backB.Text="Back";nextB.Text="Continue";nextB.Primary=true;cancelB.Text="Cancel";hint.ForeColor=T.Dim;hint.Font=T.Body(8,FontStyle.Regular);
            Controls.Add(closeB);Controls.Add(backB);Controls.Add(nextB);Controls.Add(cancelB);Controls.Add(hint);
            BuildPages();Wire();countdownTimer.Interval=100;countdownTimer.Tick+=delegate{CountdownTick();};progressTimer.Interval=250;progressTimer.Tick+=delegate{PollProgress();};tipTimer.Interval=8000;tipTimer.Tick+=delegate{Tip();};featureFadeTimer.Interval=18;featureFadeTimer.Tick+=delegate{featureArt.Shade=Math.Max(0,featureArt.Shade-24);featureArt.Invalidate();if(featureArt.Shade==0)featureFadeTimer.Stop();};ambientTimer.Interval=120;ambientTimer.Tick+=delegate{Invalidate(false);};
            ShowPage("contact");LayoutShell();if(!auditMode)ProbeManifest();if(MotionEnabled())ambientTimer.Start();
        }

        private void ProcessCommandLineOverrides()
        {
            try
            {
                string[] args=ba.Command.GetCommandLineArgs();if(args==null)return;
                var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"InstallFolder","InstallVoice","InstallRender","InstallVcam","TorrentTransport","TorrentSharing","TorrentContinueAfterExit","TorrentStartAtLogon","TorrentUploadLimitKbps","InstallCancelFile","InstallOperationId"};
                foreach(string arg in args)
                {
                    int at=arg==null?-1:arg.IndexOf('=');if(at<=0)continue;string name=arg.Substring(0,at);if(!allowed.Contains(name))continue;string value=arg.Substring(at+1);ba.Engine.StringVariables[name]=value;ba.Engine.Log(LogLevel.Verbose,"INITIATRIX command-line variable override: "+name);
                }
            }
            catch(Exception error){try{ba.Engine.Log(LogLevel.Error,"INITIATRIX command-line override parsing failed: "+error.Message);}catch{}}
        }
        [DllImport("user32.dll")]private static extern bool ReleaseCapture();[DllImport("user32.dll")]private static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);[DllImport("user32.dll")]private static extern bool SystemParametersInfo(int action,int param,ref bool value,int winini);
        private static bool MotionEnabled(){if(Environment.GetEnvironmentVariable("FLUXFORM_INITIATRIX_NOANIM")=="1")return false;bool value=true;try{SystemParametersInfo(0x1042,0,ref value,0);}catch{}return value;}
        private static Label L(string text,int x,int y,int w,int h,float size,FontStyle style,Color color){return new Label{Text=text,Left=x,Top=y,Width=w,Height=h,ForeColor=color,BackColor=Color.Transparent,Font=(size>=15?T.Display(size,style):T.Body(size,style)),AutoEllipsis=true};}
        private static Label LE(string text,int x,int y,int w,int h,float size,FontStyle style,Color color){var l=L(text,x,y,w,h,size,style,color);l.Font=T.Editorial(size,style);return l;}
        private FB B(string text,int x,int y,int w,EventHandler click,bool primary){var b=new FB{Text=text,Left=x,Top=y,Width=w,Primary=primary};b.Click+=click;return b;}
        private BP P(string key){var p=new BP();p.Visible=false;pages[key]=p;Controls.Add(p);return p;}
        private void BuildPages(){Contact();Features();Anatomy();Config();Readiness();Sharing();AssemblyPage();Completion();Maintenance();ErrorPage();}
        private void Contact()
        {
            var p=P("contact");heroArt.Image=imgHero;heroArt.SetBounds(612,30,330,462);p.Controls.Add(heroArt);var logo=new Art{Image=imgBrand,Cover=false};logo.SetBounds(48,38,112,112);p.Controls.Add(logo);
            p.Controls.Add(L("FLUXFORM",48,158,500,54,30,FontStyle.Bold,T.Text));p.Controls.Add(L("REAL-TIME IDENTITY STUDIO",50,214,430,24,10,FontStyle.Bold,T.Gold));var promise=new RL();promise.Add("Reality",T.Display(19,FontStyle.Bold),T.Hi).Add(" is ",T.Editorial(16.5f,FontStyle.Italic),T.Gold).Add("editable.",T.Display(19,FontStyle.Bold),T.Flux);promise.SetBounds(48,250,500,38);p.Controls.Add(promise);var triad=new RL();triad.Add("Your face.",T.Body(11,FontStyle.Bold),T.Text).Add("  Your voice.",T.Editorial(11,FontStyle.Italic),T.Cyan).Add("  Your form.",T.Body(11,FontStyle.Bold),T.Gold);triad.SetBounds(50,284,490,25);p.Controls.Add(triad);
            p.Controls.Add(L("Build a look, tune your voice and send a clean feed to OBS. Processing stays on your PC. This checkpoint-free setup requires separate visual models and restoration components. Choose Render Studio for local video exports.",50,315,520,68,9.3f,FontStyle.Regular,T.Muted));
            var signals=new SignalRail();signals.SetBounds(50,390,492,34);p.Controls.Add(signals);
            p.Controls.Add(B("Begin guided setup",119,444,190,delegate{ShowPage("features");},true));p.Controls.Add(B("Express setup",323,444,150,delegate{ShowPage("config");},false));
        }
        private void Features()
        {
            var p=P("features");p.Controls.Add(L("EXPLORE THE STUDIO",42,24,520,32,18,FontStyle.Bold,T.Text));p.Controls.Add(LE("Select a preview below to explore live video, voice and offline rendering.",44,58,790,38,9.2f,FontStyle.Regular,T.Muted));
            featureArt.SetBounds(44,108,560,315);featureArt.Image=shots[0];p.Controls.Add(featureArt);featureTitle.SetBounds(676,118,270,34);featureTitle.ForeColor=T.Hi;featureTitle.Font=T.Display(13,FontStyle.Bold);p.Controls.Add(featureTitle);featureBody.SetBounds(676,158,270,104);featureBody.ForeColor=T.Muted;featureBody.Font=T.Body(9.2f,FontStyle.Regular);p.Controls.Add(featureBody);featureCapture.SetBounds(676,272,270,58);featureCapture.ForeColor=T.Cyan;featureCapture.Font=T.Editorial(8.25f,FontStyle.Italic);featureCapture.Text="";p.Controls.Add(featureCapture);for(int i=0;i<shots.Length;i++){int captured=i;var thumb=new Thumb{Image=shots[i],AccessibleName=names[i]};thumb.SetBounds(44+i*71,430,63,40);thumb.Click+=delegate{SelectFeature(captured);};featureThumbs.Add(thumb);p.Controls.Add(thumb);}
            p.Controls.Add(B("‹",676,360,56,delegate{Feature(-1);},false));featureCounter.SetBounds(744,360,140,38);featureCounter.ForeColor=T.Dim;featureCounter.Font=T.Body(8.5f,FontStyle.Bold);featureCounter.TextAlign=ContentAlignment.MiddleCenter;p.Controls.Add(featureCounter);p.Controls.Add(B("›",896,360,56,delegate{Feature(1);},false));Feature(0);
        }
        private void SelectFeature(int index){featureIndex=(index+shots.Length)%shots.Length;featureArt.Image=shots[featureIndex];featureArt.Shade=MotionEnabled()?150:0;featureArt.Invalidate();if(MotionEnabled()){featureFadeTimer.Stop();featureFadeTimer.Start();}featureTitle.Text=names[featureIndex];
            string[] notes={"Replay preview. Requires visual models and a compatible restoration provider.","Included with the core app.","Available offline with the camera off.","Visual processing requires model setup.","Visual processing requires model setup.","Optional voice add-on. Voice models are separate.","OBS window capture works without the optional virtual camera.","Optional download from Python.org and PyPI. AI models are separate."};
            featureCapture.Text=notes[featureIndex];
            featureCapture.ForeColor=featureIndex==7?T.Amber:T.Cyan;
            featureBody.Text=bodies[featureIndex];featureCounter.Text=(featureIndex+1).ToString("00")+" / "+shots.Length.ToString("00");for(int i=0;i<featureThumbs.Count;i++){featureThumbs[i].Active=i==featureIndex;featureThumbs[i].Invalidate();}}
        private void Feature(int d){SelectFeature(featureIndex+d);}
        private void Anatomy()
        {
            var p=P("anatomy");p.Controls.Add(L("THE ANATOMY OF AN IDENTITY",42,24,600,32,18,FontStyle.Bold,T.Text));p.Controls.Add(LE("An identity is a layered local composition — not merely a face-swap preset.",44,58,720,26,9.2f,FontStyle.Regular,T.Muted));anatomyArt.Image=imgGenesis;anatomyArt.SetBounds(58,104,268,340);p.Controls.Add(anatomyArt);
            string[] rows={"FACE SOURCE REFERENCE|Authorized face material chosen or imported by the user.","FACIAL REFINEMENT|Saved adjustments to facial features and proportions.","COSMETICS + LIGHTING|Makeup, light and color settings for your look.","VOICE SETTINGS|Local model references; voice files are not embedded.","CLEAN OUTPUT + PREFERENCES|Output and workflow preferences for the session."};for(int i=0;i<rows.Length;i++){string[] q=rows[i].Split('|');var layerTitle=new RL();layerTitle.Add((i+1).ToString("00"),T.Mono(9.1f,FontStyle.Bold),T.Cyan).Add("  "+q[0],T.Body(9.4f,FontStyle.Bold),i==0?T.Hi:T.Text);layerTitle.SetBounds(370,112+i*58,470,26);p.Controls.Add(layerTitle);p.Controls.Add(L(q[1],398,138+i*58,455,26,8.3f,FontStyle.Regular,T.Muted));}
            p.Controls.Add(L("Identities are local JSON documents. Settings, faces, recordings and voice data are never part of public release payload sharing.",370,424,500,48,8.6f,FontStyle.Regular,T.Cyan));
        }
        private void Config()
        {
            var p=P("config");
            p.Controls.Add(L("CHOOSE COMPONENTS",54,18,860,32,18,FontStyle.Bold,T.Text));
            p.Controls.Add(L("FLUXFORM CORE",54,58,130,22,9,FontStyle.Bold,T.Cyan));
            p.Controls.Add(L("Required   /   Studio, identities and clean output. Visual models are separate.",186,58,678,22,9,FontStyle.Regular,T.Muted));
            p.Controls.Add(L("OPTIONAL COMPONENTS",54,94,400,20,8.5f,FontStyle.Bold,T.Gold));
            AddOption(p,vcamT,54,"Virtual camera","Use FLUXFORM in camera apps. Windows 11 registration needs admin access.");
            AddOption(p,voiceT,346,"Voice conversion","Transform your voice locally. Includes a large runtime download.");
            AddOption(p,renderT,638,"Render Studio","Edit video offline. 53 MiB from Python.org and PyPI. AI models are separate.");
            p.Controls.Add(L("INSTALL LOCATION",54,228,180,20,8.5f,FontStyle.Bold,T.Gold));
            folderBox.SetBounds(54,257,736,32);folderBox.BackColor=T.Carbon;folderBox.ForeColor=T.Text;folderBox.BorderStyle=BorderStyle.FixedSingle;p.Controls.Add(folderBox);
            p.Controls.Add(B("Browse...",804,250,114,delegate{using(var d=new FolderBrowserDialog{SelectedPath=folderBox.Text,Description="Choose the FLUXFORM installation folder"})if(d.ShowDialog(this)==DialogResult.OK)folderBox.Text=d.SelectedPath;},false));
            configSummary.SetBounds(54,306,864,58);configSummary.ForeColor=T.Text;configSummary.Font=T.Body(9.4f,FontStyle.Regular);p.Controls.Add(configSummary);
            manifestState.SetBounds(54,368,864,28);manifestState.ForeColor=T.Dim;manifestState.Font=T.Body(8.5f,FontStyle.Regular);p.Controls.Add(manifestState);
            string[] assurances={"SHA-256 VERIFIED|Setup verifies each part and the assembled archive before extraction.","RESUMABLE DELIVERY|Verified parts are saved so interrupted downloads can resume.","STATE PRESERVED|Upgrades keep your identities, settings, faces, recordings and profiles."};
            for(int i=0;i<assurances.Length;i++){string[] q=assurances[i].Split('|');var card=new InfoCard(q[0],q[1],i==0?T.Cyan:i==1?T.Gold:T.Flux);card.SetBounds(54+i*292,408,280,68);p.Controls.Add(card);}
            folderBox.TextChanged+=delegate{UpdateConfig();};UpdateConfig();
        }
        private void AddOption(Control page,ComponentOption option,int x,string title,string detail)
        {
            option.SetBounds(x,118,280,96);
            option.Text=title;
            option.AccessibleDescription=detail;
            option.Checked=true;
            page.Controls.Add(option);
            option.CheckedChanged+=delegate{UpdateConfig();};
        }
        private void Readiness(){var p=P("readiness");p.Controls.Add(L("SYSTEM READINESS",42,24,520,32,18,FontStyle.Bold,T.Text));p.Controls.Add(L("A truthful preflight. Recommendations are not performance promises; camera compatibility is validated by FLUXFORM at first launch.",44,58,820,34,9.2f,FontStyle.Regular,T.Muted));for(int i=0;i<6;i++){var row=new Label{Left=58,Top=112+i*53,Width=820,Height=44,ForeColor=T.Text,Font=T.Mono(8.35f,FontStyle.Regular),BackColor=T.Carbon,Padding=new Padding(12,8,8,4)};readinessRows.Add(row);p.Controls.Add(row);}RefreshReadiness();}
        private void Sharing()
        {
            var p=P("sharing");p.Controls.Add(L("HELP DISTRIBUTE FLUXFORM",42,24,560,32,18,FontStyle.Bold,T.Text));p.Controls.Add(L("Peer transfers can use upload bandwidth and reveal your IP address. Only public release files are eligible. Sharing retains several GiB of cached files. Confirm your choices in Settings > Sharing for your Windows account before sharing after setup.",48,68,820,86,9.2f,FontStyle.Regular,T.Muted));
            downloadT.Text="Use peer-assisted downloads during setup (peers can see your IP address)";
            downloadT.SetBounds(64,150,810,28);
            downloadT.Checked=false;
            p.Controls.Add(downloadT);
            shareT.Text="Help distribute FLUXFORM release packages";shareT.Font=T.Body(9.2f,FontStyle.Bold);shareT.SetBounds(64,180,560,32);shareT.Checked=false;p.Controls.Add(shareT);backgroundT.Text="Continue sharing after FLUXFORM exits";backgroundT.SetBounds(92,222,530,30);p.Controls.Add(backgroundT);logonT.Text="Start the sharing helper when I sign in to Windows";logonT.SetBounds(92,258,530,30);p.Controls.Add(logonT);shareT.CheckedChanged+=delegate{ShareState();};shareCountdown.SetBounds(64,310,760,30);shareCountdown.ForeColor=T.Amber;shareCountdown.Font=T.Body(9,FontStyle.Bold);p.Controls.Add(shareCountdown);
            string[] facts={"DEFAULT OFF|Nothing is shared unless you explicitly enable distribution.","PUBLIC PARTS ONLY|Only flat public release payload parts can enter a torrent.","IP VISIBILITY|Peers can see your IP address while you participate."};for(int i=0;i<facts.Length;i++){string[] q=facts[i].Split('|');var card=new InfoCard(q[0],q[1],i==0?T.Gold:i==1?T.Cyan:T.Flux);card.SetBounds(64+i*256,354,238,82);p.Controls.Add(card);}ShareState();
        }
        private void AssemblyPage()
        {
            var p=P("assembly");p.Controls.Add(L("THE ASSEMBLY",42,24,500,32,18,FontStyle.Bold,T.Text));phaseTitle.SetBounds(48,78,740,32);phaseTitle.ForeColor=T.Text;phaseTitle.Font=T.Display(13,FontStyle.Bold);phaseTitle.Text="Preparing verified acquisition";p.Controls.Add(phaseTitle);phaseDetail.SetBounds(48,114,740,42);phaseDetail.ForeColor=T.Muted;phaseDetail.Font=T.Body(9.2f,FontStyle.Regular);phaseDetail.Text="Waiting for the acquisition engine…";p.Controls.Add(phaseDetail);bar.SetBounds(48,170,790,16);p.Controls.Add(bar);byteLabel.SetBounds(48,194,790,24);byteLabel.ForeColor=T.Cyan;byteLabel.Font=T.Mono(8.55f,FontStyle.Bold);p.Controls.Add(byteLabel);tipLabel.SetBounds(48,240,790,72);tipLabel.ForeColor=T.Hi;tipLabel.Font=T.Body(9.3f,FontStyle.Regular);p.Controls.Add(tipLabel);logBox.SetBounds(48,326,790,106);logBox.Multiline=true;logBox.ReadOnly=true;logBox.ScrollBars=ScrollBars.None;logBox.BackColor=T.Obsidian;logBox.ForeColor=T.Muted;logBox.BorderStyle=BorderStyle.FixedSingle;logBox.Font=T.Mono(8f,FontStyle.Regular);logBox.Text="Technical details will appear here.";p.Controls.Add(logBox);p.Controls.Add(L("Cancel is cooperative: acquisition stops at a safe boundary and verified partial downloads may remain available for resume.",48,440,790,34,8.2f,FontStyle.Regular,T.Dim));Tip();
        }
        private void Tip(){tipLabel.Text="WHILE FLUXFORM ASSEMBLES\n"+tips[tipIndex++%tips.Length];}
        private void Completion()
        {
            var p=P("completion");var logo=new Art{Image=imgBrand,Cover=false};logo.SetBounds(58,36,132,132);p.Controls.Add(logo);var ascension=new RL();ascension.Add("YOUR FORM",T.Display(25,FontStyle.Bold),T.Hi).Add(" awaits.",T.Editorial(21,FontStyle.Italic),T.Gold);ascension.SetBounds(214,54,560,48);p.Controls.Add(ascension);p.Controls.Add(LE("FLUXFORM is installed and ready for first contact.",216,108,520,26,10,FontStyle.Italic,T.Cyan));
            p.Controls.Add(L("FIRST TRANSFORMATION",58,186,320,18,8.4f,FontStyle.Bold,T.Gold));
p.Controls.Add(L("1. Launch FLUXFORM and let first-run validation inspect the runtime.",58,210,760,18,8.9f,FontStyle.Regular,T.Text));
p.Controls.Add(L("2. Choose a compatible camera; approve first-run setup to download verified visual models.",58,229,760,18,8.9f,FontStyle.Regular,T.Text));
var step3=new RL();step3.Add("3. Use only ",T.Body(8.5f,FontStyle.Regular),T.Text).Add("authorized face and voice material",T.Editorial(8.6f,FontStyle.Italic),T.Cyan).Add(". Explore ",T.Body(8.5f,FontStyle.Regular),T.Text).Add("GENESIS",T.Body(8.5f,FontStyle.Bold),T.Gold).Add(", refinement, clean output and — if installed — ",T.Body(8.5f,FontStyle.Regular),T.Text).Add("Voice Studio.",T.Body(8.5f,FontStyle.Bold),T.Flux);step3.SetBounds(58,248,770,20);p.Controls.Add(step3);
p.Controls.Add(L("RESPONSIBILITY",58,282,280,18,8.4f,FontStyle.Bold,T.Flux));
p.Controls.Add(LE("Use authorized faces and voices. Respect consent and privacy.",58,304,720,18,8.8f,FontStyle.Italic,T.Cyan));
p.Controls.Add(L("Avoid deceptive impersonation, disclose synthetic media where appropriate, and expect quality to vary with hardware, lighting, camera and configuration.",58,324,770,32,8.7f,FontStyle.Regular,T.Muted));
            p.Controls.Add(B("Launch FLUXFORM",58,356,190,delegate{LaunchApp();},true));p.Controls.Add(B("Install details",262,356,142,delegate{OpenPath(Path.Combine(folderBox.Text,"install.log"));},false));p.Controls.Add(B("Website",418,356,118,delegate{OpenPath("https://fluxform.live");},false));
        }
        private void Maintenance(){var p=P("maintenance");p.Controls.Add(L("FLUXFORM IS ALREADY INSTALLED",42,36,620,36,19,FontStyle.Bold,T.Text));p.Controls.Add(LE("Repair downloads and verifies the release payload again while preserving user-controlled state. Uninstall removes application and sharing helper state while preserving user-controlled data by default.",48,90,540,78,9.3f,FontStyle.Regular,T.Muted));var art=new Art{Image=imgHero};art.SetBounds(628,66,272,330);p.Controls.Add(art);p.Controls.Add(B("Launch FLUXFORM",64,204,188,delegate{LaunchApp();},true));p.Controls.Add(B("Repair",64,258,188,delegate{BeginAction(LaunchAction.Repair);},false));p.Controls.Add(B("Uninstall",64,312,188,delegate{BeginAction(LaunchAction.Uninstall);},false));string[] actionCopy={"LAUNCH|Return to the installed studio without changing state.","REPAIR|Acquire and verify the public payload again.","UNINSTALL|Remove application and sharing runtime while preserving user-controlled data."};Color[] actionAccents={T.Gold,T.Cyan,T.Flux};for(int i=0;i<actionCopy.Length;i++){string[] q=actionCopy[i].Split('|');p.Controls.Add(L(q[0],284,204+i*58,260,16,8.1f,FontStyle.Bold,actionAccents[i]));p.Controls.Add(L(q[1],284,222+i*58,300,32,8.2f,FontStyle.Regular,T.Muted));}}
        private void ErrorPage(){var p=P("error");p.Controls.Add(L("SETUP INTERRUPTED",42,46,560,38,20,FontStyle.Bold,T.Amber));var art=new Art{Image=imgHero};art.SetBounds(666,66,236,336);p.Controls.Add(art);var body=L("The acquisition engine did not report detailed failure text. Retry after checking connectivity, storage and the acquisition log.",52,104,560,110,9.5f,FontStyle.Regular,T.Muted);body.Name="errorBody";p.Controls.Add(body);p.Controls.Add(LE("RECOVERY BOUNDARY\nCancellation is cooperative. Verified partial downloads may remain available for resume; no unchecked payload is extracted.",52,218,560,72,8.4f,FontStyle.Regular,T.Cyan));p.Controls.Add(B("Retry",64,318,132,delegate{BeginAction(action);},true));p.Controls.Add(B("Open log",212,318,132,delegate{OpenSetupLog();},false));}
        private void LayoutShell(){closeB.SetBounds(Width-58,12,42,34);foreach(var pair in pages)pair.Value.SetBounds(34,58,Width-68,Height-170);backB.SetBounds(Width-392,Height-62,104,38);cancelB.SetBounds(Width-274,Height-62,104,38);nextB.SetBounds(Width-156,Height-62,122,38);hint.SetBounds(34,Height-57,Width-470,28);}
        protected override void OnLayout(LayoutEventArgs e){base.OnLayout(e);LayoutShell();}
        protected override void OnPaint(PaintEventArgs e){var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;using(var br=new LinearGradientBrush(ClientRectangle,T.Void,T.Obsidian,90f))g.FillRectangle(br,ClientRectangle);using(var pen=new Pen(T.A(38,T.Flux),1.2f))for(int i=0;i<5;i++){int y=Height-96-i*18;using(var path=new GraphicsPath()){path.AddBezier(-40,y,Width/4,y-50-i*7,(int)(Width*.64),y+42+i*5,Width+40,y-22);g.DrawPath(pen,path);}}using(var xpen=new Pen(T.A(75,T.Flux),1.8f)){g.DrawLine(xpen,20,19,34,33);g.DrawLine(xpen,34,19,20,33);}TextRenderer.DrawText(g,"FLUXFORM   /   SETUP",T.Body(8,FontStyle.Bold),new Rectangle(42,16,250,24),T.Dim,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);using(var line=new Pen(T.A(110,T.Gold),1))g.DrawLine(line,30,52,Width-30,52);var footer=new Rectangle(0,Height-82,Width,82);using(var fb=new SolidBrush(T.A(218,T.Void)))g.FillRectangle(fb,footer);using(var sep=new Pen(T.A(72,T.Gold),1))g.DrawLine(sep,30,Height-82,Width-30,Height-82);}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Y<52){ReleaseCapture();SendMessage(Handle,0xA1,new IntPtr(2),IntPtr.Zero);}}
        private void ShowPage(string key){foreach(var pair in pages)pair.Value.Visible=false;pages[key].Visible=true;current=key;pages[key].BringToFront();closeB.BringToFront();backB.BringToFront();nextB.BringToFront();cancelB.BringToFront();hint.BringToFront();backB.Visible=key=="features"||key=="anatomy"||key=="config"||key=="readiness"||key=="sharing";cancelB.Visible=true;cancelB.Text=key=="completion"?"Finish":"Cancel";nextB.Visible=key!="assembly"&&key!="maintenance"&&key!="completion"&&key!="error";nextB.Text=key=="sharing"?"Install FLUXFORM":"Continue";nextB.Enabled=key!="sharing";hint.Text=(key=="contact"||key=="features"||key=="anatomy")?"Guided introduction • every nonessential page is skippable":key=="sharing"?"Distribution is optional and default-off":"FLUXFORM verified acquisition";if(key=="config")UpdateConfig();if(key=="readiness")RefreshReadiness();if(key=="sharing")StartCountdown();}
        private void Back(){if(current=="features")ShowPage("contact");else if(current=="anatomy")ShowPage("features");else if(current=="config")ShowPage("anatomy");else if(current=="readiness")ShowPage("config");else if(current=="sharing")ShowPage("readiness");}
        private void Forward(){if(current=="contact")ShowPage("features");else if(current=="features")ShowPage("anatomy");else if(current=="anatomy")ShowPage("config");else if(current=="config"){if(ValidConfig())ShowPage("readiness");}else if(current=="readiness"){if(blocker)MessageBox.Show(this,"Resolve the marked blocker before installing.","FLUXFORM Setup",MessageBoxButtons.OK,MessageBoxIcon.Warning);else ShowPage("sharing");}else if(current=="sharing")AcceptAndInstall();}
        private bool ValidConfig(){if(string.IsNullOrWhiteSpace(folderBox.Text)){MessageBox.Show(this,"Choose an installation folder.","FLUXFORM Setup",MessageBoxButtons.OK,MessageBoxIcon.Warning);return false;}try{Path.GetFullPath(folderBox.Text);return true;}catch{MessageBox.Show(this,"The installation path is invalid.","FLUXFORM Setup",MessageBoxButtons.OK,MessageBoxIcon.Warning);return false;}}
        private void UpdateConfig(){long c=coreC+(renderT.Checked?55497761L:0)+(voiceT.Checked?voiceC:0)+(vcamT.Checked?vcamC:0),u=coreU+(renderT.Checked?220200960L:0)+(voiceT.Checked?voiceU:0)+(vcamT.Checked?vcamU:0);configSummary.Text="Download  "+T.Bytes(c)+"   •   installed payload  "+T.Bytes(u)+"\nPeak disk space during setup  "+T.Bytes(c+u+268435456)+"";manifestState.Text=manifestExact?"Download sizes confirmed by the release manifest.":"Estimated sizes. Setup updates these figures when it connects.";}
        private void RefreshReadiness(){bool x64=Environment.Is64BitOperatingSystem;long free=0;try{free=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folderBox.Text))).AvailableFreeSpace;}catch{}bool gpu=false;try{using(var s=new ManagementObjectSearcher("select Name from Win32_VideoController"))foreach(ManagementObject o in s.Get())if((""+o["Name"]).ToLowerInvariant().Contains("nvidia"))gpu=true;}catch{}long need=coreC+(renderT.Checked?314572800L:0)+coreU+(voiceT.Checked?voiceC+voiceU:0)+(vcamT.Checked?vcamC+vcamU:0)+268435456;blocker=!x64||free<need;string[] rows={(x64?"✓":"✕")+"  Windows x64 — "+(x64?"compatible":"64-bit Windows is required"),(free>=need?"✓":"✕")+"  Storage — "+T.Bytes(free)+" free; approximately "+T.Bytes(need)+" temporarily required",(gpu?"✓":"•")+"  Acceleration — "+(gpu?"NVIDIA display adapter detected":"no NVIDIA adapter detected; CPU fallback may be limited"),"•  Existing installation — "+(installed?"detected; user-controlled state is preserved during upgrade":"none detected"),(manifestExact?"✓":"•")+"  Release manifest — "+(manifestExact?"reachable; exact payload sizes loaded":"not yet reachable; exact verification still occurs in acquisition"),"•  Camera — validated by FLUXFORM first-run tooling rather than guessed by the installer"};for(int i=0;i<rows.Length&&i<readinessRows.Count;i++){readinessRows[i].Text=rows[i];readinessRows[i].ForeColor=rows[i].StartsWith("✕")?T.Danger:rows[i].StartsWith("✓")?T.Green:T.Text;}}
        private void StartCountdown(){countdownTicks=30;nextB.Enabled=false;shareCountdown.Text="Please review this choice. Install will be available in 3 seconds.";countdownTimer.Stop();countdownTimer.Start();}
        private void CountdownTick(){if(current!="sharing"){countdownTimer.Stop();return;}countdownTicks--;if(countdownTicks>0)shareCountdown.Text="Please review this choice. Install will be available in "+((countdownTicks+9)/10)+" seconds.";else{countdownTimer.Stop();shareCountdown.Text="You may continue. Sharing remains optional and off unless explicitly enabled.";nextB.Enabled=true;}}
        private void ShareState(){backgroundT.Enabled=shareT.Checked;logonT.Enabled=shareT.Checked;if(!shareT.Checked){backgroundT.Checked=false;logonT.Checked=false;}}
        private void AcceptAndInstall(){try{ba.Engine.StringVariables["InstallFolder"]=folderBox.Text;ba.Engine.StringVariables["InstallVoice"]=voiceT.Checked?"on":"off";ba.Engine.StringVariables["InstallRender"]=renderT.Checked?"on":"off";ba.Engine.StringVariables["InstallVcam"]=vcamT.Checked?"on":"off";ba.Engine.StringVariables["TorrentTransport"]=downloadT.Checked?"on":"off";ba.Engine.StringVariables["TorrentSharing"]=shareT.Checked?"on":"off";ba.Engine.StringVariables["TorrentContinueAfterExit"]=shareT.Checked&&backgroundT.Checked?"on":"off";ba.Engine.StringVariables["TorrentStartAtLogon"]=shareT.Checked&&logonT.Checked?"on":"off";ba.Engine.StringVariables["TorrentUploadLimitKbps"]="0";}catch(Exception e){MessageBox.Show(this,e.Message,"FLUXFORM Setup",MessageBoxButtons.OK,MessageBoxIcon.Error);return;}BeginAction(LaunchAction.Install);}
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData){if(keyData==Keys.Escape){if(applying)RequestCancel();else Close();return true;}if(keyData==Keys.Enter&&nextB.Visible&&nextB.Enabled){Forward();return true;}if(keyData==Keys.Left&&backB.Visible){Back();return true;}if(keyData==Keys.Right&&nextB.Visible&&nextB.Enabled){Forward();return true;}return base.ProcessCmdKey(ref msg,keyData);}
        private void Wire(){backB.Click+=delegate{Back();};nextB.Click+=delegate{Forward();};cancelB.Click+=delegate{if(applying)RequestCancel();else Close();};ba.DetectBegin+=delegate(object s,DetectBeginEventArgs a){installed=a.Installed;};ba.DetectComplete+=delegate(object s,DetectCompleteEventArgs a){Ui(delegate{Detected(a.Status);});};ba.PlanComplete+=delegate(object s,PlanCompleteEventArgs a){Ui(delegate{Planned(a.Status);});};ba.ApplyComplete+=delegate(object s,ApplyCompleteEventArgs a){Ui(delegate{Applied(a.Status);});};ba.Error+=delegate(object s,Microsoft.Tools.WindowsInstallerXml.Bootstrapper.ErrorEventArgs a){ba.Engine.Log(LogLevel.Error,a.ErrorMessage);};}
        private void Ui(Action a){if(IsDisposed)return;try{if(InvokeRequired)BeginInvoke(a);else a();}catch(ObjectDisposedException){}catch(InvalidOperationException){}}
        protected override void OnShown(EventArgs e){base.OnShown(e);
            // A screenshot run never plans, detects or applies packages.
            if(auditMode){
                folderBox.Text=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"FLUXFORM");
                BeginAudit();
                return;
            }
            ba.Engine.Detect();}
        private void Detected(int status){if(status<0){Finish(status,"Setup could not inspect existing state.");return;}try{if(ba.Engine.StringVariables.Contains("InstallFolder"))folderBox.Text=ba.Engine.FormatString(ba.Engine.StringVariables["InstallFolder"]);if(ba.Engine.StringVariables.Contains("FluxformInstallRoot")&&!string.IsNullOrWhiteSpace(ba.Engine.StringVariables["FluxformInstallRoot"]))folderBox.Text=ba.Engine.FormatString(ba.Engine.StringVariables["FluxformInstallRoot"]);if(ba.Engine.StringVariables.Contains("InstallVoice"))voiceT.Checked=ba.Engine.StringVariables["InstallVoice"]!="off";if(ba.Engine.StringVariables.Contains("InstallRender"))renderT.Checked=ba.Engine.StringVariables["InstallRender"]!="off";if(ba.Engine.StringVariables.Contains("InstallVcam"))vcamT.Checked=ba.Engine.StringVariables["InstallVcam"]!="off";if(ba.Engine.StringVariables.Contains("InstallCancelFile")&&!string.IsNullOrWhiteSpace(ba.Engine.StringVariables["InstallCancelFile"]))cancelFilePath=ba.Engine.FormatString(ba.Engine.StringVariables["InstallCancelFile"]);}catch{}if(ba.Command.Display!=Display.Full&&!auditMode){BeginAction(ba.Command.Action==LaunchAction.Uninstall||ba.Command.Action==LaunchAction.Repair?ba.Command.Action:LaunchAction.Install);return;}bool existingInstall=File.Exists(Path.Combine(folderBox.Text,"app","FLUXFORM.exe"));ShowPage(installed||existingInstall||ba.Command.Action==LaunchAction.Uninstall||ba.Command.Action==LaunchAction.Repair?"maintenance":"contact");}
        private void BeginAction(LaunchAction a){if(auditMode)return;action=a;string existingOperation=null;try{if(ba.Engine.StringVariables.Contains("InstallOperationId"))existingOperation=ba.Engine.StringVariables["InstallOperationId"];}catch{}operationId=string.IsNullOrWhiteSpace(existingOperation)?Guid.NewGuid().ToString("N"):existingOperation;try{ba.Engine.StringVariables["InstallOperationId"]=operationId;}catch{}if(a==LaunchAction.Uninstall||a==LaunchAction.Repair){try{if(!ba.Engine.StringVariables.Contains("FluxformInstallRoot")||string.IsNullOrWhiteSpace(ba.Engine.StringVariables["FluxformInstallRoot"]))ba.Engine.StringVariables["FluxformInstallRoot"]=folderBox.Text;}catch{}}applying=true;cancelRequested=false;phaseTitle.Text=a==LaunchAction.Uninstall?"Removing FLUXFORM":a==LaunchAction.Repair?"Repairing FLUXFORM":"Assembling FLUXFORM";phaseDetail.Text="Preparing verified acquisition…";bar.Fraction=0;byteLabel.Text="";logBox.Text="";PrepareCancelFile();ShowPage("assembly");try{if(File.Exists(cancelFilePath))File.Delete(cancelFilePath);}catch{}cancelB.Enabled=true;progressTimer.Start();tipTimer.Start();ba.Engine.Plan(a);}
        private void Planned(int status){if(status<0){Finish(status,"Setup could not create an execution plan.");return;}ba.Engine.Apply(Handle);}
        private void PollProgress(){try{string path=Path.Combine(folderBox.Text,"install-progress.json");if(action==LaunchAction.Uninstall||!File.Exists(path))return;var d=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path));phaseTitle.Text=""+JsonValue(d,"phase");phaseDetail.Text=CompactDetail(""+JsonValue(d,"detail"));bar.Fraction=Convert.ToDouble(JsonValue(d,"fraction"));long done=Convert.ToInt64(JsonValue(d,"bytes_done")),total=Convert.ToInt64(JsonValue(d,"bytes_total"));byteLabel.Text=T.Bytes(done)+" of "+T.Bytes(total)+"  •  "+Math.Round(bar.Fraction*100)+"%";bar.Invalidate();}catch{}AppendLogTail();}
        private static string CompactDetail(string detail){return Regex.Replace(detail??"",@"\s+—\s+[0-9.,]+\s*(?:B|KiB|MiB|GiB|TiB)\s+of\s+[0-9.,]+\s*(?:B|KiB|MiB|GiB|TiB)\s*$","").Trim();}
        private static object JsonValue(Dictionary<string,object> d,string name){object value;if(d.TryGetValue(name,out value))return value;string pascal=char.ToUpperInvariant(name[0])+name.Substring(1);if(d.TryGetValue(pascal,out value))return value;if(name=="bytes_done"&&d.TryGetValue("BytesDone",out value))return value;if(name=="bytes_total"&&d.TryGetValue("BytesTotal",out value))return value;return name.StartsWith("bytes")?(object)0L:"";}
        private void AppendLogTail(){try{string path=Path.Combine(folderBox.Text,action==LaunchAction.Uninstall?"uninstall.log":"install.log");if(!File.Exists(path))return;string[] lines=File.ReadAllLines(path);int start=Math.Max(0,lines.Length-8);string text="";for(int i=start;i<lines.Length;i++)text+=lines[i]+Environment.NewLine;if(logBox.Text!=text){logBox.Text=text;logBox.SelectionStart=logBox.TextLength;logBox.ScrollToCaret();}}catch{}}
        private void PrepareCancelFile()
        {
            string common=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string preferred=string.IsNullOrWhiteSpace(cancelFilePath)?Path.Combine(common,"FLUXFORM","install-cancel.request"):cancelFilePath;
            var candidates=new[]{preferred,Path.Combine(common,"FLUXFORM-"+Environment.UserName,"install-cancel.request"),Path.Combine(local,"FLUXFORM","install-cancel.request")};
            foreach(string candidate in candidates)
            {
                try{Directory.CreateDirectory(Path.GetDirectoryName(candidate));string probe=candidate+".probe";File.WriteAllText(probe,"1");File.Delete(probe);cancelFilePath=candidate;try{ba.Engine.StringVariables["InstallCancelFile"]=candidate;}catch{}return;}catch{}
            }
            cancelFilePath=preferred;
        }
        private DialogResult CancelChoice()
        {
            using(var dialog=new CancelDialog(folderBox.Text))return dialog.ShowDialog(this);
        }
        private void RequestCancel(){if(cancelRequested)return;DialogResult choice=CancelChoice();if(choice==DialogResult.Cancel)return;bool deleteRoot=choice==DialogResult.No;try{Directory.CreateDirectory(Path.GetDirectoryName(cancelFilePath));var request=new Dictionary<string,object>{{"schema","fluxform-cancel-request-v1"},{"operation_id",operationId},{"requested_utc",DateTime.UtcNow.ToString("o")},{"install_root",folderBox.Text},{"delete_install_root",deleteRoot}};string temporary=cancelFilePath+".tmp";File.WriteAllText(temporary,new JavaScriptSerializer().Serialize(request));if(File.Exists(cancelFilePath))File.Delete(cancelFilePath);File.Move(temporary,cancelFilePath);}catch(Exception error){MessageBox.Show(this,"The cancellation request could not be written: "+error.Message,"FLUXFORM Setup",MessageBoxButtons.OK,MessageBoxIcon.Error);return;}cancelRequested=true;phaseDetail.Text=deleteRoot?"Cancellation requested. Acquisition will stop, delete the installation folder, and exit…":"Cancellation requested. Acquisition will stop, keep verified files for resume, and exit…";cancelB.Enabled=false;}
        private void Applied(int status){applying=false;progressTimer.Stop();tipTimer.Stop();finalStatus=status;bool cancelled=cancelRequested||ReadCancelled()||CancellationRequestMatches();if(cancelled){DeleteCancellationRequest();ba.Engine.Quit(0);return;}if(ba.Command.Display!=Display.Full&&!auditMode){ba.Engine.Quit(status);return;}if(status>=0){bar.Fraction=1;ShowPage("completion");}else Finish(status,"FLUXFORM setup did not complete. Error 0x"+status.ToString("X8"));}
        private bool CancellationRequestMatches(){try{if(!File.Exists(cancelFilePath))return false;if(string.IsNullOrWhiteSpace(operationId))return true;var d=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(cancelFilePath));object value;return d!=null&&d.TryGetValue("operation_id",out value)&&string.Equals(Convert.ToString(value),operationId,StringComparison.Ordinal);}catch{return false;}}
        private void DeleteCancellationRequest(){try{if(File.Exists(cancelFilePath))File.Delete(cancelFilePath);}catch{}try{if(File.Exists(cancelFilePath+".tmp"))File.Delete(cancelFilePath+".tmp");}catch{}}
        private bool ReadCancelled(){try{string path=Path.Combine(folderBox.Text,"install-result.json");if(!File.Exists(path))return false;var d=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path));object v;return (d.TryGetValue("cancelled",out v)||d.TryGetValue("Cancelled",out v))&&(bool)v;}catch{return false;}}
        private void Finish(int status,string message){finalStatus=status;ShowPage("error");var body=pages["error"].Controls["errorBody"]as Label;if(body!=null)body.Text=message+"\n\nSee the acquisition log for exact technical detail.";if(ba.Command.Display!=Display.Full)ba.Engine.Quit(status);}
        private void LaunchApp(){try{string exe=Path.Combine(folderBox.Text,"app","FLUXFORM.exe");if(File.Exists(exe))Process.Start(exe);else MessageBox.Show(this,"FLUXFORM.exe was not found in the installation.","FLUXFORM",MessageBoxButtons.OK,MessageBoxIcon.Information);}catch(Exception e){MessageBox.Show(this,e.Message,"FLUXFORM",MessageBoxButtons.OK,MessageBoxIcon.Error);}}
        private void OpenSetupLog(){try{string specific=Path.Combine(folderBox.Text,action==LaunchAction.Uninstall?"uninstall.log":"install.log");string burn=ba.Engine.StringVariables.Contains("WixBundleLog")?ba.Engine.StringVariables["WixBundleLog"]:null;if(!string.IsNullOrWhiteSpace(burn)&&File.Exists(burn)){OpenPath(burn);return;}if(File.Exists(specific)){OpenPath(specific);return;}MessageBox.Show(this,"No setup log exists yet.","FLUXFORM Setup",MessageBoxButtons.OK,MessageBoxIcon.Information);}catch(Exception e){MessageBox.Show(this,e.Message,"FLUXFORM Setup",MessageBoxButtons.OK,MessageBoxIcon.Error);}}
        private void OpenPath(string path){try{if(path.StartsWith("http"))Process.Start(path);else if(File.Exists(path))Process.Start("notepad.exe","\""+path+"\"");else if(Directory.Exists(path))Process.Start(path);}catch{}}
        private void ProbeManifest(){System.Threading.ThreadPool.QueueUserWorkItem(delegate{try{string url=ba.Engine.StringVariables.Contains("FluxformManifestUrl")?ba.Engine.StringVariables["FluxformManifestUrl"]:null;if(string.IsNullOrWhiteSpace(url))return;string json;if(url.StartsWith("file:",StringComparison.OrdinalIgnoreCase))json=File.ReadAllText(new Uri(url).LocalPath);else{var req=(HttpWebRequest)WebRequest.Create(url);req.Timeout=6000;using(var res=req.GetResponse())using(var reader=new StreamReader(res.GetResponseStream()))json=reader.ReadToEnd();}coreC=ReadBytes(json,"core","bytes",coreC);coreU=ReadBytes(json,"core","uncompressed_bytes",coreU);voiceC=ReadBytes(json,"voice","bytes",voiceC);voiceU=ReadBytes(json,"voice","uncompressed_bytes",voiceU);vcamC=ReadBytes(json,"vcam","bytes",vcamC);vcamU=ReadBytes(json,"vcam","uncompressed_bytes",vcamU);manifestExact=true;Ui(delegate{UpdateConfig();RefreshReadiness();});}catch{}});}
        private static long ReadBytes(string json,string id,string prop,long fallback){try{int at=json.IndexOf("\"id\": \""+id+"\"",StringComparison.Ordinal);if(at<0)at=json.IndexOf("\"id\":\""+id+"\"",StringComparison.Ordinal);if(at<0)return fallback;var m=Regex.Match(json.Substring(at,Math.Min(1800,json.Length-at)),"\""+prop+"\":\\s*(\\d+)");return m.Success?Convert.ToInt64(m.Groups[1].Value):fallback;}catch{return fallback;}}
        private void BeginAudit(){string dir=Environment.GetEnvironmentVariable("FLUXFORM_INITIATRIX_AUDIT");if(string.IsNullOrWhiteSpace(dir))return;Directory.CreateDirectory(dir);string[] sequence={"contact","features","anatomy","config","readiness","sharing","assembly","maintenance","completion","error"};int index=0;var timer=new Timer{Interval=450};var started=Environment.TickCount;timer.Tick+=delegate{if(index<sequence.Length){ShowPage(sequence[index]);if(sequence[index]=="features"){SelectFeature(7);featureArt.Shade=0;}Application.DoEvents();CaptureAuditPage(Path.Combine(dir,(index+1).ToString("00")+"-"+sequence[index]+".png"));index++;}else{timer.Stop();File.WriteAllText(Path.Combine(dir,"audit.json"),"{\"schema\":\"fluxform-initiatrix-audit-v1\",\"pages\":"+sequence.Length+",\"width\":"+Width+",\"height\":"+Height+",\"elapsed_ms\":"+(Environment.TickCount-started)+",\"peak_working_set\":"+Process.GetCurrentProcess().PeakWorkingSet64+",\"motion\":"+(MotionEnabled()?"true":"false")+"}");Close();Application.Exit();ba.Engine.Quit(0);}};timer.Start();}
        private void CaptureAuditPage(string path){using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(path,System.Drawing.Imaging.ImageFormat.Png);}}
    }
}
