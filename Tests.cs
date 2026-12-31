using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace RottiAI {
static class Tests {
    static void Check(bool b){if(!b)throw new Exception("Check failed");}
    static void Serve(){
        Console.SetIn(new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false)));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
        string line;
        while((line=Console.ReadLine())!=null){
            Map m=Json.Parse(line);
            if(!m.ContainsKey("id"))continue;
            object result;
            switch(m.Text("method")){
            case "initialize":result=new {protocolVersion="2025-11-25",serverInfo=new {name="echo"}};break;
            case "tools/list":result=new {tools=new[]{new {name="echo",inputSchema=new {type="object"}}}};break;
            default:result=new {content=new[]{new {type="text",text=((Map)((Map)m["params"])["arguments"]).Text("text")}}};break;
            }
            Console.WriteLine(Json.Encode(new {jsonrpc="2.0",id=m["id"],result}));
        }
    }
    static string B64(byte[] b){return Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');}
    static void Identity(){
        using(var key=new RSACryptoServiceProvider(2048,new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey})){
            key.PersistKeyInCsp=false;
            var pub=key.ExportParameters(false);
            var keys=Json.Parse(Json.Encode(new {keys=new[]{new {kid="test",kty="RSA",n=B64(pub.Modulus),e=B64(pub.Exponent)}}}));
            var head=B64(Encoding.UTF8.GetBytes(Json.Encode(new {alg="RS256",kid="test"})));
            var body=B64(Encoding.UTF8.GetBytes(Json.Encode(new {iss="https://auth.openai.com",exp=4102444800L,iat=1700000000,aud="c",nonce="n",sub="s"})));
            var data=head+"."+body;
            string jwt=data+"."+B64(key.SignData(Encoding.ASCII.GetBytes(data),"SHA256"));
            Check(Account.Verify(jwt,keys,"c","n")=="s");
            var array=head+"."+B64(Encoding.UTF8.GetBytes(Json.Encode(new {iss="https://auth.openai.com",exp=4102444800L,iat=1700000000,aud=new[]{"c"},nonce="n",sub="s"})));
            Check(Account.Verify(array+"."+B64(key.SignData(Encoding.ASCII.GetBytes(array),"SHA256")),keys,"c","n")=="s");
            try{Account.Verify(jwt,keys,"c","wrong");throw new Exception();}catch(InvalidDataException){}
            try{Account.Verify(jwt,keys,"wrong","n");throw new Exception();}catch(InvalidDataException){}
        }
    }
    internal static async Task Exercise(string server,bool studio){
        using(var m=new Mcp(server,studio?"":"--echo")){
            var token=CancellationToken.None;
            await m.Connect(token);
            Check(m.Studio==studio);
            var log="";
            var c=new Conversation{Server=m,Show=s=>log+=s,Approve=(n,a)=>false};
            await c.Run("/tools",token);
            Check(log.Contains(studio?"레이어":"echo"));
            var action=studio?Json.Encode(new {tool="studio_create",arguments=new {id="sample",kind="text",properties=new {Text="로띠"},durationMs=100}}):
                Json.Encode(new {tool="echo",arguments=new {text="안녕하세요"}});
            c.Reply=(rules,input,t)=>Task.FromResult(input.Length>(studio?2:1)?"done":action);
            try{await c.Run("create",token);throw new Exception();}catch(OperationCanceledException){}
            int count=0;
            c.Approve=(n,a)=>{count++;return true;};
            await c.Run("create",token);
            Check(count==1&&log.EndsWith("done"));
            if(studio){
                await c.Run("/read",token);Check(log.Contains("레이어 1개")&&!log.Contains("sample")&&!log.Contains("studio_")&&log.Contains("“로띠” 텍스트 레이어를 추가할게!"));
                c.Clear();
                const string image="iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
                c.Attachment=new Map{{"id","bin-id"},{"name","icon.png"},{"png",image}};
                int reads=0,step=0;
                c.Assets=k=>{
                    if(k=="list")return "[{\"name\":\"asset.png\",\"key\":\"file:test\"}]";
                    Check(k=="file:test");reads++;
                    return Json.Encode(new {id="asset-id",name="asset.png",png=image});
                };
                c.Reply=(rules,ctx,t)=>{
                    var body=Json.Encode(ctx);
                    Check(body.Contains("asset.png"));
                    if(step<2)Check(body.Contains("input_image")&&body.Contains(image));
                    else Check(!body.Contains(image));
                    step++;
                    return Task.FromResult(step==1?Json.Encode(new {tool="project_image",arguments=new {key="file:test"}}):"ok");
                };
                await c.Run("use image",token);
                c.Attachment=null;
                await c.Run("continue",token);
                Check(step==3&&reads==1);
                c.Reply=(rules,ctx,t)=>Task.FromResult(Json.Encode(new {tool="project_image",arguments=new {key="file:missing"}}));
                try{await c.Run("bad key",token);throw new Exception();}catch(InvalidOperationException){}
                Check(reads==1);
            }
            else {await c.Run("/call echo "+Json.Encode(new {text="한글"}),token);Check(log.EndsWith("한글"));}
            try{await c.Run("/call missing {}",token);throw new Exception();}catch(InvalidOperationException){}
        }
    }
    [STAThread] static int Main(string[] args){
        if(args.Length>0&&args[0]=="--echo"){Serve();return 0;}
        try{
            Identity();
            Check(Account.AgentLabel(new Map{{"name","이름"},{"email","private@example.org"}})==null);
            Check(Account.AgentLabel(new Map{{"agent_name","로뛰!"}})=="로뛰!");
            Check(Account.AgentLabel(new Map{{"agent_name","별빛"}})=="별빛");
            Check(Account.AgentLabel(new Map{{"agent_name","x@y.example"}})==null);
            string uuid=Guid.NewGuid().ToString("D");
            Check(Account.NormalizeHost(uuid)=="urn:uuid:"+uuid);
            Check(Account.NormalizeHost("urn:uuid:"+uuid)=="urn:uuid:"+uuid);
            var state=Json.Parse(Json.Encode(new {items=new[]{new {Id="bar01",Name="브레이크 게이지"}}}));
            var edit=Json.Parse(Json.Encode(new {id="bar01",properties=new {Color="#FFE08830",Width=500}}));
            Check(Conversation.Describe("studio_update",edit,state,false)=="“브레이크 게이지”의 색상과 크기를 바꿀게!");
            Check(Conversation.Plain("**bar01** 색상을 바꿨어!","",state)=="“브레이크 게이지” 색상을 바꿨어!");
            Check(Conversation.Plain("studio_update {revision:4}","확인했어!",state)=="확인했어!");
            var sse="data: {\"type\":\"response.output_text.delta\",\"delta\":\"ok\"}\n\ndata: {\"type\":\"response.completed\"}\n";
            using(var r=new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(sse))))Check(Account.StreamText(r).Result=="ok");
            Exercise(typeof(Tests).Assembly.Location,false).GetAwaiter().GetResult();
            Console.WriteLine("PASS OIDC, SSE, MCP stdio, Unicode, review, tool loop");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
}
