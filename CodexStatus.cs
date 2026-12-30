using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;

[assembly:DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace LinkMeter {
  // 只返回时间和事件计数。不开启网络请求，不读取会话文件，不导出日志原文。
  public sealed class CodexStatus {
    const string Sqlite = "winsqlite3.dll";
    [DllImport(Sqlite, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] name,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Sqlite, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int bytes,out IntPtr st,IntPtr tail);
    [DllImport(Sqlite, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr st);
    [DllImport(Sqlite, CallingConvention=CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr st,int col);
    [DllImport(Sqlite, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr st);
    [DllImport(Sqlite, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Sqlite, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);

    public bool Available;
    public int Retries, ModelTimeouts, Opened, Pending, Recovered, LargeRequests, Closed;
    public int HttpCode;
    public long HttpTime;
    public long LastOutput, LastRetry, LastLarge, LastWs, Timestamp;
    public string Missing="等待本机日志";
    static long Epoch(){return DateTimeOffset.UtcNow.ToUnixTimeSeconds();}
    static byte[] Utf8(string s){return Encoding.UTF8.GetBytes(s+"\0");}
    public static CodexStatus Read(){return ReadAt(Epoch());}
    internal static CodexStatus ReadAt(long now) {
      var result=new CodexStatus { Timestamp=now };
      IntPtr db=IntPtr.Zero,st=IntPtr.Zero;
      try {
        var path=Environment.GetEnvironmentVariable("CODEX_HOME");
        if(String.IsNullOrWhiteSpace(path))path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        if(!Path.IsPathRooted(path)||path.StartsWith(@"\\") || !Path.IsPathRooted(Path.GetFullPath(path)))return result;
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).DriveType==DriveType.Network) return result;
        string file=Path.Combine(path,"logs_2.sqlite");
        if(!File.Exists(file)){result.Missing="未发现本机 Codex 日志";return result;}
        result.Missing="日志暂不可读";
        if(sqlite3_open_v2(Utf8(file),out db,1,IntPtr.Zero)!=0)return result;
        sqlite3_busy_timeout(db,130);
        // 按会话分开比较，不能把另一条对话的输出当作恢复。
        string query=@"WITH ev AS (
          SELECT ts, ts_nanos, thread_id,
            CASE WHEN target='codex_core::responses_retry' AND instr(feedback_log_body,'http_status_code=')>0
              THEN CAST(substr(feedback_log_body,instr(feedback_log_body,'http_status_code=')+length('http_status_code='),3) AS INTEGER)
              ELSE 0 END http,
            CASE
             WHEN target='codex_core::responses_retry' AND level IN ('ERROR','WARN') THEN 1
             WHEN target='codex_core::stream_events_utils' AND (instr(feedback_log_body,'Output item item_type=')>0 OR instr(feedback_log_body,'from=""output_item_done""')>0) THEN 2
             WHEN target='codex_api::endpoint::responses_websocket' AND instr(feedback_log_body,'status=101')>0 THEN 3
             WHEN target='codex_models_manager::manager' AND instr(feedback_log_body,'timed out')>0 THEN 4
             WHEN target='codex_core::client' AND instr(feedback_log_body,'reason=""connection_closed""')>0 THEN 5
             WHEN target='codex_http_client::request' AND instr(feedback_log_body,'post_compression_bytes=')>0 AND
               CAST(substr(feedback_log_body,instr(feedback_log_body,'post_compression_bytes=')+length('post_compression_bytes='),14) AS INTEGER)>=8000000 THEN 6
             ELSE 0 END k
          FROM logs WHERE ts BETWEEN "+(now-600)+" AND "+now+@" AND target IN
          ('codex_core::responses_retry','codex_core::stream_events_utils','codex_api::endpoint::responses_websocket',
           'codex_models_manager::manager','codex_core::client','codex_http_client::request'))
          SELECT SUM(k=1),MAX(CASE WHEN k=1 THEN ts*1000000000+ts_nanos END),MAX(CASE WHEN k=2 THEN ts*1000000000+ts_nanos END),
            SUM(k=3),SUM(k=4),SUM(k=5),SUM(k=6),MAX(CASE WHEN k=6 THEN ts END),MAX(CASE WHEN k=3 THEN ts END),thread_id IS NOT NULL,
            MAX(CASE WHEN http BETWEEN 400 AND 599 THEN ts*1000+http END)
          FROM ev WHERE k>0 GROUP BY thread_id";
        if(sqlite3_prepare_v2(db,Utf8(query),-1,out st,IntPtr.Zero)!=0)return result;
        int rc;
        while((rc=sqlite3_step(st))==100){
          long retry=sqlite3_column_int64(st,1),output=sqlite3_column_int64(st,2);
          result.Retries+=(int)sqlite3_column_int64(st,0);
          result.LastRetry=Math.Max(result.LastRetry,retry/1000000000);
          result.LastOutput=Math.Max(result.LastOutput,output/1000000000);
          result.Opened+=(int)sqlite3_column_int64(st,3);
          result.ModelTimeouts+=(int)sqlite3_column_int64(st,4);
          result.Closed+=(int)sqlite3_column_int64(st,5);
          result.LargeRequests+=(int)sqlite3_column_int64(st,6);
          result.LastLarge=Math.Max(result.LastLarge,sqlite3_column_int64(st,7));
          result.LastWs=Math.Max(result.LastWs,sqlite3_column_int64(st,8));
          long failure=sqlite3_column_int64(st,10);
          if(failure/1000>result.HttpTime){result.HttpTime=failure/1000;result.HttpCode=(int)(failure%1000);}
          if(retry>0){
            if(sqlite3_column_int64(st,9)!=0 && output>retry)result.Recovered++;
            else result.Pending++;
          }
        }
        result.Available=rc==101;
        if(result.Available)result.Missing="";
      }catch{result.Available=false;result.Missing="日志检测不可用";}
      finally{
        if(st!=IntPtr.Zero)sqlite3_finalize(st);
        if(db!=IntPtr.Zero)sqlite3_close(db);
      }
      return result;
    }
    public static string When(long ts){return ts>0?DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("HH:mm:ss"):"—";}
    public int Severity {
      get{
        if(!Available)return 0;
        if(Pending>0 && Timestamp-LastRetry<=90)return 3;
        if(Retries>0 || Closed>0 || ModelTimeouts>0 || LargeRequests>0)return 2;
        return LastOutput>0 && Timestamp-LastOutput<60?1:0;
      }
    }
    public string Headline {
      get {
        if(!Available)return Missing;
        if(Pending>0)return "有 "+Pending+" 组重试后未见新输出";
        if(Recovered>0)return "重试后已有输出";
        if(Closed>0)return "检测到连接关闭";
        if(ModelTimeouts>0)return "模型列表请求曾超时";
        if(LargeRequests>0)return "有大请求上传";
        if(LastOutput>0)return Timestamp-LastOutput<60?"近期有输出":"暂无新输出";
        if(Opened>0)return "已连接，等待输出记录";
        return "暂无近期活动";
      }
    }
    public string Detail {
      get{
        if(!Available)return "仅显示小请求结果，无法确认 Codex 对话状态。";
        return "输出 "+When(LastOutput)+"     最近重试 "+When(LastRetry)+"     WebSocket "+When(LastWs);
      }
    }
    public string Counts {
      get { return !Available?"":"重试 "+Retries+"   断连 "+Closed+"   模型列表超时 "+ModelTimeouts+"   大请求 "+LargeRequests; }
    }
    public string HttpLabel {
      get {return Available && HttpCode>0?"HTTP "+HttpCode:"";}
    }
    public string Report(){
      return "Codex 近 10 分钟    "+Headline+(HttpLabel.Length>0?"    "+When(HttpTime)+"  "+HttpLabel:"")+"\r\n"+Detail+
        (Available?"\r\n"+Counts+"    大请求为已记录的 HTTP 压缩请求体 ≥ 8 MB":"");
    }
  }
}
