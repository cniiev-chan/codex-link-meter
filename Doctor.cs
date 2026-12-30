using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace LinkMeter {
  // Use an OpenAI-signed backend. Never launch a program found in the download directory.
  internal sealed class Doctor {
    readonly string exe;
    readonly bool networkOnly;
    internal string Last="";
    internal bool SocketOk;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct FileInfoW {public uint size;public string path;public IntPtr handle,known;}
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {
      public uint size;public IntPtr policy,sip;public uint ui,revocation,choice;
      public IntPtr info;public uint stateAction;public IntPtr state,url;public uint flags,context;public IntPtr settings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true,PreserveSig=true)]
    static extern int WinVerifyTrust(IntPtr hwnd,ref Guid action,ref TrustData data);
    static bool Trusted(string path){
      try{
        if(!File.Exists(path) || !Regex.IsMatch(path,@"^[a-zA-Z]:\\") ||
           new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)return false;
        var id=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file=new FileInfoW{size=(uint)Marshal.SizeOf(typeof(FileInfoW)),path=path};
        var trust=new TrustData{size=(uint)Marshal.SizeOf(typeof(TrustData)),ui=2,choice=1,flags=0x1000};
        trust.info=Marshal.AllocHGlobal((int)file.size);
        try{
          Marshal.StructureToPtr(file,trust.info,false);
          if(WinVerifyTrust(new IntPtr(-1),ref id,ref trust)!=0)return false;
        }finally{
          Marshal.DestroyStructure(trust.info,typeof(FileInfoW));Marshal.FreeHGlobal(trust.info);
        }
        using(var cert=new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
          return Regex.IsMatch(cert.GetNameInfo(X509NameType.SimpleName,false),@"^OpenAI(?:[ ,.]|$)",RegexOptions.IgnoreCase);
      }catch{return false;}
    }
    static IEnumerable<string> Candidates(){
      var files=new List<string>();
      foreach(var p in Process.GetProcessesByName("codex")){
        using(p)try{files.Add(p.MainModule.FileName);}catch{}
      }
      string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenAI","Codex","bin");
      try{
        if(Directory.Exists(root)){
          files.Add(Path.Combine(root,"codex.exe"));
          files.AddRange(Directory.GetDirectories(root).Select(s=>Path.Combine(s,"codex.exe"))
                         .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).Take(3));
        }
      }catch{}
      foreach(var raw in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
        try{
          string dir=raw.Trim().Trim('"');
          if(Regex.IsMatch(dir,@"^[A-Za-z]:\\"))files.Add(Path.Combine(dir,"codex.exe"));
        }catch{}
      }
      return files.Distinct(StringComparer.OrdinalIgnoreCase);
    }
    string Run(string args,int seconds){
      var start=new ProcessStartInfo(exe,args){
        WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false,CreateNoWindow=true,
        RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true
      };
      start.EnvironmentVariables["NO_COLOR"]="1";
      using(var job=Process.Start(start)){
        job.StandardInput.Close();
        var stdout=job.StandardOutput.ReadToEndAsync();
        var stderr=job.StandardError.ReadToEndAsync();
        if(!job.WaitForExit(seconds*1000)){
          try{job.Kill();}catch{} // 只终止本工具发起的本次诊断
          throw new RepairIssue("内置诊断超时，请检查代理后重试。");
        }
        if(!Task.WaitAll(new Task[]{stdout,stderr},2500))throw new RepairIssue("未能读取内置诊断结果。");
        return stdout.Result+"\n"+stderr.Result;
      }
    }
    internal Doctor(){
      exe=Candidates().FirstOrDefault(Trusted);
      if(exe==null)throw new RepairIssue("未找到签名有效的 Codex 后端，请先打开官方桌面版。");
      if(!Regex.IsMatch(Run("features list",10),@"(?mi)^\s*respect_system_proxy\s+.*\b(true|false)\s*$"))
        throw new RepairIssue("当前版本未识别系统代理选项，请检查 Codex 版本和配置。");
      string help=Run("doctor --help",10);
      if(!help.Contains("--summary"))throw new RepairIssue("未找到兼容的 Codex doctor，未自动修改。");
      networkOnly=help.Contains("--network-only");
    }
    internal bool Check(bool temporary){
      string args=(temporary?"-c features.respect_system_proxy=true ":"")+"doctor --summary"+
                  (networkOnly?" --network-only --ascii --no-color":"");
      string output=Run(args,35);
      bool http=Regex.IsMatch(output,@"(?im)^\s*(?:\[ok\]|[✓✔])\s*reachability\b") ||
                Regex.IsMatch(output,@"(?i)active provider endpoints are reachable over HTTP");
      bool ws=Regex.IsMatch(output,@"(?im)^\s*(?:\[ok\]|[✓✔])\s*websocket\b|websocket\s+connected \(HTTP 101");
      bool wsFail=Regex.IsMatch(output,@"(?im)^\s*(?:\[fail\]|\[!!\]|\[xx\]|[✗×])\s*websocket\b|websocket\s+(?:failed|error|timed out)");
      Last="HTTP "+(http?"通过":"未通过")+" · WebSocket "+(ws?"通过":wsFail?"异常":"未确认");
      SocketOk=ws && !wsFail;
      // 部分未登录或不支持 WebSocket 的环境只会产生警告，不能把它当作 HTTP 失败。
      return http && !Regex.IsMatch(output,@"(?im)^\s*(?:\[fail\]|\[xx\]|[✗×])\s*(?:network|config|websocket|reachability)\b");
    }
  }
}
