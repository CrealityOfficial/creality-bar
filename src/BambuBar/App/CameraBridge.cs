using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BambuBar.Models;
using BambuBar.Services;

namespace BambuBar.App;

/// <summary>Loopback-only video adapter. A Windows job terminates it even if the UI process crashes.</summary>
internal sealed class CameraBridge : IDisposable
{
    private Process? _process;
    private IntPtr _job;
    private string? _configFile;
    private int _port;
    private string _password="";
    public string Authorization => "Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes("monitor:"+_password));
    public Uri StreamUri => new($"ws://127.0.0.1:{_port}/api/ws?src=printer");
    private static int FreePort(){var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();return port;}
    private static string Executable()
    {
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Creality Monitor","Runtime");
        Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,"go2rtc-v1.9.15.exe");
        const string expected="994AA42768D2D6E1BBCF561C85BF9C46CAFA705A90A13537CD38BE2FAEE287DE";
        if(File.Exists(file) && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))==expected)return file;
        using var embedded=typeof(CameraBridge).Assembly.GetManifestResourceStream("CameraBridge.exe")!;
        using var memory=new MemoryStream();embedded.CopyTo(memory);var bytes=memory.ToArray();
        if(Convert.ToHexString(SHA256.HashData(bytes))!=expected)throw new IOException("Video component integrity check failed");
        var temporary=file+"."+Guid.NewGuid()+".tmp";
        File.WriteAllBytes(temporary,bytes);
        try{File.Move(temporary,file,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}
        return file;
    }
    public async Task Start(PrinterConfig config,CancellationToken token)
    {
        if(_process is {HasExited:false})return;
        Dispose();
        if(PrinterMedia.CameraEndpoint(config).Scheme!="http")throw new IOException("Encrypted camera needs a supported secure video token");
        _port=FreePort();_password=Guid.NewGuid().ToString("N");
        var configuration=new
        {
            api=new{listen="127.0.0.1:"+_port,origin="",username="monitor",password=_password,local_auth=true},
            rtsp=new{listen=""},
            srt=new{listen=""},
            webrtc=new{listen="",ice_servers=Array.Empty<object>()},
            streams=new{printer="webrtc:"+PrinterMedia.CameraEndpoint(config).AbsoluteUri+"#format=creality"},
            log=new{level="error"}
        };
        _configFile=Path.Combine(AppPaths.DataDirectory,"camera-"+Guid.NewGuid()+".json");
        File.WriteAllText(_configFile,JsonSerializer.Serialize(configuration),new UTF8Encoding(false));
        var start=new ProcessStartInfo(Executable()){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        start.ArgumentList.Add("-config");start.ArgumentList.Add(_configFile);
        _process=Process.Start(start)??throw new IOException("Video adapter did not start");
        _process.OutputDataReceived+=(_,_)=>{};_process.ErrorDataReceived+=(_,_)=>{};
        _process.BeginOutputReadLine();_process.BeginErrorReadLine();
        _job=CreateJobObject(IntPtr.Zero,null);
        var info=new ExtendedLimitInformation{BasicLimitInformation=new BasicLimitInformation{LimitFlags=0x2000}};
        if(_job==IntPtr.Zero || !SetInformationJobObject(_job,9,ref info,(uint)Marshal.SizeOf<ExtendedLimitInformation>()) || !AssignProcessToJobObject(_job,_process.Handle))
        {Dispose();throw new IOException("Could not manage video adapter lifetime");}
        using var client=new HttpClient{Timeout=TimeSpan.FromSeconds(1)};
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization",Authorization);
        for(var i=0;i<30;i++)
        {
            token.ThrowIfCancellationRequested();
            if(_process.HasExited)throw new IOException("Video adapter exited");
            try{using var response=await client.GetAsync($"http://127.0.0.1:{_port}/api",token);if(response.IsSuccessStatusCode)return;}
            catch(HttpRequestException){}
            catch(TaskCanceledException) when(!token.IsCancellationRequested){}
            await Task.Delay(100,token);
        }
        throw new IOException("Video adapter did not become ready");
    }
    public void Dispose()
    {
        if(_job!=IntPtr.Zero){CloseHandle(_job);_job=IntPtr.Zero;}
        if(_process is not null){try{if(!_process.HasExited)_process.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}_process.Dispose();_process=null;}
        if(_configFile is not null){try{File.Delete(_configFile);}catch(IOException){}catch(UnauthorizedAccessException){}_configFile=null;}
    }
    [StructLayout(LayoutKind.Sequential)]private struct BasicLimitInformation{public long PerProcessUserTimeLimit,PerJobUserTimeLimit;public uint LimitFlags;public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;public uint ActiveProcessLimit;public UIntPtr Affinity;public uint PriorityClass,SchedulingClass;}
    [StructLayout(LayoutKind.Sequential)]private struct IoCounters{public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount,ReadTransferCount,WriteTransferCount,OtherTransferCount;}
    [StructLayout(LayoutKind.Sequential)]private struct ExtendedLimitInformation{public BasicLimitInformation BasicLimitInformation;public IoCounters IoInfo;public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr CreateJobObject(IntPtr attributes,string? name);
    [DllImport("kernel32.dll")]private static extern bool SetInformationJobObject(IntPtr job,int infoClass,ref ExtendedLimitInformation info,uint length);
    [DllImport("kernel32.dll")]private static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
}
