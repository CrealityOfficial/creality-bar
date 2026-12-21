using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using BambuBar.Services;
using BambuBar.Models;
using BambuBar.UI;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static BambuBar.UI.Ui;

namespace BambuBar.App;

/// <summary>One on-demand camera per printer. Never changes printer camera settings.</summary>
public sealed class CameraWindow : Window
{
    private static readonly Dictionary<string,CameraWindow> OpenWindows=[];
    private readonly PrinterConfig _config;
    private readonly PrinterSession _session;
    private readonly CancellationTokenSource _cancel=new();
    private readonly CameraBridge _bridge=new();
    private readonly WebView2 _browser=new();
    private readonly TextBlock _state=Text("",12,color:Theme.Secondary);
    private bool _ready,_closed;
    private WindowState _previousWindowState = WindowState.Normal;
    private readonly ContentControl _pinHost = new();
    private readonly ContentControl _reconnectHost = new();
    public int StreamGeneration => _requestGeneration;
    private int _requestGeneration;
    private int _automaticRetries;
    private CancellationTokenSource? _mediaCancel;
    public int Frames { get; private set; }
    public int FrameWidth { get; private set; }
    public int FrameHeight { get; private set; }
    public string ConnectionState { get; private set; }="connecting";
    public string Diagnostic { get; private set; }="created";

