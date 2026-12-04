using System.IO;
using Nephren.Core;

namespace Nephren.Desktop;

public enum BlueprintSelectionScope { All, Buildings, Ground, Markers }
public enum BlueprintToolDock { Toolbox, Left, Right, Floating }

public sealed record BlueprintToolPalettePlacement(string Category, BlueprintToolDock Dock,
    double X = .15, double Y = .15, double Width = 190, double Height = 260, bool Collapsed = false);

public sealed record BlueprintEditorPreferences(bool FollowSelection=true,int[]? Favorites=null,int[]? Recent=null,
    double ToolsWidth=157,double InspectorWidth=195,double TimelineHeight=176,int InspectorTab=0,int ToolPage=0,
    BlueprintSelectionScope SelectionScope=BlueprintSelectionScope.All,int PreviewSpeed=2,bool StopAtPause=true,
    bool ShowGuides=true,bool SnapEnabled=false,bool SnapToBuildings=true,bool RepeatPaste=false,Dictionary<string,string>? Shortcuts=null,
    BlueprintToolPalettePlacement[]? ToolPalettes=null)
{
    public void Validate()
    {
        BlueprintActionCatalog.Validate(Shortcuts);
        var categories = CastleCatalog.Tools.Select(tool => tool.Group).Distinct().ToHashSet();
        if (ToolPalettes is { } palettes && (palettes.Length > categories.Count ||
            palettes.Any(item => item is null || !categories.Contains(item.Category) || !Enum.IsDefined(item.Dock) ||
                !double.IsFinite(item.X) || item.X is < 0 or > 1 || !double.IsFinite(item.Y) || item.Y is < 0 or > 1 ||
                !double.IsFinite(item.Width) || item.Width is < 120 or > 1000 || !double.IsFinite(item.Height) || item.Height is < 72 or > 2000) ||
            palettes.Select(item => item.Category).Distinct().Count() != palettes.Length))
            throw new InvalidDataException("绘图工具布局无效。");
        if(!Enum.IsDefined(SelectionScope) || PreviewSpeed is not (1 or 2 or 4 or 8) || new[]{ToolsWidth,InspectorWidth,TimelineHeight}.Any(value=>!double.IsFinite(value) || value<0 || value>32768) || InspectorTab is <0 or >3 || ToolPage is <0 or >2 ||
            new[]{Favorites,Recent}.Any(ids=>ids is not null && (ids.Length>4096 || ids.Any(id=>CastleCatalog.Find(id) is null))))
            throw new InvalidDataException("蓝图编辑偏好无效。");
    }
}
