using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LinkMeter {
  public sealed class RepairIssue : Exception { public RepairIssue(string message):base(message){} }

  // Only touch unambiguous assignments. Preserve the original newline style and comments.
  internal static class Edit {
    static string Eol(string text) {return text.Contains("\r\n") ? "\r\n" : text.Contains("\n") ? "\n" : Environment.NewLine;}
    static List<string> Lines(string text) {
      if(text.Contains("\0") || text.Replace("\r\n","").Contains("\r"))throw new RepairIssue("文件编码或换行格式不受支持，已停止。");
      return text.Replace("\r\n","\n").Split('\n').ToList();
    }
    static void Append(List<string> lines,string value){
      if(lines[lines.Count-1]=="")lines.Insert(lines.Count-1,value);
      else lines.Add(value);
    }
    internal static string Config(string original){
      var lines=Lines(original);
      bool feature=false,root=true;
      int table=-1,key=-1;
      const string issue="配置里有复杂或重复的 features 写法，未自动覆盖。";
      for(int i=0;i<lines.Count;i++){
        string line=lines[i], s=line.TrimStart();
        if(s.StartsWith("#") || s.Length==0)continue;
        if(s.Contains("\"\"\"") || s.Contains("'''"))throw new RepairIssue("配置包含多行字符串，为保护原文已停止。");
        if(s.StartsWith("[")){
          root=false;
          feature=Regex.IsMatch(s,@"^\[\s*features\s*\]\s*(?:#.*)?$");
          if(feature){
            if(table>=0)throw new RepairIssue(issue);
            table=i;
          }else if(Regex.IsMatch(s,@"^\[\[?\s*['""]?features['""]?\s*\]"))throw new RepairIssue(issue);
          continue;
        }
        if(!root && !feature)continue;
        if(root && Regex.IsMatch(s,@"^['""]?features['""]?\s*="))throw new RepairIssue(issue);
        string path=feature?@"respect_system_proxy":@"features\s*\.\s*respect_system_proxy";
        var m=Regex.Match(line,@"^(\s*"+path+@"\s*=\s*)(true|false)(\s*(?:#.*)?)$");
        if(m.Success){
          if(key>=0)throw new RepairIssue(issue);
          key=i;
          lines[i]=m.Groups[1].Value+"true"+m.Groups[3].Value;
        }else if(Regex.IsMatch(s,feature?@"^['""]?respect_system_proxy\b":@"^['""]?features['""]?\s*\."))throw new RepairIssue(issue);
      }
      if(key<0){
        if(table<0){Append(lines,"[features]");Append(lines,"respect_system_proxy = true");}
        else lines.Insert(table+1,"respect_system_proxy = true");
      }
      return String.Join(Eol(original),lines);
    }

    internal static bool Local(Route r){
      IPAddress addr;
      return r!=null && (r.Type=="HTTP" || r.Type=="SOCKS5") && r.Port>0 && r.Port<=65535 &&
        IPAddress.TryParse(r.Host,out addr) && IPAddress.IsLoopback(addr);
    }
    internal static string Env(string original,Route route){
      if(!Local(route))throw new RepairIssue("只允许写入已验证的本机代理。");
      string url=(route.Type=="HTTP"?"http://":"socks5h://")+route.Address;
      var lines=Lines(original);
      var found=new Dictionary<int,Match>();
      var bypass=new List<string>();
      var keys=new HashSet<string>();
      for(int i=0;i<lines.Count;i++){
        var line=lines[i];
        if(Regex.IsMatch(line,@"^\s*(?:#|$)"))continue;
        // 不在跨行引号内部修改看起来像代理配置的文字。
        if(!Regex.IsMatch(line,@"^\s*(?:export\s+)?[A-Za-z_][A-Za-z0-9_.-]*\s*=\s*(?:""(?:\\.|[^""\\])*""|'[^']*'|[^'""#]*)(?:\s*#.*)?$") ||
           line.TrimEnd().EndsWith("\\"))throw new RepairIssue(".env 有复杂或跨行内容，未自动覆盖。");
        var m=Regex.Match(line,@"^(\s*(?:export\s+)?((?:HTTP|HTTPS|ALL|NO)_PROXY)\s*=\s*)(['""]?)([^#'""]*?)\3(\s*(?:#.*)?)$",RegexOptions.IgnoreCase);
        if(!m.Success) {
          if(Regex.IsMatch(line,@"(?i)^\s*(?:export\s+)?(?:HTTP|HTTPS|ALL|NO)_PROXY\b"))throw new RepairIssue(".env 有特殊代理配置，未覆盖。");
          continue;
        }
        string name=m.Groups[2].Value,v=m.Groups[4].Value.Trim();
        if(name.Equals("NO_PROXY",StringComparison.OrdinalIgnoreCase)){
          if(v.Contains("$"))throw new RepairIssue("NO_PROXY 使用变量引用，未覆盖。");
          foreach(string host in v.Split(',').Select(a=>a.Trim()).Where(a=>a.Length>0)){
            if(Regex.IsMatch(host,@"(?i)^(?:\*|(?:\*?\.)?(?:chatgpt\.com|com)(?::443)?)$"))
              throw new RepairIssue("NO_PROXY 设置了绕过 ChatGPT，已保留原设置。");
            if(!bypass.Contains(host,StringComparer.OrdinalIgnoreCase))bypass.Add(host);
          }
        }else if(v.Length>0 && !Local(Route.Parse(v,"existing"))){
          throw new RepairIssue("已有远程、认证或变量代理，未自动覆盖。");
        }
        keys.Add(name);found.Add(i,m);
      }
      foreach(string host in new[]{"localhost","127.0.0.1","::1"})
        if(!bypass.Contains(host,StringComparer.OrdinalIgnoreCase))bypass.Add(host);
      string skip=String.Join(",",bypass);
      foreach(var pair in found){
        var g=pair.Value.Groups;
        string val=g[2].Value.Equals("NO_PROXY",StringComparison.OrdinalIgnoreCase)?skip:url;
        lines[pair.Key]=g[1].Value+g[3].Value+val+g[3].Value+g[5].Value;
      }
      foreach(string name in new[]{"HTTP_PROXY","HTTPS_PROXY","http_proxy","https_proxy","NO_PROXY","no_proxy"})
        if(!keys.Contains(name))Append(lines,name+"="+(name.StartsWith("NO_",StringComparison.OrdinalIgnoreCase)?skip:url));
      return String.Join(Eol(original),lines);
    }
  }

  // 一个 CODEX_HOME 对应一份还原记录。加密保存原文和此次写入内容，不保存会话或账号文件。
  internal sealed class Files {
    readonly string home,backup;
    internal readonly string[] paths;
    readonly byte[][] current,original;
    static readonly UTF8Encoding utf=new UTF8Encoding(false,true);
    const int Limit=2097152;
    static void Guard(string path){
      if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new RepairIssue("配置路径包含链接，已停止写入。");
    }
    static byte[] Read(string path){
      if(Directory.Exists(path))throw new RepairIssue("配置路径指向目录，无法更新。");
      if(!File.Exists(path))return null;
      Guard(path);
      if(new FileInfo(path).Length>Limit)throw new RepairIssue("配置文件过大，已停止写入。");
      return File.ReadAllBytes(path);
    }
    static bool Same(byte[] a,byte[] b){return a==b || (a!=null && b!=null && a.SequenceEqual(b));}
    static string Text(byte[] b){return b==null?"":utf.GetString(b).TrimStart('\uFEFF');}
    static byte[] Encode(byte[] was,string text){
      if(text==Text(was))return was;
      return utf.GetBytes((was!=null && utf.GetString(was).StartsWith("\uFEFF",StringComparison.Ordinal)?"\uFEFF":"")+text);
    }
    static void Write(string path,byte[] was,byte[] next){
      if(Same(was,next))return;
      if(!Same(Read(path),was))throw new RepairIssue("检测到同时编辑，已停止覆盖。");
      if(next==null){File.Delete(path);return;}
      string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
      try{
        using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
          output.Write(next,0,next.Length);output.Flush(true);
        }
        if(!Same(Read(path),was))throw new RepairIssue("文件有新改动，已停止覆盖。");
        if(was==null)File.Move(tmp,path);else File.Replace(tmp,path,null);
      }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static string Home(){
      string path=Environment.GetEnvironmentVariable("CODEX_HOME");
      if(String.IsNullOrWhiteSpace(path))path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
      if(!Regex.IsMatch(path,@"^[a-zA-Z]:[\\/]+") || !Directory.Exists(path))throw new RepairIssue("未找到本机配置目录，请先启动 Codex。");
      path=Path.GetFullPath(path).TrimEnd('\\','/');
      if(path.Length<4 || new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)
        throw new RepairIssue("只支持本机磁盘上的 Codex 配置。");
      for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)Guard(d.FullName);
      return path;
    }
    internal static string Origin(){
      return String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CODEX_HOME"))?"默认目录":"CODEX_HOME";
    }
    static string FileStatus(string path){
      try{
        var attr=File.GetAttributes(path);
        if((attr&FileAttributes.Directory)!=0)return "是目录";
        if((attr&FileAttributes.ReparsePoint)!=0)return "是链接";
        if((attr&FileAttributes.Hidden)!=0)return "已隐藏";
        return new FileInfo(path).Length>0?"存在":"空文件";
      }catch(FileNotFoundException){return "缺失";}
       catch(DirectoryNotFoundException){return "缺失";}
       catch{return "不可读";}
    }
    internal static string Status(){
      try{
        string dir=Home();
        return Origin()+"   ·   .env "+FileStatus(Path.Combine(dir,".env"))+"   ·   config.toml "+FileStatus(Path.Combine(dir,"config.toml"));
      }catch{return Origin()+"   ·   配置目录不存在或不可用";}
    }
    internal void ConfirmSaved(byte[][] plan){
      if(!String.Equals(Home(),home,StringComparison.OrdinalIgnoreCase))
        throw new RepairIssue("配置目录已变化，请点「打开目录」核对后重试。");
      for(int i=0;i<paths.Length;i++){
        var saved=Read(paths[i]);
        if(!Same(saved,plan[i])){
          string name=Path.GetFileName(paths[i]);
          throw new RepairIssue("复检后 "+name+(saved==null?" 缺失":" 已变化")+"，请打开目录核对。");
        }
      }
    }
    static string Store(string home){
      string id;
      using(var hash=SHA256.Create())id=BitConverter.ToString(hash.ComputeHash(utf.GetBytes(home.ToUpperInvariant()))).Replace("-","");
      return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexLinkMeter",id+".bin");
    }
    internal static bool CanRestore(){try{return File.Exists(Store(Home()));}catch{return false;}}
    internal const string LockedMessage="已有还原记录，重新配置前请先点「一键还原」。";
    internal Files(){
      home=Home();backup=Store(home);
      paths=new[]{Path.Combine(home,"config.toml"),Path.Combine(home,".env")};
      current=paths.Select(Read).ToArray();original=(byte[][])current.Clone();
      if(!File.Exists(backup))return;
      Guard(Path.GetDirectoryName(backup));Guard(backup);
      if(new FileInfo(backup).Length>Limit*7)throw new RepairIssue("还原记录异常，未修改配置。");
      var plain=ProtectedData.Unprotect(File.ReadAllBytes(backup),null,DataProtectionScope.CurrentUser);
      using(var input=new BinaryReader(new MemoryStream(plain),utf)){
        if(input.ReadString()!="CLM1" || !String.Equals(home,input.ReadString(),StringComparison.OrdinalIgnoreCase))
          throw new RepairIssue("还原记录与当前目录不符。");
        for(int i=0;i<2;i++){
          var baseline=Unpack(input);var before=Unpack(input);var after=Unpack(input);
          if(Same(current[i],after) || Same(current[i],before) || Same(current[i],baseline))original[i]=baseline;
          else if(Same(baseline,after) && Same(before,after))original[i]=current[i];
          else original[i]=KeepAdditions(i,baseline,after,current[i]);
        }
      }
    }
    // Codex 可能把新项目追加到配置末尾。保留追加项，不覆盖外部改写。
    static byte[] KeepAdditions(int i,byte[] baseline,byte[] after,byte[] now){
      if(after!=null && now!=null && now.Length>after.Length && now.Take(after.Length).SequenceEqual(after)){
        string extra=utf.GetString(now,after.Length,now.Length-after.Length);
        if((Text(after).EndsWith("\n") || extra.StartsWith("\n") || extra.StartsWith("\r\n")) &&
           (i==0 ? Regex.IsMatch(extra,@"^\s*\[(?!\s*features\b)") :
           !Regex.IsMatch(extra,@"(?im)^\s*(?:export\s+)?(?:http|https|all|no)_proxy\s*="))){
          string prev=Text(baseline);
          return Encode(baseline,prev+(prev.Length>0 && !prev.EndsWith("\n") && !extra.StartsWith("\n") && !extra.StartsWith("\r")?"\r\n":"")+extra);
        }
      }
      throw new RepairIssue((i==0?"config.toml":".env")+" 在修复后有其他改动，已保留文件和还原记录。");
    }
    static byte[] Unpack(BinaryReader r){
      int n=r.ReadInt32();if(n==-1)return null;
      if(n<0 || n>Limit)throw new InvalidDataException();
      var data=r.ReadBytes(n);if(data.Length!=n)throw new InvalidDataException();
      return data;
    }
    void Record(byte[][] next){
      string dir=Path.GetDirectoryName(backup);
      Directory.CreateDirectory(dir);Guard(dir);
      byte[] data;
      using(var output=new MemoryStream()){
        using(var w=new BinaryWriter(output,utf,true)){
          w.Write("CLM1");w.Write(home);
          for(int i=0;i<2;i++)foreach(var bytes in new[]{original[i],current[i],next[i]}){
            if(bytes!=null && bytes.Length>Limit)throw new RepairIssue("配置过大，已停止。");
            w.Write(bytes==null?-1:bytes.Length);if(bytes!=null)w.Write(bytes);
          }
        }
        data=ProtectedData.Protect(output.ToArray(),null,DataProtectionScope.CurrentUser);
      }
      if(File.Exists(backup))Guard(backup);
      var previous=File.Exists(backup)?File.ReadAllBytes(backup):null;
      Write(backup,previous,data);
      if(!Same(File.ReadAllBytes(backup),data))throw new RepairIssue("无法验证还原记录，未改配置。");
    }
    internal byte[][] Plan(Route r){
      var next=(byte[][])current.Clone();
      next[0]=Encode(current[0],Edit.Config(Text(current[0])));
      if(r!=null)next[1]=Encode(current[1],Edit.Env(Text(current[1]),r));
      else if(Regex.IsMatch(Text(current[1]),@"(?im)^\s*(?:export\s+)?(?:http|https|all)_proxy\s*="))
        throw new RepairIssue("已有代理配置，但本次没找到可用端口，请启动代理后重试。");
      return next;
    }
    internal bool Changes(byte[][] next,int i){return !Same(current[i],next[i]);}
    internal void Restore(){
      if(!File.Exists(backup))throw new RepairIssue("本机暂无可还原的修改。");
      Commit(original,null,true);
    }
    internal bool Commit(byte[][] next,Func<bool> verify,bool restore=false){
      if(!restore && File.Exists(backup))throw new RepairIssue(LockedMessage);
      if(Home()!=home || paths.Where((p,i)=>!Same(Read(p),current[i])).Any())throw new RepairIssue("检查期间配置已更新，请重试。");
      if(!Changes(next,0) && !Changes(next,1)){
        if(restore)File.Delete(backup);
        else{
          // 已匹配的配置也只确认一次。还原时仅解除锁定，不重写现有文件。
          if(verify!=null && !verify())throw new RepairIssue("配置已匹配，复检未通过，未锁定。");
          Record(next);
        }
        return false;
      }
      Record(next);
      int written=0;
      try{
        for(int i=0;i<2;i++){Write(paths[i],current[i],next[i]);written++;}
        if(paths.Where((p,i)=>!Same(Read(p),next[i])).Any())throw new IOException();
        if(verify!=null && !verify())throw new RepairIssue("Codex 复检未通过，已撤回这次修改。");
      }catch{
        try{
          for(int i=written-1;i>=0;i--)Write(paths[i],next[i],current[i]);
          if(Same(original[0],current[0]) && Same(original[1],current[1]))File.Delete(backup);
        }catch{throw new RepairIssue("撤回未完成。请退出 Codex，再点一键还原。");}
        throw;
      }
      if(restore)File.Delete(backup);
      return true;
    }
  }

  internal static class Repair {
    // 只有已通过目标站 TLS、内容校验且仍属于原监听进程的本机端口，才可进入写入计划。
    static bool StillHere(Route route){
      return route.Owner>0 && Discover.Listeners().Any(p=>p.Owner==route.Owner && p.Port==route.Port &&
         (p.Host==route.Host || p.Wildcard && p.Host.Contains(":")==route.Host.Contains(":")));
    }
    static Route SelectProxy(List<Route> manual){
      var ports=Discover.Listeners();
      var choices=manual??Discover.Candidates(true);
      var allowed=new List<Route>();
      foreach(var item in choices.Where(Edit.Local)){
        var listener=ports.FirstOrDefault(p=>p.Port==item.Port &&
          (p.Host==item.Host || p.Wildcard && p.Host.Contains(":")==item.Host.Contains(":")));
        if(listener==null || item.Owner!=0 && item.Owner!=listener.Owner)continue;
        if(item.Origin==Evidence.Connected && !item.Known && item.Multiple && manual==null)continue;
        var r=new Route{Host=item.Host,Port=item.Port,Source=listener.Source,Owner=listener.Owner,Type=item.Type,Origin=item.Origin};
        allowed.Add(r);
      }
      using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(25))){
        foreach(var group in allowed.Take(10).GroupBy(r=>r.Origin)){
          var passed=new List<Route>();
          foreach(var candidate in group){
            var read=Probe.Find(stop.Token,x=>{},new List<Route>{candidate});
            if(read!=null && read.Good && read.ProtocolVerified && StillHere(read.Via)){
              passed.Add(read.Via);
              if(manual!=null && passed.Count==1 && candidate.Type=="HTTP")break;
            }
          }
          if(passed.Count==0)continue;
          if(passed.Select(p=>p.Owner).Distinct().Count()>1)
            throw new RepairIssue("有多个可用代理，请用「按软件选」指定一个再修复。");
          return passed.OrderBy(r=>r.Type=="HTTP"?0:1).First();
        }
      }
      if(manual!=null && !manual.Any(p=>p.Direct))throw new RepairIssue("所选本机代理验证失败，未修改。");
      if(manual==null && choices.Any(r=>r.Origin==Evidence.Config || r.Origin==Evidence.Connected && r.Known))
        throw new RepairIssue("本机代理没有通过测试，请检查端口或用「按软件选」。");
      var system=choices.FirstOrDefault(r=>r.Direct);
      if(system==null || !Probe.Measure(system,CancellationToken.None,false).Good)
        throw new RepairIssue("没有验证通过的线路，未写入配置。");
      return null;
    }
    internal static string Execute(bool restore,List<Route> manual,Action<string> progress){
      using(var mutex=new Mutex(false,@"Local\CodexLinkMeter-v22-Config")){
        try{if(!mutex.WaitOne(0))throw new RepairIssue("另一个窗口正在处理配置，请稍候。");}
        catch(AbandonedMutexException){}
        try{
          if(!restore && Files.CanRestore())throw new RepairIssue(Files.LockedMessage);
          var files=new Files();
          if(restore){files.Restore();return "已还原到首次修复前的配置，重开 Codex 生效。";}
          progress("正在验证本机端口和代理协议…");
          var route=SelectProxy(manual);
          var next=files.Plan(route);
          string name=route==null?"系统网络":route.Type+" "+route.Port;
          progress(name+"  ·  正在检查 Codex 的 HTTP 和 WebSocket…");
          var doctor=new Doctor();
          bool healthy=doctor.Check(false),hadSocket=doctor.SocketOk;
          if(!files.Changes(next,0) && !files.Changes(next,1)){
            if(!healthy)throw new RepairIssue("配置已匹配，未锁定 · "+doctor.Last);
            if(route!=null && !StillHere(route))throw new RepairIssue("本机代理已切换，请重新修复。");
            files.ConfirmSaved(next);
            files.Commit(next,null);
            return (route==null?"系统网络 · 不写 .env":"两份配置均已匹配")+" · "+doctor.Last;
          }
          if(files.Changes(next,0)){
            progress("正在临时测试系统代理支持，尚未写入…");
            bool tested=doctor.Check(true);
            if((!tested && (healthy || !files.Changes(next,1))) || (hadSocket && !doctor.SocketOk))
              throw new RepairIssue("临时测试未通过，未写入  ·  "+doctor.Last);
          }
          if(route!=null && !StillHere(route))throw new RepairIssue("本机代理已切换，请重新修复。");
          progress("已备好还原方案，正在保存并复检…");
          files.Commit(next,()=>{
            try{return doctor.Check(false) && (!hadSocket || doctor.SocketOk) && (route==null || StillHere(route));}catch{return false;}
          });
          files.ConfirmSaved(next);
          string saved=route==null?"仅更新 config.toml，未写 .env":"已确认 .env 和 config.toml";
          if(!doctor.SocketOk)return saved+" · "+doctor.Last;
          return saved+" · 复检通过，重开 Codex 生效。";
        }finally{mutex.ReleaseMutex();}
      }
    }
  }
}
