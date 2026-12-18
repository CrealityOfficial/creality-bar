using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BambuBar.Services;
using BambuBar.Models;
using static BambuBar.UI.Ui;

namespace BambuBar.UI;

/// <summary>Per-job image cache. Loading a new job can never display another job's image.</summary>
public sealed class JobThumbnail : Border
{
    private sealed record Cached(Task<BitmapSource?> Task, DateTime Created);
    private static readonly Dictionary<string,Cached> Cache = [];
    private readonly PrinterSession? _session;
    private readonly PrinterStatus _status;
    private int _generation;
    public JobThumbnail(PrinterSession? session, PrinterStatus status, double width, double height)
    {
        _session=session; _status=status;
        Width=width;Height=height;CornerRadius=new CornerRadius(12);
        Background=Theme.Fill(.035);Padding=new Thickness(8);
        Child=Placeholder("Loading preview…");
        Loaded+=async (_,_) => await Load();
        Unloaded+=(_,_)=>_generation++;
    }
    private UIElement Placeholder(string text) => Column(8,
        Icons.Make(Icon.Cube,30,Theme.Secondary).Aligned(HorizontalAlignment.Center),
        Text(text,12,color:Theme.Secondary,wrap:true).Aligned(HorizontalAlignment.Center))
        .Aligned(vertical:VerticalAlignment.Center);
    private async Task Load()
    {
        var generation=++_generation;
        if (_session is null || (string.IsNullOrWhiteSpace(_status.JobName) &&
            (!_session.Config.UsesWss || _status.TaskId == null && _status.JobMediaId == null))){Child=Placeholder("No task preview");return;}
        var filename=string.IsNullOrEmpty(_status.JobFilePath)?_status.JobName:_status.JobFilePath;
        var key=string.Join("|",_session.Id,_session.Config.Host,_session.Config.UsesWss,_session.Config.MoonrakerPort,filename,_status.JobMediaId,_status.TaskId);
        if(!Cache.TryGetValue(key,out var cached) || cached.Task.IsCompleted && cached.Task.Result is null && DateTime.UtcNow-cached.Created>TimeSpan.FromSeconds(30))
        {
            if(Cache.Count>=48)Cache.Remove(Cache.MinBy(x=>x.Value.Created).Key);
            cached=new(Download(_session, _status),DateTime.UtcNow);
            Cache[key]=cached;
        }
        var image=await cached.Task;
        if(generation!=_generation || !IsLoaded)return;
        Child=image is null?Placeholder("No task preview"):new Image{Source=image,Stretch=Stretch.Uniform};
        ToolTip=L10n.T(image is null?"The print file has no available thumbnail.":"Current print preview");
    }
    private static async Task<BitmapSource?> Download(PrinterSession session, PrinterStatus status)
    {
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(session.Config.UsesWss ? 35 : 20));
            var data=await session.Thumbnail(status, timeout.Token);
            if(data is null)return null;
            using var stream=new MemoryStream(data);
            var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth=640;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();return bitmap;
        }
        catch(Exception e) when(e is System.Net.WebSockets.WebSocketException or System.Net.Http.HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException or ArgumentException or NotSupportedException or FormatException or System.Text.RegularExpressions.RegexMatchTimeoutException){return null;}
    }
}
