using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed partial class ConfigurationWindow
{
    private readonly DockPanel backupHeader=new() { Margin=new Thickness(9,4,9,1),LastChildFill=true };
    private readonly TextBlock emptyHint=new() { Text="暂无自动备份。可选择备份文件查看和恢复。",Margin=new Thickness(0,8,0,8),TextWrapping=TextWrapping.Wrap };
    private static string ShortVersion(string writer) => string.IsNullOrWhiteSpace(writer) ? "未知版本" : writer.Split('+',2)[0];

    private ListBox CreateBackupList()
    {
        Header("创建时间",160,Dock.Left); Header("状态",72,Dock.Right); Header("来源版本",double.NaN,null);
        Panel.Children.Add(backupHeader);
        var row=new FrameworkElementFactory(typeof(DockPanel));
        row.SetValue(DockPanel.LastChildFillProperty,true);
        Column(0,160,Dock.Left); Column(2,72,Dock.Right); Column(1,double.NaN,null);
        var list=new ListBox { Height=138,Margin=new Thickness(0,4,0,5),HorizontalContentAlignment=HorizontalAlignment.Stretch,
            ItemTemplate=new DataTemplate(typeof(ConfigurationBackup)) { VisualTree=row } };
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Auto);
        return list;

        void Header(string text,double width,Dock? dock)
        {
            var label=new TextBlock { Text=text,Width=width,Style=(Style)FindResource("MutedLabel") };
            if(dock is { } side) DockPanel.SetDock(label,side);
            backupHeader.Children.Add(label);
        }
        void Column(int column,double width,Dock? dock)
        {
            var text=new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(FrameworkElement.WidthProperty,width);
            text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
            if(dock is { } side) text.SetValue(DockPanel.DockProperty,side);
            text.SetBinding(TextBlock.TextProperty,new Binding { Converter=new BackupColumn(column) });
            text.SetBinding(FrameworkElement.ToolTipProperty,new Binding(column == 1 ? nameof(ConfigurationBackup.Writer) : nameof(ConfigurationBackup.Path)));
            row.AppendChild(text);
        }
    }
    private sealed class BackupColumn(int column):IValueConverter
    {
        public object Convert(object value,System.Type targetType,object parameter,CultureInfo culture) => value is ConfigurationBackup backup ? column switch
        {
            0=>backup.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss",culture),
            1=>ShortVersion(backup.Writer),
            _=>backup.CanRestore ? "可恢复" : backup.Version > ConfigurationStore.FormatVersion ? "较新格式" : "不可恢复"
        } : "";
        public object ConvertBack(object value,System.Type targetType,object parameter,CultureInfo culture) => throw new System.NotSupportedException();
    }
}
