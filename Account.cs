using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace RottiAI {
internal sealed class Account {
    const string Issuer="https://auth.openai.com", Api="https://api.openai.com/v1";
    const string Scope="openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
    static readonly HttpClient http=new HttpClient(new HttpClientHandler{SslProtocols=System.Security.Authentication.SslProtocols.Tls12,AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromMinutes(2),MaxResponseContentBufferSize=8388608};
    static readonly string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RottiAI");
    string bearer;
    internal string Model,AgentName;
    // Agent display metadata is optional. A profile name or email is never an agent label.
    internal static string AgentLabel(Map source){
        string name=(source.Text("agent_name")??"").Trim();
        if(name.Length<1||name.Length>24||!System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[\p{L}\p{M}\p{N} !！._\-]+\z"))return null;
        return name;
    }
    internal readonly Dictionary<string,string> Models=new Dictionary<string,string>();
    static string Url64(byte[] data){return Convert.ToBase64String(data).TrimEnd('=').Replace('+','-').Replace('/','_');}
    static byte[] Decode(string s){return Convert.FromBase64String(s.Replace('-','+').Replace('_','/').PadRight((s.Length+3)/4*4,'='));}
    static string RandomId(){var b=new byte[32];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(b);return Url64(b);}
    internal static string NormalizeHost(string value){
        const string prefix="urn:uuid:";
        string id=value.Trim();
        if(id.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))id=id.Substring(prefix.Length);
        var guid=Guid.ParseExact(id,"D").ToString("D");
        if(guid[14]!='4'||!"89ab".Contains(guid[19]))throw new InvalidDataException();
        return prefix+guid;
    }
    static string Host(){
        Directory.CreateDirectory(home);
        string path=Path.Combine(home,"host");
        using(var gate=new System.Threading.Mutex(false,"Local\\RottiAI.Host")){
            if(!gate.WaitOne(3000))throw new TimeoutException();
            try{
                var previous=File.Exists(path)?File.ReadAllText(path):null;
                var value=NormalizeHost(previous??Guid.NewGuid().ToString("D"));
                if(value!=previous)File.WriteAllText(path,value);
                return value;
            }finally{gate.ReleaseMutex();}
        }
    }
    internal static string Verify(string token,Map keys,string client,string nonce){
        if(String.IsNullOrWhiteSpace(token))throw new InvalidDataException("ID 토큰 누락");
        var parts=token.Split('.');
        if(parts.Length!=3)throw new InvalidDataException("토큰 형식");
        var header=Json.Parse(Encoding.UTF8.GetString(Decode(parts[0])));
        if(header.Text("alg")!="RS256"||String.IsNullOrEmpty(header.Text("kid")))throw new InvalidDataException("서명 형식");
        var key=keys.Rows("keys").SingleOrDefault(k=>k.Text("kid")==header.Text("kid")&&k.Text("kty")=="RSA"&&
            (k.Text("use")??"sig")=="sig"&&(k.Text("alg")??"RS256")=="RS256");
        if(key==null)throw new InvalidDataException("공개키 선택");
        using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey})){
            rsa.PersistKeyInCsp=false;
            rsa.ImportParameters(new RSAParameters{Modulus=Decode(key.Text("n")),Exponent=Decode(key.Text("e"))});
            if(!rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0]+"."+parts[1]),"SHA256",Decode(parts[2])))throw new InvalidDataException("서명 불일치");
        }
        var body=Json.Parse(Encoding.UTF8.GetString(Decode(parts[1])));
        double now=(DateTime.UtcNow-new DateTime(1970,1,1)).TotalSeconds;
        if(body.Text("iss")!=Issuer)throw new InvalidDataException("발급처");
        object aud;
        if(!body.TryGetValue("aud",out aud))throw new InvalidDataException("수신자 누락");
        var ids=aud as object[]??new object[]{aud};
        if(ids.Length!=1||!Equals(ids[0],client))throw new InvalidDataException("수신 앱");
        if(body.ContainsKey("azp")&&body.Text("azp")!=client)throw new InvalidDataException("승인 앱");
        if(body.Text("nonce")!=nonce)throw new InvalidDataException(body.ContainsKey("nonce")?"일회용 값 불일치":"일회용 값 누락");
        if(!body.ContainsKey("exp")||Convert.ToDouble(body["exp"])<=now)throw new InvalidDataException("만료 시각");
        if(!body.ContainsKey("iat")||Convert.ToDouble(body["iat"])>now+90)throw new InvalidDataException("발급 시각");
        if(String.IsNullOrWhiteSpace(body.Text("sub")))throw new InvalidDataException("계정 식별자");
        return body.Text("sub");
    }
    static async Task<Map> Fetch(HttpRequestMessage msg,CancellationToken token){
        using(msg)using(var response=await http.SendAsync(msg,token)){
            if(!response.IsSuccessStatusCode){
                string phase=msg.Method==HttpMethod.Post?"로그인 코드 교환":msg.RequestUri.AbsolutePath.EndsWith("models")?"모델 목록 조회":"로그인 서명 확인";
                throw new InvalidOperationException(phase+" 단계에서 연결이 거절됐어. (HTTP "+(int)response.StatusCode+")");
            }
            return Json.Parse(await response.Content.ReadAsStringAsync());
        }
    }
    static async Task<string> Callback(TcpListener listener,string redirect,string state,CancellationToken token){
        using(token.Register(listener.Stop)){
            while(true){
                using(var socket=await listener.AcceptTcpClientAsync())
                using(token.Register(socket.Close))
                using(var stream=socket.GetStream())
                using(var reader=new StreamReader(stream,Encoding.ASCII)){
                    var line=await reader.ReadLineAsync();
                    if(line==null||line.Length>16384||!line.StartsWith("GET /auth/callback?"))continue;
                    for(int i=0;i<80;i++){
                        string header=await reader.ReadLineAsync();
                        if(String.IsNullOrEmpty(header))break;
                        if(header.Length>16384||i==79)throw new InvalidDataException();
                    }
                    var url=new Uri(new Uri(redirect),line.Split(' ')[1]);
                    var q=HttpUtility.ParseQueryString(url.Query);
                    if(url.GetLeftPart(UriPartial.Path)!=redirect||q["state"]!=state)continue;
                    bool ok=q["error"]==null&&!String.IsNullOrEmpty(q["code"]);
                    byte[] reply=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nCache-Control: no-store\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\nReturn to Rotti AI to check the connection.");
                    await stream.WriteAsync(reply,0,reply.Length,token);
                    if(!ok)throw new InvalidOperationException("로그인 승인을 받지 못했어요.");
                    return url.Query;
                }
            }
        }
    }
    internal static string AuthorizeUrl(string client,string host,string redirect,string nonce,string state,string verifier){
            var q=HttpUtility.ParseQueryString("");
            q["client_id"]=client??"dynamic_agent_client";
            if(client==null)q["agent_name_hint"]="Rotti AI";
            q["ext_agent_host_id"]=host;q["response_type"]="code";q["redirect_uri"]=redirect;
            q["scope"]=Scope;q["resource"]=Api;q["nonce"]=nonce;q["state"]=state;q["code_challenge_method"]="S256";
            using(var sha=SHA256.Create())q["code_challenge"]=Url64(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            return Issuer+"/api/accounts/authorize?"+q;
    }
    internal async Task Login(CancellationToken token){
        string host=Host(),path=Path.Combine(home,"registration"),client=null,subject=null;
        if(File.Exists(path)){
            var prior=Json.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser)));
            client=prior.Text("client");subject=prior.Text("subject");AgentName=AgentLabel(prior);
        }
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.ExclusiveAddressUse=true;listener.Start();
        string redirect="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/auth/callback";
        string nonce=RandomId(),state=RandomId(),verifier=RandomId(),callback;
        try{
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AuthorizeUrl(client,host,redirect,nonce,state,verifier)){UseShellExecute=true});
            callback=await Callback(listener,redirect,state,token);
        }finally{listener.Stop();}
        var result=HttpUtility.ParseQueryString(callback);
        var issued=result["client_id"]??client;
        if(String.IsNullOrWhiteSpace(issued)||issued=="dynamic_agent_client"||(client!=null&&issued!=client))throw new InvalidDataException();
        var data=await Fetch(new HttpRequestMessage(HttpMethod.Post,Issuer+"/api/accounts/oauth/token"){
            Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"grant_type","authorization_code"},{"client_id",issued},
                {"code",result["code"]},{"code_verifier",verifier},{"redirect_uri",redirect},{"resource",Api}})},token);
        var keys=await Fetch(new HttpRequestMessage(HttpMethod.Get,Issuer+"/.well-known/jwks.json"),token);
        string sub;
        try{sub=Verify(data.Text("id_token"),keys,issued,nonce);}
        catch(InvalidDataException e){throw new InvalidOperationException("로그인 검증 실패 ("+e.Message+")");}
        catch(Exception e){throw new InvalidOperationException("로그인 검증 실패 (응답 해석 "+e.GetType().Name+")");}
        if(subject!=null&&sub!=subject)throw new InvalidDataException();
        var verifiedClaims=Json.Parse(Encoding.UTF8.GetString(Decode(data.Text("id_token").Split('.')[1])));
        AgentName=AgentLabel(data)??AgentLabel(verifiedClaims)??AgentName;
        File.WriteAllBytes(path,ProtectedData.Protect(Encoding.UTF8.GetBytes(Json.Encode(new {client=issued,subject=sub,agent_name=AgentName})),null,DataProtectionScope.CurrentUser));
        if(!(data.Text("scope")??"").Split(' ').Contains("chatgpt.tokens.use.direct"))
            throw new InvalidOperationException("ChatGPT 플랜 사용 권한을 허용해 주세요.");
        bearer=data.Text("access_token");
        if(String.IsNullOrEmpty(bearer))throw new InvalidDataException();
        var catalog=await Fetch(Request(HttpMethod.Get,"models"),token);
        foreach(var m in catalog.Rows("models").Where(m=>m.Text("visibility")=="list"))
            Models[m.Text("slug")]=m.Text("display_name")??m.Text("slug");
        if(Models.Count==0)throw new InvalidOperationException("사용 가능한 모델이 없어요.");
        Model=Models.Keys.First();
    }
    HttpRequestMessage Request(HttpMethod method,string route){
        var msg=new HttpRequestMessage(method,Api+"/"+route);
        msg.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",bearer);
        return msg;
    }
    internal static async Task<string> StreamText(StreamReader reader){
        var buffer=new StringBuilder();
        string line;
        while((line=await reader.ReadLineAsync())!=null){
            if(!line.StartsWith("data:"))continue;
            var data=Json.Parse(line.Substring(5));
            switch(data.Text("type")){
                case "response.output_text.delta":buffer.Append(data.Text("delta"));break;
                case "response.completed":if(buffer.Length>0)return buffer.ToString();throw new InvalidDataException();
                case "error":case "response.failed":case "response.incomplete":throw new InvalidOperationException("응답이 완료되지 않아 실행하지 않았어요.");
            }
            if(buffer.Length>65536)throw new InvalidDataException();
        }
        throw new EndOfStreamException();
    }
    internal async Task<string> Respond(string instructions,object[] input,CancellationToken token){
        using(var msg=Request(HttpMethod.Post,"responses")){
            msg.Content=new StringContent(Json.Encode(new {model=Model,instructions,input,store=false,stream=true}),Encoding.UTF8,"application/json");
            using(var response=await http.SendAsync(msg,HttpCompletionOption.ResponseHeadersRead,token)){
                if(!response.IsSuccessStatusCode)throw new InvalidOperationException("ChatGPT 요청 실패 ("+(int)response.StatusCode+")  "+(response.StatusCode==HttpStatusCode.Unauthorized?"다시 로그인해 주세요.":"플랜 권한과 사용 한도를 확인해 주세요."));
                using(var stream=await response.Content.ReadAsStreamAsync())
                using(token.Register(stream.Close))
                using(var reader=new StreamReader(stream))return await StreamText(reader);
            }
        }
    }
}
}
