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
    readonly ComboBox models=new ComboBox{MinWidth=120,Margin=new Thickness(4),Visibility=Visibility.Collapsed};
    readonly Button login,server,send,stop,clear,read;
    readonly string path;
    readonly Func<bool> allowed;
    CancellationTokenSource active;
    bool dataConsent,closed;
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
    }
    void Reset(){
        chat.Clear();dataConsent=false;messages.Children.Clear();
        Write(path==null?"어떤 작업을 해 볼까요?":"어떤 연출을 만들어 볼까요?");
    }
    void Disconnect(){
        if(chat.Server!=null)chat.Server.Dispose();
        chat.Server=null;server.Content=path==null?"MCP 서버 선택":"MCP 연결";
    }
    async Task Connect(CancellationToken token){
        if(path!=null&&!allowed())throw new InvalidOperationException("스튜디오 하단에서 로컬 MCP 허용을 켜 주세요.");
        if(chat.Server!=null||selected==null)return;
        var client=new Mcp(selected,arguments);
        try{
            await client.Connect(token);token.ThrowIfCancellationRequested();
            if(path!=null&&!client.Studio)throw new InvalidDataException();
            chat.Server=client;server.Content="MCP 연결 해제";
            Write(Path.GetFileName(selected)+" 연결됨    도구 "+client.Tools.Count+"개");
        }catch{client.Dispose();throw;}
    }
    bool Confirm(string heading,string text){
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
        dock.Children.Add(new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Padding=new Thickness(8),Background=ColorOf("#13161C"),Foreground=Brushes.White,BorderThickness=new Thickness(0)});
        return modal.ShowDialog()==true;
    }
    async void Work(Func<CancellationToken,Task> job){
        if(active!=null||closed)return;
        active=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        foreach(var b in new Control[]{login,server,clear,models,read,send})b.IsEnabled=false;
        stop.Visibility=Visibility.Visible;
        try{await job(active.Token);}
        catch(Exception ex){
            if(active.IsCancellationRequested||ex is OperationCanceledException)Write("요청을 중단했어요. 이미 적용된 변경은 유지돼요.");
            else if(ex is InvalidOperationException)Write(ex.Message);
            else if(ex is System.Net.Http.HttpRequestException)Write("OpenAI 연결에 실패했어요. 네트워크와 계정 권한을 확인해 주세요.");
            else Write("연결 또는 응답을 확인할 수 없어요.  "+ex.GetType().Name);
            Disconnect();
        }finally{
            active.Dispose();active=null;
            if(closed)Disconnect();
            foreach(var b in new Control[]{login,server,clear,models,read,send})b.IsEnabled=true;
            stop.Visibility=Visibility.Collapsed;
        }
    }
    void Login(){
        if(account!=null){
            account=null;chat.Reply=null;models.ItemsSource=null;models.Visibility=Visibility.Collapsed;
            login.Content="Continue with ChatGPT";Reset();Write("로그아웃했어요.");return;
        }
        Work(async token=>{
            Write("기본 브라우저에서 ChatGPT 플랜 사용을 승인해 주세요.");
            var next=new Account();
            await next.Login(token);
            token.ThrowIfCancellationRequested();
            account=next;chat.Reply=next.Respond;
            models.DisplayMemberPath="Value";models.SelectedValuePath="Key";models.ItemsSource=next.Models;models.SelectedIndex=0;
            models.Visibility=Visibility.Visible;login.Content="로그아웃";Reset();Write("ChatGPT 플랜 연결됨");
        });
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
        if(active!=null||String.IsNullOrWhiteSpace(text))return;
        Work(async token=>{
            if(text=="/read"&&selected==null)throw new InvalidOperationException("스튜디오 MCP 서버를 먼저 선택해 주세요.");
            await Connect(token);
            bool local=text=="/tools"||text=="/read"||text.StartsWith("/call ",StringComparison.Ordinal);
            if(!local&&account!=null&&!dataConsent){
                if(!Confirm("ChatGPT 플랜 사용량이 차감될 수 있어요.",
                    "요청과 최근 대화, 도구 정의, 스튜디오 레이어·문구·이미지 이름 및 실행 결과가 OpenAI에 전송됩니다. 개인정보를 포함하지 마세요.\n\n도구 실행은 매번 확인해요. 새 대화를 시작하면 다시 동의할 수 있어요."))return;
                dataConsent=true;
            }
            Write(text,true);
            if(typed&&(local||account!=null))prompt.Clear();
            await chat.Run(text,token);
        });
    }
    public static void Attach(Window window,Panel host,TextBox box,Button send,Button toggle,string path,Func<bool> allowed){
        new Client(window,host,box,send,toggle,path,allowed);
    }
    Client(Window owner,Panel host,TextBox box,Button submit,Button toggle,string bundled,Func<bool> permission){
        window=owner;prompt=box;send=submit;selected=path=bundled;allowed=permission;
        chat.Show=s=>Write(s);
        chat.Approve=(name,args)=>Confirm("도구 실행을 허용할까요?    "+name,Path.GetFileName(selected)+"\n\n"+args+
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
        if(toggle!=null)toggle.Click+=(s,e)=>host.Visibility=host.IsVisible?Visibility.Collapsed:Visibility.Visible;
        Action go=()=>{host.Visibility=Visibility.Visible;Submit(prompt.Text.Trim(),true);};
        send.Click+=(s,e)=>go();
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
