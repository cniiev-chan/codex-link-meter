using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LinkMeter {
  public enum Evidence { Manual, Target, Connected, Config, Program, System }
  public sealed class Route {
    public string Host;
    public int Port;
    public string Type;
    public string Source;
    public Evidence Origin;
    internal IPAddress Peer, Local;
    internal int Owner;
    internal bool Wildcard, Known, Multiple;
    public int Connections;
    public string Address { get { return Host.Contains(":") ? "["+Host+"]:"+Port : Host+":"+Port; } }
    public string Key { get { return Type+" "+Address+"|"+Local+"|"+Owner; } }
    public bool Direct { get { return Type=="SYSTEM"; } }
    public static Route SystemPath() { return new Route { Host="chatgpt.com", Port=443, Type="SYSTEM", Source="系统网络" }; }
    public Route Other() {
      var r=(Route)MemberwiseClone();
      r.Type=Type=="SOCKS5"?"HTTP":"SOCKS5";
      return r;
    }
    public string Basis {
      get {
        switch(Origin) {
          case Evidence.Target: return "Codex 目标地址匹配  ·  "+Connections+" 条连接";
          case Evidence.Connected: return "Codex 已连接该端口"+(Multiple?"  ·  存在多个候选":"  ·  "+Connections+" 条连接");
          case Evidence.Config: return "Codex 路线未确认  ·  按代理设置测试";
          case Evidence.Program: return "Codex 路线未确认  ·  按监听程序测试";
          case Evidence.System: return "Codex 路线未确认  ·  仅测系统网络";
          default: return "手动对照  ·  未跟随 Codex";
        }
      }
    }

    public static Route Parse(string raw, string source) {
      if(String.IsNullOrWhiteSpace(raw)) return null;
      raw=raw.Trim();
      if(Regex.IsMatch(raw,@"^\d{1,5}$")) raw="127.0.0.1:"+raw;
      if(!raw.Contains("://")) raw="http://"+raw;
      Uri uri;
      if(!Uri.TryCreate(raw,UriKind.Absolute,out uri) || uri.UserInfo.Length!=0 ||
         uri.Host.Length==0 || uri.HostNameType==UriHostNameType.Basic ||
         uri.Query.Length!=0 || uri.Fragment.Length!=0 || (uri.AbsolutePath!="/" && uri.AbsolutePath!="") ||
         !Regex.IsMatch(uri.Scheme,@"^(http|socks5h?|socks)$") ||
         !Regex.IsMatch(raw,@":\d{1,5}/?$") || uri.Port<1 || uri.Port>65535) return null;
      string h=uri.Host.Trim('[',']').ToLowerInvariant();
      if (h=="localhost" || h=="0.0.0.0") h="127.0.0.1";
      if (h=="::") h="::1";
      return new Route { Host=h, Port=uri.Port, Source=source, Type=uri.Scheme=="http"?"HTTP":"SOCKS5" };
    }
  }

  public static class Discover {
    // 读取系统已有的监听表，不遍历或扫描端口。
    [DllImport("iphlpapi.dll", SetLastError=true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int length, bool order, int family, int tableClass, uint reserved);
    static bool ProxyProgram(string name) {
      return Regex.IsMatch(name,@"^(?:.*clash(?:[-._ ].*)?|(?:verge-)?mihomo(?:[-._ ].*)?|(?:[vx]2ray|xray|sing[-_]?box|v2rayn|v2rayng|nekobox|nekoray|naive|hysteria2?|hiddify|shadowsocksr?|ss-local|sslocal|trojan|qv2ray|privoxy|flclash|sparkle|daed|nyanpasu|gost|v2ray-core|xray-core)(?:[-._ ].*)?)$",RegexOptions.IgnoreCase);
    }
    sealed class Flow {
      public IPAddress Peer,Local;
      public int Port;
    }
    static IPAddress AddressAt(IntPtr row,int offset,bool v6) {
      var bytes=new byte[v6?16:4];
      Marshal.Copy(IntPtr.Add(row,offset),bytes,0,bytes.Length);
      var addr=new IPAddress(bytes);
      return addr.IsIPv4MappedToIPv6 ? addr.MapToIPv4() : addr;
    }
    static int PortAt(IntPtr row,int offset) { return Marshal.ReadByte(row,offset)*256+Marshal.ReadByte(row,offset+1); }
    // 同一次 TCP 表快照中，匹配客户端的远端地址、端口与本机监听者。
    static void ReadTable(int family,List<Route> found,HashSet<int> clients=null,List<Flow> flows=null) {
      int size=0;
      int kindId=clients==null?3:5; // TCP_TABLE_OWNER_PID_LISTENER / ALL
      GetExtendedTcpTable(IntPtr.Zero,ref size,false,family,kindId,0);
      if(size<4 || size>16000000) return;
      for(int attempt=0;attempt<3;attempt++){
        int allocated=size;
        IntPtr table=Marshal.AllocHGlobal(allocated);
        try {
          uint result=GetExtendedTcpTable(table,ref size,false,family,kindId,0);
          if(result==122 && size>allocated && size<=16000000)continue;
          if(result!=0)return;
          bool v6=family==23;
          int len=v6?56:24;
          int count=Math.Min(Marshal.ReadInt32(table),(allocated-4)/len);
          var names=new Dictionary<int,string>();
          for(int i=0;i<count;i++) {
            IntPtr row=IntPtr.Add(table,4+i*len);
            int pid=Marshal.ReadInt32(row,v6?52:20);
            if(pid<5)continue;
            int state=Marshal.ReadInt32(row,v6?48:0);
            if(state==5 && clients!=null && clients.Contains(pid)){
              flows.Add(new Flow {Peer=AddressAt(row,v6?24:12,v6),Port=PortAt(row,v6?44:16),Local=AddressAt(row,v6?0:4,v6)});
              continue;
            }
            if(state!=2 || (clients!=null && clients.Contains(pid)))continue;
            IPAddress addr=AddressAt(row,v6?0:4,v6);
            bool any=addr.Equals(IPAddress.Any)||addr.Equals(IPAddress.IPv6Any);
            if(any)addr=v6?IPAddress.IPv6Loopback:IPAddress.Loopback;
            if(!IPAddress.IsLoopback(addr))continue;
            int port=PortAt(row,v6?20:8);
            if(port==0)continue;
            string name;
            if(!names.TryGetValue(pid,out name)) {
              try { using(var p=Process.GetProcessById(pid)) name=p.ProcessName; }
              catch { name=""; }
              names[pid]=name;
            }
            if(name.Length==0)continue;
            string kind=(port==1080||port==10808||port==7891||port==2080||name.StartsWith("Shadowsocks",StringComparison.OrdinalIgnoreCase))?"SOCKS5":"HTTP";
            found.Add(new Route {Host=addr.ToString(), Port=port, Source=name, Type=kind,Owner=pid,Wildcard=any});
          }
          return;
        } finally { Marshal.FreeHGlobal(table); }
      }
    }
    public static List<Route> FromSettings(string raw) {
      var list=new List<Route>();
      if(String.IsNullOrWhiteSpace(raw)) return list;
      foreach(string key in new[]{"https","","http","socks","socks5"}) {
        foreach(var item in raw.Split(';')){
          string s=item.Trim();
          int i=s.IndexOf('=');
          string prefix=i<0?"":s.Substring(0,i).Trim().ToLowerInvariant();
          if(prefix!=key) continue;
          string value=s.Substring(i+1).Trim();
          if(prefix.StartsWith("socks") && !value.Contains("://")) value="socks5://"+value;
          Route r=Route.Parse(value,"系统代理");
          if(r!=null) list.Add(r);
        }
      }
      return list;
    }
    public static List<Route> Listeners() {
      var ports=new List<Route>();
      foreach(int family in new[]{2,23}) try { ReadTable(family,ports); } catch {}
      return ports.GroupBy(r=>r.Source+"|"+r.Address).Select(g=>g.First())
                  .OrderBy(r=>r.Source).ThenBy(r=>r.Port).ToList();
    }
    static Route WindowsRoute() {
      var target=new Uri("https://chatgpt.com/cdn-cgi/trace");
      var proxy=WebRequest.GetSystemWebProxy();
      Uri url=proxy.GetProxy(target);
      if(url==null||url==target||!String.IsNullOrEmpty(url.UserInfo)) return null;
      return Route.Parse(url.Scheme+"://"+url.Host+":"+url.Port,"系统自动配置");
    }
    static string Adapter(IPAddress local) {
      try {
        foreach(var n in NetworkInterface.GetAllNetworkInterfaces()){
          if(n.OperationalStatus!=OperationalStatus.Up)continue;
          if(n.GetIPProperties().UnicastAddresses.Any(a=>a.Address.Equals(local)))
            return String.IsNullOrWhiteSpace(n.Description)?n.Name:n.Description;
        }
      }catch{}
      return "系统网络";
    }
    static List<Route> Settings() {
      var routes=new List<Route>();
      bool pac=false;
      try {
        using(var k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings")){
          pac=k!=null && !String.IsNullOrWhiteSpace(k.GetValue("AutoConfigURL") as string);
          if(k!=null && Convert.ToInt32(k.GetValue("ProxyEnable",0))==1)
            routes.AddRange(FromSettings(k.GetValue("ProxyServer","") as string));
        }
      } catch {}
      if(pac){
        try{
          var resolved=Task.Run((Func<Route>)WindowsRoute);
          if(resolved.Wait(1500) && resolved.Result!=null) routes.Insert(0,resolved.Result);
        }catch{}
      }
      string bypass=Environment.GetEnvironmentVariable("NO_PROXY")??"";
      if(!bypass.Split(',').Any(s=>Regex.IsMatch(s.Trim(),@"^(?:\*|\.?chatgpt\.com(?::443)?)$",RegexOptions.IgnoreCase))){
        foreach(var key in new[]{"HTTPS_PROXY","ALL_PROXY","HTTP_PROXY"}){
          Route r=Route.Parse(Environment.GetEnvironmentVariable(key),"环境变量");
          if(r!=null)routes.Add(r);
        }
      }
      foreach(var r in routes)r.Origin=Evidence.Config;
      return routes;
    }
    // 单独看到 443、某段 IP 或某个网卡名，均不够判断 Codex 的目标。
    static Route MatchTarget(List<Flow> flows) {
      var web=flows.Where(f=>f.Port==443 && !IPAddress.IsLoopback(f.Peer)).ToList();
      if(web.Count==0)return null;
      try {
        var dns=Dns.GetHostAddressesAsync("chatgpt.com");
        if(!dns.Wait(1500))return null;
        var matches=web.Where(f=>dns.Result.Contains(f.Peer)).GroupBy(f=>new { f.Peer,f.Local })
                       .OrderByDescending(g=>g.Count()).ToList();
        if(matches.Count==0)return null;
        var best=matches.First();
        var target=Route.SystemPath();
        target.Origin=Evidence.Target;
        target.Peer=best.Key.Peer;
        target.Local=best.Key.Local;
        target.Source=Adapter(target.Local);
        target.Connections=best.Count();
        target.Multiple=matches.Select(g=>g.Key.Local).Distinct().Count()>1;
        return target;
      }catch{return null;}
    }
    public static List<Route> Candidates(bool forRepair=false) {
      var ids=new HashSet<int>();
      try{foreach(var p in Process.GetProcessesByName("codex")) using(p)ids.Add(p.Id);}catch{}
      return Collect(ids,forRepair);
    }
    internal static List<Route> Collect(HashSet<int> clients,bool forRepair=false) {
      var listening=new List<Route>();
      var flows=new List<Flow>();
      foreach(int family in new[]{2,23})try{ReadTable(family,listening,clients,flows);}catch{}
      var target=MatchTarget(flows);
      if(target!=null && !forRepair) {
        // 目标 IP 匹配与本机活动端口同时出现时，无法据此断定每个对话都用同一条线路。
        if(flows.Any(f=>IPAddress.IsLoopback(f.Peer) && listening.Any(r=>r.Port==f.Port &&
            (r.Host==f.Peer.ToString() || (r.Wildcard && r.Host.Contains(":")==f.Peer.ToString().Contains(":"))))))
          target.Multiple=true;
        return new List<Route>{target};
      }
      var config=Settings();
      var hits=new List<Route>();
      // 只验证 Codex 已连的回环端口。不把碰巧占用常见端口的陌生程序当成代理。
      foreach(var group in flows.Where(f=>IPAddress.IsLoopback(f.Peer)).GroupBy(f=>new{f.Peer,f.Port})){
        string host=group.Key.Peer.ToString();
        var owner=listening.Where(r=>r.Port==group.Key.Port)
           .OrderByDescending(r=>r.Host==host)
           .FirstOrDefault(r=>r.Host==host || (r.Wildcard && r.Host.Contains(":")==host.Contains(":")));
        if(owner==null)continue;
        var match=config.FirstOrDefault(r=>r.Port==owner.Port && r.Host==host);
        hits.Add(new Route {Host=host,Port=owner.Port,Owner=owner.Owner,Source=owner.Source,
          Type=match==null?owner.Type:match.Type,Origin=Evidence.Connected,Connections=group.Count(),
          Known=match!=null || ProxyProgram(owner.Source)});
      }
      // 明确配置的局域网代理也可以由 Codex 的已有连接佐证。
      foreach(var r in config){
        IPAddress peer;
        if(IPAddress.TryParse(r.Host,out peer) && !IPAddress.IsLoopback(peer)){
          int count=flows.Count(f=>f.Peer.Equals(peer) && f.Port==r.Port);
          if(count>0){r.Origin=Evidence.Connected;r.Known=true;r.Connections=count;hits.Add(r);}
        }
      }
      hits=hits.GroupBy(r=>r.Address).Select(g=>g.First()).OrderByDescending(r=>r.Known)
               .ThenByDescending(r=>r.Connections).ThenBy(r=>r.Address).ToList();
      foreach(var r in hits)r.Multiple=hits.Count>1;
      var result=new List<Route>(hits);
      foreach(var r in config){
        var owner=listening.FirstOrDefault(p=>p.Address==r.Address);
        if(owner!=null){r.Owner=owner.Owner;r.Source=owner.Source;}
        result.Add(r);
      }
      int[] common={7890,10809,10808,1080,7891,2080,2081,1087,1086,7897,7892,1081,10810};
      foreach(var r in listening.Where(p=>ProxyProgram(p.Source))
               .OrderBy(p=>common.Contains(p.Port)?0:p.Port>=9090&&p.Port<=9099?2:1)
               .ThenBy(p=>p.Host=="127.0.0.1"?0:1).ThenBy(p=>p.Port)){
        r.Origin=Evidence.Program;
        result.Add(r);
      }
      if(forRepair && target!=null)result.Add(target);
      else if(config.Count==0) {
        var fallback=Route.SystemPath();fallback.Origin=Evidence.System;result.Add(fallback);
      }
      return result.GroupBy(r=>r.Address).Select(g=>g.First()).Take(12).ToList();
    }
  }

  public class Reading {
    public Route Via;
    public DateTime Time=DateTime.Now;
    public int Tunnel=-1, Tls=-1, First=-1, Status=0;
    public string Error="", ExitIP="", Region="";
    public bool ProxySeen=false;
    internal string Plan;
    internal DateTime Recheck;
    public bool ProtocolVerified;
    public bool SameInterface;
    public string EvidenceText {
      get{
        if(Via.Origin==Evidence.Target && !SameInterface)return "Codex 目标地址匹配  ·  测试网卡未确认";
        if(Via.Origin==Evidence.Target && Via.Multiple)return "Codex 有多条候选线路  ·  本次按目标地址测试";
        if(Via.Origin==Evidence.Connected && !ProtocolVerified)return "Codex 已连接该端口  ·  代理协议未确认";
        return Via.Basis;
      }
    }
    public bool Matched {
      get { return !Via.Multiple && ((Via.Origin==Evidence.Target && SameInterface) ||
                                   (Via.Origin==Evidence.Connected && ProtocolVerified)); }
    }
    public bool Good { get {return Status==200 && Tls>=0 && First>=0 && ExitIP.Length>0 && Error.Length==0;} }
    public bool Stable { get {return Good && Tls<=1200 && Tunnel<=1200 && First<=1200;} }
    public string State {
      get {
        if(Error.Length>0) return Error;
        if(Status!=200) return "HTTP "+Status;
        if(ExitIP.Length==0)return "响应内容异常";
        if(Tunnel>1200)return "建连偏慢";
        if(First>1200)return "首字节慢";
        return Stable?"小请求通过":"握手偏慢";
      }
    }
  }

  public static class Probe {
    const string Target="chatgpt.com";
    static readonly byte[] crlf={13,10,13,10};
    static void Send(Stream s,byte[] b){s.Write(b,0,b.Length);}
    static void Send(Stream s,string str){Send(s,Encoding.ASCII.GetBytes(str));}
    static byte[] ReadN(Stream s,int n) {
      var data=new byte[n];
      for(int i=0;i<n;){
        int j=s.Read(data,i,n-i);
        if(j<1) throw new EndOfStreamException();
        i+=j;
      }
      return data;
    }
    static void ConnectHttp(Stream s,Reading r) {
      Send(s,"CONNECT "+Target+":443 HTTP/1.1\r\nHost: "+Target+":443\r\n\r\n");
      var data=new byte[16384];
      int match=0, n=0;
      while(n<data.Length) {
        int c=s.ReadByte();
        if(c<0) throw new EndOfStreamException();
        if(n==0 && c!='H') throw new InvalidDataException();
        data[n++]=(byte)c;
        match=(c==crlf[match])?match+1:(c==13?1:0);
        if(match==4)break;
      }
      if(match!=4) throw new InvalidDataException();
      var status=Regex.Match(Encoding.ASCII.GetString(data,0,n),@"^HTTP/1\.[01] (\d{3})");
      if(!status.Success) throw new InvalidDataException();
      int code=Int32.Parse(status.Groups[1].Value);
      if(code==407 || code==502 || code==503 || code==504)r.ProxySeen=true;
      r.ProtocolVerified=code==407 || (code==200 && Regex.IsMatch(Encoding.ASCII.GetString(data,0,n),@"^HTTP/1\.[01] 200 Connection established",RegexOptions.IgnoreCase));
      if(code!=200) {
        r.Error=(code==407?"代理需要认证":"代理返回 "+code);
        throw new InvalidDataException();
      }
    }
    static void ConnectSocks(Stream s,Reading r) {
      Send(s,new byte[]{5,1,0});
      byte[] hello=ReadN(s,2);
      if(hello[0]!=5) throw new InvalidDataException();
      r.ProxySeen=true;r.ProtocolVerified=true;
      if(hello[1]!=0){r.Error="代理需要认证";throw new InvalidDataException();}
      byte[] name=Encoding.ASCII.GetBytes(Target);
      Send(s,new byte[]{5,1,0,3,(byte)name.Length}.Concat(name).Concat(new byte[]{1,187}).ToArray());
      byte[] header=ReadN(s,4);
      if(header[0]!=5 || header[1]!=0){r.Error="代理连接被拒";throw new InvalidDataException();}
      int count=header[3]==1?4:header[3]==4?16:header[3]==3?ReadN(s,1)[0]:-1;
      if(count<0) throw new InvalidDataException();
      ReadN(s,count+2);
    }
    static void Trace(SslStream ssl,Reading r) {
      var watch=Stopwatch.StartNew();
      Send(ssl,"GET /cdn-cgi/trace HTTP/1.1\r\nHost: "+Target+"\r\nUser-Agent: LinkMeter/2.2\r\nAccept: text/plain\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n");
      byte[] b=new byte[16384]; int n=0;
      while(n<b.Length){
        int got=ssl.Read(b,n,b.Length-n);
        if(got==0) break;
        if(n==0) r.First=(int)watch.ElapsedMilliseconds;
        n+=got;
        string text=Encoding.ASCII.GetString(b,0,n);
        int offset=text.IndexOf("\r\n\r\n",StringComparison.Ordinal);
        if(offset<0) continue;
        var status=Regex.Match(text,@"^HTTP/1\.[01] (\d{3})");
        if(!status.Success) throw new InvalidDataException();
        r.Status=Int32.Parse(status.Groups[1].Value);
        if(r.Status!=200) return;
        string body=text.Substring(offset+4);
        var ip=Regex.Match(body,@"(?m)^ip=([a-fA-F0-9:.]+)\r?$");
        var loc=Regex.Match(body,@"(?m)^loc=([A-Z]{2})\r?$");
        IPAddress parsed;
        if(ip.Success && IPAddress.TryParse(ip.Groups[1].Value,out parsed))r.ExitIP=parsed.ToString();
        if(loc.Success) r.Region=loc.Groups[1].Value;
        if(r.ExitIP.Length>0 && loc.Success) return;
        var len=Regex.Match(text.Substring(0,offset),@"(?im)^content-length:\s*(\d+)");
        if(len.Success && body.Length>=int.Parse(len.Groups[1].Value)) break;
        if(body.EndsWith("\r\n0\r\n\r\n")) break;
      }
      if(r.Status==0) throw new EndOfStreamException();
    }
    public static Reading Measure(Route route,CancellationToken cancel,bool discovery) {
      var r=new Reading{ Via=route };
      string stage="连接";
      using(var client=new TcpClient(route.Peer!=null?route.Peer.AddressFamily:route.Host.Contains(":")?AddressFamily.InterNetworkV6:AddressFamily.InterNetwork))
      using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel))
      using(deadline.Token.Register(()=>client.Close())) {
        try {
          cancel.ThrowIfCancellationRequested();
          deadline.CancelAfter(discovery?2200:6500);
          var t=Stopwatch.StartNew();
          client.NoDelay=true;
          if(route.Peer!=null){
            client.Connect(route.Peer,route.Port);
            r.SameInterface=((IPEndPoint)client.Client.LocalEndPoint).Address.Equals(route.Local);
          } else client.Connect(route.Host,route.Port);
          using(var stream=client.GetStream()) {
            stage="代理隧道";
            if(!route.Direct){
              if(route.Type=="SOCKS5") ConnectSocks(stream,r); else ConnectHttp(stream,r);
            }
            r.ProxySeen=true;
            r.Tunnel=(int)t.ElapsedMilliseconds;
            stage="TLS 握手";
            deadline.CancelAfter(10000);
            using(var ssl=new SslStream(stream,false)){
              t.Restart();
              ssl.AuthenticateAsClient(Target,null,SslProtocols.None,false);
              r.Tls=(int)t.ElapsedMilliseconds;
              if(!route.Direct)r.ProtocolVerified=true;
              stage="首字节";
              deadline.CancelAfter(8500);
              Trace(ssl,r);
            }
          }
        } catch(Exception ex) {
          if(cancel.IsCancellationRequested)throw new OperationCanceledException(cancel);
          if(r.Error.Length==0) {
            if(deadline.IsCancellationRequested) r.Error=stage+"超时";
            else if(stage=="TLS 握手" && ex is ArgumentException) r.Error="TLS 参数错误";
            else if(ex is SocketException) r.Error=stage+"失败";
            else if(ex is AuthenticationException) r.Error="TLS 验证失败";
            else if(ex is EndOfStreamException) r.Error=stage+"中断";
            else r.Error=stage+"失败";
          }
        }
      }
      return r;
    }
    // 每轮重新读本机状态。只有候选端点和所属进程均未改变时，才复用上轮验证过的协议。
    public static Reading Auto(CancellationToken token,Action<Route> checking,Reading previous) {
      return Sample(token,checking,previous,Discover.Candidates());
    }
    internal static Reading Sample(CancellationToken token,Action<Route> checking,Reading previous,List<Route> routes){
      token.ThrowIfCancellationRequested();
      string signature=String.Join("\n",routes.Select(r=>r.Origin+"|"+r.Key+"|"+r.Multiple));
      Reading result=null;
      if(previous!=null && previous.Plan==signature && DateTime.UtcNow<previous.Recheck &&
         (previous.ProxySeen || previous.Via.Direct)){
        var same=routes.FirstOrDefault(r=>r.Origin==previous.Via.Origin && r.Address==previous.Via.Address);
        if(same!=null) {
          if(same.Type!=previous.Via.Type)same=same.Other();
          result=Measure(same,token,false);
          result.Recheck=previous.Recheck;
        }
      }
      if(result==null){
        result=Find(token,checking,routes);
        if(result!=null)result.Recheck=result.Matched ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(30);
      }
      if(result!=null)result.Plan=signature;
      return result;
    }
    public static Reading Find(CancellationToken token,Action<Route> checking,List<Route> selected) {
      Reading fallback=null,linked=null;
      foreach(Route route in selected){
        token.ThrowIfCancellationRequested();
        // 已看到 Codex 用代理，故障时保留故障，避免拿另一条通畅线路替代。
        if(route.Origin!=Evidence.Connected && linked!=null)return linked;
        checking(route);
        Reading r=Measure(route,token,selected.Count>1 && !route.Direct);
        if(r.Good || route.Direct)return r;
        if(!r.ProxySeen && r.Error!="连接失败" && r.Error!="连接超时" && IPAddress.IsLoopback(ParseIP(route.Host))){
          Reading other=Measure(route.Other(),token,true);
          if(other.Good)return other;
          if(other.ProxySeen)r=other;
        }
        if(route.Origin==Evidence.Connected){
          if(r.ProxySeen || route.Known){
            if(!route.Multiple)return r;
            if(linked==null)linked=r;
          }
          continue;
        }
        if(fallback==null || (r.ProxySeen && !fallback.ProxySeen))fallback=r;
      }
      return linked??fallback;
    }
    static IPAddress ParseIP(string host) { IPAddress ip; return IPAddress.TryParse(host,out ip)?ip:IPAddress.Any; }
  }
}
