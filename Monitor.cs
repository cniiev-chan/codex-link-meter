using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
[assembly:AssemblyTitle("Codex 网络助手")]
[assembly:AssemblyDescription("通过本机代理或当前网络测试到 chatgpt.com 的 TLS 握手")]
// 独立启动时启用新版 .NET 网络默认值，支持由系统选择 TLS 协议。
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly:AssemblyVersion("2.2.3.0")]
[assembly:AssemblyCopyright("Copyright © 2026 cniiev-chan. PolyForm Noncommercial 1.0.0 · https://polyformproject.org/licenses/noncommercial/1.0.0")]

namespace LinkMeter {
  static class Startup {
    [STAThread] static void Main(string[] args) {
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);
      if(args.Length==1 && args[0]=="--check") {
        using(var meter=new Meter()) meter.Check();
        return;
      }
      Application.Run(new Meter());
    }
  }

  public sealed class Meter : Form {
    static readonly Color bg=Hex(0x10161F),panel=Hex(0x18212E),rule=Hex(0x2A3748),fg=Hex(0xEBF1FC),muted=Hex(0x9DAFC6),
      mint=Hex(0x53E1BB),blue=Hex(0x83BCFF),amber=Hex(0xF9C470),red=Hex(0xFF848A);
    static Color Hex(int n){return Color.FromArgb(255,(n>>16)&255,(n>>8)&255,n&255);}
    readonly List<Reading> rows=new List<Reading>();
    readonly ToolTip tips=new ToolTip { InitialDelay=400, AutoPopDelay=13000, ReshowDelay=200 };
    Button pause,copy,again,software,system,clear,repair,undo,folder;
    string configState="", lastChange="未执行修复或还原";
    DateTime nextConfig=DateTime.MinValue;
    bool busy;
    bool? repairLocked;
    string actionText="";
    Color actionColor=muted;
    string pathText="正在检查 Codex 的连接…", message="",lastExit="",flash="";
    DateTime flashUntil=DateTime.MinValue;
    int streak, changes, total;
    bool paused=false, active=false;
    List<Route> choice;
    CancellationTokenSource job;
    CodexStatus status=new CodexStatus();
    bool reading, testMode;
    DateTime nextRead=DateTime.MinValue;
    readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer{Interval=700};
    public Meter() {
      Text="Codex 网络助手  2.2.3  ·  线路诊断与修复";
      AutoScaleMode=AutoScaleMode.None;
      BackColor=bg;
      ForeColor=fg;
      DoubleBuffered=true;
      Font=new Font("Microsoft YaHei UI",13,GraphicsUnit.Pixel);
      ClientSize=new Size(776,686);
      FormBorderStyle=FormBorderStyle.FixedSingle;
      MaximizeBox=false;
      StartPosition=FormStartPosition.CenterScreen;
      try { Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath); }catch{}
      Add("许可",388,19,57,false,"查看许可条款和项目地址",()=>MessageBox.Show(this,
        "Codex 网络助手 2.2.3  ·  © 2026 cniiev-chan\n\n"+
        "源码及程序采用 PolyForm Noncommercial 1.0.0。\n限非商业用途，商用请另行取得授权。分发时请随附许可条款或以下网址。\n\n"+
        "https://polyformproject.org/licenses/noncommercial/1.0.0\n\n"+
        "https://github.com/cniiev-chan/codex-link-meter","关于与许可",MessageBoxButtons.OK,MessageBoxIcon.Information));
      copy=Add("复制结果",558,19,94,false,"复制测速和本机事件计数，不含代理地址、出口 IP 及对话内容",CopyStats);
      pause=Add("暂停测速",662,19,94,true,"暂停或继续采样",Toggle);
      again=Add("跟随 Codex",425,83,97,false,"默认自动跟随。每轮核对 Codex 的连接和本机代理。不会改动 VPN。",()=>Start(null,true));
      software=Add("按软件选 ▾",530,83,103,false,"临时对比某个代理软件或端口，点「跟随 Codex」恢复自动识别。",ShowChoices);
      system=Add("系统网络对照",641,83,104,false,"临时跳过显式代理，只测试系统网络，可能仍由 VPN 接管。",()=>Start(new List<Route>{Route.SystemPath()},true));
      folder=Add("打开目录",425,156,97,false,"查看本工具实际使用的配置文件夹",OpenHome);
      repair=Add("一键修复",530,156,103,true,"验证本机代理并检查 Codex，备份后更新 .env 与 config.toml。不会重启程序。",()=>ChangeSettings(false));
      undo=Add("一键还原",641,156,104,false,"只还原本工具修改过的配置，保留其他程序的设置。",()=>ChangeSettings(true));
      repair.Paint+=PaintInactive;
      undo.Paint+=PaintInactive;
      RefreshConfig();
      clear=Add("清空测速",666,467,90,false,"只清空小请求统计，Codex 事件按实际时间滚动",()=>{Reset();Invalidate();});
      tick.Tick+=(s,e)=>{ if(flash.Length>0 && DateTime.Now>=flashUntil){flash="";Invalidate(); } if(!busy && DateTime.UtcNow>=nextConfig)RefreshConfig(); ReadStatus(); };
      tick.Start();
      Shown+=(s,e)=>Start(null,true);
      FormClosing+=(s,e)=>{ if(busy && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Note("配置检查中，请等结果出现再关闭。");return;} if(job!=null)job.Cancel(); tick.Stop(); };
      FormClosed+=(s,e)=>{ tick.Dispose(); tips.Dispose(); };
    }
    async void ReadStatus(){
      if(paused || reading || DateTime.UtcNow<nextRead || IsDisposed)return;
      reading=true;
      try{
        var next=await Task.Run(()=>CodexStatus.Read());
        if(!IsDisposed && !paused){status=next;Invalidate();}
      }catch{status=new CodexStatus{Missing="日志暂不可读"};}
      finally{reading=false;nextRead=DateTime.UtcNow.AddSeconds(4);}
    }
    // 不显示窗口，走与双击相同的识别和测速流程，便于验收发布的单文件。
    internal void Check(){
      var handle=Handle;
      var timeout=System.Diagnostics.Stopwatch.StartNew();
      using(var stdout=new System.IO.StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false))){
        stdout.AutoFlush=true;
        testMode=true;
        stdout.WriteLine("LinkMeter 2.2.3  "+AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName);
        Start(null,true);
        while(total<10 && timeout.Elapsed.TotalSeconds<50){
          Application.DoEvents();
          Thread.Sleep(50);
        }
        if(job!=null)job.Cancel();
        stdout.WriteLine(total>0?Report():"No working proxy found");
        Environment.ExitCode=(total==10 && rows.All(r=>r.Good))?0:2;
      }
      tick.Stop();
      tick.Dispose();
      tips.Dispose();
    }
    Button Add(string text,int x,int y,int w,bool on,string tip,Action action){
      var b=new Button{ Text=text, Location=new Point(x,y), Size=new Size(w,32), FlatStyle=FlatStyle.Flat, TabStop=true,
        BackColor=on?mint:Hex(0x233044), ForeColor=on?bg:fg, Cursor=Cursors.Hand, UseVisualStyleBackColor=false };
      b.FlatAppearance.BorderSize=0;
      b.FlatAppearance.MouseOverBackColor=on?Hex(0x87F1D1):Hex(0x32455F);
      b.Click+=(s,e)=>action();
      Controls.Add(b);
      tips.SetToolTip(b,tip);
      return b;
    }
    void Note(string text){flash=text;flashUntil=DateTime.Now.AddSeconds(3.5);Invalidate();}
    void Reset(){ rows.Clear();streak=0;changes=0;total=0;lastExit="";flash=""; }
    void ShowChoices(){
      var menu=new ContextMenuStrip{Font=Font,ShowImageMargin=false};
      menu.Items.Add("手动输入地址或端口…",null,(s,e)=>Manual());
      menu.Items.Add(new ToolStripSeparator());
      var apps=Discover.Listeners().GroupBy(r=>r.Source).OrderBy(g=>g.Key).ToList();
      if(apps.Count==0)menu.Items.Add(new ToolStripMenuItem("未找到本地监听程序"){Enabled=false});
      foreach(var group in apps) {
        var routes=group.OrderBy(r=>r.Host=="127.0.0.1"?0:1).ToList();
        string hint=String.Join("、",routes.Take(3).Select(r=>r.Port.ToString()));
        var app=new ToolStripMenuItem(group.Key.Replace("&","&&")+"    "+hint+(routes.Count>3?" …":""));
        if(routes.Count==1)app.Click+=(s,e)=>Start(routes,true);
        else {
          app.DropDownItems.Add("自动挑选此软件的可用端口",null,(s,e)=>Start(routes,true));
          foreach(var r in routes){
            var chosen=r;
            app.DropDownItems.Add(r.Address,null,(s,e)=>Start(new List<Route>{chosen},true));
          }
        }
        menu.Items.Add(app);
      }
      menu.Closed+=(s,e)=>BeginInvoke((Action)(()=>menu.Dispose()));
      menu.Show(software,0,software.Height+2);
    }
    void Manual(){
      using(var f=new Form {Text="手动指定代理",BackColor=bg,ForeColor=fg,Font=Font,ClientSize=new Size(410,146),
        FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,StartPosition=FormStartPosition.CenterParent}){
        var l=new Label{Text="输入端口或地址，例如 7890 或 socks5://127.0.0.1:1080",AutoSize=true,Location=new Point(15,16)};
        var t=new TextBox{Location=new Point(18,48),Size=new Size(375,27),MaxLength=260};
        var ok=new Button{Text="开始测速",Location=new Point(287,94),Size=new Size(106,32),FlatStyle=FlatStyle.Flat,BackColor=mint,ForeColor=bg};
        ok.Click+=(s,e)=>{
          var a=Route.Parse(t.Text,"手动指定");
          if(a==null){l.Text="请输入有效地址和端口，不要粘贴订阅链接或密码。";l.ForeColor=amber;return;}
          f.DialogResult=DialogResult.OK;
          Start(new List<Route>{a},true);
        };
        f.Controls.AddRange(new Control[]{l,t,ok}); f.AcceptButton=ok;
        f.ShowDialog(this);
      }
    }
    void RefreshConfig(){
      nextConfig=DateTime.UtcNow.AddSeconds(4);
      if(!busy)RefreshActions();
      string current=Files.Status();
      if(configState!=current){
        configState=current;
        Invalidate();
      }
    }
    void OpenHome(){
      if(busy)return;
      try{
        RefreshConfig();
        string dir=Files.Home();
        string exe=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,"\""+dir+"\""){UseShellExecute=false});
      }catch(RepairIssue err){actionText=err.Message;actionColor=amber;Invalidate();}
       catch{actionText="无法打开配置目录，请检查当前 Windows 账户与目录权限。";actionColor=amber;Invalidate();}
    }
    string Diagnostic(){
      RefreshConfig();
      return "Codex 网络助手 2.2.3 · "+configState+" · "+(busy?"处理中":repairLocked==true?"修复已锁定":"修复未锁定")+"\r\n本次运行 · "+lastChange;
    }
    // WinForms 自带的禁用文字在深色背景上对比度过低。
    void PaintInactive(object sender,PaintEventArgs e){
      var b=(Button)sender;
      if(b.Enabled)return;
      e.Graphics.Clear(Hex(0x344051));
      TextRenderer.DrawText(e.Graphics,b.Text,b.Font,b.ClientRectangle,Hex(0xC4CBD5),
        TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
    }
    // 还原记录既是恢复依据，也是跨窗口、跨启动的修复锁。
    void RefreshActions(bool keepResult=false){
      bool locked=Files.CanRestore();
      if(!keepResult && repairLocked==locked)return;
      repairLocked=locked;
      repair.Enabled=!locked;
      repair.Text=locked?"修复已锁定":"一键修复";
      undo.Enabled=locked;
      undo.Text=locked?"一键还原":"暂无还原";
      tips.SetToolTip(undo,locked?"撤销本工具的配置修改，成功还原后可重新修复。":"修复前会自动备份。");
      if(!keepResult){
        actionColor=muted;
        actionText=locked?"网络波动请看测速。需要重新配置时，先点「一键还原」。":"只需配置一次。网络波动请看测速，修复前请保存任务。";
      }
      Invalidate();
    }
    async void ChangeSettings(bool restore){
      if(busy)return;
      RefreshActions();
      if(repairLocked!=restore)return;
      busy=true;
      bool resume=!paused;
      if(resume)Toggle();
      var selected=choice;
      foreach(var b in new[]{repair,undo,pause,again,software,system,folder})b.Enabled=false;
      if(restore)undo.Text="还原中…";else repair.Text="检查中…";
      actionColor=blue;actionText=restore?"正在核对本机还原记录…":"正在验证代理…";Invalidate();
      var progress=new Progress<string>(v=>{if(busy && !IsDisposed){actionText=v;Invalidate();}});
      try{
        actionText=await Task.Run(()=>Repair.Execute(restore,selected,((IProgress<string>)progress).Report));
        actionColor=actionText.Contains("未通过") || actionText.Contains("异常")?amber:mint;
      }catch(RepairIssue err){actionText=err.Message;actionColor=amber;}
      catch(OperationCanceledException){actionText="代理验证超时，未写入。请按软件选择后再试。";actionColor=amber;}
      catch(UnauthorizedAccessException){actionText="无法写入配置，请检查文件是否只读或被占用。";actionColor=amber;}
      catch(Exception){actionText="未能完成操作，请关闭占用配置的程序后重试。";actionColor=amber;}
      finally{
        busy=false;
        if(!IsDisposed){
          foreach(var b in new[]{pause,again,software,system,folder})b.Enabled=true;
          lastChange=(restore?"还原 · ":"修复 · ")+actionText;
          RefreshActions(true);RefreshConfig();
          if(resume)Start(selected,false);
          Invalidate();
        }
      }
    }
    void Toggle(){
      if(!paused){
        if(job!=null)job.Cancel();
        paused=true;active=false;pause.Text="继续测速";message="已暂停";Invalidate();
      } else Start(choice,false);
    }
    void Start(List<Route> selected,bool reset){
      if(job!=null)job.Cancel();
      if(reset) Reset();
      choice=selected;
      job=new CancellationTokenSource();
      nextRead=DateTime.MinValue;
      ReadStatus();
      pause.Text="暂停测速";active=false;paused=false;
      pathText=selected==null?"正在检查 Codex 的连接…":"正在验证 "+selected[0].Source+"…";
      message="正在建立连接";Invalidate();
      Monitor(job,selected);
    }
    string Describe(Route r) {
      if(r.Origin==Evidence.Target)return "chatgpt.com:443   ·   "+r.Source;
      return r.Direct?"系统网络   ·   未指定代理端口":r.Type+"   "+r.Address+"   ·   "+r.Source;
    }
    async void Monitor(CancellationTokenSource source,List<Route> selected){
      var token=source.Token;
      Route route=null;
      int bad=0;
      Reading previous=null;
      var progress=new Progress<Route>(r=>{
          if(!token.IsCancellationRequested && !active){pathText="正在验证  "+Describe(r);Invalidate();}
      });
      try{
        while(!token.IsCancellationRequested) {
          var timer=System.Diagnostics.Stopwatch.StartNew();
          Reading value=null;
          try{
            value=await Task.Run(()=>selected==null?
              Probe.Auto(token,((IProgress<Route>)progress).Report,previous):
              route==null?Probe.Find(token,((IProgress<Route>)progress).Report,selected):Probe.Measure(route,token,false),token);
          }catch(OperationCanceledException){return;}
          catch(Exception){ if(!token.IsCancellationRequested)Note("检测遇到错误，稍后重试"); }
          if(token.IsCancellationRequested)return;
          if(value==null){
            active=false;
            pathText=selected==null?"线路未确认 · 8 秒后重试":"所选软件没有可用端口";
            message="打开 Codex 并发一条消息，工具会重新核对连接。";
            Invalidate();
            await Task.Delay(8000,token);
            continue;
          }
          route=value.Via;active=true;pathText=Describe(route);
          if(rows.Count>0 && rows[0].Via.Key!=route.Key){
            Reset();Note("检测到测速线路变化，已重新统计");
          }
          Push(value);
          bad=value.Good?0:bad+1;
          previous=bad>=3?null:value;
          if(bad>=3){bad=0;route=null;}
          Invalidate();
          await Task.Delay(Math.Max(300,(testMode?1400:5000)-(int)timer.ElapsedMilliseconds),token);
        }
      }catch(OperationCanceledException){}
      finally{ if(job==source)job=null;source.Dispose(); }
    }
    void Push(Reading value){
      if(value.ExitIP.Length>0) {
        if(lastExit.Length>0 && lastExit!=value.ExitIP){ changes++; streak=0;Note("检测到出口变化，连续稳定次数重新计算"); }
        lastExit=value.ExitIP;
      }
      streak=value.Stable?streak+1:0;
      total++;
      rows.Insert(0,value);
      if(rows.Count>40)rows.RemoveAt(40);
      message=!value.Good?"本次小请求未通过  ·  "+value.State+"，请结合上方 Codex 事件判断。":
        choice!=null?"当前为手动对照，点「跟随 Codex」恢复自动识别。":
        value.Via.Multiple?"发现多条候选线路，只显示其中一条的结果，无法区分每个对话。":
        !value.Matched?"本次仅供对照。Codex 产生新连接时，工具会自动核对线路。":
        "每 5 秒核对一次线路  ·  小请求通过时，仍需看上方 Codex 是否发生重试或中断。";
    }
    static string Num(int n){return n<0?"—":n.ToString();}
    static string Ms(int n){return n<0?"—":n+" ms";}
    string ExitName(Reading r){
      if(r.Region.Length==0 && r.ExitIP.Length==0) return "—";
      string tail=r.ExitIP.Split('.').Length==4?" · *."+r.ExitIP.Split('.').Last():"";
      return (r.Region.Length==0?"未知":r.Region)+tail;
    }
    string Report(){
      var top=rows.Take(10).ToList();
      var tls=top.Where(x=>x.Tls>=0).Select(x=>x.Tls).ToList();
      string lines="ChatGPT 握手测速  "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"\r\n"+
        rows[0].EvidenceText+"\r\n"+(rows[0].Via.Direct?"系统网络":rows[0].Via.Type+" 代理")+
        "  ·  最近 "+top.Count+" 次，TLS 成功 "+tls.Count+" 次，HTTP 200 "+top.Count(x=>x.Good)+" 次\r\n"+
        (tls.Count==0?"尚无握手数据":"握手平均 "+Ms((int)Math.Round(tls.Average()))+"，最慢 "+Ms(tls.Max()))+
        "，小请求连续达标 "+streak+" 次，本轮出口变化 "+changes+" 次\r\n"+
        "时间    建连 / TLS / 首字节 (ms)    结果\r\n"+
        String.Join("\r\n",top.Select(x=>x.Time.ToString("HH:mm:ss")+"    "+Num(x.Tunnel)+" / "+Num(x.Tls)+" / "+Num(x.First)+"    "+x.State));
      return status.Report()+"\r\n\r\n"+lines;
    }
    void CopyStats(){
      try { Clipboard.SetText(Diagnostic()+"\r\n"+(rows.Count==0?status.Report():Report()));Note("结果已复制，不含代理地址、出口 IP 或账号信息。"); }
      catch { Note("剪贴板正忙，请再试一次。"); }
    }

    static void Txt(Graphics g,string value,int x,int y,int w,int h,float size,Color color,bool bold=false,bool mono=false,bool right=false){
      using(var f=new Font(mono?"Consolas":"Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        TextRenderer.DrawText(g,value,f,new Rectangle(x,y,w,h),color,TextFormatFlags.PreserveGraphicsTranslateTransform|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|
        TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|(right?TextFormatFlags.Right:TextFormatFlags.Left));
    }
    static void Box(Graphics g,Color color,int x,int y,int w,int h,int r=10) {
      using(var p=new GraphicsPath())using(var fill=new SolidBrush(color)){
        p.AddArc(x,y,r*2,r*2,180,90);p.AddArc(x+w-r*2,y,r*2,r*2,270,90);
        p.AddArc(x+w-r*2,y+h-r*2,r*2,r*2,0,90);p.AddArc(x,y+h-r*2,r*2,r*2,90,90);
        p.CloseFigure();g.FillPath(fill,p);
      }
    }
    static void Dot(Graphics g,int x,int y,Color c,int r=4) {
      using(var b=new SolidBrush(c))g.FillEllipse(b,x-r,y-r,r*2,r*2);
    }
    static Color Grade(Reading r){return r.Tls<0?red:r.Stable?mint:amber;}
    void Curve(Graphics g){
      int x=392,y=194,w=343,h=68;
      var seq=rows.Take(30).Reverse().ToList();
      int max=Math.Max(1500,seq.Count>0?seq.Max(a=>a.Tls):0);
      float mark=y+h-h*1200f/max;
      using(var p=new Pen(rule))g.DrawLine(p,x,y+h,x+w,y+h);
      using(var p=new Pen(Color.FromArgb(110,amber))){p.DashStyle=DashStyle.Dash;g.DrawLine(p,x,mark,x+w,mark);}
      if(seq.Count==0){
        Txt(g,"等待握手数据",x+118,y+20,160,35,13,muted);
        return;
      }
      float step=w/30f;
      using(var p=new Pen(mint,2)){
        for(int i=0;i<seq.Count;i++){
          Reading r=seq[i];
          float px=x+w-(seq.Count-i-0.5f)*step;
          float py=y+h-h*Math.Max(0,r.Tls)/(float)max;
          if(i>0 && r.Tls>=0 && seq[i-1].Tls>=0) {
            p.Color=Color.FromArgb(160,Grade(r));
            g.DrawLine(p,px-step,y+h-h*seq[i-1].Tls/(float)max,px,py);
          }
          using(var b=new SolidBrush(Color.FromArgb(45,Grade(r)))) g.FillRectangle(b,px-3,py,6,Math.Max(2,y+h-py));
          Dot(g,(int)Math.Round(px),(int)Math.Round(py),Grade(r),i==seq.Count-1?4:3);
        }
      }
    }
    protected override void OnPaint(PaintEventArgs e) {
      base.OnPaint(e);
      Graphics g=e.Graphics;
      g.SmoothingMode=SmoothingMode.AntiAlias;
      Box(g,Hex(0x153A3D),20,16,42,39,10);
      using(var p=new Pen(mint,2.4f)){p.LineJoin=LineJoin.Round;g.DrawLines(p,new[]{new Point(26,37),new Point(33,37),new Point(37,27),new Point(43,45),new Point(48,33),new Point(51,37),new Point(56,37)});}
      Txt(g,"Codex 网络助手",74,14,205,38,23,fg,true);
      Txt(g,"Windows  /  2.2.3",262,17,121,35,13,muted);
      Color state=paused?muted:status.Severity==3?red:active?blue:amber;
      Dot(g,465,35,state);
      Txt(g,busy?"处理中":paused?"已暂停":active?"测速中":"寻找中",479,16,75,38,14,state,true);
      Box(g,panel,20,69,736,60);
      var current=active?rows.FirstOrDefault():null;
      string basis=current!=null?current.EvidenceText:choice==null?"自动跟随 Codex":"手动对照";
      Txt(g,basis,34,75,377,19,12,current==null?muted:current.Matched?mint:choice==null?amber:blue);
      Txt(g,pathText,34,93,378,27,14,fg,true);
      Box(g,Hex(0x162B32),20,141,736,60);
      Txt(g,"Codex 配置",34,145,116,25,15,fg,true);
      Txt(g,configState,126,145,290,25,12,muted);
      Txt(g,actionText,34,168,383,26,12,actionColor);
      var shifted=g.Save();
      g.TranslateTransform(0,72);
      Box(g,panel,20,141,736,82);
      Color cc=status.Severity==3?red:status.Severity==2?amber:status.Severity==1?mint:muted;
      Dot(g,40,163,cc);
      Txt(g,"Codex  ·  近 10 分钟",52,147,177,30,14,fg,true);
      if(status.HttpLabel.Length>0) {
        Box(g,Hex(0x49382B),212,151,96,24,5);
        Txt(g,status.HttpLabel,223,151,80,24,14,amber,true,true);
      }
      Txt(g,status.Headline,35,174,302,39,18,cc,true);
      Txt(g,status.Counts,341,147,400,31,13,fg,false,false,true);
      Txt(g,status.Detail,329,176,412,32,13,muted,false,false,true);
      g.Restore(shifted);
      var saved=g.Save();
      g.TranslateTransform(0,166);
      Box(g,panel,20,142,340,144);
      var top=rows.Take(10).ToList();
      var times=top.Where(r=>r.Tls>=0).Select(r=>r.Tls).ToList();
      Reading last=rows.FirstOrDefault();
      Txt(g,"TLS 握手 · chatgpt.com",37,152,181,24,14,muted);
      string now=last==null?"—":last.Tls<0?"失败":last.Tls.ToString();
      Txt(g,now,36,175,164,57,41,last==null?fg:Grade(last),true,last==null || last.Tls>=0);
      if(last!=null&&last.Tls>=0)Txt(g,"ms",42+now.Length*23,192,45,34,17,muted);
      Txt(g,"连续达标",219,153,122,24,14,muted);
      Txt(g,streak+" 次",218,180,130,44,25,fg,true);
      Txt(g,"近 "+top.Count+" 次  ·  均值 "+(times.Count>0?Ms((int)Math.Round(times.Average())):"—")+"   最慢 "+(times.Count>0?Ms(times.Max()):"—"),37,244,317,26,13,muted);
      Box(g,panel,374,142,382,144);
      Txt(g,"握手走势",391,152,112,25,14,fg,true);
      Txt(g,"近 30 次   /   虚线 1,200 ms",499,152,237,25,13,muted,false,false,true);
      Curve(g);
      Txt(g,"小请求",21,300,103,32,17,fg,true);
      Txt(g,top.Count==0?"等待首次测速":"近 "+top.Count+" 次    TLS 成功 "+times.Count+"/"+top.Count+"     HTTP 200  "+top.Count(r=>r.Good)+"/"+top.Count+"     本轮出口变化 "+changes+" 次",119,301,540,32,13,muted);
      Box(g,panel,20,343,736,134);
      int[] xs={38,157,263,379,490,620};
      string[] labels={"时间","建连","TLS 握手","首字节","出口","状态"};
      for(int i=0;i<labels.Length;i++)Txt(g,labels[i],xs[i],346,107,31,13,muted);
      using(var p=new Pen(rule))g.DrawLine(p,35,379,739,379);
      if(last==null) {
        Txt(g,paused?"测速已暂停":message.StartsWith("打开")?"没有找到可验证的代理端口":"正在检测连接，请稍候",201,400,485,40,20,fg,true);
        Txt(g,"有 Codex 连接时自动识别，手动选择仅用于对照。",201,442,520,30,14,muted);
      }
      for(int k=0;k<Math.Min(3,rows.Count);k++){
        var r=rows[k];int y=381+29*k;
        if(k==0)Box(g,Hex(0x1D2A38),26,y,724,29,5);
        Txt(g,r.Time.ToString("HH:mm:ss"),xs[0],y,113,29,15,fg,false,true);
        Txt(g,Ms(r.Tunnel),xs[1],y,103,29,15,fg,false,true);
        Txt(g,Ms(r.Tls),xs[2],y,116,29,15,r.Tls<0?red:r.Tls>1200?amber:mint,true,true);
        Txt(g,Ms(r.First),xs[3],y,108,29,15,r.First>1200?amber:fg,false,true);
        Txt(g,ExitName(r),xs[4],y,116,29,14,muted,false,true);
        Dot(g,xs[5]+3,y+15,Grade(r),3);
        Txt(g,r.State,xs[5]+14,y,112,29,13,Grade(r));
      }
      g.Restore(saved);
      Txt(g,busy?"测速暂停，检查完会自动恢复。":flash.Length>0?flash:message,22,648,623,32,13,flash.Length>0?mint:muted);
      Txt(g,"共 "+total+" 次",650,648,104,32,13,muted,false,false,true);
    }
  }
}