    public static CameraWindow? Open(string? serial)
    {
        var session=serial is null?PrinterStore.Shared.Current:PrinterStore.Shared.Session(serial);
        if(session is null)return null;
        if(OpenWindows.TryGetValue(session.Id,out var existing)){existing.WindowState=WindowState.Normal;existing.Activate();return existing;}
        var window=new CameraWindow(session);OpenWindows[session.Id]=window;window.Show();return window;
    }
    public static void CloseAll(){foreach(var window in OpenWindows.Values.ToArray())window.Close();}
    private CameraWindow(PrinterSession session)
    {
        _session=session;_config=session.Config with {};
        Title=$"{L10n.T("Camera")} · {_config.Name} — Creality Monitor";
        Icon=BitmapFrame.Create(new Uri("pack://application:,,,/Resources/CrealityMonitor.ico"));
        Width=860;Height=590;MinWidth=500;MinHeight=360;Background=Theme.Brush(Theme.WindowColor);
        UpdatePin();
        UpdateConnectionControls();
        var heading=Row(12,Grow(Column(4,Text(_config.Name,20,Bold),Text(_config.ModelName+" · "+_config.Host,12,color:Theme.Secondary))),
            _pinHost,_reconnectHost).WithMargin(20,16,20,16);
        var footer=Row(8,Grow(Text("Camera pauses when minimized and disconnects when closed.",12,color:Theme.Secondary,wrap:true)),_state).WithMargin(20,10,20,12);
        var dock=new DockPanel();DockPanel.SetDock(heading,Dock.Top);dock.Children.Add(heading);DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);dock.Children.Add(_browser);Content=dock;
        Loaded+=async (_,_)=>await Initialize();
        StateChanged+=async (_,_)=>
        {
            var previous = _previousWindowState; _previousWindowState = WindowState;
            if(!_ready||_closed)return;
            if(WindowState==WindowState.Minimized)
            {
                _requestGeneration++; _mediaCancel?.Cancel(); ConnectionState="paused"; UpdateConnectionControls();
                try { await _browser.ExecuteScriptAsync("stop()"); } catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.COMException) {}
                _bridge.Dispose();
            }
            else if(previous==WindowState.Minimized) await Restart();
        };
        // Do not leave a legacy stream alive after an address or transport change.
        void CheckEndpoint()
        {
            if (session.Config.UsesWss != _config.UsesWss || session.Config.Host != _config.Host) Close();
        }
        session.Changed += CheckEndpoint;
        Closed+=(_,_)=>{session.Changed -= CheckEndpoint;_closed=true;_requestGeneration++;_cancel.Cancel();_bridge.Dispose();_browser.Dispose();_cancel.Dispose();OpenWindows.Remove(session.Id);};
    }
    private void UpdatePin()
    {
        _pinHost.Content=ControlButton(Topmost?"Unpin window":"Keep on top",Topmost?BambuBar.UI.Icon.Check:null,()=>{Topmost=!Topmost;UpdatePin();},Topmost?Palette.Accent:null);
        System.Windows.Automation.AutomationProperties.SetName(_pinHost,L10n.T(Topmost?"Pinned above other windows":"Keep on top"));
    }
    private void UpdateConnectionControls()
    {
        _state.Text=L10n.T(ConnectionState switch { "live"=>"Live camera", "failed"=>"Camera unavailable", "paused"=>"Camera paused while minimized", _=>"Connecting…" });
        _reconnectHost.Content=Push("Reconnect camera",()=>_ = Restart(),accent:ConnectionState=="failed");
    }
    private async Task Initialize()
    {
        try
        {
            Diagnostic="runtime: "+CoreWebView2Environment.GetAvailableBrowserVersionString();
            var environment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(AppPaths.DataDirectory,"CameraWebView"),new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required")).WaitAsync(TimeSpan.FromSeconds(15));
            Diagnostic="environment-ready";
            if(_closed)return;
            await _browser.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(15));
            Diagnostic="controller-ready";
            if(_closed)return;
            var core=_browser.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreDevToolsEnabled=false;
            core.Settings.IsStatusBarEnabled=false;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.NavigationStarting+=(_,e)=>{Diagnostic="navigation: "+e.Uri.Split(':')[0];if(_ready || !(e.Uri.StartsWith("about:blank",StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase)))e.Cancel=true;};
            core.WebMessageReceived+=async (_,e)=>await Message(e.WebMessageAsJson);
            core.NavigationCompleted+=async (_,e)=>{Diagnostic+=" | completed: "+e.IsSuccess+" "+e.WebErrorStatus;if(!_closed&&e.IsSuccess){_ready=true;await Restart();}};
            using var stream=typeof(CameraWindow).Assembly.GetManifestResourceStream("Camera.html")!;
            using var reader=new StreamReader(stream);
            _browser.NavigateToString(await reader.ReadToEndAsync());
        }
        catch(Exception e) when(e is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException or IOException or TimeoutException or DllNotFoundException or BadImageFormatException)
        {
            if(_closed)return;
            Diagnostic+=" | "+e.GetType().Name+": "+e.Message;
            _state.Text=L10n.T("Camera component unavailable");
            Content=Column(16,Text("Camera component unavailable",22,Bold),
                Text("Install Microsoft Edge WebView2 Runtime, then reopen the camera.",14,wrap:true),
                Push("Get WebView2 Runtime",()=>OpenWeb("https://developer.microsoft.com/microsoft-edge/webview2/#download"))).WithMargin(28);
            ConnectionState="runtime-unavailable";
        }
    }
    private static void OpenWeb(string uri)=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri){UseShellExecute=true});
    private async Task Restart(bool manual=true)
    {
        if(!_ready||_closed||WindowState == WindowState.Minimized)return;
        _mediaCancel?.Cancel();
        if(manual)_automaticRetries=0;
        _requestGeneration++;Frames=0;ConnectionState="connecting";UpdateConnectionControls();
        var chinese = L10n.T("Camera") == "摄像头";
        var secure = _session.Config.UsesWss;
        try { await _browser.ExecuteScriptAsync($"start({JsonSerializer.Serialize(chinese)},{JsonSerializer.Serialize(secure)})"); }
        catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.COMException){}
    }
    private async Task Message(string json)
    {
        if(_closed)return;
        try
        {
            using var doc=JsonDocument.Parse(json);var data=doc.RootElement;
            var type=data.GetProperty("type").GetString();
            if(type=="stats"){Frames=data.GetProperty("frames").GetInt32();FrameWidth=data.GetProperty("width").GetInt32();FrameHeight=data.GetProperty("height").GetInt32();if(Frames>0&&ConnectionState!="live"){ConnectionState="live";UpdateConnectionControls();}return;}
            if(type=="state"){ConnectionState=data.GetProperty("state").GetString()??"unknown";UpdateConnectionControls();if(data.TryGetProperty("detail",out var detail))Diagnostic=detail.GetString()??"";if(ConnectionState=="failed")
                {
                    _mediaCancel?.Cancel();var pending=_requestGeneration;
                    if(_automaticRetries++<2){_state.Text=L10n.T("Reconnecting camera…");await Task.Delay(2000);if(!_closed&&pending==_requestGeneration&&WindowState!=WindowState.Minimized)await Restart(false);}
                }return;}
            if(type is not ("mse-ready" or "offer") || WindowState == WindowState.Minimized) return;
            var generation=data.GetProperty("generation").GetInt32();
            _mediaCancel?.Cancel();
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
            _mediaCancel=cancel;
            var requestGeneration=_requestGeneration;
            void Send(string type,string value)
            {
                if(!_closed && requestGeneration==_requestGeneration && !cancel.IsCancellationRequested)
                    _browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{type,generation,value}));
            }
            try
            {
                if (type == "offer")
                {
                    var sdp = data.GetProperty("sdp").GetString() ?? "";
                    var answer = await _session.CameraAnswer(sdp, cancel.Token);
                    Send("answer", answer);
                    return;
                }
                if (_session.Config.UsesWss) throw new IOException("Secure camera requires WebRTC");
                var codecs = data.GetProperty("codecs").GetString() ?? "";
                if (codecs.Length > 512) return;
                await _bridge.Start(_session.Config,cancel.Token);
                using var socket=new System.Net.WebSockets.ClientWebSocket();
                socket.Options.SetRequestHeader("Authorization",_bridge.Authorization);
                await socket.ConnectAsync(_bridge.StreamUri,cancel.Token);
                var request=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{type="mse",value=codecs}));
                await socket.SendAsync(request,System.Net.WebSockets.WebSocketMessageType.Text,true,cancel.Token);
                var buffer=new byte[64*1024];
                while(!cancel.IsCancellationRequested)
                {
                    using var message=new MemoryStream();
                    System.Net.WebSockets.WebSocketReceiveResult result;
                    do
                    {
                        result=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),cancel.Token);
                        if(result.MessageType==System.Net.WebSockets.WebSocketMessageType.Close)throw new IOException("Camera stream closed");
                        message.Write(buffer,0,result.Count);
                        if(message.Length>4*1024*1024)throw new IOException("Oversized video fragment");
                    }while(!result.EndOfMessage);
                    if(result.MessageType==System.Net.WebSockets.WebSocketMessageType.Binary)Send("fragment",Convert.ToBase64String(message.ToArray()));
                    else
                    {
                        using var reply=JsonDocument.Parse(message.ToArray());
                        var kind=reply.RootElement.GetProperty("type").GetString();
                        var value=reply.RootElement.GetProperty("value").GetString()??"";
                        if(kind is "mse" or "error")Send(kind,value);
                    }
                }
            }
            catch(Exception e) when(e is HttpRequestException or IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException or System.ComponentModel.Win32Exception or System.Net.Sockets.SocketException)
            {
                if(!cancel.IsCancellationRequested){Diagnostic=e.GetType().Name+": "+e.Message;Send("error",type == "offer" ? (e is IOException ? e.Message : e.GetType().Name) : "Video connection unavailable");}
            }
            finally{if(ReferenceEquals(_mediaCancel,cancel))_mediaCancel=null;}
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }
    internal async Task Capture(string file)
    {
        if(!_ready||_closed)return;
        using var stream=File.Create(file);
        await _browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
    }
}
