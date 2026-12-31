using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace RottiAI {
public sealed class Client {
    readonly Conversation chat=new Conversation();
    readonly Window window;
    readonly TextBox prompt;
    readonly StackPanel messages=new StackPanel();
    readonly ScrollViewer transcript=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly WrapPanel actions=new WrapPanel();
    ComboBox models=new ComboBox{MinWidth=120,Margin=new Thickness(4),Visibility=Visibility.Collapsed};
    readonly Button login,server,send,stop,clear,read;
    readonly string path;
    readonly Func<bool> allowed;
    CancellationTokenSource active;
    bool dataConsent,closed;
    Action<string> notify;
    Action<string> nameChanged;
    Button attachment;
    object idleIcon;
    void RemoveAttachment(){
        chat.Attachment=null;
        if(attachment!=null){attachment.Content=idleIcon;attachment.ToolTip="이미지 첨부";}
    }
    string selected,arguments="";
    Account account;
    static SolidColorBrush ColorOf(string s){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));}
    static Button ButtonFor(string text){
        return new Button{Content=text,Padding=new Thickness(10,5,10,5),Margin=new Thickness(3),MinHeight=30,
            Background=ColorOf("#2C3442"),Foreground=Brushes.White,BorderThickness=new Thickness(0),Cursor=Cursors.Hand};
    }
    Button Action(string title,Action task){
        var b=ButtonFor(title);b.Click+=(s,e)=>task();actions.Children.Add(b);return b;
    }
    void Write(string text,bool user=false){
        if(closed)return;
        messages.Children.Add(new TextBlock{Text=text.Length>6000?text.Substring(0,6000)+"…":text,TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(10,5,12,5),Foreground=ColorOf(user?"#FFB68C":"#E3EAF5"),FontSize=14});
        if(messages.Children.Count>70)messages.Children.RemoveAt(0);
        transcript.ScrollToEnd();
        if(!user&&notify!=null)notify(text);
    }
    void Reset(){
        chat.Clear();RemoveAttachment();dataConsent=false;messages.Children.Clear();
        Write(path==null?"어떤 작업을 해 볼까요?":"어떤 연출을 만들어 볼까요?");
    }
    void Disconnect(){
        if(chat.Server!=null)chat.Server.Dispose();
        chat.Server=null;server.Content=path==null?"MCP 서버 선택":"MCP 연결";
    }
    async Task Connect(CancellationToken token){
        if(path!=null&&!allowed())throw new InvalidOperationException("스튜디오 연결을 확인해 주세요.");
        if(chat.Server!=null||selected==null)return;
        var client=new Mcp(selected,arguments);
        try{
            await client.Connect(token);token.ThrowIfCancellationRequested();
            if(path!=null&&!client.Studio)throw new InvalidDataException();
            chat.Server=client;server.Content="MCP 연결 해제";
            if(!client.Studio)Write(Path.GetFileName(selected)+" 연결됨    도구 "+client.Tools.Count+"개");
        }catch{client.Dispose();throw;}
    }
    bool Confirm(string heading,string text,string details=null){
        var modal=new Window{Owner=window,Title="Rotti AI",Width=540,Height=350,MinHeight=260,MinWidth=360,Background=ColorOf("#191E27"),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=window.FontFamily};
        var dock=new DockPanel{Margin=new Thickness(18)};
        modal.Content=dock;
        var head=new TextBlock{Text=heading,Foreground=Brushes.White,FontSize=16,Margin=new Thickness(0,0,0,12),TextWrapping=TextWrapping.Wrap};
        DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);
        var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var no=ButtonFor("취소");no.IsCancel=true;
        var yes=ButtonFor("허용");yes.Background=ColorOf("#BE491C");yes.Click+=(s,e)=>modal.DialogResult=true;
        bar.Children.Add(no);bar.Children.Add(yes);DockPanel.SetDock(bar,Dock.Bottom);dock.Children.Add(bar);
        if(details!=null){
            var detail=new TextBox{Text=details,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=120,Background=ColorOf("#13161C"),Foreground=Brushes.White};
            var expander=new Expander{Header="실행할 명령 자세히 보기",Content=detail,Foreground=Brushes.White,Margin=new Thickness(0,6,0,6)};
            DockPanel.SetDock(expander,Dock.Bottom);dock.Children.Add(expander);
        }
        dock.Children.Add(new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Padding=new Thickness(8),Background=ColorOf("#13161C"),Foreground=Brushes.White,BorderThickness=new Thickness(0)});
        return modal.ShowDialog()==true;
    }
    async void Work(Func<CancellationToken,Task> job){
        if(active!=null||closed)return;
        if(attachment!=null)attachment.IsEnabled=false;
        active=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        foreach(var b in new Control[]{login,server,clear,models,read,send})b.IsEnabled=false;
        stop.Visibility=Visibility.Visible;
        if(notify!=null){send.Content="연결 중";stop.Visibility=Visibility.Collapsed;}
        try{await job(active.Token);}
        catch(Exception ex){
            if(active.IsCancellationRequested||ex is OperationCanceledException)Write(Equals(send.Content,"로그인 취소")?"로그인을 취소했어.":"요청을 멈췄어. 이미 적용한 변경은 그대로 뒀어.");
            else if(ex is InvalidOperationException)Write(ex.Message.StartsWith("도구 실행 중단")?
                (ex.Message.Contains("stale_revision")?"작업 중에 프로젝트가 바뀌어서 멈췄어. 지금 모습에서 이어갈까?":"편집을 진행할 수 없어서 멈췄어. 현재 프로젝트를 확인해 줘."):ex.Message);
            else if(ex is System.Net.Http.HttpRequestException)Write("OpenAI 연결에 실패했어요. 네트워크와 계정 권한을 확인해 주세요.");
            else Write("연결이 끊겼거나 답변을 읽지 못했어. 연결 상태를 확인해 줘.");
            Disconnect();
        }finally{
            if(attachment!=null)attachment.IsEnabled=true;
            active.Dispose();active=null;
            if(closed)Disconnect();
            foreach(var b in new Control[]{login,server,clear,models,read,send})b.IsEnabled=true;
            send.Content="보내기";stop.Visibility=Visibility.Collapsed;
        }
    }
    void Login(){
        if(account!=null){
            if(nameChanged!=null)nameChanged(null);
            account=null;chat.Reply=null;models.ItemsSource=null;models.Visibility=Visibility.Collapsed;
            login.Content="Continue with ChatGPT";Reset();Write("로그아웃했어요.");return;
        }
        Work(SignIn);
    }
    async Task SignIn(CancellationToken token){
            if(notify!=null){send.Content="로그인 취소";send.IsEnabled=true;}
            Write("기본 브라우저에서 ChatGPT 플랜 사용을 승인해 주세요.");
            var next=new Account();
            await next.Login(token);
            token.ThrowIfCancellationRequested();
            account=next;chat.Reply=next.Respond;
            if(nameChanged!=null)nameChanged(next.AgentName);
            models.DisplayMemberPath="Value";models.SelectedValuePath="Key";models.ItemsSource=next.Models;models.SelectedIndex=0;
            models.Visibility=Visibility.Visible;login.Content="로그아웃";Write("ChatGPT 플랜 연결됨");
    }
    void Server(){
        if(chat.Server!=null){Disconnect();Reset();if(path==null)selected=null;return;}
        if(path==null){
            var dlg=new OpenFileDialog{Title="신뢰하는 로컬 MCP 서버 선택",Filter="MCP 서버|*.exe"};
            if(dlg.ShowDialog(window)!=true)return;
            if(!Confirm("선택한 프로그램을 현재 사용자 권한으로 실행할까요?",dlg.FileName+"\n\n신뢰하는 stdio 서버만 실행하세요."))return;
            selected=dlg.FileName;arguments="";Reset();
        }
        Work(Connect);
    }
    void Submit(string text,bool typed){
        if(active!=null)return;
        bool photoOnly=String.IsNullOrWhiteSpace(text)&&chat.Attachment!=null;
        if(photoOnly)text="첨부한 이미지를 살펴보고 이 프로젝트에 어떻게 활용할 수 있을지 알려 줘.";
        if(String.IsNullOrWhiteSpace(text))return;
        Work(async token=>{
            if(text=="/read"&&selected==null)throw new InvalidOperationException("스튜디오 MCP 서버를 먼저 선택해 주세요.");
            await Connect(token);
            bool local=text=="/tools"||text=="/read"||text.StartsWith("/call ",StringComparison.Ordinal);
            if(!local&&notify!=null&&account==null){
                prompt.IsReadOnly=true;
                try{await SignIn(token);}
                finally{prompt.IsReadOnly=false;}
            }
            token.ThrowIfCancellationRequested();
            if(!local&&account!=null&&!dataConsent){
                string privacy=notify==null?
                    "요청, 최근 대화, 연결한 도구의 설명과 실행 결과를 OpenAI로 보내요. 스튜디오를 연결하면 프로젝트의 레이어와 문구, 이미지 이름도 포함돼요.\n\n새 대화를 시작하면 다시 물어볼게요.":
                    "요청과 최근 대화, 레이어와 문구, 이미지 이름, 첨부한 이미지, 편집 도구 설명과 실행 결과를 OpenAI로 보내요.\n\n폴더 이미지 목록 공유와 도구 실행은 따로 확인해요. 새 프로젝트를 만들거나 다른 프로젝트를 열면 다시 물어볼게요.";
                if(!Confirm("ChatGPT 플랜을 사용해 요청을 보낼까요?",privacy+"\n\n개인정보는 입력하지 마세요."))return;
                dataConsent=true;
            }
            Write((photoOnly?"이미지 첨부":text)+(!local&&chat.Attachment!=null?"  ["+chat.Attachment.Text("name")+"]":""),true);
            if(!local&&notify!=null){send.Content="중단";send.IsEnabled=true;notify("프로젝트를 살펴보고 있어.");}
            bool tookInput=typed&&prompt.Text.Trim()==text&&(local||account!=null);
            if(tookInput)prompt.Clear();
            try{await chat.Run(text,token);}
            catch{
                if(tookInput&&!token.IsCancellationRequested&&prompt.Text.Length==0)prompt.Text=text;
                throw;
            }
            if(!local)RemoveAttachment();
        });
    }
    public static Action AttachEmbedded(Window owner,Panel panel,TextBox input,Button submit,Button toggle,Button menu,Button attach,ComboBox selector,string serverPath,string args,Func<bool> enabled,Action<string> assistant,Func<string,string> assets){
        return AttachNamed(owner,panel,input,submit,toggle,menu,attach,selector,serverPath,args,enabled,assistant,assets,null);
    }
    public static Action AttachNamed(Window owner,Panel panel,TextBox input,Button submit,Button toggle,Button menu,Button attach,ComboBox selector,string serverPath,string args,Func<bool> enabled,Action<string> assistant,Func<string,string> assets,Action<string> displayName){
        var client=new Client(owner,panel,input,submit,toggle,serverPath,enabled);
        client.arguments=args;
        client.notify=assistant;client.nameChanged=displayName;
        if(Environment.GetEnvironmentVariable("ROTTI_AI_LOGIN_ON_OPEN")=="1"){
            Environment.SetEnvironmentVariable("ROTTI_AI_LOGIN_ON_OPEN",null);
            EventHandler first=null;
            first=(s,e)=>{owner.ContentRendered-=first;client.Login();};
            owner.ContentRendered+=first;
        }
        client.chat.Assets=assets;
        client.attachment=attach;client.idleIcon=attach.Content;
        client.actions.Children.Remove(client.models);
        client.models=selector;
        selector.SelectionChanged+=(s,e)=>{if(client.account!=null&&selector.SelectedValue!=null)client.account.Model=(string)selector.SelectedValue;};
        attach.Click+=(s,e)=>{
            if(client.chat.Attachment!=null){client.RemoveAttachment();assistant("첨부만 해제했어. 이미지는 빈에 남겨 뒀어.");return;}
            try{
                string image=assets("");if(image==null)return;
                client.chat.Attachment=Json.Parse(image);
                attach.Content="×";attach.ToolTip=client.chat.Attachment.Text("name")+"   첨부 해제";
                assistant("이미지 빈에 넣었어. 다음 요청에 함께 보낼게.");
            }catch(Exception){assistant("이미지를 불러올 수 없어. 파일 형식과 용량을 확인해 줘.");}
        };
        client.actions.Visibility=Visibility.Collapsed;
        menu.Click+=(s,e)=>{
            var list=new ContextMenu{PlacementTarget=menu,Placement=System.Windows.Controls.Primitives.PlacementMode.Top,
                Background=ColorOf("#20242E"),Foreground=Brushes.White,FontFamily=owner.FontFamily};
            Action<string,Action> add=(caption,click)=>{
                var item=new MenuItem{Header=caption,IsEnabled=client.active==null};
                item.Click+=(o,x)=>click();list.Items.Add(item);
            };

            if(client.account!=null)add("로그아웃",client.Login);
            else add("Continue with ChatGPT",client.Login);
            var extend=menu.Tag as Action<ContextMenu>;
            if(extend!=null)extend(list);
            list.IsOpen=true;
        };
        return ()=>{
            if(client.active!=null)client.active.Cancel();else client.Disconnect();
            client.Reset();input.Clear();
        };
    }
    public static void Attach(Window window,Panel host,TextBox box,Button send,Button toggle,string path,Func<bool> allowed){
        new Client(window,host,box,send,toggle,path,allowed);
    }
    Client(Window owner,Panel host,TextBox box,Button submit,Button toggle,string bundled,Func<bool> permission){
        window=owner;prompt=box;send=submit;selected=path=bundled;allowed=permission;
        chat.Show=s=>Write(s);
        chat.Approve=(name,args)=>chat.Server!=null&&chat.Server.Studio?
            Confirm("이대로 진행할까?",chat.Plan+(account==null?"":"\n\n실행 결과는 ChatGPT에도 전달돼."),name+"\n"+args):Confirm("도구 실행을 허용할까요?    "+name,Path.GetFileName(selected)+"\n\n"+args+
            (account!=null?"\n\nAI 요청 중에는 실행 결과도 모델에 전달됩니다.":""));
        var body=new DockPanel{Background=ColorOf("#191E27"),Margin=new Thickness(4)};
        host.Children.Add(body);
        DockPanel.SetDock(actions,Dock.Top);body.Children.Add(actions);
        login=Action("Continue with ChatGPT",Login);actions.Children.Add(models);
        models.SelectionChanged+=(s,e)=>{if(account!=null&&models.SelectedValue!=null)account.Model=(string)models.SelectedValue;};
        server=Action(path==null?"MCP 서버 선택":"MCP 연결",Server);
        if(path!=null)server.Visibility=Visibility.Collapsed;
        read=Action(path==null?"도구 목록":"프로젝트 확인",()=>Submit(path==null?"/tools":"/read",false));
        clear=Action("새 대화",Reset);
        stop=Action("중단",()=>{if(active!=null)active.Cancel();});stop.Visibility=Visibility.Collapsed;
        transcript.Content=messages;body.Children.Add(transcript);
        if(toggle!=null&&bundled==null)toggle.Click+=(s,e)=>host.Visibility=host.IsVisible?Visibility.Collapsed:Visibility.Visible;
        Action go=()=>{if(notify==null)host.Visibility=Visibility.Visible;Submit(prompt.Text.Trim(),true);};
        send.Click+=(s,e)=>{if(active!=null)active.Cancel();else go();};
        prompt.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.None&&!e.ImeProcessedKey.Equals(Key.Enter)){e.Handled=true;go();}};
        owner.Closed+=(s,e)=>{closed=true;if(active!=null)active.Cancel();else Disconnect();};
        Reset();
    }
    [STAThread] public static void Main(){
        var app=new Application();
        var w=new Window{Title="Rotti AI",Width=740,Height=540,MinHeight=380,MinWidth=480,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            Background=ColorOf("#11151C"),Foreground=Brushes.White,FontFamily=new FontFamily("Paperlogy 4 Regular, Segoe UI"),FontSize=14};
        var dock=new DockPanel{Margin=new Thickness(16)};w.Content=dock;
        var title=new TextBlock{Text="Rotti AI",FontWeight=FontWeights.Bold,FontSize=22,Foreground=ColorOf("#FF9960"),Margin=new Thickness(6,2,0,14)};
        DockPanel.SetDock(title,Dock.Top);dock.Children.Add(title);
        var row=new DockPanel{Margin=new Thickness(4,10,4,0)};DockPanel.SetDock(row,Dock.Bottom);dock.Children.Add(row);
        var send=ButtonFor("보내기");send.Background=ColorOf("#C54A21");DockPanel.SetDock(send,Dock.Right);row.Children.Add(send);
        var prompt=new TextBox{Padding=new Thickness(12),MaxLength=8192,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLines=6,Background=ColorOf("#242A35"),Foreground=Brushes.White,CaretBrush=Brushes.White,BorderThickness=new Thickness(0)};
        row.Children.Add(prompt);
        var host=new Grid();dock.Children.Add(host);
        Attach(w,host,prompt,send,null,null,null);
        app.Run(w);
    }
}
}
