using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    internal static string DefaultConfigurationPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Nephren","settings-v1.json");
    private static string LegacyConfigurationPath => Path.Combine(Path.GetDirectoryName(DefaultConfigurationPath)!,"settings.json");
    private readonly ConfigurationStore configurationStore;
    private ConfigurationState configurationState = null!;
    private bool configurationRestartRequired;

    private static void ValidateSettingsValues(JsonObject values)
    {
        Settings settings;
        try { settings=values.Deserialize<Settings>() ?? throw new InvalidDataException("配置内容为空。"); }
        catch(JsonException error) { throw new InvalidDataException("配置字段类型无效。",error); }
        settings.BlueprintDisplay?.Validate();
        settings.BlueprintEditor?.Validate();
        foreach(string? path in new[]{settings.GamePath,settings.DataDirectory,settings.FfmpegPath})
            if(path is not null && (!Path.IsPathFullyQualified(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)) throw new InvalidDataException("配置中的目录或程序位置必须是有效绝对路径。");
        foreach(double? size in new[]{settings.WindowWidth,settings.WindowHeight,settings.LibraryWidth,settings.FilesHeight})
            if(size is { } number && (!double.IsFinite(number) || number < 0 || number > 32768)) throw new InvalidDataException("配置中的窗口尺寸无效。");
        if(settings.ArtworkBindings is { } bindings)
        {
            if(bindings.Count > 4096) throw new InvalidDataException("素材绑定数量过多。");
            foreach(var binding in bindings.Values)
                if(binding is null || string.IsNullOrWhiteSpace(binding.Name) || string.IsNullOrWhiteSpace(binding.RelativePath) || Path.IsPathRooted(binding.RelativePath) ||
                    binding.RelativePath.Replace('\\','/').Split('/').Any(part=>part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw new InvalidDataException("配置中的素材绑定位置无效。");
        }
        if(settings.LastFiles is { } files && (files.Count > 4096 || files.Any(pair=>pair.Value is null || pair.Value.Length > 8 || pair.Value.Any(item=>item is null))))
            throw new InvalidDataException("配置中的文件选择记录无效。");
        if(settings.LibraryOrders is { } orders && (orders.Count > 256 || orders.Any(pair=>!Path.IsPathFullyQualified(pair.Key) || pair.Value is null || pair.Value.Length > 10000 ||
            pair.Value.Any(key=>string.IsNullOrEmpty(key) || key.Length > 1024) || pair.Value.Distinct(StringComparer.OrdinalIgnoreCase).Count() != pair.Value.Length)))
            throw new InvalidDataException("领主排序配置无效。");
    }
    private Settings LoadSettings()
    {
        configurationState=configurationStore.Load();
        if(configurationState.CanWrite && configurationState.Values is { } values) return values.Deserialize<Settings>() ?? new(null,null);
        DiagnosticLog.Error("读取设置",new InvalidDataException(configurationState.Message));
        return new(null,null,WorkOffline:true);
    }
    private void SaveSettings(string? install,string dataDirectory,Dictionary<int,GameAssetRef> bindings,string? converter,bool offline)
    {
        if(configurationRestartRequired || !configurationState.CanWrite) { UpdateConfigurationStatus(); return; }
        var settings=new Settings(install,dataDirectory,bindings,converter,offline,
            RestoreBounds.Width > 0 ? RestoreBounds.Width : Width,RestoreBounds.Height > 0 ? RestoreBounds.Height : Height,
            LibraryColumn.ActualWidth >= 228 ? LibraryColumn.ActualWidth : null,LibraryFilesHeight.ActualHeight >= 100 ? LibraryFilesHeight.ActualHeight : null,
            ReviewPane.Visibility == Visibility.Visible,workspaceSelections,WorkspaceInfo.Visibility == Visibility.Collapsed,libraryOrders,
            CastlePane.DisplayOptions,checkForUpdates,includePrereleaseUpdates,CastlePane.EditorPreferences);
        try { configurationState=configurationStore.Save(configurationState,JsonSerializer.SerializeToNode(settings)!.AsObject()); }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            configurationState=configurationState with { CanWrite=false,Message="配置保存失败，已停止本次运行的后续配置写入："+error.Message+" 请核对配置备份，或重启重新读取。" };
            UpdateConfigurationStatus(); throw;
        }
        UpdateConfigurationStatus();
    }
    private void UpdateConfigurationStatus()
    {
        bool blocked=!configurationState.CanWrite || configurationRestartRequired;
        ConfigurationButton.Content=configurationRestartRequired ? "配置待重启" : blocked ? "配置已保护" : "配置备份";
        ConfigurationButton.ToolTip=(configurationRestartRequired ? "重启后应用已恢复的配置。" : configurationState.Message)+"\n配置："+settingsPath;
        ConfigurationNotice.Visibility=blocked ? Visibility.Visible : Visibility.Collapsed;
        ConfigurationNoticeText.Text=configurationRestartRequired ? "配置已恢复，重启后生效。" : configurationState.Message;
    }
    private void RequireConfigurationWritable()
    {
        if(configurationRestartRequired || !configurationState.CanWrite) throw new IOException("配置待恢复或重启，请先打开「配置备份」处理。当前作品仍可正常保存。");
    }
    private void ConfigurationClick(object sender,RoutedEventArgs e) => Run(()=>ShowConfiguration(DialogOwner));
    private bool ShowConfiguration(Window? owner)
    {
        CheckpointBeforeOperation();
        var dialog=new ConfigurationWindow(configurationStore);
        if(owner?.IsVisible == true) dialog.Owner=owner;
        if(dialog.ShowDialog() != true || !dialog.Changed) return false;
        configurationRestartRequired=true; UpdateConfigurationStatus();
        Status.Text="配置已恢复；请保存当前作品，然后重启应用配置。";
        return true;
    }
    private void SettingsConfiguration(Window owner)
    {
        if(ShowConfiguration(owner)) owner.Close();
    }
}
