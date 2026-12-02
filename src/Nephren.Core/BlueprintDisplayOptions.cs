namespace Nephren.Core;

public sealed record BlueprintDisplayOptions(bool ConstructionOrder = false, double MarkerScale = 1, double HoverScale = 1)
{
    public void Validate()
    {
        if (!double.IsFinite(MarkerScale) || MarkerScale is < 0.5 or > 3 ||
            !double.IsFinite(HoverScale) || HoverScale is < 1 or > 2)
            throw new InvalidDataException("蓝图显示倍率超出范围。");
    }
}
