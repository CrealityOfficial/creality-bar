using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static BambuBar.UI.Ui;
namespace BambuBar.UI;

public static class ThemeGallery
{
    public static FrameworkElement Build()
    {
        var grid=new AdaptiveGrid{MinColumnWidth=224,Spacing=12};
        foreach(var theme in Theme.Themes)grid.Children.Add(Card(theme));
        return Column(12,
            Row(8,Text("Color themes",18,Semibold),Spacer(),Text("Saved automatically",11,color:Theme.Secondary)),
            Text("Choose a palette. The window, tray and widgets update immediately.",12,color:Theme.Secondary,wrap:true),grid);
    }
    private static FrameworkElement Card(ColorTheme theme)
    {
        var selected=Theme.Current.Id==theme.Id;
        var bg=Theme.Hex(theme.Background);var surface=Theme.Hex(theme.Surface);var ink=Theme.Hex(theme.Text);var accent=Theme.Hex(theme.Accent);
        var preview=new Grid{Height=96,Background=Theme.Brush(bg)};
        preview.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(48)});preview.ColumnDefinitions.Add(new ColumnDefinition());
        var rail=Column(8,new Border{Height=4,Width=24,Background=Theme.Brush(accent),CornerRadius=new CornerRadius(2)},
            new Border{Height=4,Width=24,Background=Theme.Brush(ink,.15),CornerRadius=new CornerRadius(2)},
            new Border{Height=4,Width=24,Background=Theme.Brush(ink,.15),CornerRadius=new CornerRadius(2)});
        rail.Margin=new Thickness(8,16,8,0);rail.VerticalAlignment=VerticalAlignment.Top;preview.Children.Add(rail);
        var monitor=Column(8,Row(6,Text("Monitor",12,Semibold,Theme.Brush(ink)),Spacer(),Dot(accent,5)),
            new Border{Height=5,Background=Theme.Brush(accent),CornerRadius=new CornerRadius(2),HorizontalAlignment=HorizontalAlignment.Left,Width=72},
            Row(5,Grow(new Border{Height=16,Background=Theme.Brush(accent,.12),CornerRadius=new CornerRadius(4)}),
                Grow(new Border{Height=17,Background=Theme.Brush(Theme.Hex(theme.Highlight),.40),CornerRadius=new CornerRadius(4)}),
                Grow(new Border{Height=17,Background=Theme.Brush(Theme.Hex(theme.Detail),.22),CornerRadius=new CornerRadius(4)})));
        var inner=new Border{Child=monitor,Background=Theme.Brush(surface),CornerRadius=new CornerRadius(8),Padding=new Thickness(12),Margin=new Thickness(0,8,8,8)};
        Grid.SetColumn(inner,1);preview.Children.Add(inner);
        var colors=new[]{theme.First,theme.Second,theme.Third};
        var swatches=Row(0,[..colors.Select(c=>Grow(new Border{Height=5,Background=Theme.Brush(Theme.Hex(c))}))]);
        var expander=new Expander { Header=L10n.T("Preview palette"), FontSize=12, Foreground=Theme.Secondary, Content=Column(8,preview,Text(theme.Description,12,color:Theme.Secondary,wrap:true),Text(string.Join("  ",colors),12,color:Theme.Secondary,mono:true)), Margin=new Thickness(0,8,0,0) };
        var heading=Row(8,Grow(Text(theme.Name,14,Semibold)),selected?Icons.Make(Icon.CheckCircle,16,Theme.Brush(Palette.Accent)):null);
        var selectorContent=Column(8,heading,swatches);
        var border=new Border{Child=selectorContent,Padding=new Thickness(12),CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),
            Background=selected?Theme.Fill(.04):Theme.Surface,BorderBrush=selected?Theme.Brush(Palette.Accent):Theme.Hairline};
        var button=Button(border,()=>Theme.Select(theme.Id),tap=>{
            border.BorderBrush=selected||tap.IsMouseOver?Theme.Brush(Palette.Accent):Theme.Hairline;
            border.Opacity=tap.IsPressed ? .85 : 1;
        },theme.Name);
        System.Windows.Automation.AutomationProperties.SetName(button,L10n.T(theme.Name)+(selected?" · "+L10n.T("Selected"):""));
        return Column(0,button,expander);
    }
}
