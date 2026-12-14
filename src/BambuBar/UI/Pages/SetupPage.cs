using System.Windows;
using System.Windows.Controls;
using BambuBar.App;
using BambuBar.Models;
using BambuBar.Platform;
using BambuBar.Protocol;
using BambuBar.Services;
using BambuBar.UI;
using static BambuBar.UI.Pages.PageKit;
using static BambuBar.UI.Ui;
namespace BambuBar.UI.Pages;
public sealed class SetupPage : ContentControl
{
    private static PrinterStore Store => PrinterStore.Shared;
    private readonly TextBox _host = new() { MinWidth = 220, Padding = new Thickness(8), ToolTip = "Printer IP or ws://host:port" };
    private readonly TextBox _name = new() { MinWidth = 220, Padding = new Thickness(8) };
    private readonly CheckBox _login = new() { Content = "Open Creality Monitor at sign-in", IsChecked = false };
    private bool _busy;
    private string _message = "Enter the printer IP, or pick a device saved in Creality Print. No cloud account is required.";
    public SetupPage()
    {
        Content = new Live(() => (_busy, _message, Store.SlicerPrinters, Store.Discovered.Count, Store.IsConfigured), Build);
        _host.KeyDown += (_,e) => { if(e.Key == System.Windows.Input.Key.Enter) Connect(); };
        IsVisibleChanged += (_,_) => { if(IsVisible) { Store.ReloadSlicerPrinters(); if(Navigation.Shared.SetupCandidate is {} d) { Pick(d.Host,d.Name); Navigation.Shared.SetupCandidate=null; } } };
    }
    private UIElement Build()
    {
        _login.Content = L10n.T("Open Creality Monitor at sign-in");
        _host.ToolTip = L10n.T("Printer IP or ws://host:port");
        var rows = new List<UIElement?>
        {
            PageHeader("Add a Creality printer", "Print status, filament and desktop widgets — connected to Creality Print compatible printers."),
            Panel(Text(_message, 13, color: Theme.Secondary, wrap: true),16,14),
            SectionLabel("1  Choose a printer"),
            Row(10,Push("Refresh list",Store.ReloadSlicerPrinters),Push("Import Creality settings…",Import)),
        };
        var devices = new StackPanel();
        foreach(var p in Store.SlicerPrinters.Where(p=>Store.Session(p.Serial) is null))
        {
            var item=p;
            var modelName = PrinterModel.NameFor(p.ModelCode);
            var details = Column(3, Text(modelName, 12.5, Semibold), Text($"{p.Host}" + (string.IsNullOrWhiteSpace(p.Name) ? "" : " · " + p.Name), 11.5, color: Theme.Secondary));
            var cover = new CrealityCoverView(modelName, 52, 48);
            devices.Children.Add(Button(Panel(Row(10, cover, Grow(details)), 12, 8), () => Pick(item.Host!, item.Name ?? "")).WithMargin(0,0,0,6));
        }
        if (devices.Children.Count > 0) rows.Add(new ScrollViewer { Content=devices, MaxHeight=190, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled });
        if(Store.ReadySlicerPrinters.Count>1) rows.Add(Push($"Add all {Store.ReadySlicerPrinters.Count} saved printers",()=>{Store.AddAll(Store.ReadySlicerPrinters);Navigation.Shared.AddingPrinter=false;}));
        rows.Add(SectionLabel("2  Connection"));
        rows.Add(Row(10,Text("Printer IP",12).Sized(120),Reuse.Place(_host)));
        rows.Add(Row(10,Text("Display name",12).Sized(120),Reuse.Place(_name)));
        rows.Add(Text("Enter the printer IP on the same network. Save after the connection check succeeds.",12,color:Theme.Secondary,wrap:true));
        rows.Add(new Expander { Header=L10n.T("Advanced connection details"), Foreground=Theme.Secondary, FontSize=12, Content=Text("The address is checked before saving. Standard Creality LAN uses WebSocket 9999; Moonraker 7125 adds material and stage details when available. Protected WSS devices require their own authorized connection.",12,color:Theme.Secondary,wrap:true).WithMargin(0,8,0,0) });
        rows.Add(Reuse.Place(_login));
        var button=ControlButton(_busy?"Connecting…":"Connect",null,Connect,Palette.AccentDeep,prominent:true);button.IsEnabled=!_busy;
        rows.Add(Row(12,button,Store.IsConfigured?Push("Cancel",()=>Navigation.Shared.AddingPrinter=false):null));
        AllowDrop=true;
        Drop -= OnDrop; Drop += OnDrop;
        return Column(16,[..rows]);
    }
    private void Pick(string host,string name) { _host.Text=host; _name.Text=name; }
    private void Import()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Title=L10n.T("Choose Creality Print deviceInfo.json"),Filter="Creality device settings|deviceInfo.json|JSON files|*.json",InitialDirectory=SlicerImport.SuggestedFolder};
        if(dialog.ShowDialog()==true){var count=Store.ImportSlicerSettings(dialog.FileName);_message=$"Imported {count} Creality device entries. Pick one to connect.";Live.Invalidate();}
    }
    private void OnDrop(object sender,DragEventArgs e) { if(e.Data.GetData(DataFormats.FileDrop) is string[] {Length:>0} paths){var count=Store.ImportSlicerSettings(paths[0]);_message=$"Imported {count} device entries.";Live.Invalidate();} }
    private async void Connect()
    {
        if(_busy)return;
        if(string.IsNullOrWhiteSpace(_host.Text)){_message="Enter a printer IP to connect";Live.Invalidate();_host.Focus();return;}
        _busy=true;_message="Checking the printer…";Live.Invalidate();
        try
        {
            var host=_host.Text.Trim();var match=Store.SlicerPrinters.FirstOrDefault(p=>p.Host==host);
            var d=await PrinterDiscovery.Inspect(host,match?.Serial);
            var config=new PrinterConfig{Host=host,Serial=d.Serial.ToUpperInvariant(),Name=string.IsNullOrWhiteSpace(_name.Text)?d.Name:_name.Text.Trim(),ModelCode=d.ModelCode};
            Store.Connect(config);Navigation.Shared.AddingPrinter=false;
            if(_login.IsChecked==true&&!LoginItem.Shared.IsEnabled)LoginItem.Shared.SetEnabled(true);
            _host.Text="";_name.Text="";_message="Connected. You can add another printer here.";
        }
        catch(Exception e){_message="Connection failed: "+e.Message+" Check the IP and LAN access settings.";}
        finally{_busy=false;Live.Invalidate();}
    }
}
