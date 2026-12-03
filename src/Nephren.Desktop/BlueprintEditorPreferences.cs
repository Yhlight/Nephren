using System.IO;
using Nephren.Core;

namespace Nephren.Desktop;

public enum BlueprintSelectionScope { All, Buildings, Ground, Markers }

public sealed record BlueprintEditorPreferences(bool FollowSelection=true,int[]? Favorites=null,int[]? Recent=null,
    double ToolsWidth=157,double InspectorWidth=195,double TimelineHeight=176,int InspectorTab=0,int ToolPage=0,
    BlueprintSelectionScope SelectionScope=BlueprintSelectionScope.All,int PreviewSpeed=2,bool StopAtPause=true)
{
    public void Validate()
    {
        if(!Enum.IsDefined(SelectionScope) || PreviewSpeed is not (1 or 2 or 4 or 8) || new[]{ToolsWidth,InspectorWidth,TimelineHeight}.Any(value=>!double.IsFinite(value) || value<0 || value>32768) || InspectorTab is <0 or >3 || ToolPage is <0 or >2 ||
            new[]{Favorites,Recent}.Any(ids=>ids is not null && (ids.Length>4096 || ids.Any(id=>CastleCatalog.Find(id) is null))))
            throw new InvalidDataException("蓝图编辑偏好无效。");
    }
}
