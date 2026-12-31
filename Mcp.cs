using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace RottiAI {
internal static class Json {
    static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=8388608,RecursionLimit=64};}
    internal static string Encode(object o){return Serializer().Serialize(o);}
    internal static Map Parse(string s){return (Map)Serializer().DeserializeObject(s);}
    internal static string Text(this Map m,string key){object o;return m.TryGetValue(key,out o)?o as string:null;}
    internal static IEnumerable<Map> Rows(this Map m,string key){
        object o;return m.TryGetValue(key,out o)&&o is object[]?((object[])o).OfType<Map>():Enumerable.Empty<Map>();
    }
}
internal sealed class Mcp:IDisposable {
    Process proc;
    StreamWriter input;
    int seq;
    internal readonly Dictionary<string,Map> Tools=new Dictionary<string,Map>();
    internal bool Studio;
    internal Mcp(string path,string args){
        if(!Path.IsPathRooted(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||path.StartsWith(@"\\"))
            throw new InvalidOperationException("로컬 실행 파일을 선택해 주세요.");
        var info=new ProcessStartInfo(path,args){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(path),
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=new UTF8Encoding(false,true)
        };
        info.EnvironmentVariables.Remove("OPENAI_API_KEY");
        proc=Process.Start(info);
        proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
        input=new StreamWriter(proc.StandardInput.BaseStream,new UTF8Encoding(false)){NewLine="\n",AutoFlush=true};
    }
    void Send(object payload){input.WriteLine(Json.Encode(payload));}
    async Task<Map> Rpc(string method,object parameters,CancellationToken token){
        var id=++seq;
        using(var timer=CancellationTokenSource.CreateLinkedTokenSource(token)){
            timer.CancelAfter(15000);
            using(timer.Token.Register(Stop)){
                try{
                    Send(new {jsonrpc="2.0",id,method,@params=parameters});
                    for(int i=0;i<128;i++){
                        string line=await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                        if(line==null||line.Length>8388608)throw new IOException("MCP 연결이 종료됐어요.");
                        var result=Json.Parse(line);
                        if(result.Text("jsonrpc")!="2.0")throw new InvalidDataException();
                        if(!result.ContainsKey("id"))continue;
                        if(result.ContainsKey("method")){
                            Send(new {jsonrpc="2.0",id=result["id"],error=new {code=-32601,message="Not supported"}});
                            continue;
                        }
                        if(!Equals(result["id"],id)||result.ContainsKey("error"))throw new InvalidDataException("MCP 요청이 거절됐어요.");
                        return (Map)result["result"];
                    }
                    throw new InvalidDataException();
                }finally{timer.Token.ThrowIfCancellationRequested();}
            }
        }
    }
    internal async Task Connect(CancellationToken token){
        var init=await Rpc("initialize",new {protocolVersion="2025-11-25",capabilities=new {},clientInfo=new {name="Rotti AI",version="0.1.0"}},token);
        if(!new[]{"2025-11-25","2025-06-18","2025-03-26","2024-11-05"}.Contains(init.Text("protocolVersion")))throw new InvalidDataException();
        Studio=((Map)init["serverInfo"]).Text("name")=="rotti-fx-studio2";
        Send(new {jsonrpc="2.0",method="notifications/initialized"});
        string cursor=null;
        for(int i=0;i<32;i++){
            var list=await Rpc("tools/list",cursor==null?(object)new {}:new {cursor},token);
            foreach(var tool in list.Rows("tools"))Tools.Add(tool.Text("name"),tool);
            cursor=list.Text("nextCursor");
            if(String.IsNullOrEmpty(cursor))return;
        }
        throw new InvalidDataException();
    }
    internal async Task<string> Call(string name,Map args,CancellationToken token){
        if(!Tools.ContainsKey(name))throw new InvalidOperationException("등록되지 않은 도구예요.");
        var reply=await Rpc("tools/call",new {name,arguments=args},token);
        string text=String.Join("\n",reply.Rows("content").Where(r=>r.Text("type")=="text").Select(r=>r.Text("text")));
        if(reply.ContainsKey("isError")&&Equals(true,reply["isError"])){
            string reason=null;
            if(Studio)try{reason=Json.Parse(text).Text("error");}catch{}
            throw new InvalidOperationException("도구 실행 중단  "+(reason??name));
        }
        return String.IsNullOrEmpty(text)&&reply.ContainsKey("structuredContent")?Json.Encode(reply["structuredContent"]):text;
    }
    void Stop(){try{if(!proc.HasExited)proc.Kill();}catch{}}
    public void Dispose(){try{input.Close();}catch{}Stop();proc.Dispose();}
}
}
